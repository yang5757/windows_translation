using SkiaSharp;
using WindowsTranslation.Capture;
using WindowsTranslation.Capture.Capture;
using WindowsTranslation.Capture.Layout;
using WindowsTranslation.Capture.Ocr;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using Xunit;

namespace WindowsTranslation.Tests;

public sealed class CaptureOcrLayoutTests
{
    [Fact]
    public void CaptureModule_CreateDefault_ReturnsAllServices()
    {
        var services = CaptureModule.CreateDefault();

        Assert.NotNull(services.CaptureService);
        Assert.NotNull(services.OcrEngineFactory);
        Assert.NotNull(services.LayoutAnalyzer);

        var statuses = services.OcrEngineFactory.GetEngineStatuses(new OcrSettings());
        Assert.Equal(2, statuses.Count);
        Assert.Contains(statuses, s => s.Kind == OcrEngineKind.RapidOcrOnnx);
        Assert.Contains(statuses, s => s.Kind == OcrEngineKind.WinRtOcr);
    }

    [Fact]
    public void ImageMetricsHelper_VisualHash_IsDeterministicAndSensitiveToChanges()
    {
        var imgA = CreateSyntheticTextPng(400, 200, SKColors.White, SKColors.Black, "Hello Translation", 32);
        var imgB = CreateSyntheticTextPng(400, 200, SKColors.White, SKColors.Black, "Hello Translation", 32);
        var imgC = CreateSyntheticTextPng(400, 200, SKColors.White, SKColors.Black, "Different Content!", 32);

        var hashA = ImageMetricsHelper.ComputeVisualHash(imgA);
        var hashB = ImageMetricsHelper.ComputeVisualHash(imgB);
        var hashC = ImageMetricsHelper.ComputeVisualHash(imgC);

        Assert.NotEqual(0UL, hashA);
        Assert.Equal(hashA, hashB);
        Assert.NotEqual(hashA, hashC);
    }

    [Fact]
    public void ScreenshotPng_PreservesEveryPixelIncludingOddRowWidths()
    {
        using var original = new SKBitmap(257, 53, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < original.Height; y++)
        for (int x = 0; x < original.Width; x++)
            original.SetPixel(x, y, new SKColor((byte)x, (byte)(y * 5), (byte)(x + y)));

        using var decoded = SKBitmap.Decode(ImageMetricsHelper.EncodePng(original));
        Assert.Equal(original.Pixels, decoded.Pixels);
    }

    [Fact]
    public void VisualHash_DetectsSmallChangeBetweenCoarseSamplePoints()
    {
        using var image = new SKBitmap(1280, 720);
        using var canvas = new SKCanvas(image);
        canvas.Clear(SKColors.White);
        var before = ImageMetricsHelper.ComputeVisualHash(image);
        using var paint = new SKPaint { Color = SKColors.Black };
        canvas.DrawRect(31, 24, 9, 12, paint);
        var after = ImageMetricsHelper.ComputeVisualHash(image);
        Assert.NotEqual(before, after);
        Assert.Equal(after, ImageMetricsHelper.ComputeVisualHash(ImageMetricsHelper.EncodePng(image)));
    }

    [Fact]
    public void ImageMetricsHelper_ProtectedBlackFrameDetection_DistinguishesBlackFromDarkTheme()
    {
        using var pureBlack = new SKBitmap(200, 120);
        using (var c = new SKCanvas(pureBlack))
        {
            c.Clear(SKColors.Black);
        }

        using var darkTheme = new SKBitmap(200, 120);
        using (var c = new SKCanvas(darkTheme))
        {
            c.Clear(new SKColor(22, 25, 34));
        }

        Assert.True(ImageMetricsHelper.IsLikelyProtectedBlackFrame(pureBlack));
        Assert.False(ImageMetricsHelper.IsLikelyProtectedBlackFrame(darkTheme));
    }

