using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using WindowsTranslation.App.Interop;
using WindowsTranslation.App.Windows;
using WindowsTranslation.Capture;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using WindowsTranslation.Core.Services;
using WindowsTranslation.Providers;

namespace WindowsTranslation.App.Services;

public sealed class AppCoordinator : IDisposable
{
    private readonly CaptureServices _capture;
    private readonly ProviderServices _providers;
    private readonly TranslationPipeline _pipeline;
    private readonly GlobalHotkeyService _hotkeys;
    private readonly TrayIconService _tray;
    private readonly WindowAutoFollowService _autoFollow;
    private readonly FloatingBarWindow _floatingBar;
    private readonly OverlayWindow _overlay;
    private readonly DispatcherTimer _foregroundTracker;
    private readonly int _currentProcessId = Environment.ProcessId;

    private AppSettings _settings;
    private OverlayRenderMode _currentMode;
    private TtsTargetContent _currentTtsContentMode;
    private bool _overlayVisible;
    private bool _hiddenByTargetMinimize;
    private bool _clickThrough;
    private TranslatedDocument? _currentDocument;
    private nint _lastExternalHwnd;
    private CancellationTokenSource? _translationCts;
    private SettingsWindow? _openSettingsWindow;
    private bool _disposed;

    public AppCoordinator()
        : this(CaptureModule.CreateDefault(), ProvidersModule.CreateDefault())
    {
    }

    public AppCoordinator(CaptureServices capture, ProviderServices providers)
    {
        _capture = capture;
        _providers = providers;

        _settings = _providers.SettingsStore.Load();
        _settings.Normalize();

        _currentMode = _settings.Overlay.DefaultMode;
        _currentTtsContentMode = _settings.DoubaoTts.DefaultContentMode;

        _pipeline = new TranslationPipeline(
            _capture.CaptureService,
            _capture.OcrEngineFactory,
            _capture.LayoutAnalyzer,
            _providers.TranslationProvider,
            _providers.TranslationCache);

        _hotkeys = new GlobalHotkeyService();
        _tray = new TrayIconService();
        _autoFollow = new WindowAutoFollowService(_capture.CaptureService);
        _floatingBar = new FloatingBarWindow();
        _overlay = new OverlayWindow();

        _foregroundTracker = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _foregroundTracker.Tick += OnTrackExternalForegroundWindow;

        WireEvents();
    }

    public void Start()
    {
        _autoFollow.Configure(_settings.Overlay.AutoFollowEnabled, _settings.Overlay.AutoFollowDebounceMs);

        var hotkeyWarnings = _hotkeys.ApplySettings(_settings.Hotkeys);
        _floatingBar.SyncState(
            _currentMode,
            _overlayVisible,
            _settings.Overlay.AutoFollowEnabled,
            _clickThrough,
            _currentTtsContentMode,
            _settings.DeepSeek.TargetLanguage);
        _floatingBar.UpdateTtsSnapshot(_providers.TtsPlaybackController.Current);
        _floatingBar.Show();

        if (hotkeyWarnings.Count > 0)
        {
            _floatingBar.ShowTransientMessage($"快捷键提示：{string.Join("；", hotkeyWarnings)}", isError: true);
        }
        else if (string.IsNullOrWhiteSpace(_settings.DeepSeek.ApiKey))
        {
            _floatingBar.ShowTransientMessage("欢迎使用！请先点击“设置”配置 DeepSeek API Key");
        }

        _foregroundTracker.Start();
    }

