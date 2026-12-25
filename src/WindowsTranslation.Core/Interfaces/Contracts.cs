using System.Security.Cryptography;
using System.Text;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Core.Interfaces;

public interface IWindowCaptureService
{
    IReadOnlyList<WindowInfo> EnumerateVisibleWindows(nint excludeHandle = 0);
    WindowInfo? GetForegroundWindowInfo(nint excludeHandle = 0);
    WindowInfo? GetWindowInfo(nint handle);
    Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct = default);
    // Returns null for an unavailable frame. A probe never supplies image data for translation.
    Task<ulong?> ProbeVisualHashAsync(nint handle, CancellationToken ct = default);
}

public interface IOcrEngine
{
    OcrEngineKind Kind { get; }
    bool IsAvailable { get; }
    string StatusDetail { get; }
    Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default);
}

public interface IOcrEngineFactory
{
    IOcrEngine GetEngine(OcrSettings settings);
    IReadOnlyList<(OcrEngineKind Kind, bool Available, string Detail)> GetEngineStatuses(OcrSettings settings);
}

public interface ILayoutAnalyzer
{
    LayoutDocument Analyze(byte[] pngBytes, int width, int height, OcrResult ocrResult);

    async Task<(OcrResult Ocr, LayoutDocument Layout)> RecognizeAndAnalyzeAsync(
        IOcrEngine engine, CaptureResult capture, Action onAnalyzing, CancellationToken ct = default)
    {
        var ocr = await engine.RecognizeAsync(capture.PngBytes, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        onAnalyzing();
        return (ocr, Analyze(capture.PngBytes, capture.PixelWidth, capture.PixelHeight, ocr));
    }
}

public interface ITranslationProvider
{
    Task<TranslationBatchResult> TranslateBatchAsync(
        IReadOnlyList<TranslationBatchItem> items,
        DeepSeekSettings settings,
        CancellationToken ct = default);

    Task<ProviderTestResult> TestConnectionAsync(
        DeepSeekSettings settings,
        CancellationToken ct = default);
}

public interface ITranslationCache
{
    bool TryGet(string cacheKey, out string translatedText);
    void Set(string cacheKey, string translatedText);
    void Clear();
    int Count { get; }

    public static string BuildKey(string sourceText, string targetLanguage, string model, string? customPrompt)
    {
        var payload = $"{targetLanguage}{model}{customPrompt ?? string.Empty}{sourceText.Trim()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash);
    }
}

public interface ITtsProvider
{
    IAsyncEnumerable<PcmAudioChunk> StreamSynthesizeAsync(
        TtsRequest request,
        DoubaoTtsSettings settings,
        CancellationToken ct = default);

    Task<ProviderTestResult> TestConnectionAsync(
        DoubaoTtsSettings settings,
        CancellationToken ct = default);

    IReadOnlyList<TtsVoicePreset> GetPresets();
}

public interface ITtsPlaybackController : IDisposable
{
    TtsPlaybackSnapshot Current { get; }
    event EventHandler<TtsPlaybackSnapshot>? StateChanged;

    Task SpeakSingleBlockAsync(
        TranslatedBlock block,
        TtsTargetContent contentMode,
        DoubaoTtsSettings settings,
        CancellationToken ct = default);

    Task PlayDocumentAsync(
        TranslatedDocument document,
        int startIndex,
        TtsTargetContent contentMode,
        DoubaoTtsSettings settings,
        CancellationToken ct = default);

    void Pause();
    void Resume();
    void Stop();
    Task NextAsync();
    Task PreviousAsync();
}

public interface ISettingsStore
{
    string SettingsFilePath { get; }
    AppSettings Load();
    void Save(AppSettings settings);
}