    [Fact]
    public async Task Win32WindowCaptureService_HandlesInvalidRequestsGracefully()
    {
        var service = new Win32WindowCaptureService();

        var invalidRegion = await service.CaptureAsync(new CaptureRequest(CaptureMode.Region, ScreenRegion: new PixelRect(10, 10, 1, 1)));
        Assert.False(invalidRegion.Success);
        Assert.Equal(CaptureFailureReason.InvalidRegion, invalidRegion.FailureReason);

        var missingRegion = await service.CaptureAsync(new CaptureRequest(CaptureMode.Region, ScreenRegion: null));
        Assert.False(missingRegion.Success);
        Assert.Equal(CaptureFailureReason.InvalidRegion, missingRegion.FailureReason);

        var invalidWindow = await service.CaptureAsync(new CaptureRequest(CaptureMode.WholeWindow, TargetWindowHandle: (nint)0x7FFFFFF));
        Assert.False(invalidWindow.Success);
        Assert.Equal(CaptureFailureReason.WindowNotFound, invalidWindow.FailureReason);

        Assert.Null(service.GetWindowInfo(0));
        Assert.Null(await service.ProbeVisualHashAsync(0));
        Assert.Null(await service.ProbeVisualHashAsync((nint)0x7FFFFFF));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ProbeVisualHashAsync(0, new CancellationToken(canceled: true)));

