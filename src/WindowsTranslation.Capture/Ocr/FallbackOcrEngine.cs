using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Capture.Ocr;

public sealed class FallbackOcrEngine : IOcrEngine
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

    public async Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
    {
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
            return await _primary.RecognizeAsync(pngBytes, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (_fallback.IsAvailable)
        {
            var fallbackResult = await _fallback.RecognizeAsync(pngBytes, ct).ConfigureAwait(false);
            var warning = CombineWarnings(
                $"主 OCR 引擎 ({_primary.Kind}) 执行失败（{ex.Message}），已自动降级为 {_fallback.Kind}。",
                fallbackResult.Warning);
            return fallbackResult with { Warning = warning };
        }
    }

    private static string CombineWarnings(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first : $"{first} {second}";
}
