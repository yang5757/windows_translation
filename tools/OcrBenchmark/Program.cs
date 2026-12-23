using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SkiaSharp;
using WindowsTranslation.Capture.Capture;
using WindowsTranslation.Capture.Ocr;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var verify = args.Contains("--verify");
var bundled = args.Contains("--latin");
var count = args.Where(arg => arg is not ("--verify" or "--latin")).SingleOrDefault();
var repetitions = count is null ? 9 : int.Parse(count);
if (repetitions < 1) throw new ArgumentOutOfRangeException(nameof(repetitions));
var modelDir = bundled ? Path.Combine(AppContext.BaseDirectory, "models", "v5") : null;
var models = RapidOcrModelLocator.Locate(modelDir);
if (!models.IsComplete) throw new InvalidOperationException(models.Detail);
using var engine = new RapidOcrOnnxEngine(modelDir);
if (bundled && !engine.IsLatinOnlyModel) throw new InvalidOperationException("Expected bundled Latin model");
using var process = Process.GetCurrentProcess();
Console.WriteLine($".NET {Environment.Version}, {Environment.ProcessorCount} CPUs, RapidOcrNet {typeof(RapidOcrNet.RapidOcr).Assembly.GetName().Version}, {Path.GetFileName(models.RecPath)}");
var lines = Enumerable.Range(1, 9).Select(i => $"Test line {i} offers a sample of the translation system.").ToArray();
await Measure("desktop", Draw(1280, 720, 24, 47, false, lines), repetitions);
await Measure("dark", Draw(879, 460, 20, 31, true, lines), 3);
await Measure("small", Draw(640, 180, 36, 40, false, ["Hello Windows Translation"]), 3);
if (!engine.IsLatinOnlyModel)
    await Measure("mixed", Draw(960, 300, 28, 48, false, ["中文和 English 混合排版", "翻译结果与原文对照", "Welcome to Windows"]), 3);

async Task Measure(string name, byte[] png, int n)
{
    const double mib = 1024 * 1024;
    var sw = Stopwatch.StartNew();
    var first = await engine.RecognizeAsync(png);
    var firstMs = sw.Elapsed.TotalMilliseconds;
    if (first.Lines.Count == 0) throw new InvalidOperationException($"{name}: no text");
    var ms = new double[n];
    var cpu = process.TotalProcessorTime;
    var allocated = GC.GetTotalAllocatedBytes(true);
    var gen2 = GC.CollectionCount(2);
    for (var i = 0; i < n; i++)
    {
        sw.Restart();
        var result = await engine.RecognizeAsync(png);
        ms[i] = sw.Elapsed.TotalMilliseconds;
        if (!result.Lines.SequenceEqual(first.Lines))
            throw new InvalidOperationException($"{name}: OCR output changed on iteration {i + 1}");
    }
    var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
    var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
    process.Refresh();
    Array.Sort(ms);
    Console.WriteLine($"{name} n={n} first={firstMs:F1}ms median={(ms[(n - 1) / 2] + ms[n / 2]) / 2:F1}ms " +
        $"range={ms[0]:F1}..{ms[^1]:F1}ms CPU={cpuMs / n:F1}ms/op allocated={bytes / mib / n:F2}MiB/op " +
        $"Gen2={GC.CollectionCount(2) - gen2} private={process.PrivateMemorySize64 / mib:F1}MiB");
    Console.WriteLine($"{name} output {JsonSerializer.Serialize(first.Lines.Select(l => new { l.Text, l.Bounds.X, l.Bounds.Y, l.Bounds.Width, l.Bounds.Height, l.Confidence }))}");
    if (verify && name == "desktop" && bytes / mib / n > 100)
        throw new InvalidOperationException("Desktop OCR exceeded 100 MiB of managed allocations per operation");
    if (verify && name == "desktop" && !engine.IsLatinOnlyModel && !first.Lines.Select(l => l.Text).SequenceEqual(lines))
        throw new InvalidOperationException("Unexpected desktop OCR text");
}

static byte[] Draw(int width, int height, int size, int step, bool dark, string[] rows)
{
    using var image = new SKBitmap(width, height);
    using var canvas = new SKCanvas(image);
    using var face = SKTypeface.FromFamilyName("Microsoft YaHei UI");
    using var font = new SKFont(face, size);
    using var paint = new SKPaint { Color = dark ? SKColors.White : SKColors.Black, IsAntialias = true };
    canvas.Clear(dark ? new SKColor(21, 24, 29) : SKColors.White);
    for (int i = 0; i < rows.Length; i++)
        canvas.DrawText(rows[i], 26, 55 + step * i, SKTextAlign.Left, font, paint);
    return ImageMetricsHelper.EncodePng(image);
}
