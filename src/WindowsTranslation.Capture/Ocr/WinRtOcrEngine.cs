using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using SkiaSharp;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using CoreOcrLine = WindowsTranslation.Core.Models.OcrLine;
using CoreOcrResult = WindowsTranslation.Core.Models.OcrResult;
using WinRtEngine = Windows.Media.Ocr.OcrEngine;
using WinRtOcrWord = Windows.Media.Ocr.OcrWord;

namespace WindowsTranslation.Capture.Ocr;

public sealed class WinRtOcrEngine : IOcrEngine
{
    private readonly string _preferredLanguageTag;

    public WinRtOcrEngine(string? languageTag = null)
    {
        _preferredLanguageTag = string.IsNullOrWhiteSpace(languageTag) ? "en-US" : languageTag.Trim();
    }

    public OcrEngineKind Kind => OcrEngineKind.WinRtOcr;

    public bool IsAvailable
    {
        get
        {
            var (engine, _, _) = TryCreateEngine();
            return engine is not null;
        }
    }

    public string StatusDetail
    {
        get
        {
            var (engine, detail, _) = TryCreateEngine();
            return engine is not null ? detail : detail;
        }
    }

    public async Task<CoreOcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("PNG 图像字节数组不能为空。", nameof(pngBytes));
        }

        ct.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();

        var (engine, detail, warning) = TryCreateEngine();
        if (engine is null)
        {
            throw new InvalidOperationException(detail);
        }

        var (inputPng, origWidth, origHeight, scaleX, scaleY) = PrepareImageForWinRt(pngBytes);

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(inputPng.AsBuffer()).AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
        using var decoded = await decoder.GetSoftwareBitmapAsync().AsTask(ct).ConfigureAwait(false);
        using var bgra = decoded.BitmapPixelFormat == BitmapPixelFormat.Bgra8
            ? decoded
            : SoftwareBitmap.Convert(decoded, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        var winRtResult = await engine.RecognizeAsync(bgra).AsTask(ct).ConfigureAwait(false);
        var lines = new List<CoreOcrLine>(winRtResult.Lines.Count);

        foreach (var line in winRtResult.Lines)
        {
            if (line.Words.Count == 0)
            {
                continue;
            }

            var text = FormatLineText(line.Words);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var minX = double.MaxValue;
            var minY = double.MaxValue;
            var maxX = double.MinValue;
            var maxY = double.MinValue;

            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }

            var rect = new PixelRect(
                (int)Math.Floor(minX * scaleX),
                (int)Math.Floor(minY * scaleY),
                (int)Math.Ceiling((maxX - minX) * scaleX),
                (int)Math.Ceiling((maxY - minY) * scaleY))
                .ClampTo(origWidth, origHeight);

            if (!rect.IsEmpty)
            {
                lines.Add(new CoreOcrLine(text, rect, 0.90f));
            }
        }

        lines.Sort(static (a, b) =>
        {
            var yDiff = a.Bounds.Y.CompareTo(b.Bounds.Y);
            return yDiff != 0 ? yDiff : a.Bounds.X.CompareTo(b.Bounds.X);
        });

        sw.Stop();
        return new CoreOcrResult(lines, OcrEngineKind.WinRtOcr, sw.Elapsed, warning);
    }

    private (WinRtEngine? Engine, string Detail, string? Warning) TryCreateEngine()
    {
        try
        {
            var available = WinRtEngine.AvailableRecognizerLanguages;
            var availableTags = available.Select(l => l.LanguageTag).ToList();

            if (!string.IsNullOrWhiteSpace(_preferredLanguageTag))
            {
                try
                {
                    var requested = new Language(_preferredLanguageTag);
                    if (WinRtEngine.IsLanguageSupported(requested))
                    {
                        var created = WinRtEngine.TryCreateFromLanguage(requested);
                        if (created is not null)
                        {
                            return (created, $"已就绪 (WinRT OCR, 语言: {requested.LanguageTag})", null);
                        }
                    }
                }
                catch
                {
                    // Invalid language tag; fall back to user profile languages.
                }
            }

            var fallback = WinRtEngine.TryCreateFromUserProfileLanguages();
            if (fallback is not null)
            {
                var usedTag = fallback.RecognizerLanguage.LanguageTag;
                var warn = !string.Equals(usedTag, _preferredLanguageTag, StringComparison.OrdinalIgnoreCase)
                    ? $"未安装 WinRT OCR 语言包 “{_preferredLanguageTag}”，已改用系统语言 “{usedTag}”。"
                    : null;
                return (fallback, $"已就绪 (WinRT OCR, 系统默认语言: {usedTag}; 已安装: {string.Join(", ", availableTags)})", warn);
            }

            if (available.Count > 0)
            {
                var first = WinRtEngine.TryCreateFromLanguage(available[0]);
                if (first is not null)
                {
                    var usedTag = first.RecognizerLanguage.LanguageTag;
                    var warn = $"未安装 WinRT OCR 语言包 “{_preferredLanguageTag}”，已改用可用语言 “{usedTag}”。";
                    return (first, $"已就绪 (WinRT OCR, 语言: {usedTag})", warn);
                }
            }

            return (null, "Windows 未安装任何 WinRT OCR 语言包，请在 Windows 设置中添加语言 OCR 组件。", null);
        }
        catch (Exception ex)
        {
            return (null, $"WinRT OCR 不可用：{ex.Message}", null);
        }
    }

    private static (byte[] PngBytes, int OrigWidth, int OrigHeight, double ScaleX, double ScaleY) PrepareImageForWinRt(byte[] pngBytes)
    {
        using var bitmap = SKBitmap.Decode(pngBytes)
            ?? throw new InvalidOperationException("无法解码输入 PNG 图像。");

        var maxDim = (int)WinRtEngine.MaxImageDimension;
        if (maxDim <= 0 || (bitmap.Width <= maxDim && bitmap.Height <= maxDim))
        {
            return (pngBytes, bitmap.Width, bitmap.Height, 1.0, 1.0);
        }

        var ratio = Math.Min((double)maxDim / bitmap.Width, (double)maxDim / bitmap.Height);
        var newW = Math.Max(1, (int)Math.Floor(bitmap.Width * ratio));
        var newH = Math.Max(1, (int)Math.Floor(bitmap.Height * ratio));

        var info = new SKImageInfo(newW, newH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var resized = new SKBitmap(info);
        using (var canvas = new SKCanvas(resized))
        using (var img = SKImage.FromBitmap(bitmap))
        {
            canvas.DrawImage(img, new SKRect(0, 0, newW, newH), new SKSamplingOptions(SKFilterMode.Linear));
        }

        using var outImg = SKImage.FromBitmap(resized);
        using var encoded = outImg.Encode(SKEncodedImageFormat.Png, 100);
        return (encoded.ToArray(), bitmap.Width, bitmap.Height, (double)bitmap.Width / newW, (double)bitmap.Height / newH);
    }

    internal static string FormatLineText(IReadOnlyList<WinRtOcrWord> words)
    {
        if (words.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (var i = 0; i < words.Count; i++)
        {
            var token = words[i].Text?.Trim() ?? string.Empty;
            if (token.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                var prevChar = sb[^1];
                var nextChar = token[0];
                if (!IsCjk(prevChar) && !IsCjk(nextChar))
                {
                    sb.Append(' ');
                }
            }

            sb.Append(token);
        }

        return sb.ToString().Trim();
    }

    private static bool IsCjk(char ch) =>
        (ch >= '一' && ch <= '鿿')
        || (ch >= '㐀' && ch <= '䶿')
        || (ch >= '぀' && ch <= 'ヿ')
        || (ch >= '가' && ch <= '힯');
}
