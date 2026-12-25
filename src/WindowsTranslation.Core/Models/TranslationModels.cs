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
    string? ErrorMessage = null)
{
    public bool IsSkipped { get; init; }
    public bool IsPending { get; init; }
}

public sealed record TranslatedDocument(
    CaptureResult Capture,
    LayoutDocument Layout,
    IReadOnlyList<TranslatedBlock> Blocks,
    string TargetLanguage,
    DateTimeOffset CreatedAt,
    int CacheHits,
    int ApiCalls,
    string? Warning = null)
{
    public bool IsPartial { get; init; }

    public PipelineProgress Completion
    {
        get
        {
            var total = Blocks.Count(b => b.Source.IsTranslatable);
            var pending = Blocks.Count(b => b.IsPending);
            if (IsPartial)
            {
                var done = Math.Max(0, total - pending);
                return new PipelineProgress(PipelineStage.Translating, $"翻译进度 {done}/{total}", done, total);
            }

            var skipped = Blocks.Count(b => b.IsSkipped);
            var failed = Blocks.Count(b => b.ErrorMessage != null);
            var translated = total - skipped - failed;
            var counts = $"已译 {translated} 段（缓存 {CacheHits}），跳过 {skipped}，失败 {failed}";
            var (stage, message) = (total, translated, failed) switch
            {
                (0, _, _) => (PipelineStage.NoText, "未检测到文字，请重新框选或检查 OCR 设置"),
                (_, 0, 0) => (PipelineStage.Skipped, $"未发现需翻译的文字，跳过 {skipped} 段"),
                (_, 0, _) => (PipelineStage.Failed, $"翻译失败，{counts}"),
                (_, _, > 0) => (PipelineStage.Partial, $"部分翻译失败，{counts}"),
                _ => (PipelineStage.Completed, $"翻译完成，{counts}")
            };
            var detail = Warning ?? Blocks.FirstOrDefault(b => b.ErrorMessage != null)?.ErrorMessage;
            return new PipelineProgress(stage, string.IsNullOrWhiteSpace(detail) ? message : $"{message}。{detail}", total, total);
        }
    }

    public TranslatedDocument FinalizeCancelledPartial()
    {
        if (!IsPartial && !Blocks.Any(b => b.IsPending))
        {
            return this;
        }

        var finalized = Blocks.Select(b => b.IsPending
            ? new TranslatedBlock(b.Source, string.Empty, false, "翻译已取消")
            : b).ToList();
        return this with
        {
            Blocks = finalized,
            IsPartial = false,
            Warning = Warning ?? "部分段落因取消未完成翻译"
        };
    }
}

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
    Failed,
    Partial,
    NoText,
    Skipped
}

public sealed record PipelineProgress(
    PipelineStage Stage,
    string Message,
    int CompletedBlocks = 0,
    int TotalBlocks = 0);
