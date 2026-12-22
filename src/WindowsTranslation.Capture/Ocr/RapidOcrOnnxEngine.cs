using System.Diagnostics;
using RapidOcrNet;
using SkiaSharp;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using CoreOcrLine = WindowsTranslation.Core.Models.OcrLine;
using CoreOcrResult = WindowsTranslation.Core.Models.OcrResult;

namespace WindowsTranslation.Capture.Ocr;

public sealed class RapidOcrOnnxEngine : IOcrEngine, IDisposable
{
    private static readonly RapidOcrOptions DesktopOcrOptions = CreateDesktopOcrOptions();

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

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();

            using var bitmap = SKBitmap.Decode(pngBytes)
                ?? throw new InvalidOperationException("无法解码输入 PNG 图像。");

            if (bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return new CoreOcrResult([], OcrEngineKind.RapidOcrOnnx, sw.Elapsed);
            }

            RapidOcrNet.OcrResult raw;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ct.ThrowIfCancellationRequested();
                var engine = EnsureInitializedLocked();
                raw = engine.Detect(bitmap, DesktopOcrOptions);
            }

            var lines = ConvertBlocks(raw.TextBlocks, bitmap.Width, bitmap.Height);
            sw.Stop();
            return new CoreOcrResult(lines, OcrEngineKind.RapidOcrOnnx, sw.Elapsed);
        }, ct);
    }

    private static RapidOcrOptions CreateDesktopOcrOptions()
    {
        var defaults = RapidOcrOptions.Default;
        return new RapidOcrOptions
        {
            Padding = defaults.Padding,
            ImgResize = defaults.ImgResize,
            BoxScoreThresh = defaults.BoxScoreThresh,
            BoxThresh = defaults.BoxThresh,
            UnClipRatio = defaults.UnClipRatio,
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
            var rapid = new RapidOcr();
            rapid.InitModels(located.DetPath, located.ClsPath, located.RecPath, located.KeysPath, _numThreads);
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

    internal static IReadOnlyList<CoreOcrLine> ConvertBlocks(TextBlock[]? blocks, int imageWidth, int imageHeight)
    {
        if (blocks is null || blocks.Length == 0)
        {
            return [];
        }

        var lines = new List<CoreOcrLine>(blocks.Length);
        foreach (var block in blocks)
        {
            var text = block.GetText()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var bounds = ComputeBounds(block.BoxPoints, imageWidth, imageHeight);
            if (bounds.IsEmpty)
            {
                continue;
            }

            var confidence = ComputeConfidence(block);
            if (confidence < 0.62f)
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

    private static PixelRect ComputeBounds(SKPointI[]? points, int imageWidth, int imageHeight)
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

        return new PixelRect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY))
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
