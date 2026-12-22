using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using SkiaSharp;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Capture.Capture;

public sealed class Win32WindowCaptureService : IWindowCaptureService
{
    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow"
    };

    private static readonly Lazy<bool> CurrentProcessElevated = new(CheckCurrentProcessElevated);

    public IReadOnlyList<WindowInfo> EnumerateVisibleWindows(nint excludeHandle = 0)
    {
        var results = new List<WindowInfo>();
        var shellHwnd = Win32CaptureInterop.GetShellWindow();

        Win32CaptureInterop.EnumWindows((hwnd, _) =>
        {
            if (hwnd == 0 || hwnd == excludeHandle || hwnd == shellHwnd)
            {
                return true;
            }

            if (!Win32CaptureInterop.IsWindowVisible(hwnd) || Win32CaptureInterop.IsWindowCloaked(hwnd))
            {
                return true;
            }

            var exStyle = Win32CaptureInterop.GetWindowLongPtr(hwnd, Win32CaptureInterop.GwlExStyle).ToInt64();
            if ((exStyle & Win32CaptureInterop.WsExToolWindow) != 0)
            {
                return true;
            }

            var title = Win32CaptureInterop.GetWindowTitle(hwnd).Trim();
            if (string.IsNullOrEmpty(title))
            {
                return true;
            }

            var className = Win32CaptureInterop.GetWindowClassName(hwnd);
            if (IgnoredWindowClasses.Contains(className))
            {
                return true;
            }

            var info = BuildWindowInfo(hwnd, title);
            if (info is not null && !info.IsMinimized && info.Bounds.Width > 1 && info.Bounds.Height > 1)
            {
                results.Add(info);
            }

            return true;
        }, 0);

        return results;
    }

    public WindowInfo? GetForegroundWindowInfo(nint excludeHandle = 0)
    {
        var fg = Win32CaptureInterop.GetForegroundWindow();
        if (fg == 0 || fg == excludeHandle)
        {
            return null;
        }

        return GetWindowInfo(fg);
    }

    public WindowInfo? GetWindowInfo(nint handle)
    {
        if (handle == 0 || !Win32CaptureInterop.IsWindow(handle))
        {
            return null;
        }

        var title = Win32CaptureInterop.GetWindowTitle(handle).Trim();
        return BuildWindowInfo(handle, title);
    }

    public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return request.Mode switch
            {
                CaptureMode.Region => CaptureRegion(request),
                CaptureMode.WholeWindow => CaptureWholeWindow(request),
                _ => CaptureResult.Fail(CaptureFailureReason.UnexpectedError, $"不支持的捕获模式: {request.Mode}")
            };
        }, ct);
    }

    private static WindowInfo? BuildWindowInfo(nint hwnd, string title)
    {
        if (!Win32CaptureInterop.GetWindowRect(hwnd, out var nativeRect))
        {
            return null;
        }

        _ = Win32CaptureInterop.GetWindowThreadProcessId(hwnd, out var pid);
        var processName = TryGetProcessName((int)pid);
        var isElevated = Win32CaptureInterop.IsProcessElevated(pid, out _);
        var isMinimized = Win32CaptureInterop.IsIconic(hwnd);
        var dpi = Win32CaptureInterop.GetDpiForWindowSafe(hwnd);

        return new WindowInfo(
            Handle: hwnd,
            Title: title,
            ProcessName: processName,
            ProcessId: (int)pid,
            Bounds: nativeRect.ToPixelRect(),
            Dpi: dpi,
            IsElevated: isElevated,
            IsMinimized: isMinimized);
    }

    private CaptureResult CaptureRegion(CaptureRequest request)
    {
        if (request.ScreenRegion is not { } region || region.IsEmpty || region.Width < 2 || region.Height < 2)
        {
            return CaptureResult.Fail(CaptureFailureReason.InvalidRegion, "选定区域无效或尺寸过小（至少 2×2 像素）。");
        }

        try
        {
            using var bitmap = CaptureScreenRectBitmap(region);
            if (bitmap is null)
            {
                return CaptureResult.Fail(CaptureFailureReason.UnexpectedError, "无法捕获选定的屏幕区域。");
            }

            if (region.Width >= 80 && region.Height >= 80 && ImageMetricsHelper.IsLikelyProtectedBlackFrame(bitmap))
            {
                return CaptureResult.Fail(
                    CaptureFailureReason.DrmOrProtectedBlackFrame,
                    "选定区域返回纯黑画面，目标内容可能受 DRM 或系统安全保护限制。");
            }

            var pngBytes = ImageMetricsHelper.EncodePng(bitmap);
            var visualHash = ImageMetricsHelper.ComputeVisualHash(bitmap);
            var dpi = Win32CaptureInterop.GetDpiForRectSafe(region);
            var targetHwnd = request.TargetWindowHandle ?? 0;
            var title = targetHwnd != 0 ? Win32CaptureInterop.GetWindowTitle(targetHwnd).Trim() : string.Empty;

            return new CaptureResult(
                Success: true,
                PngBytes: pngBytes,
                PixelWidth: bitmap.Width,
                PixelHeight: bitmap.Height,
                ScreenBounds: region,
                Dpi: dpi,
                TargetWindowHandle: targetHwnd,
                TargetWindowTitle: title,
                VisualHash: visualHash);
        }
        catch (Exception ex)
        {
            return CaptureResult.Fail(CaptureFailureReason.UnexpectedError, $"区域捕获异常：{ex.Message}");
        }
    }

    private CaptureResult CaptureWholeWindow(CaptureRequest request)
    {
        var hwnd = request.TargetWindowHandle is { } explicitHwnd && explicitHwnd != 0
            ? explicitHwnd
            : Win32CaptureInterop.GetForegroundWindow();

        if (hwnd == 0 || !Win32CaptureInterop.IsWindow(hwnd))
        {
            return CaptureResult.Fail(CaptureFailureReason.WindowNotFound, "未找到可捕获的目标窗口。", hwnd);
        }

        var info = GetWindowInfo(hwnd);
        if (info is null)
        {
            return CaptureResult.Fail(CaptureFailureReason.WindowNotFound, "无法读取目标窗口属性。", hwnd);
        }

        if (info.IsMinimized || info.Bounds.IsEmpty || info.Bounds.Width < 2 || info.Bounds.Height < 2)
        {
            return CaptureResult.Fail(
                CaptureFailureReason.WindowMinimized,
                "目标窗口已最小化或尺寸无效，请先还原窗口后再翻译。",
                hwnd,
                info.Title);
        }

        try
        {
            SKBitmap? captured = TryPrintWindowBitmap(hwnd, info.Bounds.Width, info.Bounds.Height);
            var printWindowBlack = captured is not null && ImageMetricsHelper.IsLikelyProtectedBlackFrame(captured);

            if (captured is null || printWindowBlack)
            {
                var screenFallback = CaptureScreenRectBitmap(info.Bounds);
                if (screenFallback is not null && !ImageMetricsHelper.IsLikelyProtectedBlackFrame(screenFallback))
                {
                    captured?.Dispose();
                    captured = screenFallback;
                    printWindowBlack = false;
                }
                else
                {
                    screenFallback?.Dispose();
                }
            }

            if (captured is null)
            {
                if (info.IsElevated && !CurrentProcessElevated.Value)
                {
                    return CaptureResult.Fail(
                        CaptureFailureReason.AccessDeniedElevated,
                        $"目标窗口“{info.Title}”以管理员权限运行，当前进程无权捕获，请以管理员身份运行本程序。",
                        hwnd,
                        info.Title);
                }

                return CaptureResult.Fail(
                    CaptureFailureReason.UnexpectedError,
                    $"无法捕获目标窗口“{info.Title}”的画面。",
                    hwnd,
                    info.Title);
            }

            using (captured)
            {
                if (printWindowBlack || ImageMetricsHelper.IsLikelyProtectedBlackFrame(captured))
                {
                    if (info.IsElevated && !CurrentProcessElevated.Value)
                    {
                        return CaptureResult.Fail(
                            CaptureFailureReason.AccessDeniedElevated,
                            $"目标窗口“{info.Title}”以管理员权限运行，当前进程无权捕获，请以管理员身份运行本程序。",
                            hwnd,
                            info.Title);
                    }

                    return CaptureResult.Fail(
                        CaptureFailureReason.DrmOrProtectedBlackFrame,
                        $"目标窗口“{info.Title}”返回纯黑画面，可能启用了 DRM 版权保护或硬件受保护内容。",
                        hwnd,
                        info.Title);
                }

                var pngBytes = ImageMetricsHelper.EncodePng(captured);
                var visualHash = ImageMetricsHelper.ComputeVisualHash(captured);

                return new CaptureResult(
                    Success: true,
                    PngBytes: pngBytes,
                    PixelWidth: captured.Width,
                    PixelHeight: captured.Height,
                    ScreenBounds: info.Bounds,
                    Dpi: info.Dpi,
                    TargetWindowHandle: hwnd,
                    TargetWindowTitle: info.Title,
                    VisualHash: visualHash);
            }
        }
        catch (Exception ex)
        {
            return CaptureResult.Fail(CaptureFailureReason.UnexpectedError, $"窗口捕获异常：{ex.Message}", hwnd, info.Title);
        }
    }

    private static SKBitmap? TryPrintWindowBitmap(nint hwnd, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var screenDc = Win32CaptureInterop.GetDC(0);
        if (screenDc == 0)
        {
            return null;
        }

        try
        {
            var memDc = Win32CaptureInterop.CreateCompatibleDC(screenDc);
            if (memDc == 0)
            {
                return null;
            }

            try
            {
                var hBitmap = Win32CaptureInterop.CreateCompatibleBitmap(screenDc, width, height);
                if (hBitmap == 0)
                {
                    return null;
                }

                try
                {
                    var oldObj = Win32CaptureInterop.SelectObject(memDc, hBitmap);
                    try
                    {
                        var ok = Win32CaptureInterop.PrintWindow(hwnd, memDc, Win32CaptureInterop.PwRenderFullContent);
                        if (!ok)
                        {
                            ok = Win32CaptureInterop.PrintWindow(hwnd, memDc, 0);
                        }

                        if (!ok)
                        {
                            return null;
                        }

                        return CopyHBitmapToSkBitmap(memDc, hBitmap, width, height);
                    }
                    finally
                    {
                        Win32CaptureInterop.SelectObject(memDc, oldObj);
                    }
                }
                finally
                {
                    Win32CaptureInterop.DeleteObject(hBitmap);
                }
            }
            finally
            {
                Win32CaptureInterop.DeleteDC(memDc);
            }
        }
        finally
        {
            Win32CaptureInterop.ReleaseDC(0, screenDc);
        }
    }

    private static SKBitmap? CaptureScreenRectBitmap(PixelRect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return null;
        }

        var screenDc = Win32CaptureInterop.GetDC(0);
        if (screenDc == 0)
        {
            return null;
        }

        try
        {
            var memDc = Win32CaptureInterop.CreateCompatibleDC(screenDc);
            if (memDc == 0)
            {
                return null;
            }

            try
            {
                var hBitmap = Win32CaptureInterop.CreateCompatibleBitmap(screenDc, rect.Width, rect.Height);
                if (hBitmap == 0)
                {
                    return null;
                }

                try
                {
                    var oldObj = Win32CaptureInterop.SelectObject(memDc, hBitmap);
                    try
                    {
                        var ok = Win32CaptureInterop.BitBlt(
                            memDc,
                            0,
                            0,
                            rect.Width,
                            rect.Height,
                            screenDc,
                            rect.X,
                            rect.Y,
                            Win32CaptureInterop.SrcCopy | Win32CaptureInterop.CaptureBlt);

                        if (!ok)
                        {
                            return null;
                        }

                        return CopyHBitmapToSkBitmap(memDc, hBitmap, rect.Width, rect.Height);
                    }
                    finally
                    {
                        Win32CaptureInterop.SelectObject(memDc, oldObj);
                    }
                }
                finally
                {
                    Win32CaptureInterop.DeleteObject(hBitmap);
                }
            }
            finally
            {
                Win32CaptureInterop.DeleteDC(memDc);
            }
        }
        finally
        {
            Win32CaptureInterop.ReleaseDC(0, screenDc);
        }
    }

    private static unsafe SKBitmap? CopyHBitmapToSkBitmap(nint hdc, nint hBitmap, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var bitmap = new SKBitmap(info);
        var pixels = bitmap.GetPixels();
        if (pixels == 0)
        {
            bitmap.Dispose();
            return null;
        }

        var bmi = new Win32CaptureInterop.BitmapInfo
        {
            bmiHeader = new Win32CaptureInterop.BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<Win32CaptureInterop.BitmapInfoHeader>(),
                biWidth = width,
                biHeight = -height, // Top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Win32CaptureInterop.BiRgb
            }
        };

        var copiedLines = Win32CaptureInterop.GetDIBits(
            hdc,
            hBitmap,
            0,
            (uint)height,
            pixels,
            ref bmi,
            Win32CaptureInterop.DibRgbColors);

        if (copiedLines == 0)
        {
            bitmap.Dispose();
            return null;
        }

        // Ensure alpha channel is 255 for GDI-captured BGRA32 buffers.
        var totalPixels = width * height;
        var ptr = (byte*)pixels;
        for (var i = 3; i < totalPixels * 4; i += 4)
        {
            ptr[i] = 255;
        }

        return bitmap;
    }

    private static string TryGetProcessName(int processId)
    {
        if (processId <= 0)
        {
            return string.Empty;
        }

        try
        {
            using var proc = Process.GetProcessById(processId);
            return proc.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool CheckCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
