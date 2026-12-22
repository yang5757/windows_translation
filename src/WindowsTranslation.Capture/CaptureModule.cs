using WindowsTranslation.Capture.Capture;
using WindowsTranslation.Capture.Layout;
using WindowsTranslation.Capture.Ocr;
using WindowsTranslation.Core.Interfaces;

namespace WindowsTranslation.Capture;

public sealed record CaptureServices(
    IWindowCaptureService CaptureService,
    IOcrEngineFactory OcrEngineFactory,
    ILayoutAnalyzer LayoutAnalyzer);

public static class CaptureModule
{
    public static CaptureServices CreateDefault() => new(
        CaptureService: new Win32WindowCaptureService(),
        OcrEngineFactory: new DefaultOcrEngineFactory(),
        LayoutAnalyzer: new SkiaLayoutAnalyzer());
}