    private void WireEvents()
    {
        _floatingBar.WindowEnumerator = EnumerateExternalWindows;
        _floatingBar.TranslateWindowRequested += async (_, _) => await TranslateForegroundWindowAsync();
        _floatingBar.TranslateSpecificWindowRequested += async (_, hwnd) => await TranslateSpecificWindowAsync(hwnd);
        _floatingBar.TranslateRegionRequested += async (_, _) => await TranslateRegionAsync();
        _floatingBar.ModeSelected += (_, mode) => SwitchMode(mode);
        _floatingBar.OverlayVisibilityChanged += (_, visible) => SetOverlayVisibility(visible);
        _floatingBar.AutoFollowChanged += (_, enabled) => SetAutoFollow(enabled);
        _floatingBar.ClickThroughChanged += (_, enabled) => SetClickThrough(enabled);
        _floatingBar.TtsPlayPauseRequested += async (_, _) => await HandleTtsPlayPauseAsync();
        _floatingBar.TtsStopRequested += (_, _) => _providers.TtsPlaybackController.Stop();
        _floatingBar.TtsNextRequested += async (_, _) => await SafeRunTtsAsync(() => _providers.TtsPlaybackController.NextAsync());
        _floatingBar.TtsPreviousRequested += async (_, _) => await SafeRunTtsAsync(() => _providers.TtsPlaybackController.PreviousAsync());
        _floatingBar.TargetLanguageChanged += (_, lang) => SetTargetLanguage(lang);
        _floatingBar.TtsContentModeChanged += (_, mode) => SetTtsContentMode(mode);
        _floatingBar.OpenSettingsRequested += (_, _) => OpenSettings();
        _floatingBar.CancelTranslationRequested += (_, _) => StopAndPauseTranslation();

        _overlay.SpeakSingleBlockRequested += async (_, block) => await SpeakSingleBlockAsync(block);
        _overlay.PlayFromBlockIndexRequested += async (_, index) => await PlayDocumentFromIndexAsync(index);
        _overlay.ModeSwitchRequested += (_, mode) => SwitchMode(mode);
        _overlay.HideRequested += (_, _) => SetOverlayVisibility(false);
        _overlay.ToastMessageRequested += (_, msg) => _floatingBar.ShowTransientMessage(msg);

        _hotkeys.HotkeyPressed += OnHotkeyPressed;

        _tray.TranslateWindowRequested += async (_, _) => await TranslateForegroundWindowAsync();
        _tray.TranslateRegionRequested += async (_, _) => await TranslateRegionAsync();
        _tray.ToggleModeRequested += (_, _) => ToggleMode();
        _tray.ToggleVisibilityRequested += (_, _) => SetOverlayVisibility(!_overlayVisible);
        _tray.ShowFloatingBarRequested += (_, _) => ShowFloatingBar();
        _tray.StopTranslationRequested += (_, _) => StopAndPauseTranslation();
        _tray.StopTtsRequested += (_, _) => _providers.TtsPlaybackController.Stop();
        _tray.OpenSettingsRequested += (_, _) => OpenSettings();
        _tray.ExitRequested += (_, _) => System.Windows.Application.Current.Shutdown();

        _autoFollow.TargetGeometryChanged += OnTargetGeometryChanged;
        _autoFollow.ContentChangedDebounced += async (_, hwnd) => await TranslateSpecificWindowAsync(hwnd, isAutoFollow: true);

        _providers.TtsPlaybackController.StateChanged += OnTtsStateChanged;
    }

    private void OnTrackExternalForegroundWindow(object? sender, EventArgs e)
    {
        var fg = Win32Interop.GetForegroundWindow();
        if (fg == 0 || IsOwnWindow(fg))
        {
            return;
        }

        var info = _capture.CaptureService.GetWindowInfo(fg);
        if (info is not null && info.ProcessId != _currentProcessId && !info.IsMinimized && !info.Bounds.IsEmpty)
        {
            _lastExternalHwnd = fg;
        }
    }

