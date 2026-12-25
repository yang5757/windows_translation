using System.Collections.Concurrent;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Core.Services;

public sealed class TranslationPipeline
{
    private readonly IWindowCaptureService _captureService;
    private readonly IOcrEngineFactory _ocrFactory;
    private readonly ILayoutAnalyzer _layoutAnalyzer;
    private readonly ITranslationProvider _translationProvider;
    private readonly ITranslationCache _cache;
    private sealed record LastFrame(WeakReference<TranslatedDocument> Document, OcrSettings Ocr);
    private volatile LastFrame? _lastFrame;

    public TranslationPipeline(
        IWindowCaptureService captureService,
        IOcrEngineFactory ocrFactory,
        ILayoutAnalyzer layoutAnalyzer,
        ITranslationProvider translationProvider,
        ITranslationCache cache)
    {
        _captureService = captureService;
        _ocrFactory = ocrFactory;
        _layoutAnalyzer = layoutAnalyzer;
        _translationProvider = translationProvider;
        _cache = cache;
    }

    public async Task<TranslatedDocument> ExecuteAsync(
        CaptureRequest request,
        AppSettings settings,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken ct = default)
    {
        settings.Normalize();

        progress?.Report(new PipelineProgress(PipelineStage.Capturing, "正在捕获目标窗口画面..."));
        var capture = await _captureService.CaptureAsync(request, ct).ConfigureAwait(false);
        if (!capture.Success)
        {
            progress?.Report(new PipelineProgress(PipelineStage.Failed, capture.ErrorMessage ?? "窗口捕获失败"));
            throw new InvalidOperationException(capture.ErrorMessage ?? $"捕获失败: {capture.FailureReason}");
        }

        return await TranslateCapturedImageAsync(capture, settings, progress, ct).ConfigureAwait(false);
    }

