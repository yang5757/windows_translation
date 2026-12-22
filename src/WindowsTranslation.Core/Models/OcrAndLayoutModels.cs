namespace WindowsTranslation.Core.Models;

public enum OcrEngineKind
{
    RapidOcrOnnx,
    WinRtOcr
}

public sealed record OcrLine(
    string Text,
    PixelRect Bounds,
    float Confidence);

public sealed record OcrResult(
    IReadOnlyList<OcrLine> Lines,
    OcrEngineKind EngineUsed,
    TimeSpan Elapsed,
    string? Warning = null);

public enum DocumentBlockKind
{
    Heading,
    Paragraph,
    ListItem,
    UiLabel,
    ImageRegion
}

public sealed record DocumentBlock(
    string Id,
    DocumentBlockKind Kind,
    PixelRect Bounds,
    string SourceText,
    byte[]? CroppedImagePng,
    ColorRgb BackgroundColor,
    ColorRgb ForegroundColor,
    double EstimatedFontSizePx,
    bool IsBold,
    int ReadingOrder)
{
    public bool IsTranslatable => Kind != DocumentBlockKind.ImageRegion && !string.IsNullOrWhiteSpace(SourceText);
}

public sealed record LayoutDocument(
    IReadOnlyList<DocumentBlock> Blocks,
    int ImageWidth,
    int ImageHeight,
    ColorRgb PageBackgroundColor,
    ColorRgb PageForegroundColor,
    bool IsDarkTheme,
    bool RecommendBilingualReader);