        var windows = service.EnumerateVisibleWindows();
        if (windows.Count > 0)
        {
            var excluded = service.EnumerateVisibleWindows(windows[0].Handle);
            Assert.DoesNotContain(excluded, w => w.Handle == windows[0].Handle);
        }
    }

    [Fact]
    public void RapidOcrModelLocator_FindsBundledAndCustomModels()
    {
        var bundled = RapidOcrModelLocator.Locate(null);
        Assert.True(bundled.IsComplete, bundled.Detail);
        Assert.True(File.Exists(bundled.DetPath));
        Assert.True(File.Exists(bundled.ClsPath));
        Assert.True(File.Exists(bundled.RecPath));
        Assert.True(File.Exists(bundled.KeysPath));

        var tempDir = Path.Combine(Path.GetTempPath(), "wt-custom-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "custom_det.onnx"), "det");
            File.WriteAllText(Path.Combine(tempDir, "custom_cls.onnx"), "cls");
            File.WriteAllText(Path.Combine(tempDir, "custom_rec.onnx"), "rec");
            File.WriteAllText(Path.Combine(tempDir, "custom_keys.txt"), "a\nb\n");

            var custom = RapidOcrModelLocator.Locate(tempDir);
            Assert.True(custom.IsComplete, custom.Detail);
            Assert.Equal(Path.GetFullPath(tempDir), custom.Directory);
            Assert.EndsWith("custom_det.onnx", custom.DetPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("custom_keys.txt", custom.KeysPath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RapidOcrOnnxEngine_RecognizesSyntheticEnglishTextEndToEnd()
    {
        using var engine = new RapidOcrOnnxEngine();
        Assert.True(engine.IsAvailable, engine.StatusDetail);

        var png = CreateSyntheticTextPng(640, 180, SKColors.White, SKColors.Black, "Hello Windows Translation", 40);
        var result = await engine.RecognizeAsync(png);

        Assert.Equal(OcrEngineKind.RapidOcrOnnx, result.EngineUsed);
        Assert.NotEmpty(result.Lines);
        var joined = string.Join(" ", result.Lines.Select(l => l.Text));
        Assert.Contains("Hello", joined, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Translation", joined, StringComparison.OrdinalIgnoreCase);
        Assert.All(result.Lines, line =>
        {
            Assert.False(line.Bounds.IsEmpty);
            Assert.InRange(line.Bounds.X, 0, 640);
            Assert.InRange(line.Bounds.Y, 0, 180);
            Assert.InRange(line.Confidence, 0f, 1f);
        });
    }

    [Fact]
    public async Task RapidOcr_FallbackWrapperReusesOriginalPixelsDuringLayout()
    {
        using var rapid = new RapidOcrOnnxEngine();
        var engine = new FallbackOcrEngine(rapid, new FakeOcrEngine(OcrEngineKind.WinRtOcr, false));
        var png = CreateSyntheticTextPng(640, 180, new SKColor(21, 24, 29), SKColors.White, "Hello Windows", 40);
        var capture = new CaptureResult(true, png, 640, 180, default, DpiScale.Identity, 0, "", 0);
        ILayoutAnalyzer analyzer = new SkiaLayoutAnalyzer();
        var original = png.ToArray();
        var calls = 0;
        var (ocr, layout) = await analyzer.RecognizeAndAnalyzeAsync(engine, capture, () =>
        {
            // A second PNG decode after the stage change would lose the dark background.
            calls++;
            Array.Clear(png);
        });
        var expected = analyzer.Analyze(original, 640, 180, ocr);
        Assert.Equal(1, calls);
        Assert.Equal(OcrEngineKind.RapidOcrOnnx, ocr.EngineUsed);
        Assert.Contains(ocr.Lines, l => l.Text.Contains("Hello", StringComparison.OrdinalIgnoreCase));
        Assert.True(layout.IsDarkTheme);
        Assert.Equal(expected.PageBackgroundColor, layout.PageBackgroundColor);
        Assert.Equal(expected.Blocks.Where(b => b.IsTranslatable), layout.Blocks.Where(b => b.IsTranslatable));
    }

    [Fact]
    public async Task OcrCancellation_DoesNotTriggerFallbackOrLayout()
    {
        using var rapid = new RapidOcrOnnxEngine();
        var engine = new FallbackOcrEngine(rapid, new FakeOcrEngine(OcrEngineKind.WinRtOcr, true, throwOnRecognize: true));
        var capture = new CaptureResult(true, [1], 10, 10, default, DpiScale.Identity, 0, "", 0);
        ILayoutAnalyzer analyzer = new SkiaLayoutAnalyzer();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            analyzer.RecognizeAndAnalyzeAsync(engine, capture, () => Assert.Fail("Unexpected layout"), cancellation.Token));
    }

    [Fact]
    public async Task RapidOcr_DarkParagraphStaysReadableAcrossUpscaleThreshold()
    {
        string[] rows =
        [
            "A guide to reading on Windows",
            "Welcome to the translation test.",
            "Open the settings window and choose a language.",
            "When you finish reading, you can hide the overlay.",
            "Press the stop button if you need to stop translation.",
            "Changing the language will update the next document.",
            "Keep the original text close to the translated text.",
            "You can also use the search box to find a word.",
            "Thank you for trying this example."
        ];
        using var engine = new RapidOcrOnnxEngine();
        using var typeface = SKTypeface.FromFamilyName("Microsoft YaHei UI");
        using var font = new SKFont(typeface, 20);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        foreach (var width in new[] { 879, 880 })
        {
            using var bitmap = new SKBitmap(width, 460);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(new SKColor(21, 24, 29));
            for (var i = 0; i < rows.Length; i++)
                canvas.DrawText(rows[i], 26, 46 + i * 31, SKTextAlign.Left, font, paint);

            var result = await engine.RecognizeAsync(ImageMetricsHelper.EncodePng(bitmap));
            Assert.InRange(result.Lines.Count, rows.Length - 1, rows.Length + 3);
            Assert.Contains(result.Lines, l => l.Text.Contains("translation test", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task WinRtOcrEngine_RecognizesSyntheticTextWhenAvailable()
    {
        var engine = new WinRtOcrEngine("en-US");
        if (!engine.IsAvailable)
        {
            return;
        }

        var png = CreateSyntheticTextPng(640, 180, SKColors.White, SKColors.Black, "Windows OCR 2026", 42);
        var result = await engine.RecognizeAsync(png);

        Assert.Equal(OcrEngineKind.WinRtOcr, result.EngineUsed);
        Assert.NotEmpty(result.Lines);
        var joined = string.Join(" ", result.Lines.Select(l => l.Text));
        Assert.Contains("Windows", joined, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OcrEngineFactory_FallbackLogic_HandlesUnavailableAndRuntimeFailure()
    {
        var fakeRapidUnavailable = new FakeOcrEngine(OcrEngineKind.RapidOcrOnnx, available: false, text: "rapid");
        var fakeWinRt = new FakeOcrEngine(OcrEngineKind.WinRtOcr, available: true, text: "winrt-result");

        var factory1 = new DefaultOcrEngineFactory(_ => fakeRapidUnavailable, _ => fakeWinRt);
        var engine1 = factory1.GetEngine(new OcrSettings
        {
            PreferredEngine = OcrEngineKind.RapidOcrOnnx,
            FallbackToWinRt = true
        });

        var res1 = await engine1.RecognizeAsync([1, 2, 3]);
        Assert.Equal(OcrEngineKind.WinRtOcr, res1.EngineUsed);
        Assert.Equal("winrt-result", res1.Lines[0].Text);
        Assert.False(string.IsNullOrWhiteSpace(res1.Warning));

        var fakeRapidThrows = new FakeOcrEngine(OcrEngineKind.RapidOcrOnnx, available: true, throwOnRecognize: true);
        var factory2 = new DefaultOcrEngineFactory(_ => fakeRapidThrows, _ => fakeWinRt);

        var engine2 = factory2.GetEngine(new OcrSettings
        {
            PreferredEngine = OcrEngineKind.RapidOcrOnnx,
            FallbackToWinRt = true
        });
        var res2 = await engine2.RecognizeAsync([1, 2, 3]);
        Assert.Equal(OcrEngineKind.WinRtOcr, res2.EngineUsed);
        Assert.Contains("降级", res2.Warning ?? string.Empty);

        var engineNoFallback = factory2.GetEngine(new OcrSettings
        {
            PreferredEngine = OcrEngineKind.RapidOcrOnnx,
            FallbackToWinRt = false
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => engineNoFallback.RecognizeAsync([1, 2, 3]));

        var engineDirectWinRt = factory2.GetEngine(new OcrSettings
        {
            PreferredEngine = OcrEngineKind.WinRtOcr
        });
        var resDirect = await engineDirectWinRt.RecognizeAsync([1, 2, 3]);
        Assert.Equal(OcrEngineKind.WinRtOcr, resDirect.EngineUsed);
        Assert.Null(resDirect.Warning);
    }

    [Fact]
    public void SkiaLayoutAnalyzer_DetectsDarkThemeAndBlockColors()
    {
        var darkBg = new SKColor(22, 25, 34);
        var lightFg = new SKColor(240, 244, 248);
        var png = CreateSyntheticTextPng(600, 260, darkBg, lightFg, "Dark Mode Heading", 36);

        var ocr = new OcrResult(
            [new OcrLine("Dark Mode Heading", new PixelRect(40, 60, 420, 44), 0.96f)],
            OcrEngineKind.RapidOcrOnnx,
            TimeSpan.FromMilliseconds(15));

        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 600, 260, ocr);

        Assert.True(doc.IsDarkTheme);
        Assert.True(doc.PageBackgroundColor.IsDark);
        Assert.Single(doc.Blocks);
        Assert.True(doc.Blocks[0].BackgroundColor.IsDark);
        Assert.False(doc.Blocks[0].ForegroundColor.IsDark);
        Assert.False(doc.RecommendBilingualReader);
    }

    [Fact]
    public void SkiaLayoutAnalyzer_MergesParagraphsClassifiesKindsAndRejoinsHyphens()
    {
        var png = CreateSolidPng(800, 600, SKColors.White);
        var ocr = new OcrResult(
            [
                new OcrLine("Document Overview", new PixelRect(40, 30, 340, 36), 0.98f),
                new OcrLine("This is the first line of a multi-line transla-", new PixelRect(40, 90, 560, 20), 0.95f),
                new OcrLine("tion paragraph that should be merged smoothly.", new PixelRect(40, 116, 540, 20), 0.95f),
                new OcrLine("• First bullet point", new PixelRect(40, 170, 260, 20), 0.95f),
                new OcrLine("• Second bullet point", new PixelRect(40, 200, 280, 20), 0.95f),
                new OcrLine("Save", new PixelRect(620, 520, 80, 20), 0.96f)
            ],
            OcrEngineKind.RapidOcrOnnx,
            TimeSpan.FromMilliseconds(20));

        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 800, 600, ocr);

        Assert.Equal(5, doc.Blocks.Count);

        Assert.Equal(DocumentBlockKind.Heading, doc.Blocks[0].Kind);
        Assert.Equal("Document Overview", doc.Blocks[0].SourceText);
        Assert.True(doc.Blocks[0].IsBold);

        Assert.Equal(DocumentBlockKind.Paragraph, doc.Blocks[1].Kind);
        Assert.Contains("translation paragraph", doc.Blocks[1].SourceText);

        Assert.Equal(DocumentBlockKind.ListItem, doc.Blocks[2].Kind);
        Assert.Equal("First bullet point", doc.Blocks[2].SourceText);

        Assert.Equal(DocumentBlockKind.ListItem, doc.Blocks[3].Kind);
        Assert.Equal("Second bullet point", doc.Blocks[3].SourceText);

        Assert.Equal(DocumentBlockKind.UiLabel, doc.Blocks[4].Kind);
        Assert.Equal("Save", doc.Blocks[4].SourceText);
    }

    [Fact]
    public void SkiaLayoutAnalyzer_PreservesMultiColumnReadingOrder()
    {
        var png = CreateSolidPng(1000, 700, SKColors.White);
        var ocr = new OcrResult(
            [
                // Full-width top title
                new OcrLine("Two Column Technical Article", new PixelRect(40, 20, 880, 38), 0.98f),
                // Left column lines
                new OcrLine("Left column line one starts the introduction.", new PixelRect(40, 100, 380, 20), 0.95f),
                new OcrLine("Left column line two continues the same topic.", new PixelRect(40, 126, 380, 20), 0.95f),
                new OcrLine("Left column second paragraph starts here.", new PixelRect(40, 190, 380, 20), 0.95f),
                // Right column lines (notice interleaved Y coordinates with left column!)
                new OcrLine("Right column line one discusses architecture.", new PixelRect(520, 100, 400, 20), 0.95f),
                new OcrLine("Right column line two finishes that section.", new PixelRect(520, 126, 400, 20), 0.95f),
                new OcrLine("Right column second paragraph closes out.", new PixelRect(520, 190, 400, 20), 0.95f),
                // Full-width bottom footer
                new OcrLine("Copyright 2026 Full Width Footer Banner Text Here", new PixelRect(40, 560, 880, 20), 0.95f)
            ],
            OcrEngineKind.RapidOcrOnnx,
            TimeSpan.FromMilliseconds(20));

        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 1000, 700, ocr);

        var ordered = doc.Blocks.OrderBy(b => b.ReadingOrder).ToList();
        Assert.True(ordered.Count >= 4);
        Assert.Contains("Two Column", ordered[0].SourceText);

        var leftIndices = ordered.Where(b => b.SourceText.Contains("Left column")).Select(b => b.ReadingOrder).ToList();
        var rightIndices = ordered.Where(b => b.SourceText.Contains("Right column")).Select(b => b.ReadingOrder).ToList();
        var footerIndex = ordered.Single(b => b.SourceText.Contains("Footer")).ReadingOrder;

        Assert.NotEmpty(leftIndices);
        Assert.NotEmpty(rightIndices);
        Assert.True(leftIndices.Max() < rightIndices.Min(), "All left-column blocks must precede right-column blocks.");
        Assert.True(rightIndices.Max() < footerIndex, "Footer must come after both columns.");
    }

    [Fact]
    public void SkiaLayoutAnalyzer_DetectsNonTextImageRegionsAndRecommendsReaderForDenseArticles()
    {
        using var bmp = new SKBitmap(900, 800);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);

            // Draw a rich non-text illustration/chart box in the middle
            var chartRect = new SKRect(80, 260, 420, 480);
            using var bgPaint = new SKPaint { Color = new SKColor(28, 64, 128), Style = SKPaintStyle.Fill };
            canvas.DrawRect(chartRect, bgPaint);

            using var bar1 = new SKPaint { Color = new SKColor(245, 158, 11), Style = SKPaintStyle.Fill };
            using var bar2 = new SKPaint { Color = new SKColor(16, 185, 129), Style = SKPaintStyle.Fill };
            using var bar3 = new SKPaint { Color = new SKColor(239, 68, 68), Style = SKPaintStyle.Fill };
            canvas.DrawRect(new SKRect(110, 320, 170, 460), bar1);
            canvas.DrawRect(new SKRect(200, 290, 260, 460), bar2);
            canvas.DrawRect(new SKRect(290, 350, 360, 460), bar3);
        }

        var png = ImageMetricsHelper.EncodePng(bmp);

        // Dense article OCR lines above and below the chart
        var ocr = new OcrResult(
            [
                new OcrLine("Quarterly Performance Report", new PixelRect(60, 30, 480, 34), 0.97f),
                new OcrLine("Paragraph one contains detailed analysis of the global desktop translation workflow across Windows devices.", new PixelRect(60, 90, 760, 20), 0.95f),
                new OcrLine("It measures OCR throughput, layout grouping stability, and streaming audio latency under realistic workloads.", new PixelRect(60, 116, 760, 20), 0.95f),
                new OcrLine("Paragraph two explains why long-form technical articles benefit from a dedicated bilingual reading mode.", new PixelRect(60, 520, 760, 20), 0.95f),
                new OcrLine("Users can compare source sentences and translated paragraphs side by side while preserving figures inline.", new PixelRect(60, 546, 760, 20), 0.95f),
                new OcrLine("Paragraph three verifies that caching eliminates duplicate API calls when scrolling back to previous sections.", new PixelRect(60, 600, 760, 20), 0.95f),
                new OcrLine("Paragraph four confirms that playback controls highlight each active block during continuous reading.", new PixelRect(60, 660, 760, 20), 0.95f)
            ],
            OcrEngineKind.RapidOcrOnnx,
            TimeSpan.FromMilliseconds(25));

        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 900, 800, ocr);

        Assert.True(doc.RecommendBilingualReader);

        var imgBlocks = doc.Blocks.Where(b => b.Kind == DocumentBlockKind.ImageRegion).ToList();
        Assert.NotEmpty(imgBlocks);
        Assert.All(imgBlocks, ib =>
        {
            Assert.False(ib.IsTranslatable);
            Assert.NotNull(ib.CroppedImagePng);
            Assert.NotEmpty(ib.CroppedImagePng!);
            using var cropped = SKBitmap.Decode(ib.CroppedImagePng);
            Assert.NotNull(cropped);
            Assert.True(cropped!.Width >= 80 && cropped.Height >= 60);
        });
    }

    [Fact]
    public void SkiaLayoutAnalyzer_HandlesEmptyOcrGracefully()
    {
        var png = CreateSolidPng(320, 240, SKColors.White);
        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 320, 240, new OcrResult([], OcrEngineKind.RapidOcrOnnx, TimeSpan.Zero));

        Assert.Equal(320, doc.ImageWidth);
        Assert.Equal(240, doc.ImageHeight);
        Assert.Empty(doc.Blocks);
        Assert.False(doc.IsDarkTheme);
        Assert.False(doc.RecommendBilingualReader);
    }

    private static byte[] CreateSolidPng(int width, int height, SKColor bg)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(bg);
        return ImageMetricsHelper.EncodePng(bmp);
    }

    private static byte[] CreateSyntheticTextPng(int width, int height, SKColor bg, SKColor fg, string text, float fontSize)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(bg);

        using var typeface = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, fontSize);
        using var paint = new SKPaint
        {
            Color = fg,
            IsAntialias = true
        };

        canvas.DrawText(text, 40, height / 2f + fontSize / 3f, SKTextAlign.Left, font, paint);
        return ImageMetricsHelper.EncodePng(bmp);
    }

    [Fact]
    public void SkiaLayoutAnalyzer_SingleRowIconBarDoesNotSplitParagraphs_AndBlankLineSeparatesParagraphs()
    {
        var png = CreateSolidPng(500, 720, SKColors.Black);
        var ocr = new OcrResult(
            [
                // Heading
                new OcrLine("Ways to make money with AI in 2027", new PixelRect(28, 40, 420, 36), 0.98f),
                // Single-row social metric bar (5 small items on one row — must NOT trigger false 2-column split)
                new OcrLine("26", new PixelRect(30, 100, 30, 20), 0.95f),
                new OcrLine("130", new PixelRect(130, 100, 40, 20), 0.95f),
                new OcrLine("839", new PixelRect(230, 100, 40, 20), 0.95f),
                new OcrLine("50k", new PixelRect(330, 100, 40, 20), 0.95f),
                new OcrLine("share", new PixelRect(430, 100, 40, 20), 0.95f),
                // Paragraph 1 (3 tightly spaced lines, 3px gap)
                new OcrLine("Three years ago, an agency needed a designer, an editor and a", new PixelRect(30, 160, 420, 20), 0.97f),
                new OcrLine("community manager to ship a website and a month of posts.", new PixelRect(30, 183, 415, 20), 0.97f),
                new OcrLine("That gap is what this whole article is about.", new PixelRect(30, 206, 310, 20), 0.97f),
                // Paragraph 2 (separated by 22px blank line)
                new OcrLine("Making content, code and design now costs almost nothing.", new PixelRect(30, 248, 425, 20), 0.97f),
                new OcrLine("You sit in the middle, with AI as your team, and keep the difference.", new PixelRect(30, 271, 430, 20), 0.97f),
                // Subheading (separated by 24px gap)
                new OcrLine("The summary", new PixelRect(30, 315, 145, 26), 0.97f),
                // Paragraph 3 (separated by 20px gap)
                new OcrLine("Read this first, then jump to the one that fits you.", new PixelRect(30, 361, 390, 20), 0.97f)
            ],
            OcrEngineKind.RapidOcrOnnx,
            TimeSpan.FromMilliseconds(10));

        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 500, 720, ocr);

        var paragraphs = doc.Blocks.Where(b => b.Kind == DocumentBlockKind.Paragraph).ToList();
        var headings = doc.Blocks.Where(b => b.Kind == DocumentBlockKind.Heading).ToList();

        Assert.True(doc.RecommendBilingualReader);
        Assert.Equal(2, headings.Count);
        Assert.Contains(headings, h => h.SourceText.Contains("Ways to make money"));
        Assert.Contains(headings, h => h.SourceText == "The summary");

        Assert.Equal(3, paragraphs.Count);
        Assert.Contains("Three years ago", paragraphs[0].SourceText);
        Assert.Contains("whole article is about.", paragraphs[0].SourceText);
        Assert.DoesNotContain("Making content", paragraphs[0].SourceText);

        Assert.Contains("Making content", paragraphs[1].SourceText);
        Assert.Contains("keep the difference.", paragraphs[1].SourceText);
        Assert.Contains("Read this first", paragraphs[2].SourceText);
    }

    [Fact]
    public void FallbackOcrEngine_MergeLatinRapidWithWinRtCjk_ReplacesChineseHallucinationsKeepsEnglish()
    {
        var rapidLines = new List<OcrLine>
        {
            new("a 17:21 B [2 tushid: A", new PixelRect(69, 163, 171, 25), 0.97f),
            new("Ways to make money with AI in 2027", new PixelRect(32, 287, 411, 34), 0.99f)
        };
        var winRtLines = new List<OcrLine>
        {
            new("服务号：机器之心", new PixelRect(68, 162, 168, 24), 0.90f),
            new("Ways tO make money with AI in 2027", new PixelRect(32, 287, 411, 34), 0.90f)
        };

        var merged = FallbackOcrEngine.MergeLatinRapidWithWinRtCjk(rapidLines, winRtLines);

        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, l => l.Text == "服务号：机器之心");
        Assert.Contains(merged, l => l.Text == "Ways to make money with AI in 2027");
        Assert.DoesNotContain(merged, l => l.Text.Contains("tushid"));
    }

    [Fact]
    public void SkiaLayoutAnalyzer_KeepsGenerousLineSpacingAndChineseIndentedParagraphIntact()
    {
        var png = CreateSolidPng(560, 480, SKColors.White);
        var ocr = new OcrResult(
            [
                // Paragraph 1 with Chinese 2-em first-line indent and generous 1.6x line spacing (12px gap on 20px lines)
                new OcrLine("近年来人工智能技术发展迅速，已经深度融入日常办公。", new PixelRect(72, 40, 428, 20), 0.96f),
                new OcrLine("无论是在文档翻译、代码编写还是语音朗读领域，工具都在持续进化。", new PixelRect(32, 72, 468, 20), 0.96f),
                new OcrLine("这使得个人创作者也能拥有极高的生产效率。", new PixelRect(32, 104, 340, 20), 0.96f),
                // Paragraph 2 separated by a real paragraph break (30px gap)
                new OcrLine("下一阶段的关键在于把多种能力无缝整合到桌面工作流中。", new PixelRect(72, 154, 428, 20), 0.96f),
                new OcrLine("用户无需频繁切换窗口即可完成阅读与理解。", new PixelRect(32, 186, 360, 20), 0.96f)
            ],
            OcrEngineKind.RapidOcrOnnx,
            TimeSpan.FromMilliseconds(8));

        var analyzer = new SkiaLayoutAnalyzer();
        var doc = analyzer.Analyze(png, 560, 480, ocr);

        var paragraphs = doc.Blocks.Where(b => b.Kind == DocumentBlockKind.Paragraph).ToList();
        Assert.Equal(2, paragraphs.Count);
        Assert.Contains("近年来人工智能技术发展迅速", paragraphs[0].SourceText);
        Assert.Contains("拥有极高的生产效率。", paragraphs[0].SourceText);
        Assert.DoesNotContain("下一阶段的关键", paragraphs[0].SourceText);

        Assert.Contains("下一阶段的关键", paragraphs[1].SourceText);
        Assert.Contains("完成阅读与理解。", paragraphs[1].SourceText);
    }

    private sealed class FakeOcrEngine : IOcrEngine
    {
        private readonly string _text;
        private readonly bool _throwOnRecognize;

        public FakeOcrEngine(OcrEngineKind kind, bool available, string text = "ok", bool throwOnRecognize = false)
        {
            Kind = kind;
            IsAvailable = available;
            StatusDetail = available ? "ready" : "missing";
            _text = text;
            _throwOnRecognize = throwOnRecognize;
        }

        public OcrEngineKind Kind { get; }
        public bool IsAvailable { get; }
        public string StatusDetail { get; }

        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
        {
            if (_throwOnRecognize)
            {
                throw new InvalidOperationException("Simulated OCR runtime failure");
            }

            return Task.FromResult(new OcrResult(
                [new OcrLine(_text, new PixelRect(10, 10, 100, 20), 0.95f)],
                Kind,
                TimeSpan.FromMilliseconds(5)));
        }
    }
}