    private IReadOnlyList<WindowInfo> EnumerateExternalWindows()
    {
        try
        {
            return _capture.CaptureService
                .EnumerateVisibleWindows(Win32Interop.GetHandle(_floatingBar))
                .Where(w => w.ProcessId != _currentProcessId && !w.IsMinimized && !w.Bounds.IsEmpty)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private bool IsOwnWindow(nint hwnd)
    {
        if (hwnd == 0) return false;
        if (hwnd == Win32Interop.GetHandle(_floatingBar)) return true;
        if (hwnd == Win32Interop.GetHandle(_overlay)) return true;
        if (hwnd == Win32Interop.GetHandle(_openSettingsWindow)) return true;
        return false;
    }

    private void OnHotkeyPressed(object? sender, HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.TranslateWindow:
                _ = TranslateForegroundWindowAsync();
                break;
            case HotkeyAction.TranslateRegion:
                _ = TranslateRegionAsync();
                break;
            case HotkeyAction.ToggleMode:
                ToggleMode();
                break;
            case HotkeyAction.ToggleVisibility:
                if (_translationCts is not null)
                {
                    StopAndPauseTranslation();
                }
                else
                {
                    SetOverlayVisibility(!_overlayVisible);
                }
                break;
            case HotkeyAction.StopTts:
                _providers.TtsPlaybackController.Stop();
                break;
        }
    }

    private nint ResolveTargetWindowHandle()
    {
        var fg = Win32Interop.GetForegroundWindow();
        if (fg != 0 && !IsOwnWindow(fg))
        {
            var fgInfo = _capture.CaptureService.GetWindowInfo(fg);
            if (fgInfo is not null && fgInfo.ProcessId != _currentProcessId && !fgInfo.IsMinimized)
            {
                _lastExternalHwnd = fg;
                return fg;
            }
        }

        if (_lastExternalHwnd != 0 && Win32Interop.IsWindow(_lastExternalHwnd) && !Win32Interop.IsIconic(_lastExternalHwnd))
        {
            return _lastExternalHwnd;
        }

        var fallback = EnumerateExternalWindows().FirstOrDefault();
        return fallback?.Handle ?? 0;
    }

    public async Task TranslateForegroundWindowAsync()
    {
        var targetHwnd = ResolveTargetWindowHandle();
        if (targetHwnd == 0)
        {
            _floatingBar.ShowTransientMessage("未找到可翻译的目标窗口，请先切换至目标窗口或使用下拉选择器", isError: true);
            return;
        }

        await TranslateSpecificWindowAsync(targetHwnd);
    }

    public async Task TranslateSpecificWindowAsync(nint targetHwnd, bool isAutoFollow = false)
    {
        if (targetHwnd == 0)
        {
            return;
        }

        if (isAutoFollow && _translationCts is not null)
        {
            return;
        }

        _lastExternalHwnd = targetHwnd;
        var request = new CaptureRequest(CaptureMode.WholeWindow, TargetWindowHandle: targetHwnd);
        await RunPipelineAsync(request, trackWindow: true, isAutoFollow: isAutoFollow);
    }

    public async Task TranslateRegionAsync()
    {
        var wasOverlayVisible = _overlay.IsVisible;
        if (wasOverlayVisible)
        {
            _overlay.Hide();
        }

        PixelRect? selectedRegion;
        try
        {
            var selector = new RegionSelectionWindow();
            var accepted = selector.ShowDialog();
            selectedRegion = accepted == true ? selector.SelectedPixelRegion : null;
        }
        catch (Exception ex)
        {
            _floatingBar.ShowTransientMessage($"打开框选工具失败：{ex.Message}", isError: true);
            if (wasOverlayVisible) _overlay.Show();
            return;
        }

        if (selectedRegion is null || selectedRegion.Value.IsEmpty)
        {
            if (wasOverlayVisible && _overlayVisible)
            {
                _overlay.Show();
            }

            return;
        }

        var request = new CaptureRequest(CaptureMode.Region, ScreenRegion: selectedRegion.Value);
        await RunPipelineAsync(request, trackWindow: false);
    }

    private async Task RunPipelineAsync(CaptureRequest request, bool trackWindow, bool isAutoFollow = false)
    {
        CancelActiveTranslation();
        var cts = new CancellationTokenSource();
        _translationCts = cts;
        _autoFollow.SetBusy(true);

        var progress = new Progress<PipelineProgress>(p =>
        {
            if (_disposed) return;
            var isRunning = p.Stage is not (PipelineStage.Completed or PipelineStage.Failed);
            _floatingBar.UpdatePipelineStatus(p, isRunning, p.Stage == PipelineStage.Failed);
        });

        try
        {
            _floatingBar.UpdatePipelineStatus(new PipelineProgress(PipelineStage.Capturing, "正在捕获画面..."), isRunning: true);

            var document = await _pipeline.ExecuteAsync(request, _settings.Clone(), progress, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            _currentDocument = document;
            _overlayVisible = true;
            _hiddenByTargetMinimize = false;

            if (!isAutoFollow && _settings.Overlay.AutoSuggestBilingualReader)
            {
                _currentMode = document.Layout.RecommendBilingualReader
                    ? OverlayRenderMode.BilingualReader
                    : OverlayRenderMode.InPlaceOverlay;
            }

            _overlay.DisplayDocument(document, _currentMode, _settings.Overlay);
            _floatingBar.SyncState(
                _currentMode,
                _overlayVisible,
                _settings.Overlay.AutoFollowEnabled,
                _clickThrough,
                _currentTtsContentMode);

            if (trackWindow && document.Capture.TargetWindowHandle != 0)
            {
                _autoFollow.StartTracking(
                    document.Capture.TargetWindowHandle,
                    document.Capture.ScreenBounds,
                    document.Capture.VisualHash);
            }
            else
            {
                _autoFollow.StopTracking();
            }

            if (!string.IsNullOrWhiteSpace(document.Warning))
            {
                _floatingBar.ShowTransientMessage($"翻译完成（含提示）：{document.Warning}", isError: false);
            }
        }
        catch (OperationCanceledException)
        {
            _floatingBar.ShowTransientMessage("已取消翻译");
        }
        catch (Exception ex)
        {
            _floatingBar.UpdatePipelineStatus(
                new PipelineProgress(PipelineStage.Failed, $"翻译失败：{ex.Message}"),
                isRunning: false,
                isError: true);
        }
        finally
        {
            if (ReferenceEquals(_translationCts, cts))
            {
                _translationCts = null;
            }

            cts.Dispose();
            _autoFollow.SetBusy(false);
        }
    }

    private void CancelActiveTranslation()
    {
        var cts = _translationCts;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Ignore cancellation race.
            }
        }
    }

