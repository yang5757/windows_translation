namespace WindowsTranslation.Core.Models;

public enum CaptureMode
{
    WholeWindow,
    Region
}

public enum CaptureFailureReason
{
    None,
    WindowNotFound,
    WindowMinimized,
    DrmOrProtectedBlackFrame,
    AccessDeniedElevated,
    InvalidRegion,
    UnexpectedError
}

public sealed record WindowInfo(
    nint Handle,
    string Title,
    string ProcessName,
    int ProcessId,
    PixelRect Bounds,
    DpiScale Dpi,
    bool IsElevated,
    bool IsMinimized);

public sealed record CaptureRequest(
    CaptureMode Mode,
    nint? TargetWindowHandle = null,
    PixelRect? ScreenRegion = null);

public sealed record CaptureResult(
    bool Success,
    byte[] PngBytes,
    int PixelWidth,
    int PixelHeight,
    PixelRect ScreenBounds,
    DpiScale Dpi,
    nint TargetWindowHandle,
    string TargetWindowTitle,
    ulong VisualHash,
    CaptureFailureReason FailureReason = CaptureFailureReason.None,
    string? ErrorMessage = null)
{
    public static CaptureResult Fail(CaptureFailureReason reason, string message, nint hwnd = 0, string title = "") =>
        new(false, [], 0, 0, default, DpiScale.Identity, hwnd, title, 0, reason, message);
}
