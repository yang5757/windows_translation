using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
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
    private readonly ConcurrentDictionary<string, InFlightSelection> _inFlightSelections = new(StringComparer.Ordinal);

    private sealed class InFlightSelection
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly TaskCompletionSource<string> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waiters = 1;
        private bool _completed;

        public Task<string> Task => _tcs.Task;
        public CancellationToken Token => _cts.Token;

        public bool TryJoin()
        {
            lock (_sync)
            {
                if (_completed || _waiters <= 0) return false;
                _waiters++;
                return true;
            }
        }

        public void ReleaseWaiter()
        {
            lock (_sync)
            {
                if (_completed || _waiters <= 0) return;
                _waiters--;
                if (_waiters == 0) _cts.Cancel();
            }
        }

        public void SetResult(string result) => _tcs.TrySetResult(result);
        public void SetException(Exception ex)
        {
            if (_tcs.TrySetException(ex))
            {
                // Observe the task exception so cancelling all waiters cannot raise UnobservedTaskException.
                _ = _tcs.Task.Exception;
            }
        }
        public void SetCanceled(CancellationToken token) => _tcs.TrySetCanceled(token);

        public void Complete()
        {
            lock (_sync)
            {
                if (_completed) return;
                _completed = true;
                _waiters = 0;
                _cts.Dispose();
            }
        }
    }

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
        CancellationToken ct = default,
        Action<TranslatedDocument>? onPartialDocument = null)
    {
        settings.Normalize();

        progress?.Report(new PipelineProgress(PipelineStage.Capturing, "正在捕获目标窗口画面..."));
        var capture = await _captureService.CaptureAsync(request, ct).ConfigureAwait(false);
        if (!capture.Success)
        {
            progress?.Report(new PipelineProgress(PipelineStage.Failed, capture.ErrorMessage ?? "窗口捕获失败"));
            throw new InvalidOperationException(capture.ErrorMessage ?? $"捕获失败: {capture.FailureReason}");
        }

        return await TranslateCapturedImageAsync(capture, settings, progress, ct, forceTranslation: false, onPartialDocument).ConfigureAwait(false);
    }

    public async Task<TranslatedDocument> TranslateCapturedImageAsync(
        CaptureResult capture,
        AppSettings settings,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken ct = default,
        bool forceTranslation = false,
        Action<TranslatedDocument>? onPartialDocument = null)
    {
        ct.ThrowIfCancellationRequested();
        settings.Normalize();

        var layout = FindPreviousLayout(capture, settings.Ocr);
        string? ocrWarning = null;
        var reusable = true;
        if (layout is null)
        {
            progress?.Report(new PipelineProgress(PipelineStage.Recognizing, "正在执行 OCR 文字识别..."));
            var ocrEngine = _ocrFactory.GetEngine(settings.Ocr);
            var analysis = await _layoutAnalyzer.RecognizeAndAnalyzeAsync(ocrEngine, capture,
                () => progress?.Report(new PipelineProgress(PipelineStage.AnalyzingLayout, "正在分析版面与段落层级...")),
                ct).ConfigureAwait(false);
            layout = analysis.Layout;
            ocrWarning = analysis.Ocr.Warning;
            reusable = ocrWarning is null && analysis.Ocr.EngineUsed == settings.Ocr.PreferredEngine;
        }
        ct.ThrowIfCancellationRequested();

        var translatableBlocks = layout.Blocks
            .Where(b => b.IsTranslatable)
            .OrderBy(b => b.ReadingOrder)
            .ToList();
        var totalTranslatable = translatableBlocks.Count;
        var translations = new ConcurrentDictionary<string, (string Text, bool FromCache, string? Error)>();
        var uncachedItems = new List<TranslationBatchItem>();
        var duplicateGroupsByKey = new Dictionary<string, List<DocumentBlock>>(StringComparer.Ordinal);
        var keyByRepresentativeId = new Dictionary<string, string>(StringComparer.Ordinal);
        var uncachedChars = 0;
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
            else if (duplicateGroupsByKey.TryGetValue(key, out var existingGroup))
            {
                existingGroup.Add(block);
            }
            else
            {
                duplicateGroupsByKey[key] = [block];
                keyByRepresentativeId[block.Id] = key;
                uncachedItems.Add(new TranslationBatchItem(block.Id, block.SourceText, block.Kind));
                uncachedChars += block.SourceText.Length;
            }
        }

        var apiCalls = 0;
        var translatedSuccessCount = cacheHits;
        var warnings = new ConcurrentBag<string>();
        if (!string.IsNullOrWhiteSpace(ocrWarning))
        {
            warnings.Add(ocrWarning);
        }

        TranslatedDocument BuildDocument(bool isPartial)
        {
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

                if (translations.TryGetValue(block.Id, out var t))
                {
                    return new TranslatedBlock(block, t.Text, t.FromCache, t.Error);
                }

                return isPartial
                    ? new TranslatedBlock(block, string.Empty, false) { IsPending = true }
                    : new TranslatedBlock(block, block.SourceText, false, "未处理");
            }).ToList();

            var warningText = warnings.IsEmpty ? null : string.Join("; ", warnings.Distinct());
            return new TranslatedDocument(
                capture,
                layout,
                resultBlocks,
                settings.DeepSeek.TargetLanguage,
                DateTimeOffset.UtcNow,
                cacheHits,
                Volatile.Read(ref apiCalls),
                warningText)
            {
                IsPartial = isPartial
            };
        }

        if (uncachedItems.Count > 0)
        {
            int? firstBatchMaxChars = onPartialDocument is not null && uncachedChars > settings.DeepSeek.MaxBatchChars
                ? Math.Clamp(settings.DeepSeek.MaxBatchChars / 3, 400, 700)
                : null;
            var batches = BuildBatches(uncachedItems, settings.DeepSeek.MaxBatchChars, firstBatchMaxChars);
            var completedCount = cacheHits + skipped.Count;
            var completedBatches = 0;
            var publishedPartial = false;
            var publishLock = new object();

            if (onPartialDocument is not null && cacheHits > 0)
            {
                publishedPartial = true;
                onPartialDocument(BuildDocument(isPartial: true));
            }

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
                        var key = keyByRepresentativeId[item.BlockId];
                        var group = duplicateGroupsByKey[key];
                        if (batchResult.Translations.TryGetValue(item.BlockId, out var translated) &&
                            !string.IsNullOrWhiteSpace(translated))
                        {
                            _cache.Set(key, translated);
                            foreach (var block in group)
                            {
                                translations[block.Id] = (translated, false, null);
                            }

                            Interlocked.Add(ref translatedSuccessCount, group.Count);
                        }
                        else
                        {
                            foreach (var block in group)
                            {
                                translations[block.Id] = (string.Empty, false, "翻译结果缺失");
                            }
                        }

                        var done = Interlocked.Add(ref completedCount, group.Count);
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
                        var group = duplicateGroupsByKey[keyByRepresentativeId[item.BlockId]];
                        foreach (var block in group)
                        {
                            translations[block.Id] = (string.Empty, false, ex.Message);
                        }

                        Interlocked.Add(ref completedCount, group.Count);
                    }
                }
                finally
                {
                    semaphore.Release();
                }

                if (onPartialDocument is not null && !ct.IsCancellationRequested)
                {
                    lock (publishLock)
                    {
                        completedBatches++;
                        if (completedBatches < batches.Count && !ct.IsCancellationRequested
                            && (publishedPartial || Volatile.Read(ref translatedSuccessCount) > 0))
                        {
                            publishedPartial = true;
                            onPartialDocument(BuildDocument(isPartial: true));
                        }
                    }
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        var document = BuildDocument(isPartial: false);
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
        var cacheKey = ITranslationCache.BuildKey(source, settings.TargetLanguage, settings.Model, settings.CustomPrompt);
        if (_cache.TryGet(cacheKey, out var cached) && !string.IsNullOrWhiteSpace(cached)) return cached;

        var inFlightKey = BuildSelectionInFlightKey(source, settings);
        InFlightSelection entry;
        while (true)
        {
            if (_cache.TryGet(cacheKey, out cached) && !string.IsNullOrWhiteSpace(cached)) return cached;

            if (_inFlightSelections.TryGetValue(inFlightKey, out var existing) && existing.TryJoin())
            {
                entry = existing;
                break;
            }

            var created = new InFlightSelection();
            if (_inFlightSelections.TryAdd(inFlightKey, created))
            {
                _ = RunSelectionTranslationAsync(inFlightKey, cacheKey, source, settings.Clone(), created);
                entry = created;
                break;
            }

            created.Complete();
        }

        try
        {
            return await entry.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            entry.ReleaseWaiter();
        }
    }

    private async Task RunSelectionTranslationAsync(
        string inFlightKey,
        string cacheKey,
        string source,
        DeepSeekSettings settings,
        InFlightSelection entry)
    {
        try
        {
            const string id = "selection";
            var response = await _translationProvider.TranslateBatchAsync(
                [new TranslationBatchItem(id, source, DocumentBlockKind.Paragraph)], settings, entry.Token).ConfigureAwait(false);
            entry.Token.ThrowIfCancellationRequested();
            if (!response.Translations.TryGetValue(id, out var translation) || string.IsNullOrWhiteSpace(translation))
                throw new InvalidOperationException("未收到译文，请重试。");
            _cache.Set(cacheKey, translation);
            entry.SetResult(translation);
        }
        catch (OperationCanceledException) when (entry.Token.IsCancellationRequested)
        {
            entry.SetCanceled(entry.Token);
        }
        catch (Exception ex)
        {
            entry.SetException(ex);
        }
        finally
        {
            _inFlightSelections.TryRemove(new KeyValuePair<string, InFlightSelection>(inFlightKey, entry));
            entry.Complete();
        }
    }

    private static string BuildSelectionInFlightKey(string source, DeepSeekSettings settings)
    {
        var baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl) ? "https://api.deepseek.com" : settings.BaseUrl.Trim().TrimEnd('/');
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "deepseek-chat" : settings.Model.Trim();
        var target = string.IsNullOrWhiteSpace(settings.TargetLanguage) ? "简体中文" : settings.TargetLanguage.Trim();
        var prompt = settings.CustomPrompt?.Trim() ?? string.Empty;
        var apiKey = settings.ApiKey?.Trim() ?? string.Empty;
        var payload = $"{baseUrl}\0{model}\0{target}\0{prompt}\0{apiKey}\0{source}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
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
            Blocks = blocks,
            IsPartial = blocks.Any(b => b.IsPending),
            CacheHits = blocks.Count(b => b.FromCache),
            ApiCalls = document.ApiCalls + 1,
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
        int maxBatchChars,
        int? firstBatchMaxChars = null)
    {
        var batches = new List<IReadOnlyList<TranslationBatchItem>>();
        var current = new List<TranslationBatchItem>();
        var currentChars = 0;

        foreach (var item in items)
        {
            var limit = batches.Count == 0 && firstBatchMaxChars is { } firstCap && firstCap > 0 && firstCap < maxBatchChars
                ? firstCap
                : maxBatchChars;
            var len = item.SourceText.Length;
            if (current.Count > 0 && currentChars + len > limit)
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
