using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using WindowsTranslation.Core.Services;
using Xunit;

namespace WindowsTranslation.Tests;

public sealed class CorePipelineTests
{
    [Fact]
    public void SelectionPhonetics_HandlesCaseApostrophesAndMultipleReadings()
    {
        Assert.Equal("/ˈæpəɫ/", Assert.Single(EnglishPhonetics.Lookup("Apple!")));
        Assert.Equal("/ˈkænt/", Assert.Single(EnglishPhonetics.Lookup("CAN’T")));
        var phrase = EnglishPhonetics.Lookup("Read this word.");
        Assert.Contains("Read /ˈɹɛd/, /ˈɹid/", phrase);
        Assert.Contains("word /ˈwɝd/", phrase);
    }

    [Theory]
    [InlineData("无英文")]
    [InlineData("123...")]
    [InlineData("zzxqwvvz")]
    public void SelectionPhonetics_DoesNotInventReadings(string input)
    {
        Assert.Empty(EnglishPhonetics.Lookup(input));
    }

    [Fact]
    public async Task Selection_TranslatesOnlySelectedTextAndCachesByLanguage()
    {
        var provider = new StubTranslator();
        var pipeline = CreatePipeline(provider, "Unselected text");
        var settings = new DeepSeekSettings();
        Assert.Equal("ZH:G", await pipeline.TranslateSelectionAsync(" G ", settings));
        Assert.Equal("ZH:G", await pipeline.TranslateSelectionAsync("G", settings));
        Assert.Equal(1, provider.CallCount);
        settings.TargetLanguage = "English";
        await pipeline.TranslateSelectionAsync("G", settings);
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public async Task Selection_RejectsEmptyOversizedAndCancelledRequestsBeforeTranslation()
    {
        var provider = new StubTranslator();
        var pipeline = CreatePipeline(provider);
        var settings = new DeepSeekSettings();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.TranslateSelectionAsync(" \r\n ", settings));
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.TranslateSelectionAsync(new string('a', settings.MaxBatchChars + 1), settings));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.TranslateSelectionAsync("hello", settings, new CancellationToken(true)));
        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task Selection_MissingTranslationDoesNotPoisonCache()
    {
        var provider = new StubTranslator(omitLast: true);
        var pipeline = CreatePipeline(provider);
        for (int i = 0; i < 2; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.TranslateSelectionAsync("test", new DeepSeekSettings()));
        Assert.Equal(2, provider.CallCount);
    }

    private sealed class InMemoryCache : ITranslationCache
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        public int Count => _map.Count;
        public bool TryGet(string cacheKey, out string translatedText) => _map.TryGetValue(cacheKey, out translatedText!);
        public void Set(string cacheKey, string translatedText) => _map[cacheKey] = translatedText;
        public void Clear() => _map.Clear();
    }

    private sealed class StubCaptureService(CaptureResult result) : IWindowCaptureService
    {
        public IReadOnlyList<WindowInfo> EnumerateVisibleWindows(nint excludeHandle = 0) => [];
        public WindowInfo? GetForegroundWindowInfo(nint excludeHandle = 0) => null;
        public WindowInfo? GetWindowInfo(nint handle) => null;
        public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct = default) => Task.FromResult(result);
        public Task<ulong?> ProbeVisualHashAsync(nint handle, CancellationToken ct = default) =>
            Task.FromResult<ulong?>(result.Success ? result.VisualHash : null);
    }

    private sealed class StubOcrFactory(OcrResult result) : IOcrEngineFactory
    {
        private sealed class StubEngine(OcrResult r) : IOcrEngine
        {
            public OcrEngineKind Kind => OcrEngineKind.WinRtOcr;
            public bool IsAvailable => true;
            public string StatusDetail => "Stub";
            public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default) => Task.FromResult(r);
        }

        public IOcrEngine GetEngine(OcrSettings settings) => new StubEngine(result);
        public IReadOnlyList<(OcrEngineKind Kind, bool Available, string Detail)> GetEngineStatuses(OcrSettings settings) =>
            [(OcrEngineKind.WinRtOcr, true, "Stub")];
    }

    private sealed class StubLayoutAnalyzer(LayoutDocument doc) : ILayoutAnalyzer
    {
        public int Calls { get; private set; }
        public LayoutDocument Analyze(byte[] pngBytes, int width, int height, OcrResult ocrResult)
        {
            Calls++;
            return doc;
        }
    }

    private sealed class StubTranslator(bool omitLast = false, bool fail = false) : ITranslationProvider
    {
        public int CallCount { get; private set; }

        public Task<TranslationBatchResult> TranslateBatchAsync(
            IReadOnlyList<TranslationBatchItem> items,
            DeepSeekSettings settings,
            CancellationToken ct = default)
        {
            CallCount++;
            if (fail) throw new InvalidOperationException("API Key 未配置");
            var dict = items.ToDictionary(i => i.BlockId, i => $"ZH:{i.SourceText}");
            if (omitLast) dict.Remove(items[^1].BlockId);
            return Task.FromResult(new TranslationBatchResult(dict));
        }

        public Task<ProviderTestResult> TestConnectionAsync(DeepSeekSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ProviderTestResult(true, "OK", TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public async Task SameWindowFrame_ReusesAnalysisOnlyForIdenticalImageAndOcrSettings()
    {
        var capture = new CaptureResult(true, [1, 2], 200, 100, new PixelRect(0, 0, 200, 100),
            DpiScale.Identity, 123, "Test", 42);
        var block = new DocumentBlock("a", DocumentBlockKind.Paragraph, new PixelRect(5, 5, 60, 22),
            "Hello", null, ColorRgb.White, ColorRgb.Black, 14, false, 0);
        var analyzer = new StubLayoutAnalyzer(new LayoutDocument([block], 200, 100, ColorRgb.White, ColorRgb.Black, false, false));
        var pipeline = new TranslationPipeline(new StubCaptureService(capture),
            new StubOcrFactory(new OcrResult([], OcrEngineKind.WinRtOcr, TimeSpan.Zero)),
            analyzer, new StubTranslator(), new InMemoryCache());
        var settings = new AppSettings();
        settings.Ocr.PreferredEngine = OcrEngineKind.WinRtOcr;
        var first = await pipeline.TranslateCapturedImageAsync(capture, settings);
        var moved = capture with { PngBytes = [1, 2], ScreenBounds = new PixelRect(30, 20, 200, 100) };
        var second = await pipeline.TranslateCapturedImageAsync(moved, settings, forceTranslation: true);
        GC.KeepAlive(first);
        Assert.Equal(1, analyzer.Calls);
        Assert.Equal(moved.ScreenBounds, second.Capture.ScreenBounds);
        Assert.Equal(1, second.ApiCalls);

        // The visual hash deliberately collides across all following frames.
        var changed = moved with { PngBytes = [1, 3] };
        await pipeline.TranslateCapturedImageAsync(changed, settings);
        Assert.Equal(2, analyzer.Calls);
        var other = changed with { TargetWindowHandle = 456 };
        await pipeline.TranslateCapturedImageAsync(other, settings);
        Assert.Equal(3, analyzer.Calls);
        var scaled = other with { Dpi = new DpiScale(1.5, 1.5) };
        await pipeline.TranslateCapturedImageAsync(scaled, settings);
        Assert.Equal(4, analyzer.Calls);
        settings.Ocr.WinRtLanguageTag = "ja-JP";
        await pipeline.TranslateCapturedImageAsync(scaled, settings);
        Assert.Equal(5, analyzer.Calls);
        await pipeline.TranslateCapturedImageAsync(scaled with { PixelWidth = 201 }, settings);
        Assert.Equal(6, analyzer.Calls);
    }

    [Fact]
    public async Task Pipeline_TranslatesUncachedAndReusesCacheOnSecondRun()
    {
        var capture = new CaptureResult(true, [1, 2, 3], 800, 600, new PixelRect(0, 0, 800, 600), DpiScale.Identity, 123, "Test", 42);
        var blocks = new List<DocumentBlock>
        {
            new("img-0", DocumentBlockKind.ImageRegion, new PixelRect(0, 0, 800, 200), "", [9, 9], ColorRgb.Black, ColorRgb.White, 0, false, 0),
            new("b-1", DocumentBlockKind.Heading, new PixelRect(20, 220, 760, 40), "Ways to make money with AI", null, ColorRgb.Black, ColorRgb.White, 28, true, 1),
            new("b-2", DocumentBlockKind.Paragraph, new PixelRect(20, 280, 760, 60), "Earn money with AI.", null, ColorRgb.Black, ColorRgb.White, 16, false, 2)
        };
        var layout = new LayoutDocument(blocks, 800, 600, ColorRgb.Black, ColorRgb.White, true, true);

        var cache = new InMemoryCache();
        var translator = new StubTranslator();
        var pipeline = new TranslationPipeline(
            new StubCaptureService(capture),
            new StubOcrFactory(new OcrResult([], OcrEngineKind.WinRtOcr, TimeSpan.FromMilliseconds(5))),
            new StubLayoutAnalyzer(layout),
            translator,
            cache);

        var settings = new AppSettings();
        var first = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), settings);
        Assert.Equal(0, first.CacheHits);
        Assert.Equal(1, first.ApiCalls);
        Assert.Equal("", first.Blocks[0].TranslatedText);
        Assert.Equal("ZH:Ways to make money with AI", first.Blocks[1].TranslatedText);
        Assert.Equal("ZH:Earn money with AI.", first.Blocks[2].TranslatedText);

        var second = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), settings);
        Assert.Equal(2, second.CacheHits);
        Assert.Equal(0, second.ApiCalls);
        Assert.Equal(1, translator.CallCount);
    }

    private sealed class ProgressLog : IProgress<PipelineProgress>
    {
        public List<PipelineProgress> Entries { get; } = [];
        public CancellationTokenSource? CancelAtRecognition { get; init; }
        public void Report(PipelineProgress value)
        {
            Entries.Add(value);
            if (value.Stage == PipelineStage.Recognizing) CancelAtRecognition?.Cancel();
        }
    }

    private static TranslationPipeline CreatePipeline(ITranslationProvider translator, params string[] texts)
    {
        var capture = new CaptureResult(true, [1], 800, 600, new PixelRect(0, 0, 800, 600), DpiScale.Identity, 123, "Test", 42);
        var blocks = texts.Select((text, i) => new DocumentBlock(i.ToString(), DocumentBlockKind.Paragraph,
            new PixelRect(0, i * 30, 600, 28), text, null, ColorRgb.Black, ColorRgb.White, 16, false, i)).ToList();
        return new TranslationPipeline(new StubCaptureService(capture),
            new StubOcrFactory(new OcrResult([], OcrEngineKind.WinRtOcr, TimeSpan.Zero)),
            new StubLayoutAnalyzer(new LayoutDocument(blocks, 800, 600, ColorRgb.Black, ColorRgb.White, true, false)),
            translator, new InMemoryCache());
    }

    [Theory]
    [InlineData("Bonjour le monde", "English")]
    [InlineData("Guten Morgen", "English")]
    [InlineData("設定を変更する", "简体中文")]
    [InlineData("欢迎回来", "繁體中文")]
    public void ForeignTextIsNotSkipped(string text, string language) =>
        Assert.False(TranslationPipeline.ShouldSkipTranslation(text, language));

    [Fact]
    public async Task SameLanguageIsNotACacheHit()
    {
        var pipeline = CreatePipeline(new StubTranslator(), "欢迎回来");
        var doc = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), new AppSettings());
        Assert.Equal(0, doc.CacheHits);
        Assert.False(doc.Blocks.Single().FromCache);
        Assert.Equal(0, doc.ApiCalls);
    }

    [Theory]
    [InlineData("", "未检测到文字")]
    [InlineData("Hello", "翻译失败")]
    [InlineData("Hello|Good morning", "部分翻译失败")]
    public async Task EmptyOrIncompleteTranslationIsNotSuccess(string input, string message)
    {
        var pipeline = CreatePipeline(new StubTranslator(omitLast: true), input.Split('|'));
        var log = new ProgressLog();
        await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), new AppSettings(), log);
        Assert.NotEqual(PipelineStage.Completed, log.Entries[^1].Stage);
        Assert.Contains(message, log.Entries[^1].Message);
    }

    [Fact]
    public async Task ForcedRetranslationBypassesCacheAndSameLanguageButNotNumbers()
    {
        var translator = new StubTranslator();
        var pipeline = CreatePipeline(translator, "Hello", "欢迎回来", "123");
        var settings = new AppSettings();
        var original = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), settings);
        var forced = await pipeline.TranslateCapturedImageAsync(original.Capture, settings, forceTranslation: true);
        Assert.Equal(2, translator.CallCount);
        Assert.Equal(0, forced.CacheHits);
        Assert.Equal("ZH:Hello", forced.Blocks[0].TranslatedText);
        Assert.Equal("ZH:欢迎回来", forced.Blocks[1].TranslatedText);
        Assert.True(forced.Blocks[2].IsSkipped);
    }

    [Fact]
    public async Task ProviderFailureWithSkippedTextIsStillFailure()
    {
        var pipeline = CreatePipeline(new StubTranslator(fail: true), "Hello", "欢迎回来");
        var result = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), new AppSettings());
        Assert.Equal(PipelineStage.Failed, result.Completion.Stage);
        Assert.Contains("API Key 未配置", result.Completion.Message);
        Assert.Empty(result.Blocks[0].TranslatedText);
        Assert.True(result.Blocks[1].IsSkipped);
    }

    [Fact]
    public async Task CancellationDuringOcrCannotPublishSuccessEvenOnCacheHit()
    {
        using var cts = new CancellationTokenSource();
        var pipeline = CreatePipeline(new StubTranslator(), "Hello");
        var request = new CaptureRequest(CaptureMode.WholeWindow, 123);
        await pipeline.ExecuteAsync(request, new AppSettings());
        var log = new ProgressLog { CancelAtRecognition = cts };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.ExecuteAsync(request, new AppSettings(), log, cts.Token));
        Assert.DoesNotContain(log.Entries, p => p.Stage == PipelineStage.Completed);
    }

    [Fact]
    public async Task SingleBlockRetryKeepsOtherResultsAndUpdatesCache()
    {
        var provider = new StubTranslator();
        var pipeline = CreatePipeline(provider, "Hello", "Welcome");
        var settings = new AppSettings();
        var request = new CaptureRequest(CaptureMode.WholeWindow, 123);
        await pipeline.ExecuteAsync(request, settings);
        var original = await pipeline.ExecuteAsync(request, settings);
        var fresh = await pipeline.RetranslateBlockAsync(original, original.Blocks[1], settings.DeepSeek);
        Assert.Equal(1, fresh.CacheHits);
        Assert.Same(original.Blocks[0], fresh.Blocks[0]);
        Assert.False(fresh.Blocks[1].FromCache);
        Assert.Equal("ZH:Welcome", fresh.Blocks[1].TranslatedText);
        settings.DeepSeek.TargetLanguage = "English";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.RetranslateBlockAsync(original, original.Blocks[1], settings.DeepSeek));
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public async Task ExportSeparatesOriginalAndTranslationAndMarksFailures()
    {
        var pipeline = CreatePipeline(new StubTranslator(omitLast: true), "Welcome", "原文", "Goodbye");
        var doc = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), new AppSettings());
        var md = ReadingExport.Format(doc, translationOnly: false, markdown: true);
        Assert.Contains("Welcome" + Environment.NewLine + Environment.NewLine + "> ZH:Welcome", md);
        Assert.Equal(1, md.Split("原文").Length - 1);
        Assert.Contains("Goodbye", md);
        var txt = ReadingExport.Format(doc, translationOnly: true, markdown: false);
        Assert.StartsWith("ZH:Welcome", txt);
        Assert.DoesNotContain("Goodbye", txt);
        Assert.Contains("本段翻译失败", txt);
    }

    [Fact]
    public void PixelRect_ToDip_RespectsPerMonitorScale()
    {
        var rect = new PixelRect(150, 300, 600, 450);
        var dip = rect.ToDip(DpiScale.FromDpi(144, 144));
        Assert.Equal(100, dip.X, 3);
        Assert.Equal(200, dip.Y, 3);
        Assert.Equal(400, dip.Width, 3);
        Assert.Equal(300, dip.Height, 3);
    }

    [Fact]
    public void ShouldSkipTranslation_SkipsAlreadyChineseAndPureNumbers_TranslatesEnglish()
    {
        Assert.True(TranslationPipeline.ShouldSkipTranslation("百词斩爱阅读", "简体中文"));
        Assert.True(TranslationPipeline.ShouldSkipTranslation("85年，41岁，已经没有人喜欢我了", "简体中文"));
        Assert.True(TranslationPipeline.ShouldSkipTranslation("12/15", "简体中文"));
        Assert.True(TranslationPipeline.ShouldSkipTranslation("G", "简体中文"));
        Assert.False(TranslationPipeline.ShouldSkipTranslation("Ways to make money with AI in 2027", "简体中文"));
        Assert.False(TranslationPipeline.ShouldSkipTranslation("Three years ago, an agency needed a designer.", "简体中文"));

        // Chinese -> English direction
        Assert.False(TranslationPipeline.ShouldSkipTranslation("百词斩爱阅读", "English"));
        Assert.False(TranslationPipeline.ShouldSkipTranslation("为什么 ChatGPT 4 社会总生产力纹丝不动？", "English"));
        Assert.True(TranslationPipeline.ShouldSkipTranslation("Settings", "English"));
    }

    private sealed class CapturingTranslator(
        Func<IReadOnlyList<TranslationBatchItem>, DeepSeekSettings, CancellationToken, Task<TranslationBatchResult>> handler)
        : ITranslationProvider
    {
        public int CallCount { get; private set; }
        public List<IReadOnlyList<TranslationBatchItem>> ReceivedBatches { get; } = [];

        public Task<TranslationBatchResult> TranslateBatchAsync(
            IReadOnlyList<TranslationBatchItem> items,
            DeepSeekSettings settings,
            CancellationToken ct = default)
        {
            lock (ReceivedBatches)
            {
                CallCount++;
                ReceivedBatches.Add(items.ToList());
            }

            return handler(items, settings, ct);
        }

        public Task<ProviderTestResult> TestConnectionAsync(DeepSeekSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ProviderTestResult(true, "OK", TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public async Task DuplicateBlocks_MergedIntoSingleItem_BackfilledInOriginalOrder_AndForcedBypassesCache()
    {
        var provider = new CapturingTranslator((items, _, _) =>
            Task.FromResult(new TranslationBatchResult(items.ToDictionary(i => i.BlockId, i => $"ZH:{i.SourceText.Trim()}"))));
        var pipeline = CreatePipeline(provider, "Reply now", "Share link", "Reply now", "  Reply now  ", "Share link");
        var settings = new AppSettings();

        var first = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), settings);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal(2, provider.ReceivedBatches[0].Count);
        Assert.Equal(["0", "1"], provider.ReceivedBatches[0].Select(i => i.BlockId).ToArray());
        Assert.Equal(["0", "1", "2", "3", "4"], first.Blocks.Select(b => b.Source.Id).ToArray());
        Assert.Equal("ZH:Reply now", first.Blocks[0].TranslatedText);
        Assert.Equal("ZH:Share link", first.Blocks[1].TranslatedText);
        Assert.Equal("ZH:Reply now", first.Blocks[2].TranslatedText);
        Assert.Equal("ZH:Reply now", first.Blocks[3].TranslatedText);
        Assert.Equal("ZH:Share link", first.Blocks[4].TranslatedText);

        var forced = await pipeline.TranslateCapturedImageAsync(first.Capture, settings, forceTranslation: true);
        Assert.Equal(2, provider.CallCount);
        Assert.Equal(0, forced.CacheHits);
        Assert.Equal(2, provider.ReceivedBatches[1].Count);
        Assert.All(forced.Blocks, b => Assert.Null(b.ErrorMessage));
    }

    [Fact]
    public async Task DuplicateBlocks_ProviderFailurePropagatesToAllMatchingIds()
    {
        var provider = new CapturingTranslator((_, _, _) => throw new InvalidOperationException("HTTP 500"));
        var pipeline = CreatePipeline(provider, "Alpha text", "Alpha text");
        var doc = await pipeline.ExecuteAsync(new CaptureRequest(CaptureMode.WholeWindow, 123), new AppSettings());

        Assert.Equal(1, provider.CallCount);
        Assert.Equal(PipelineStage.Failed, doc.Completion.Stage);
        Assert.All(doc.Blocks, b => Assert.Equal("HTTP 500", b.ErrorMessage));
    }

    [Fact]
    public async Task ProgressivePartialDocuments_StreamBatchesInOrder_AndSupportPartialFailureRetry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failBatch2 = true;
        var provider = new CapturingTranslator(async (items, _, ct) =>
        {
            if (items[0].BlockId != "0")
            {
                await gate.Task.WaitAsync(ct);
                if (failBatch2) throw new InvalidOperationException("batch-2 failed");
            }

            return new TranslationBatchResult(items.ToDictionary(i => i.BlockId, i => $"ZH:{i.BlockId}"));
        });

        var p0 = new string('A', 220);
        var p1 = new string('B', 220);
        var p2 = new string('C', 220);
        var p3 = new string('D', 220);
        var pipeline = CreatePipeline(provider, p0, p1, p2, p3);
        var settings = new AppSettings();
        settings.DeepSeek.MaxBatchChars = 500;
        settings.DeepSeek.MaxConcurrency = 2;

        var partials = new List<TranslatedDocument>();
        var firstPartialArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runTask = pipeline.ExecuteAsync(
            new CaptureRequest(CaptureMode.WholeWindow, 123),
            settings,
            onPartialDocument: partial =>
            {
                partials.Add(partial);
                firstPartialArrived.TrySetResult();
            });

        await firstPartialArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(partials);
        Assert.True(partials[0].IsPartial);
        Assert.Equal(PipelineStage.Translating, partials[0].Completion.Stage);
        Assert.Equal("ZH:0", partials[0].Blocks[0].TranslatedText);
        Assert.False(partials[0].Blocks[0].IsPending);
        Assert.True(partials[0].Blocks[^1].IsPending);

        gate.TrySetResult();
        var finalDoc = await runTask;
        Assert.False(finalDoc.IsPartial);
        Assert.Equal(PipelineStage.Partial, finalDoc.Completion.Stage);
        Assert.Equal(["0", "1", "2", "3"], finalDoc.Blocks.Select(b => b.Source.Id).ToArray());
        Assert.Equal("ZH:0", finalDoc.Blocks[0].TranslatedText);
        Assert.Equal("batch-2 failed", finalDoc.Blocks[^1].ErrorMessage);

        failBatch2 = false;
        var retried = await pipeline.RetranslateBlockAsync(finalDoc, finalDoc.Blocks[^1], settings.DeepSeek);
        Assert.Null(retried.Blocks[^1].ErrorMessage);
        Assert.Equal("ZH:3", retried.Blocks[^1].TranslatedText);
    }

    [Fact]
    public async Task ProgressivePartialDocuments_EmitImmediatelyForCacheHits_AndStopOnCancellation()
    {
        var secondBatchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new CapturingTranslator(async (items, _, ct) =>
        {
            await secondBatchGate.Task.WaitAsync(ct);
            return new TranslationBatchResult(items.ToDictionary(i => i.BlockId, i => $"ZH:{i.SourceText}"));
        });

        var capture = new CaptureResult(true, [1], 800, 600, new PixelRect(0, 0, 800, 600), DpiScale.Identity, 123, "Test", 42);
        var blocks = new List<DocumentBlock>
        {
            new("0", DocumentBlockKind.Paragraph, new PixelRect(0, 0, 600, 28), "Cached intro line", null, ColorRgb.Black, ColorRgb.White, 16, false, 0),
            new("1", DocumentBlockKind.Paragraph, new PixelRect(0, 30, 600, 28), "Uncached second line", null, ColorRgb.Black, ColorRgb.White, 16, false, 1)
        };
        var cache = new InMemoryCache();
        var settings = new AppSettings();
        cache.Set(ITranslationCache.BuildKey("Cached intro line", settings.DeepSeek.TargetLanguage, settings.DeepSeek.Model, settings.DeepSeek.CustomPrompt), "缓存译文");
        var pipeline = new TranslationPipeline(
            new StubCaptureService(capture),
            new StubOcrFactory(new OcrResult([], OcrEngineKind.WinRtOcr, TimeSpan.Zero)),
            new StubLayoutAnalyzer(new LayoutDocument(blocks, 800, 600, ColorRgb.Black, ColorRgb.White, true, false)),
            provider,
            cache);

        using var cts = new CancellationTokenSource();
        var partials = new List<TranslatedDocument>();
        var firstCachePartial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = pipeline.ExecuteAsync(
            new CaptureRequest(CaptureMode.WholeWindow, 123),
            settings,
            ct: cts.Token,
            onPartialDocument: partial =>
            {
                partials.Add(partial);
                firstCachePartial.TrySetResult();
            });

        await firstCachePartial.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(partials);
        Assert.Equal("缓存译文", partials[0].Blocks[0].TranslatedText);
        Assert.True(partials[0].Blocks[1].IsPending);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Single(partials);
    }

    [Fact]
    public async Task Selection_ConcurrentIdenticalConfig_SharesInFlightRequest_AndIsolatesCancellation()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new CapturingTranslator(async (items, settings, ct) =>
        {
            started.TrySetResult();
            await gate.Task.WaitAsync(ct);
            return new TranslationBatchResult(items.ToDictionary(i => i.BlockId, i => $"{settings.TargetLanguage}:{i.SourceText}"));
        });
        var pipeline = CreatePipeline(provider);
        var settingsA = new DeepSeekSettings { TargetLanguage = "简体中文", Model = "deepseek-chat", ApiKey = "k1" };
        var settingsB = new DeepSeekSettings { TargetLanguage = "简体中文", Model = "deepseek-chat", ApiKey = "k1" };
        var settingsDifferentLang = new DeepSeekSettings { TargetLanguage = "English", Model = "deepseek-chat", ApiKey = "k1" };

        using var cts1 = new CancellationTokenSource();
        var req1 = pipeline.TranslateSelectionAsync("Hello world", settingsA, cts1.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var req2 = pipeline.TranslateSelectionAsync(" Hello world ", settingsB);
        var req3 = pipeline.TranslateSelectionAsync("Hello world", settingsDifferentLang);

        cts1.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => req1);

        gate.TrySetResult();
        Assert.Equal("简体中文:Hello world", await req2);
        Assert.Equal("English:Hello world", await req3);
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public void BuildBatches_FrontLoadsFirstBatchWithoutDroppingOversizedFirstItem()
    {
        var items = Enumerable.Range(0, 6)
            .Select(i => new TranslationBatchItem($"b-{i}", new string('x', 250), DocumentBlockKind.Paragraph))
            .ToList();

        var batches = TranslationPipeline.BuildBatches(items, maxBatchChars: 1000, firstBatchMaxChars: 450);
        Assert.Single(batches[0]);
        Assert.Equal(4, batches[1].Count);
        Assert.Single(batches[2]);
        Assert.Equal(items.Select(i => i.BlockId), batches.SelectMany(b => b).Select(i => i.BlockId));

        var oversized = new List<TranslationBatchItem>
        {
            new("big", new string('y', 700), DocumentBlockKind.Paragraph),
            new("small", new string('z', 200), DocumentBlockKind.Paragraph)
        };
        var oversizedBatches = TranslationPipeline.BuildBatches(oversized, maxBatchChars: 1000, firstBatchMaxChars: 450);
        Assert.Equal(2, oversizedBatches.Count);
        Assert.Equal("big", Assert.Single(oversizedBatches[0]).BlockId);
    }

    [Fact]
    public async Task CancelledPartialDocument_FinalizesPendingBlocks_AndAllowsSingleBlockRetry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new CapturingTranslator(async (items, _, ct) =>
        {
            if (items[0].BlockId != "0") await gate.Task.WaitAsync(ct);
            return new TranslationBatchResult(items.ToDictionary(i => i.BlockId, i => $"ZH:{i.BlockId}"));
        });

        var pipeline = CreatePipeline(provider, new string('A', 220), new string('B', 220), new string('C', 220));
        var settings = new AppSettings();
        settings.DeepSeek.MaxBatchChars = 500;

        TranslatedDocument? partial = null;
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var runTask = pipeline.ExecuteAsync(
            new CaptureRequest(CaptureMode.WholeWindow, 123),
            settings,
            ct: cts.Token,
            onPartialDocument: doc =>
            {
                partial = doc;
                arrived.TrySetResult();
            });

        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);

        Assert.NotNull(partial);
        var finalized = partial!.FinalizeCancelledPartial();
        Assert.False(finalized.IsPartial);
        Assert.Equal(PipelineStage.Partial, finalized.Completion.Stage);
        Assert.All(finalized.Blocks, b => Assert.False(b.IsPending));
        Assert.Equal("ZH:0", finalized.Blocks[0].TranslatedText);
        Assert.Equal("翻译已取消", finalized.Blocks[^1].ErrorMessage);

        gate.TrySetResult();
        var retried = await pipeline.RetranslateBlockAsync(finalized, finalized.Blocks[^1], settings.DeepSeek);
        Assert.False(retried.IsPartial);
        Assert.Null(retried.Blocks[^1].ErrorMessage);
        Assert.Equal("ZH:2", retried.Blocks[^1].TranslatedText);
    }

    [Fact]
    public async Task Selection_AllWaitersCancelBeforeProviderFault_AllowsCleanRetry()
    {
        var faultGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempt = 0;
        var provider = new CapturingTranslator(async (items, _, _) =>
        {
            if (Interlocked.Increment(ref attempt) == 1)
            {
                started.TrySetResult();
                await faultGate.Task;
                throw new InvalidOperationException("transient network error");
            }

            return new TranslationBatchResult(items.ToDictionary(i => i.BlockId, i => $"ZH:{i.SourceText}"));
        });

        var pipeline = CreatePipeline(provider);
        var settings = new DeepSeekSettings { ApiKey = "k1" };

        using var cts = new CancellationTokenSource();
        var first = pipeline.TranslateSelectionAsync("Retry me", settings, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        faultGate.TrySetResult();
        await Task.Delay(30);
        Assert.Equal("ZH:Retry me", await pipeline.TranslateSelectionAsync("Retry me", settings));
        Assert.Equal(2, provider.CallCount);
    }
}
