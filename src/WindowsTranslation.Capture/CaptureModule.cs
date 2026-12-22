using WindowsTranslation.Core.Interfaces;

namespace WindowsTranslation.Capture;

public sealed record CaptureServices(
    IWindowCaptureService CaptureService,
    IOcrEngineFactory OcrEngineFactory,
    ILayoutAnalyzer LayoutAnalyzer);

public static class CaptureModule
{
    public static CaptureServices CreateDefault() =>
        throw new NotImplementedException("Pending implementation by capture-ocr module.");
}