    public async Task<TranslatedDocument> TranslateCapturedImageAsync(
        CaptureResult capture,
        AppSettings settings,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken ct = default,
        bool forceTranslation = false)
    {
        ct.ThrowIfCancellationRequested();
        settings.Normalize();

        progress?.Report(new PipelineProgress(PipelineStage.Recognizing, "正在执行 OCR 文字识别..."));
        var layout = FindPreviousLayout(capture, settings.Ocr);
        string? ocrWarning = null;
        var reusable = true;
        if (layout is null)
        {
            var ocrEngine = _ocrFactory.GetEngine(settings.Ocr);
            var analysis = await _layoutAnalyzer.RecognizeAndAnalyzeAsync(ocrEngine, capture,
                () => progress?.Report(new PipelineProgress(PipelineStage.AnalyzingLayout, "正在分析版面与段落层级...")),
                ct).ConfigureAwait(false);
            layout = analysis.Layout;
            ocrWarning = analysis.Ocr.Warning;
            reusable = ocrWarning is null && analysis.Ocr.EngineUsed == settings.Ocr.PreferredEngine;
        }
        ct.ThrowIfCancellationRequested();

        var translatableBlocks = layout.Blocks.Where(b => b.IsTranslatable).ToList();
        var totalTranslatable = translatableBlocks.Count;
        var translations = new ConcurrentDictionary<string, (string Text, bool FromCache, string? Error)>();
        var uncachedItems = new List<TranslationBatchItem>();
        var cacheHits = 0;
        var skipped = new HashSet<string>(StringComparer.Ordinal);

        foreach (var block in translatableBlocks)
        {
            if (forceTranslation ? !block.SourceText.Any(char.IsLetter)
                                 : ShouldSkipTranslation(block.SourceText, settings.DeepSeek.TargetLanguage))
            {
                skipped.Add(block.Id);
                continue;
            }

            var key = ITranslationCache.BuildKey(
                block.SourceText,
                settings.DeepSeek.TargetLanguage,
                settings.DeepSeek.Model,
                settings.DeepSeek.CustomPrompt);

            if (!forceTranslation && _cache.TryGet(key, out var cached))
            {
                translations[block.Id] = (cached, true, null);
                cacheHits++;
            }
            else
            {
                uncachedItems.Add(new TranslationBatchItem(block.Id, block.SourceText, block.Kind));
            }
        }

        var apiCalls = 0;
        var warnings = new ConcurrentBag<string>();
        if (!string.IsNullOrWhiteSpace(ocrWarning))
        {
            warnings.Add(ocrWarning);
        }

        if (uncachedItems.Count > 0)
        {
            var batches = BuildBatches(uncachedItems, settings.DeepSeek.MaxBatchChars);
            var completedCount = cacheHits + skipped.Count;
            progress?.Report(new PipelineProgress(
                PipelineStage.Translating,
                $"正在调用 DeepSeek 翻译 ({batches.Count} 批，缓存命中 {cacheHits}/{totalTranslatable})...",
                completedCount,
                totalTranslatable));

            using var semaphore = new SemaphoreSlim(settings.DeepSeek.MaxConcurrency);
            var tasks = batches.Select(async batch =>
            {
                await semaphore.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    Interlocked.Increment(ref apiCalls);
                    var batchResult = await _translationProvider
                        .TranslateBatchAsync(batch, settings.DeepSeek, ct)
                        .ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();

                    if (!string.IsNullOrWhiteSpace(batchResult.Warning))
                    {
                        warnings.Add(batchResult.Warning);
                    }

                    foreach (var item in batch)
                    {
                        if (batchResult.Translations.TryGetValue(item.BlockId, out var translated) &&
                            !string.IsNullOrWhiteSpace(translated))
                        {
                            var key = ITranslationCache.BuildKey(
                                item.SourceText,
                                settings.DeepSeek.TargetLanguage,
                                settings.DeepSeek.Model,
                                settings.DeepSeek.CustomPrompt);
                            _cache.Set(key, translated);
                            translations[item.BlockId] = (translated, false, null);
                        }
                        else
                        {
                            translations[item.BlockId] = (string.Empty, false, "翻译结果缺失");
                        }

                        var done = Interlocked.Increment(ref completedCount);
                        progress?.Report(new PipelineProgress(
                            PipelineStage.Translating,
                            $"翻译进度 {done}/{totalTranslatable}",
                            done,
                            totalTranslatable));
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    warnings.Add(ex.Message);
                    foreach (var item in batch)
                    {
                        translations[item.BlockId] = (string.Empty, false, ex.Message);
                        Interlocked.Increment(ref completedCount);
                    }
                }
                finally
                {
                    semaphore.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        var resultBlocks = layout.Blocks.Select(block =>
        {
            if (!block.IsTranslatable)
            {
                return new TranslatedBlock(block, string.Empty, false, null);
            }

            if (skipped.Contains(block.Id))
            {
                return new TranslatedBlock(block, block.SourceText, false) { IsSkipped = true };
            }

            return translations.TryGetValue(block.Id, out var t)
                ? new TranslatedBlock(block, t.Text, t.FromCache, t.Error)
                : new TranslatedBlock(block, block.SourceText, false, "未处理");
        }).ToList();

        var warningText = warnings.IsEmpty ? null : string.Join("; ", warnings.Distinct());
        var document = new TranslatedDocument(
            capture,
            layout,
            resultBlocks,
            settings.DeepSeek.TargetLanguage,
            DateTimeOffset.UtcNow,
            cacheHits,
            apiCalls,
            warningText);
        // The UI owns the document. Reuse must not keep screenshots alive after it is closed.
        _lastFrame = reusable && capture.TargetWindowHandle != 0 && totalTranslatable > 0
            ? new LastFrame(new WeakReference<TranslatedDocument>(document), settings.Ocr.Clone())
            : null;
        progress?.Report(document.Completion);
        return document;
    }

    private LayoutDocument? FindPreviousLayout(CaptureResult capture, OcrSettings settings)
    {
        var last = _lastFrame;
        if (last is null || !last.Document.TryGetTarget(out var document)) return null;
        var previous = document.Capture;
        // The sampled hash is only a fast rejection. Compare every encoded byte before skipping OCR.
        return previous.TargetWindowHandle == capture.TargetWindowHandle
            && previous.PixelWidth == capture.PixelWidth && previous.PixelHeight == capture.PixelHeight
            && previous.Dpi == capture.Dpi && previous.VisualHash == capture.VisualHash
            && last.Ocr.PreferredEngine == settings.PreferredEngine
            && last.Ocr.FallbackToWinRt == settings.FallbackToWinRt
            && last.Ocr.WinRtLanguageTag == settings.WinRtLanguageTag
            && last.Ocr.CustomModelDirectory == settings.CustomModelDirectory
            && capture.PngBytes.Length > 0 && previous.PngBytes.AsSpan().SequenceEqual(capture.PngBytes)
            ? document.Layout : null;
    }

    public async Task<string> TranslateSelectionAsync(string text, DeepSeekSettings settings, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("请先选中要翻译的文字，再按划词快捷键。");
        if (text.Length > settings.MaxBatchChars)
            throw new InvalidOperationException($"选中文字过长，请分段选择，每次最多 {settings.MaxBatchChars} 个字符。");

        // An explicit selection can be a single letter that screen OCR would normally skip.
        var source = text.Trim();
        var key = ITranslationCache.BuildKey(source, settings.TargetLanguage, settings.Model, settings.CustomPrompt);
        if (_cache.TryGet(key, out var cached) && !string.IsNullOrWhiteSpace(cached)) return cached;

        const string id = "selection";
        var response = await _translationProvider.TranslateBatchAsync(
            [new TranslationBatchItem(id, source, DocumentBlockKind.Paragraph)], settings, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!response.Translations.TryGetValue(id, out var translation) || string.IsNullOrWhiteSpace(translation))
            throw new InvalidOperationException("未收到译文，请重试。");
        _cache.Set(key, translation);
        return translation;
    }

    public async Task<TranslatedDocument> RetranslateBlockAsync(TranslatedDocument document, TranslatedBlock block,
        DeepSeekSettings settings, CancellationToken ct = default)
    {
        if (!document.Blocks.Contains(block) || !block.Source.IsTranslatable)
            throw new InvalidOperationException("段落已变化，请重新选择。");
        if (!string.Equals(document.TargetLanguage, settings.TargetLanguage, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("目标语言已改变，请先强制重译整页。");

        var source = block.Source;
        var response = await _translationProvider.TranslateBatchAsync(
            [new TranslationBatchItem(source.Id, source.SourceText, source.Kind)], settings, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!response.Translations.TryGetValue(source.Id, out var text) || string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("本段未返回译文，已保留原结果。");

        _cache.Set(ITranslationCache.BuildKey(source.SourceText, settings.TargetLanguage, settings.Model, settings.CustomPrompt), text);
        var blocks = document.Blocks.Select(b => b.Source.Id == source.Id ? new TranslatedBlock(source, text, false) : b).ToList();
        return document with
        {
            Blocks = blocks, CacheHits = blocks.Count(b => b.FromCache), ApiCalls = document.ApiCalls + 1,
            Warning = response.Warning ?? blocks.FirstOrDefault(b => b.ErrorMessage != null)?.ErrorMessage
        };
    }

    public static bool ShouldSkipTranslation(string text, string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var trimmed = text.Trim();
        var cjkLetters = 0;
        var latinLetters = 0;
        var otherLetters = 0;

        foreach (var ch in trimmed)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF')
            {
                cjkLetters++;
            }
            else if (ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                latinLetters++;
            }
            else if (char.IsLetter(ch))
            {
                otherLetters++;
            }
        }

        var totalLetters = cjkLetters + latinLetters + otherLetters;
        if (totalLetters == 0)
        {
            return true;
        }

        var target = targetLanguage?.Trim() ?? string.Empty;
        var targetIsChinese = target.Contains("中文", StringComparison.OrdinalIgnoreCase)
            || target.Contains("汉语", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

        if (targetIsChinese)
        {
            if (cjkLetters == 0 && otherLetters == 0 && latinLetters <= 1 && trimmed.Length <= 3)
            {
                return true;
            }

            if (otherLetters == 0 && cjkLetters >= 2 && latinLetters == 0
                && !target.Contains('繁') && !target.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                && !target.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var targetIsEnglish = target.Contains("English", StringComparison.OrdinalIgnoreCase)
            || target.Contains("英文", StringComparison.OrdinalIgnoreCase)
            || target.Contains("英语", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("en", StringComparison.OrdinalIgnoreCase);

        // Latin letters alone cannot distinguish English from French or German.
        return targetIsEnglish && EnglishUiLabels.Contains(trimmed);
    }

    private static readonly HashSet<string> EnglishUiLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Settings", "Cancel", "Save", "Open", "Close", "Next", "Back", "Search", "Help", "File", "Edit"
    };

    public static IReadOnlyList<IReadOnlyList<TranslationBatchItem>> BuildBatches(
        IReadOnlyList<TranslationBatchItem> items,
        int maxBatchChars)
    {
        var batches = new List<IReadOnlyList<TranslationBatchItem>>();
        var current = new List<TranslationBatchItem>();
        var currentChars = 0;

        foreach (var item in items)
        {
            var len = item.SourceText.Length;
            if (current.Count > 0 && currentChars + len > maxBatchChars)
            {
                batches.Add(current);
                current = new List<TranslationBatchItem>();
                currentChars = 0;
            }

            current.Add(item);
            currentChars += len;
        }

        if (current.Count > 0)
        {
            batches.Add(current);
        }

        return batches;
    }
}
