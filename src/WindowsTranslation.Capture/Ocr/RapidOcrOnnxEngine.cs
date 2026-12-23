using System.Diagnostics;
using RapidOcrNet;
using SkiaSharp;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using CoreOcrLine = WindowsTranslation.Core.Models.OcrLine;
using CoreOcrResult = WindowsTranslation.Core.Models.OcrResult;

namespace WindowsTranslation.Capture.Ocr;

public sealed class RapidOcrOnnxEngine : IOcrEngine, ISkiaOcrEngine, IDisposable
{
    private const int SmallImageUpscaleThresholdPx = 880;
    private const int MaxDetectorResizePx = 2400;

    private readonly string _customModelDirectory;
    private readonly int _numThreads;
    private readonly object _sync = new();
    private RapidOcr? _engine;
    private string? _initError;
    private bool _disposed;

    public RapidOcrOnnxEngine(string? customModelDirectory = null, int? numThreads = null)
    {
        _customModelDirectory = customModelDirectory?.Trim() ?? string.Empty;
        _numThreads = numThreads ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    }

    public OcrEngineKind Kind => OcrEngineKind.RapidOcrOnnx;

    public bool IsLatinOnlyModel
    {
        get
        {
            var located = RapidOcrModelLocator.Locate(_customModelDirectory);
            if (!located.IsComplete) return false;
            var recName = Path.GetFileName(located.RecPath);
            return recName.Contains("latin", StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsAvailable
    {
        get
        {
            if (_disposed || !string.IsNullOrEmpty(_initError))
            {
                return false;
            }

            return RapidOcrModelLocator.Locate(_customModelDirectory).IsComplete;
        }
    }

    public string StatusDetail
    {
        get
        {
            if (_disposed)
            {
                return "引擎已释放";
            }

            if (!string.IsNullOrEmpty(_initError))
            {
                return $"初始化失败：{_initError}";
            }

            return RapidOcrModelLocator.Locate(_customModelDirectory).Detail;
        }
    }

    public Task<CoreOcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("PNG 图像字节数组不能为空。", nameof(pngBytes));
        }

        ct.ThrowIfCancellationRequested();
        return SkiaOcrFrame.RecognizeStandaloneAsync(this, pngBytes, ct);
    }

    Task<CoreOcrResult> ISkiaOcrEngine.RecognizeAsync(SkiaOcrFrame frame, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();

            var bitmap = frame.Bitmap
                ?? throw new InvalidOperationException("无法解码输入 PNG 图像。");

            if (bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return new CoreOcrResult([], OcrEngineKind.RapidOcrOnnx, sw.Elapsed);
            }

            var origWidth = bitmap.Width;
            var origHeight = bitmap.Height;
            var upscale = Math.Max(origWidth, origHeight) < SmallImageUpscaleThresholdPx ? 2.0f : 1.0f;

            SKBitmap? upscaledBitmap = null;
            try
            {
                var workBitmap = bitmap;
                if (upscale > 1.01f)
                {
                    var targetW = Math.Max(1, (int)Math.Round(origWidth * upscale));
                    var targetH = Math.Max(1, (int)Math.Round(origHeight * upscale));
                    upscaledBitmap = bitmap.Resize(
                        new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul),
                        new SKSamplingOptions(SKCubicResampler.CatmullRom));
                    if (upscaledBitmap is not null)
                    {
                        workBitmap = upscaledBitmap;
                    }
                    else
                    {
                        upscale = 1.0f;
                    }
                }

                var lines = Detect(workBitmap, origWidth, origHeight, 1.0 / upscale, ct);
                // Enlarging a paragraph can split individual lines into many short word boxes.
                // Retry only suspect crops and keep the native pass only if it retains the text.
                if (upscaledBitmap is not null && lines.Count >= 12
                    && lines.Count(l => l.Text.Length <= 10) * 2 >= lines.Count)
                {
                    var native = Detect(bitmap, origWidth, origHeight, 1, ct);
                    if (native.Count * 2 <= lines.Count &&
                        native.Sum(l => l.Text.Length) >= 0.8 * lines.Sum(l => l.Text.Length))
                    {
                        lines = native;
                    }
                }

                sw.Stop();
                return new CoreOcrResult(lines, OcrEngineKind.RapidOcrOnnx, sw.Elapsed);
            }
            finally
            {
                upscaledBitmap?.Dispose();
            }
        }, ct);
    }

    private IReadOnlyList<CoreOcrLine> Detect(SKBitmap image, int width, int height, double scale, CancellationToken ct)
    {
        var options = CreateAdaptiveDesktopOcrOptions(image.Width, image.Height);
        RapidOcrNet.OcrResult raw;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            raw = EnsureInitializedLocked().Detect(image, options, ct);
        }
        ct.ThrowIfCancellationRequested();
        return ConvertBlocks(raw.TextBlocks, width, height, scale);
    }

    private static RapidOcrOptions CreateAdaptiveDesktopOcrOptions(int width, int height)
    {
        var maxSide = Math.Max(width, height);
        var adaptiveResize = Math.Clamp(maxSide, 1024, MaxDetectorResizePx);
        return new RapidOcrOptions
        {
            Padding = 40,
            ImgResize = adaptiveResize,
            BoxScoreThresh = 0.42f,
            BoxThresh = 0.25f,
            UnClipRatio = 1.75f,
            DoAngle = false,
            MostAngle = false
        };
    }

    private RapidOcr EnsureInitializedLocked()
    {
        if (_engine is not null)
        {
            return _engine;
        }

        var located = RapidOcrModelLocator.Locate(_customModelDirectory);
        if (!located.IsComplete)
        {
            throw new InvalidOperationException(located.Detail);
        }

        try
        {
            using var options = RapidOcr.GetDefaultSessionOptions(_numThreads);
            // Screenshots vary in size. Release peak buffers and let workers sleep between inferences.
            options.EnableCpuMemArena = false;
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            var rapid = new RapidOcr();
            try
            {
                rapid.InitModels(located.DetPath, located.ClsPath, located.RecPath, located.KeysPath, options);
            }
            catch
            {
                rapid.Dispose();
                throw;
            }
            _engine = rapid;
            _initError = null;
            return _engine;
        }
        catch (Exception ex)
        {
            _initError = ex.Message;
            throw new InvalidOperationException($"RapidOCR ONNX 模型初始化失败：{ex.Message}", ex);
        }
    }

    internal static IReadOnlyList<CoreOcrLine> ConvertBlocks(TextBlock[]? blocks, int imageWidth, int imageHeight, double coordScale = 1.0)
    {
        if (blocks is null || blocks.Length == 0)
        {
            return [];
        }

        var lines = new List<CoreOcrLine>(blocks.Length);
        foreach (var block in blocks)
        {
            var text = block.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var bounds = ComputeBounds(block.BoxPoints, imageWidth, imageHeight, coordScale);
            if (bounds.IsEmpty)
            {
                continue;
            }

            var confidence = ComputeConfidence(block);
            if (confidence < 0.48f)
            {
                continue;
            }

            if (text.Length == 1 && !char.IsLetterOrDigit(text[0]))
            {
                continue;
            }

            lines.Add(new CoreOcrLine(text, bounds, confidence));
        }

        lines.Sort(static (a, b) =>
        {
            var yDiff = a.Bounds.Y.CompareTo(b.Bounds.Y);
            return yDiff != 0 ? yDiff : a.Bounds.X.CompareTo(b.Bounds.X);
        });

        return lines;
    }

    private static PixelRect ComputeBounds(SKPointI[]? points, int imageWidth, int imageHeight, double coordScale = 1.0)
    {
        if (points is null || points.Length == 0)
        {
            return default;
        }

        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;

        foreach (var pt in points)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        var x = (int)Math.Floor(minX * coordScale);
        var y = (int)Math.Floor(minY * coordScale);
        var right = (int)Math.Ceiling(maxX * coordScale);
        var bottom = (int)Math.Ceiling(maxY * coordScale);

        return new PixelRect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y))
            .ClampTo(imageWidth, imageHeight);
    }

    private static float ComputeConfidence(TextBlock block)
    {
        if (block.CharScores is { Length: > 0 } scores)
        {
            var sum = 0f;
            var count = 0;
            foreach (var s in scores)
            {
                if (!float.IsNaN(s) && !float.IsInfinity(s))
                {
                    sum += s;
                    count++;
                }
            }

            if (count > 0)
            {
                return Math.Clamp(sum / count, 0f, 1f);
            }
        }

        return float.IsFinite(block.BoxScore) ? Math.Clamp(block.BoxScore, 0f, 1f) : 0.85f;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _engine?.Dispose();
            _engine = null;
        }
    }
}
