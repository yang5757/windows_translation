namespace WindowsTranslation.Core.Models;

public enum OverlayRenderMode
{
    InPlaceOverlay,
    BilingualReader
}

public sealed record TranslationBatchItem(
    string BlockId,
    string SourceText,
    DocumentBlockKind Kind);

public sealed record TranslationBatchResult(
    IReadOnlyDictionary<string, string> Translations,
    string? Warning = null);

public sealed record TranslatedBlock(
    DocumentBlock Source,
    string TranslatedText,
    bool FromCache,
    string? ErrorMessage = null);

public sealed record TranslatedDocument(
    CaptureResult Capture,
    LayoutDocument Layout,
    IReadOnlyList<TranslatedBlock> Blocks,
    string TargetLanguage,
    DateTimeOffset CreatedAt,
    int CacheHits,
    int ApiCalls,
    string? Warning = null);

public sealed record ProviderTestResult(
    bool Success,
    string Message,
    TimeSpan Latency);

public enum PipelineStage
{
    Capturing,
    Recognizing,
    AnalyzingLayout,
    Translating,
    Completed,
    Failed
}

public sealed record PipelineProgress(
    PipelineStage Stage,
    string Message,
    int CompletedBlocks = 0,
    int TotalBlocks = 0);
