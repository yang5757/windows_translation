using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Capture.Ocr;

public sealed class FallbackOcrEngine : IOcrEngine, ISkiaOcrEngine
{
    private readonly IOcrEngine _primary;
    private readonly IOcrEngine _fallback;

    public FallbackOcrEngine(IOcrEngine primary, IOcrEngine fallback)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    public OcrEngineKind Kind => _primary.IsAvailable ? _primary.Kind : _fallback.Kind;

    public bool IsAvailable => _primary.IsAvailable || _fallback.IsAvailable;

    public string StatusDetail => _primary.IsAvailable
        ? $"{_primary.StatusDetail}（支持降级至 {_fallback.Kind}）"
        : $"主引擎不可用，将降级至 {_fallback.Kind}：{_fallback.StatusDetail}";

    public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
        => SkiaOcrFrame.RecognizeStandaloneAsync(this, pngBytes, ct);

    async Task<OcrResult> ISkiaOcrEngine.RecognizeAsync(SkiaOcrFrame frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pngBytes = frame.PngBytes;
        if (!_primary.IsAvailable)
        {
            if (!_fallback.IsAvailable)
            {
                throw new InvalidOperationException(
                    $"主 OCR 引擎 ({_primary.Kind}) 不可用：{_primary.StatusDetail}；且降级引擎 ({_fallback.Kind}) 不可用：{_fallback.StatusDetail}");
            }

            var fallbackResult = await _fallback.RecognizeAsync(pngBytes, ct).ConfigureAwait(false);
            var warning = CombineWarnings(
                $"主 OCR 引擎 ({_primary.Kind}) 不可用，已自动降级为 {_fallback.Kind}。",
                fallbackResult.Warning);
            return fallbackResult with { Warning = warning };
        }

        try
        {
            if (_primary is RapidOcrOnnxEngine { IsLatinOnlyModel: true } && _fallback.IsAvailable)
            {
                var primaryTask = frame.RecognizeAsync(_primary, ct);
                var fallbackTask = TryRunWinRtGuardAsync(pngBytes, ct);
                await Task.WhenAll((Task)primaryTask, (Task)fallbackTask).ConfigureAwait(false);

                var primaryResult = await primaryTask.ConfigureAwait(false);
                var winRtResult = await fallbackTask.ConfigureAwait(false);
                if (winRtResult is not null && winRtResult.Lines.Count > 0)
                {
                    var merged = MergeLatinRapidWithWinRtCjk(primaryResult.Lines, winRtResult.Lines);
                    return primaryResult with { Lines = merged };
                }

                return primaryResult;
            }

            return await frame.RecognizeAsync(_primary, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (_fallback.IsAvailable)
        {
            ct.ThrowIfCancellationRequested();
            var fallbackResult = await _fallback.RecognizeAsync(pngBytes, ct).ConfigureAwait(false);
            var warning = CombineWarnings(
                $"主 OCR 引擎 ({_primary.Kind}) 执行失败（{ex.Message}），已自动降级为 {_fallback.Kind}。",
                fallbackResult.Warning);
            return fallbackResult with { Warning = warning };
        }
    }

    private async Task<OcrResult?> TryRunWinRtGuardAsync(byte[] pngBytes, CancellationToken ct)
    {
        try
        {
            return await _fallback.RecognizeAsync(pngBytes, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<OcrLine> MergeLatinRapidWithWinRtCjk(
        IReadOnlyList<OcrLine> rapidLines,
        IReadOnlyList<OcrLine> winRtLines)
    {
        var cjkWinRtLines = winRtLines.Where(l => ContainsSignificantCjk(l.Text)).ToList();
        if (cjkWinRtLines.Count == 0)
        {
            return rapidLines;
        }

        var merged = new List<OcrLine>(rapidLines.Count + cjkWinRtLines.Count);
        var usedWinRt = new HashSet<int>();

        foreach (var rLine in rapidLines)
        {
            var matchedAnyCjk = false;
            for (var i = 0; i < cjkWinRtLines.Count; i++)
            {
                if (BoxesOverlapSignificantly(rLine.Bounds, cjkWinRtLines[i].Bounds))
                {
                    matchedAnyCjk = true;
                    if (usedWinRt.Add(i))
                    {
                        merged.Add(cjkWinRtLines[i]);
                    }
                }
            }

            if (!matchedAnyCjk)
            {
                merged.Add(rLine);
            }
        }

        for (var i = 0; i < cjkWinRtLines.Count; i++)
        {
            if (usedWinRt.Add(i))
            {
                merged.Add(cjkWinRtLines[i]);
            }
        }

        // Also recover substantial non-CJK lines detected by WinRT that RapidOCR completely missed.
        foreach (var wLine in winRtLines)
        {
            if (ContainsSignificantCjk(wLine.Text) || wLine.Text.Trim().Length < 3)
            {
                continue;
            }

            if (!merged.Any(m => BoxesOverlapSignificantly(m.Bounds, wLine.Bounds)))
            {
                merged.Add(wLine);
            }
        }

        merged.Sort(static (a, b) =>
        {
            var yDiff = a.Bounds.Y.CompareTo(b.Bounds.Y);
            return yDiff != 0 ? yDiff : a.Bounds.X.CompareTo(b.Bounds.X);
        });
        return merged;
    }

    private static bool ContainsSignificantCjk(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cjk = 0;
        var nonSpace = 0;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            nonSpace++;
            if (IsCjkChar(ch)) cjk++;
        }

        return cjk >= 2 || (cjk == 1 && nonSpace <= 2);
    }

    private static bool IsCjkChar(char ch) =>
        (ch >= 0x4E00 && ch <= 0x9FFF)
        || (ch >= 0x3400 && ch <= 0x4DBF)
        || (ch >= 0x3040 && ch <= 0x30FF)
        || (ch >= 0xAC00 && ch <= 0xD7AF);

    private static bool BoxesOverlapSignificantly(PixelRect a, PixelRect b)
    {
        var inter = a.Intersect(b);
        if (inter.IsEmpty)
        {
            var expandedA = new PixelRect(a.X - 4, a.Y - 4, a.Width + 8, a.Height + 8);
            inter = expandedA.Intersect(b);
            if (inter.IsEmpty) return false;
        }

        var minArea = Math.Min(a.Area, b.Area);
        return minArea > 0 && (double)inter.Area / minArea >= 0.25;
    }

    private static string CombineWarnings(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first : $"{first} {second}";
}
