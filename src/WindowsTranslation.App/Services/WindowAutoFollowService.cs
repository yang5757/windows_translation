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
    private const int ActivePollMs = 250;
    private readonly IWindowCaptureService _captureService;
    private readonly DispatcherTimer _geometryTimer;
    private readonly DispatcherTimer _contentPollTimer;

    private nint _trackedHandle;
    private PixelRect _lastBounds;
    private bool _lastMinimized;
    private ulong _lastVisualHash;
    private bool _autoRetranslateEnabled;
    private int _debounceMs = 600;
    private DpiScale _lastDpi;
    private int _unchangedProbes;
    private bool _confirmChange;
    private CancellationTokenSource? _probe;
    private bool _isBusy;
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

        _contentPollTimer = new DispatcherTimer(DispatcherPriority.Background);
        _contentPollTimer.Tick += OnContentPollTick;
    }

    public void Configure(bool autoRetranslateEnabled, int debounceMs)
    {
        _autoRetranslateEnabled = autoRetranslateEnabled;
        _debounceMs = Math.Clamp(debounceMs, 250, 5000);

        ResetPolling();
    }

    public void StartTracking(nint windowHandle, PixelRect initialBounds, ulong initialVisualHash)
    {
        _trackedHandle = windowHandle;
        _lastBounds = initialBounds;
        _lastMinimized = false;
        _lastVisualHash = initialVisualHash;

        if (_trackedHandle == 0)
        {
            StopTracking();
            return;
        }

        _lastDpi = Win32Interop.GetWindowDpiScale(windowHandle);
        _geometryTimer.Start();
        ResetPolling();
    }

    public void UpdateVisualHash(ulong visualHash)
    {
        _lastVisualHash = visualHash;
        ResetPolling();
    }

    public void SetBusy(bool busy)
    {
        _isBusy = busy;
        ResetPolling();
    }

    public void StopTracking()
    {
        _trackedHandle = 0;
        _geometryTimer.Stop();
        ResetPolling();
    }

    private void ResetPolling()
    {
        _probe?.Cancel();
        _unchangedProbes = 0;
        _confirmChange = false;
        ScheduleProbe(ActivePollMs);
    }

    private void ScheduleProbe(int delayMs)
    {
        _contentPollTimer.Stop();
        if (_disposed || !_autoRetranslateEnabled || _trackedHandle == 0 || _isBusy || _lastMinimized) return;
        _contentPollTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _contentPollTimer.Start();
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
                ResetPolling();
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
            if (_lastMinimized || currentBounds != _lastBounds || dpi != _lastDpi)
            {
                var dpiChanged = dpi != _lastDpi;
                _lastDpi = dpi;
                _lastMinimized = false;
                _lastBounds = currentBounds;
                if (dpiChanged) _lastVisualHash = 0;
                ResetPolling();
                TargetGeometryChanged?.Invoke(
                    this,
                    new TargetWindowGeometryEventArgs(_trackedHandle, currentBounds, dpi, false, false));
            }
        }
    }

    private async void OnContentPollTick(object? sender, EventArgs e)
    {
        // One shot: the next interval starts when this probe finishes.
        _contentPollTimer.Stop();
        using var probe = new CancellationTokenSource();
        _probe = probe;
        ulong? hash;
        try
        {
            hash = await _captureService.ProbeVisualHashAsync(_trackedHandle, probe.Token);
        }
        catch (OperationCanceledException) when (probe.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            // A transient PrintWindow failure must not remove the current translation.
            hash = null;
        }
        finally
        {
            if (ReferenceEquals(_probe, probe)) _probe = null;
        }

        if (probe.IsCancellationRequested) return;

        if (hash is null or 0 || hash == _lastVisualHash)
        {
            _confirmChange = false;
            _unchangedProbes = Math.Min(8, _unchangedProbes + 1);
            ScheduleProbe(_unchangedProbes switch { < 4 => ActivePollMs, < 8 => 500, _ => 800 });
            return;
        }

        _unchangedProbes = 0;
        // Recheck after debounce so transient changes can settle back to the translated frame.
        if (!_confirmChange)
        {
            _confirmChange = true;
            ScheduleProbe(_debounceMs);
            return;
        }

        _confirmChange = false;
        ScheduleProbe(ActivePollMs);
        ContentChangedDebounced?.Invoke(this, _trackedHandle);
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