    public void StopAndPauseTranslation()
    {
        CancelActiveTranslation();

        if (_settings.Overlay.AutoFollowEnabled)
        {
            _settings.Overlay.AutoFollowEnabled = false;
            _autoFollow.Configure(false, _settings.Overlay.AutoFollowDebounceMs);
            SaveSettingsSafe();
        }

        _autoFollow.StopTracking();
        _providers.TtsPlaybackController.Stop();

        _overlayVisible = false;
        _hiddenByTargetMinimize = false;
        _overlay.Hide();

        _floatingBar.SyncState(
            _currentMode,
            _overlayVisible,
            _settings.Overlay.AutoFollowEnabled,
            _clickThrough,
            _currentTtsContentMode,
            _settings.DeepSeek.TargetLanguage);
        _floatingBar.UpdatePipelineStatus(null, isRunning: false);
        _floatingBar.ShowTransientMessage("已停止/暂停翻译（自动跟随已关闭）");
    }

    private void ToggleMode()
    {
        var next = _currentMode == OverlayRenderMode.InPlaceOverlay
            ? OverlayRenderMode.BilingualReader
            : OverlayRenderMode.InPlaceOverlay;
        SwitchMode(next);
    }

    private void SwitchMode(OverlayRenderMode mode)
    {
        _currentMode = mode;
        _overlay.SetMode(mode);
        _floatingBar.SyncState(
            _currentMode,
            _overlayVisible,
            _settings.Overlay.AutoFollowEnabled,
            _clickThrough,
            _currentTtsContentMode,
            _settings.DeepSeek.TargetLanguage);
    }

    private void SetOverlayVisibility(bool visible)
    {
        _overlayVisible = visible;
        _hiddenByTargetMinimize = false;

        if (_currentDocument is null)
        {
            _overlay.Hide();
            _overlayVisible = false;
        }
        else if (visible)
        {
            _overlay.Show();
        }
        else
        {
            _overlay.Hide();
        }

        _floatingBar.SyncState(
            _currentMode,
            _overlayVisible,
            _settings.Overlay.AutoFollowEnabled,
            _clickThrough,
            _currentTtsContentMode,
            _settings.DeepSeek.TargetLanguage);
    }

    private void SetAutoFollow(bool enabled)
    {
        _settings.Overlay.AutoFollowEnabled = enabled;
        _autoFollow.Configure(enabled, _settings.Overlay.AutoFollowDebounceMs);
        SaveSettingsSafe();
        _floatingBar.SyncState(
            _currentMode,
            _overlayVisible,
            enabled,
            _clickThrough,
            _currentTtsContentMode);
    }

