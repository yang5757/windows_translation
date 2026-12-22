using System.Windows.Threading;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.App.Services;

public sealed record TargetWindowGeometryEventArgs(
    nint WindowHandle,
    PixelRect Bounds,
    DpiScale Dpi,
    bool IsMinimized,
    bool IsClosed);

public sealed class WindowAutoFollowService : IDisposable
{
    private readonly IWindowCaptureService _captureService;
    private readonly DispatcherTimer _geometryTimer;
    private readonly DispatcherTimer _contentPollTimer;

    private nint _trackedHandle;
    private PixelRect _lastBounds;
    private bool _lastMinimized;
    private ulong _lastVisualHash;
    private bool _autoRetranslateEnabled;
    private int _debounceMs = 600;
    private DateTimeOffset _lastChangeDetectedAt = DateTimeOffset.MinValue;
    private bool _pendingRetranslate;
    private bool _isBusy;
    private bool _isProbing;
    private bool _disposed;

    public event EventHandler<TargetWindowGeometryEventArgs>? TargetGeometryChanged;
    public event EventHandler<nint>? ContentChangedDebounced;

    public nint TrackedHandle => _trackedHandle;

    public WindowAutoFollowService(IWindowCaptureService captureService)
    {
        _captureService = captureService;

        _geometryTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _geometryTimer.Tick += OnGeometryTick;

        _contentPollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _contentPollTimer.Tick += OnContentPollTick;
    }

    public void Configure(bool autoRetranslateEnabled, int debounceMs)
    {
        _autoRetranslateEnabled = autoRetranslateEnabled;
        _debounceMs = Math.Clamp(debounceMs, 250, 5000);

        if (_trackedHandle != 0 && _autoRetranslateEnabled)
        {
            _contentPollTimer.Start();
        }
        else
        {
            _contentPollTimer.Stop();
            _pendingRetranslate = false;
        }
    }

    public void StartTracking(nint windowHandle, PixelRect initialBounds, ulong initialVisualHash)
    {
        _trackedHandle = windowHandle;
        _lastBounds = initialBounds;
        _lastMinimized = false;
        _lastVisualHash = initialVisualHash;
        _pendingRetranslate = false;

        if (_trackedHandle == 0)
        {
            StopTracking();
            return;
        }

        _geometryTimer.Start();
        if (_autoRetranslateEnabled)
        {
            _contentPollTimer.Start();
        }
    }

    public void UpdateVisualHash(ulong visualHash)
    {
        _lastVisualHash = visualHash;
        _pendingRetranslate = false;
    }

    public void SetBusy(bool busy)
    {
        _isBusy = busy;
    }

    public void StopTracking()
    {
        _trackedHandle = 0;
        _pendingRetranslate = false;
        _geometryTimer.Stop();
        _contentPollTimer.Stop();
    }

    private void OnGeometryTick(object? sender, EventArgs e)
    {
        if (_trackedHandle == 0)
        {
            return;
        }

        if (!Win32Interop.IsWindow(_trackedHandle))
        {
            var closedHandle = _trackedHandle;
            StopTracking();
            TargetGeometryChanged?.Invoke(
                this,
                new TargetWindowGeometryEventArgs(closedHandle, default, DpiScale.Identity, false, true));
            return;
        }

        var isMinimized = Win32Interop.IsIconic(_trackedHandle) || !Win32Interop.IsWindowVisible(_trackedHandle);
        if (isMinimized)
        {
            if (!_lastMinimized)
            {
                _lastMinimized = true;
                TargetGeometryChanged?.Invoke(
                    this,
                    new TargetWindowGeometryEventArgs(_trackedHandle, _lastBounds, DpiScale.Identity, true, false));
            }

            return;
        }

        if (Win32Interop.GetWindowRect(_trackedHandle, out var nativeRect))
        {
            var currentBounds = nativeRect.ToPixelRect();
            var dpi = Win32Interop.GetWindowDpiScale(_trackedHandle);
            if (_lastMinimized || currentBounds != _lastBounds)
            {
                _lastMinimized = false;
                _lastBounds = currentBounds;
                TargetGeometryChanged?.Invoke(
                    this,
                    new TargetWindowGeometryEventArgs(_trackedHandle, currentBounds, dpi, false, false));

                if (_autoRetranslateEnabled)
                {
                    _pendingRetranslate = true;
                    _lastChangeDetectedAt = DateTimeOffset.UtcNow;
                }
            }
        }
    }

    private async void OnContentPollTick(object? sender, EventArgs e)
    {
        if (_disposed || !_autoRetranslateEnabled || _trackedHandle == 0 || _isBusy || _isProbing || _lastMinimized)
        {
            return;
        }

        if (_pendingRetranslate)
        {
            var elapsed = (DateTimeOffset.UtcNow - _lastChangeDetectedAt).TotalMilliseconds;
            if (elapsed >= _debounceMs)
            {
                _pendingRetranslate = false;
                ContentChangedDebounced?.Invoke(this, _trackedHandle);
            }

            return;
        }

        _isProbing = true;
        var handle = _trackedHandle;
        try
        {
            var probe = await _captureService.CaptureAsync(
                new CaptureRequest(CaptureMode.WholeWindow, handle));
            if (_disposed || !_autoRetranslateEnabled || handle != _trackedHandle || _isBusy) return;

            if (probe.Success && probe.VisualHash != 0 && probe.VisualHash != _lastVisualHash)
            {
                _pendingRetranslate = true;
                _lastChangeDetectedAt = DateTimeOffset.UtcNow;
            }
        }
        catch
        {
            // Ignore transient capture probe errors during background polling.
        }
        finally
        {
            _isProbing = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopTracking();
    }
}
