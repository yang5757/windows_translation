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
        CancellationToken ct = default)
    {
        settings.Normalize();

        progress?.Report(new PipelineProgress(PipelineStage.Recognizing, "正在执行 OCR 文字识别..."));
        var ocrEngine = _ocrFactory.GetEngine(settings.Ocr);
        var ocrResult = await ocrEngine.RecognizeAsync(capture.PngBytes, ct).ConfigureAwait(false);

        progress?.Report(new PipelineProgress(PipelineStage.AnalyzingLayout, "正在分析版面与段落层级..."));
        var layout = _layoutAnalyzer.Analyze(capture.PngBytes, capture.PixelWidth, capture.PixelHeight, ocrResult);

        var translatableBlocks = layout.Blocks.Where(b => b.IsTranslatable).ToList();
        var totalTranslatable = translatableBlocks.Count;
        var translations = new ConcurrentDictionary<string, (string Text, bool FromCache, string? Error)>();
        var uncachedItems = new List<TranslationBatchItem>();
        var cacheHits = 0;

        foreach (var block in translatableBlocks)
        {
            if (ShouldSkipTranslation(block.SourceText, settings.DeepSeek.TargetLanguage))
            {
                translations[block.Id] = (block.SourceText, true, null);
                cacheHits++;
                continue;
            }

            var key = ITranslationCache.BuildKey(
                block.SourceText,
                settings.DeepSeek.TargetLanguage,
                settings.DeepSeek.Model,
                settings.DeepSeek.CustomPrompt);

            if (_cache.TryGet(key, out var cached))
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
        if (!string.IsNullOrWhiteSpace(ocrResult.Warning))
        {
            warnings.Add(ocrResult.Warning);
        }

        if (uncachedItems.Count > 0)
        {
            var batches = BuildBatches(uncachedItems, settings.DeepSeek.MaxBatchChars);
            var completedCount = cacheHits;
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
                            translations[item.BlockId] = (item.SourceText, false, "翻译结果缺失");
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
                        translations[item.BlockId] = (item.SourceText, false, ex.Message);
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

        var resultBlocks = layout.Blocks.Select(block =>
        {
            if (!block.IsTranslatable)
            {
                return new TranslatedBlock(block, string.Empty, false, null);
            }

            return translations.TryGetValue(block.Id, out var t)
                ? new TranslatedBlock(block, t.Text, t.FromCache, t.Error)
                : new TranslatedBlock(block, block.SourceText, false, "未处理");
        }).ToList();

        var warningText = warnings.IsEmpty ? null : string.Join("; ", warnings.Distinct());
        progress?.Report(new PipelineProgress(
            PipelineStage.Completed,
            $"翻译完成（{totalTranslatable} 段，缓存命中 {cacheHits}）",
            totalTranslatable,
            totalTranslatable));

        return new TranslatedDocument(
            capture,
            layout,
            resultBlocks,
            settings.DeepSeek.TargetLanguage,
            DateTimeOffset.UtcNow,
            cacheHits,
            apiCalls,
            warningText);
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

            if (cjkLetters >= 2 && (double)cjkLetters / totalLetters >= 0.45 && latinLetters < 16)
            {
                return true;
            }
        }

        var targetIsEnglish = target.Contains("English", StringComparison.OrdinalIgnoreCase)
            || target.Contains("英文", StringComparison.OrdinalIgnoreCase)
            || target.Contains("英语", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("en", StringComparison.OrdinalIgnoreCase);

        if (targetIsEnglish && cjkLetters == 0 && otherLetters == 0 && latinLetters > 0)
        {
            return true;
        }

        return false;
    }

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