    private void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        _overlay.SetClickThrough(enabled);
        _floatingBar.SyncState(
            _currentMode,
            _overlayVisible,
            _settings.Overlay.AutoFollowEnabled,
            _clickThrough,
            _currentTtsContentMode,
            _settings.DeepSeek.TargetLanguage);
    }

    private void SetTargetLanguage(string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(targetLanguage)
            || string.Equals(_settings.DeepSeek.TargetLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settings.DeepSeek.TargetLanguage = targetLanguage.Trim();
        SaveSettingsSafe();
        var hint = targetLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? "目标语言已切换为：English（支持中文翻译成英文）"
            : $"目标语言已切换为：{targetLanguage}";
        _floatingBar.ShowTransientMessage(hint);
    }

    private void SetTtsContentMode(TtsTargetContent mode)
    {
        _currentTtsContentMode = mode;
        _settings.DoubaoTts.DefaultContentMode = mode;
        SaveSettingsSafe();
    }

    private async Task HandleTtsPlayPauseAsync()
    {
        var status = _providers.TtsPlaybackController.Current.Status;
        if (status == TtsPlaybackStatus.Playing)
        {
            _providers.TtsPlaybackController.Pause();
            return;
        }

        if (status == TtsPlaybackStatus.Paused)
        {
            _providers.TtsPlaybackController.Resume();
            return;
        }

        if (_currentDocument is null)
        {
            _floatingBar.ShowTransientMessage("请先翻译一个窗口或区域后再朗读");
            return;
        }

        await PlayDocumentFromIndexAsync(0);
    }

    private async Task SpeakSingleBlockAsync(TranslatedBlock block)
    {
        await SafeRunTtsAsync(() =>
            _providers.TtsPlaybackController.SpeakSingleBlockAsync(
                block,
                _currentTtsContentMode,
                _settings.DoubaoTts.Clone()));
    }

    private async Task PlayDocumentFromIndexAsync(int startIndex)
    {
        if (_currentDocument is null)
        {
            return;
        }

        await SafeRunTtsAsync(() =>
            _providers.TtsPlaybackController.PlayDocumentAsync(
                _currentDocument,
                startIndex,
                _currentTtsContentMode,
                _settings.DoubaoTts.Clone()));
    }

    private async Task SafeRunTtsAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // Expected when stopped/switched.
        }
        catch (Exception ex)
        {
            _floatingBar.ShowTransientMessage($"语音朗读异常：{ex.Message}", isError: true);
        }
    }

    private void OnTtsStateChanged(object? sender, TtsPlaybackSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _floatingBar.UpdateTtsSnapshot(snapshot);
            _overlay.HighlightTtsBlock(snapshot.ActiveBlockId);
        });
    }

    private void OnTargetGeometryChanged(object? sender, TargetWindowGeometryEventArgs e)
    {
        if (_disposed || _currentDocument is null)
        {
            return;
        }

        if (e.IsClosed)
        {
            _overlay.Hide();
            _overlayVisible = false;
            _floatingBar.SyncState(
                _currentMode,
                _overlayVisible,
                _settings.Overlay.AutoFollowEnabled,
                _clickThrough,
                _currentTtsContentMode);
            return;
        }

        if (e.IsMinimized)
        {
            if (_overlayVisible && _overlay.IsVisible)
            {
                _hiddenByTargetMinimize = true;
                _overlay.Hide();
            }

            return;
        }

        if (_currentMode == OverlayRenderMode.InPlaceOverlay)
        {
            _overlay.PositionOverPixelBounds(e.Bounds, e.Dpi);
        }

        if (_hiddenByTargetMinimize && _overlayVisible)
        {
            _hiddenByTargetMinimize = false;
            _overlay.Show();
        }
    }

    private void ShowFloatingBar()
    {
        if (!_floatingBar.IsVisible)
        {
            _floatingBar.Show();
        }

        _floatingBar.Activate();
    }

    private void OpenSettings()
    {
        if (_openSettingsWindow is not null)
        {
            _openSettingsWindow.Activate();
            return;
        }

        var dialog = new SettingsWindow(
            _settings,
            _providers.SettingsStore.SettingsFilePath,
            _providers.TranslationProvider,
            _providers.TranslationCache,
            _providers.TtsProvider,
            _capture.OcrEngineFactory);

        _openSettingsWindow = dialog;
        try
        {
            var saved = dialog.ShowDialog();
            if (saved == true)
            {
                _settings = dialog.ResultSettings.Clone();
                _settings.Normalize();
                SaveSettingsSafe();

                _currentTtsContentMode = _settings.DoubaoTts.DefaultContentMode;
                _autoFollow.Configure(_settings.Overlay.AutoFollowEnabled, _settings.Overlay.AutoFollowDebounceMs);
                _overlay.ApplySettings(_settings.Overlay);

                var warnings = _hotkeys.ApplySettings(_settings.Hotkeys);
                _floatingBar.SyncState(
                    _currentMode,
                    _overlayVisible,
                    _settings.Overlay.AutoFollowEnabled,
                    _clickThrough,
                    _currentTtsContentMode);

                if (warnings.Count > 0)
                {
                    _floatingBar.ShowTransientMessage($"设置已保存，快捷键冲突：{string.Join("；", warnings)}", isError: true);
                }
                else
                {
                    _floatingBar.ShowTransientMessage("设置已保存并立即生效");
                }
            }
        }
        finally
        {
            _openSettingsWindow = null;
        }
    }

    private void SaveSettingsSafe()
    {
        try
        {
            _providers.SettingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to persist settings: {ex}");
            _floatingBar.ShowTransientMessage($"保存配置失败：{ex.Message}", isError: true);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _foregroundTracker.Stop();
        CancelActiveTranslation();

        _providers.TtsPlaybackController.StateChanged -= OnTtsStateChanged;
        _providers.TtsPlaybackController.Stop();
        _providers.TtsPlaybackController.Dispose();

        _autoFollow.Dispose();
        _hotkeys.Dispose();
        _tray.Dispose();

        _overlay.AllowClose = true;
        _floatingBar.AllowClose = true;
        _overlay.Close();
        _floatingBar.Close();
    }
}
