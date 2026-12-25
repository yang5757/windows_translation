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
    private CaptureResult? _retryCapture;
    private nint _lastExternalHwnd;
    private CancellationTokenSource? _translationCts;
    private SettingsWindow? _openSettingsWindow;
    private SelectionWindow? _selectionWindow;
    private InputTranslationWindow? _inputWindow;
    private CancellationTokenSource? _inputCts;
    private bool _selectingRegion;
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

        _floatingBar.ApplyPreferences(_settings.Overlay);
        WireEvents();
    }

    public void Start()
    {
        ConfigureFollow();

        var hotkeyWarnings = _hotkeys.ApplySettings(_settings.Hotkeys);
        SyncBar();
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
        if (!System.IO.File.Exists(_providers.SettingsStore.SettingsFilePath) && string.IsNullOrWhiteSpace(_settings.DeepSeek.ApiKey))
            _floatingBar.Dispatcher.InvokeAsync(OpenSettings, DispatcherPriority.ApplicationIdle);
    }

    private void WireEvents()
    {
        _floatingBar.PreferencesChanged += (_, _) => SaveSettingsSafe();
        _floatingBar.WindowEnumerator = EnumerateExternalWindows;
        _floatingBar.TranslateWindowRequested += async (_, _) => await TranslateForegroundWindowAsync();
        _floatingBar.TranslateSpecificWindowRequested += async (_, hwnd) => await TranslateSpecificWindowAsync(hwnd);
        _floatingBar.TranslateRegionRequested += async (_, _) => await TranslateRegionAsync();
        _floatingBar.TranslateInputRequested += (_, _) => OpenInputTranslation();
        _floatingBar.RetranslateRequested += async (_, _) => await RunPipelineAsync(null);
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
        _overlay.ReadingPreferencesChanged += (_, _) => SaveSettingsSafe();
        _overlay.RetranslateBlockRequested += async (_, block) => await RunPipelineAsync(null, singleBlock: block);
        _overlay.PlayFromBlockIndexRequested += async (_, index) => await PlayDocumentFromIndexAsync(index);
        _overlay.ModeSwitchRequested += (_, mode) => SwitchMode(mode);
        _overlay.HideRequested += (_, _) => SetOverlayVisibility(false);
        _overlay.ToastMessageRequested += (_, msg) => _floatingBar.ShowTransientMessage(msg);

        _hotkeys.HotkeyPressed += OnHotkeyPressed;

        _tray.TranslateWindowRequested += async (_, _) => await TranslateForegroundWindowAsync();
        _tray.TranslateRegionRequested += async (_, _) => await TranslateRegionAsync();
        _tray.TranslateInputRequested += (_, _) => OpenInputTranslation();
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
        if (_selectingRegion) return;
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
        if (hwnd == Win32Interop.GetHandle(_selectionWindow)) return true;
        if (hwnd == Win32Interop.GetHandle(_inputWindow)) return true;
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
            case HotkeyAction.TranslateSelection:
                _ = TranslateSelectionAsync();
                break;
            case HotkeyAction.TranslateInput:
                OpenInputTranslation();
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

    private async Task TranslateSelectionAsync()
    {
        if (_disposed || _openSettingsWindow != null) return;
        var target = Win32Interop.GetForegroundWindow();
        if (target == 0 || IsOwnWindow(target))
        {
            _floatingBar.ShowTransientMessage("请在其他应用中选中文字，再按划词快捷键。");
            return;
        }

        _inputWindow?.Close();
        _selectionWindow?.Close();
        var settings = _settings.DeepSeek.Clone();
        var window = _selectionWindow = new SelectionWindow(settings.TargetLanguage, _settings.Overlay);
        UpdateOverlayEscapeAvailability();
        using var cts = new CancellationTokenSource();
        void Cancel(object? sender, EventArgs e) => cts.Cancel();
        window.Closed += Cancel;
        window.Closed += (_, _) =>
        {
            if (_selectionWindow == window) _selectionWindow = null;
            UpdateOverlayEscapeAvailability();
            var player = _providers.TtsPlaybackController;
            if (player.Current.ActiveBlockId == window.SpeechId) player.Stop();
        };
        window.Show();
        var reading = true;
        try
        {
            var source = await SelectedTextReader.ReadAsync(target, settings.MaxBatchChars, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            window.ShowSource(source);
            reading = false;
            var text = await _pipeline.TranslateSelectionAsync(source, settings, cts.Token);
            if (!cts.IsCancellationRequested)
                await ShowSelectionResultAsync(window, source, text);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            if (reading && ex is UnauthorizedAccessException)
                window.ShowError(ex.Message, "关闭");
            else if (reading)
            {
                var message = ex switch
                {
                    TimeoutException => "应用响应超时，请重试或使用框选翻译。",
                    InvalidOperationException => ex.Message,
                    _ => "无法读取所选文字，请重试或使用框选翻译。"
                };
                window.ShowError(message, "框选翻译", () => _ = TranslateRegionAsync());
            }
            else window.ShowError(ex.Message, "打开设置", OpenSettings);
        }
        finally
        {
            window.Closed -= Cancel;
        }
    }

    private Task ShowSelectionResultAsync(SelectionWindow window, string source, string translation)
    {
        var paragraph = new DocumentBlock(window.SpeechId, DocumentBlockKind.Paragraph, default,
            source, null, default, default, 0, false, 0);
        var block = new TranslatedBlock(paragraph, translation, false);
        window.SpeechRequested += async (_, _) =>
        {
            if (_selectionWindow != window || _disposed) return;
            var player = _providers.TtsPlaybackController;
            var state = player.Current;
            if (state.ActiveBlockId == window.SpeechId && state.Status != TtsPlaybackStatus.Error)
            {
                player.Stop();
                return;
            }
            await SafeRunTtsAsync(() => player.SpeakSingleBlockAsync(block,
                _settings.Overlay.SelectionSpeechContent, _settings.DoubaoTts.Clone()));
        };
        return window.ShowTranslationAsync(translation);
    }

    public void OpenInputTranslation()
    {
        if (_disposed || _openSettingsWindow is not null) return;
        if (_inputWindow is { IsVisible: true } existing)
        {
            existing.FocusInput(selectAll: true);
            return;
        }

        _selectionWindow?.Close();
        var window = new InputTranslationWindow(_settings.DeepSeek.TargetLanguage, _settings.Overlay);
        _inputWindow = window;
        UpdateOverlayEscapeAvailability();

        window.TranslateRequested += async (_, req) => await TranslateInputAsync(window, req);
        window.SpeechRequested += async (_, req) => await SpeakInputAsync(window, req);
        window.OpenSettingsRequested += (_, _) => OpenSettings();
        window.Closed += (_, _) =>
        {
            if (_inputWindow == window) _inputWindow = null;
            CancelInputTranslation();
            UpdateOverlayEscapeAvailability();
            var player = _providers.TtsPlaybackController;
            if (player.Current.ActiveBlockId == window.SpeechId) player.Stop();
        };

        window.Show();
    }

    private async Task TranslateInputAsync(InputTranslationWindow window, InputTranslationRequest request)
    {
        if (_disposed || _inputWindow != window) return;

        CancelInputTranslation();
        using var cts = new CancellationTokenSource();
        _inputCts = cts;
        bool IsCurrent() => !_disposed && _inputWindow == window && ReferenceEquals(_inputCts, cts) && !cts.IsCancellationRequested;

        window.ShowTranslating();
        var settings = _settings.DeepSeek.Clone();
        settings.TargetLanguage = request.TargetLanguage;
        try
        {
            var translated = await _pipeline.TranslateSelectionAsync(request.Text, settings, cts.Token);
            if (!IsCurrent()) return;
            await window.ShowResultAsync(request.Text, translated, settings.TargetLanguage);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            var showSettings = ex.Message.Contains("API Key", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("401", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("未配置", StringComparison.OrdinalIgnoreCase);
            window.ShowError(ex.Message, showSettingsAction: showSettings);
        }
        finally
        {
            if (ReferenceEquals(_inputCts, cts))
            {
                _inputCts = null;
            }
        }
    }

    private async Task SpeakInputAsync(InputTranslationWindow window, InputSpeechRequest request)
    {
        if (_disposed || _inputWindow != window) return;

        var player = _providers.TtsPlaybackController;
        var current = player.Current;
        if (current.ActiveBlockId == window.SpeechId
            && current.Status is TtsPlaybackStatus.Playing or TtsPlaybackStatus.Synthesizing
            && current.ContentMode == request.ContentMode)
        {
            player.Stop();
            return;
        }

        var paragraph = new DocumentBlock(window.SpeechId, DocumentBlockKind.Paragraph, default,
            request.SourceText, null, default, default, 0, false, 0);
        var block = new TranslatedBlock(paragraph, request.TranslatedText, false);
        await SafeRunTtsAsync(() => player.SpeakSingleBlockAsync(block, request.ContentMode, _settings.DoubaoTts.Clone()));
    }

    private void CancelInputTranslation()
    {
        if (_inputCts is not { } cts) return;
        _inputCts = null;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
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

        if (isAutoFollow && (_translationCts is not null || !_overlayVisible || !_overlay.IsVisible
            || !_settings.Overlay.AutoFollowEnabled || targetHwnd != _autoFollow.TrackedHandle))
        {
            return;
        }

        _lastExternalHwnd = targetHwnd;
        var request = new CaptureRequest(CaptureMode.WholeWindow, TargetWindowHandle: targetHwnd);
        await RunPipelineAsync(request, isAutoFollow);
    }

    public async Task TranslateRegionAsync()
    {
        if (_selectingRegion || _disposed) return;
        _selectingRegion = true;
        UpdateOverlayEscapeAvailability();
        ConfigureFollow();
        _inputWindow?.Close();
        _selectionWindow?.Close();
        CancelActiveTranslation();
        var restoreOnCancel = _overlay.IsVisible || _hiddenByTargetMinimize;
        if (_overlay.IsVisible)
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
            selectedRegion = null;
        }
        finally
        {
            _selectingRegion = false;
            if (!_disposed)
            {
                ConfigureFollow();
                UpdateOverlayEscapeAvailability();
            }
        }

        if (_disposed) return;
        if (selectedRegion is null || selectedRegion.Value.IsEmpty)
        {
            if (restoreOnCancel && _overlayVisible && !_hiddenByTargetMinimize)
            {
                _overlay.Show();
            }

            return;
        }

        var request = new CaptureRequest(CaptureMode.Region, ScreenRegion: selectedRegion.Value);
        await RunPipelineAsync(request);
    }

    private void SyncBar() =>
        _floatingBar.SyncState(_currentMode, _overlayVisible, _settings.Overlay.AutoFollowEnabled,
            _clickThrough, _currentTtsContentMode, _settings.DeepSeek.TargetLanguage, _autoFollow.TrackedHandle != 0);

    private void ClearResult()
    {
        StopOverlaySpeech();
        _currentDocument = null;
        _overlayVisible = false;
        _hiddenByTargetMinimize = false;
        _overlay.Hide();
        _overlay.ClearDocument();
        _autoFollow.StopTracking();
        SyncBar();
    }

    private async Task RunPipelineAsync(CaptureRequest? request, bool isAutoFollow = false, TranslatedBlock? singleBlock = null)
    {
        // A retry uses the last capture, never the window currently behind the toolbar.
        var retry = request is null ? _retryCapture : null;
        if (request is null && retry is null) return;
        if (singleBlock != null && (_currentDocument == null || _translationCts != null)) return;

        CancelActiveTranslation();
        using var cts = new CancellationTokenSource();
        _translationCts = cts;
        _autoFollow.SetBusy(true);

        bool IsCurrent() => !_disposed && ReferenceEquals(_translationCts, cts) && !cts.IsCancellationRequested;
        var progress = new Progress<PipelineProgress>(p =>
        {
            if (IsCurrent() && p.Stage is (PipelineStage.Capturing or PipelineStage.Recognizing
                    or PipelineStage.AnalyzingLayout or PipelineStage.Translating))
                _floatingBar.UpdatePipelineStatus(p, isRunning: true);
        });

        try
        {
            _floatingBar.UpdatePipelineStatus(new PipelineProgress(PipelineStage.Capturing,
                singleBlock != null ? "正在重译所选段落..." : retry is null ? "正在捕获画面..." : "正在重新翻译上次截图..."), isRunning: true);

            var settings = _settings.Clone();
            var displayedPartial = false;
            var pipelineCompleted = false;

            void ShowInitialDocument(TranslatedDocument doc)
            {
                _overlayVisible = true;
                _hiddenByTargetMinimize = false;
                if (!isAutoFollow && retry is null && _settings.Overlay.AutoSuggestBilingualReader)
                {
                    _currentMode = doc.Layout.RecommendBilingualReader
                        ? OverlayRenderMode.BilingualReader
                        : OverlayRenderMode.InPlaceOverlay;
                }

                _overlay.DisplayDocument(doc, _currentMode, _settings.Overlay, preserveView: isAutoFollow);
            }

            void PublishPartial(TranslatedDocument partial)
            {
                if (cts.IsCancellationRequested) return;
                _overlay.Dispatcher.BeginInvoke(() =>
                {
                    if (!IsCurrent() || pipelineCompleted) return;
                    _currentDocument = partial;
                    _retryCapture = partial.Capture;
                    if (!displayedPartial)
                    {
                        ShowInitialDocument(partial);
                        if (partial.Capture.TargetWindowHandle != 0)
                        {
                            _autoFollow.StartTracking(partial.Capture.TargetWindowHandle, partial.Capture.ScreenBounds, partial.Capture.VisualHash);
                        }
                        else
                        {
                            _autoFollow.StopTracking();
                        }

                        displayedPartial = true;
                        SyncBar();
                    }
                    else
                    {
                        _overlay.UpdatePartialDocument(partial);
                    }
                });
            }

            TranslatedDocument document;
            if (singleBlock != null)
                document = await _pipeline.RetranslateBlockAsync(_currentDocument!, singleBlock, settings.DeepSeek, cts.Token);
            else if (retry != null)
                document = await _pipeline.TranslateCapturedImageAsync(retry, settings, progress, cts.Token, forceTranslation: true, PublishPartial);
            else
                document = await _pipeline.ExecuteAsync(request!, settings, progress, cts.Token, PublishPartial);
            pipelineCompleted = true;
            if (!IsCurrent()) return;

            var result = document.Completion;
            _retryCapture = result.Stage == PipelineStage.NoText ? null : document.Capture;
            _floatingBar.UpdatePipelineStatus(result, isRunning: false, canRetranslate: _retryCapture != null);
            if (result.Stage is PipelineStage.NoText or PipelineStage.Failed)
            {
                ClearResult();
                return;
            }

            _currentDocument = document;
            if (singleBlock != null)
            {
                _overlay.UpdateBlockTranslation(document);
                return;
            }

            if (displayedPartial)
            {
                _overlay.UpdatePartialDocument(document);
            }
            else
            {
                ShowInitialDocument(document);
            }
            var capture = document.Capture;
            if (capture.TargetWindowHandle != 0)
            {
                if (!isAutoFollow) _floatingBar.RememberWindow(capture.TargetWindowHandle);
                _autoFollow.StartTracking(capture.TargetWindowHandle, capture.ScreenBounds, capture.VisualHash);
                ConfigureFollow();
            }
            else
            {
                _autoFollow.StopTracking();
            }
            SyncBar();
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            _retryCapture = retry;
            if (singleBlock == null) ClearResult();
            _floatingBar.UpdatePipelineStatus(
                new PipelineProgress(PipelineStage.Failed, $"翻译失败：{ex.Message}"),
                isRunning: false, canRetranslate: retry != null);
        }
        finally
        {
            if (ReferenceEquals(_translationCts, cts))
            {
                _translationCts = null;
                _autoFollow.SetBusy(false);
            }
        }
    }

    private void CancelActiveTranslation()
    {
        if (_translationCts is not { } cts) return;
        _translationCts = null;
        _autoFollow.SetBusy(false);
        cts.Cancel();
        if (_currentDocument is { IsPartial: true } partialDoc)
        {
            _currentDocument = partialDoc.FinalizeCancelledPartial();
            _overlay.UpdatePartialDocument(_currentDocument);
        }

        _floatingBar.UpdatePipelineStatus(null, isRunning: false, canRetranslate: _retryCapture != null);
    }

    public void StopAndPauseTranslation()
    {
        _inputWindow?.Close();
        _selectionWindow?.Close();
        var wasFollowing = _settings.Overlay.AutoFollowEnabled;
        _settings.Overlay.AutoFollowEnabled = false;
        _autoFollow.StopTracking();
        _providers.TtsPlaybackController.Stop();
        SetOverlayVisibility(false);
        _floatingBar.UpdatePipelineStatus(null, isRunning: false);
        _floatingBar.ShowTransientMessage("已停止翻译（自动跟随已关闭）");
        if (wasFollowing) SaveSettingsSafe();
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
        SyncBar();
    }

    private void SetOverlayVisibility(bool visible)
    {
        _overlayVisible = visible && _currentDocument != null;
        _hiddenByTargetMinimize = false;
        if (_overlayVisible && _currentDocument is { } document)
        {
            _overlay.Show();
            if (_translationCts is null)
            {
                _floatingBar.UpdatePipelineStatus(document.Completion, isRunning: false, canRetranslate: true);
                if (document.TargetLanguage != _settings.DeepSeek.TargetLanguage)
                    _floatingBar.ShowTransientMessage($"当前译文为 {document.TargetLanguage}，点击“强制重译”更新为 {_settings.DeepSeek.TargetLanguage}");
            }
        }
        else
        {
            CancelActiveTranslation();
            StopOverlaySpeech();
            _overlay.Hide();
        }

        ConfigureFollow();
        SyncBar();
    }

    private void StopOverlaySpeech()
    {
        var player = _providers.TtsPlaybackController;
        if (player.Current.Status == TtsPlaybackStatus.Idle)
        {
            return;
        }

        var activeId = player.Current.ActiveBlockId;
        if (_selectionWindow is not null && string.Equals(activeId, _selectionWindow.SpeechId, StringComparison.Ordinal))
        {
            return;
        }

        if (activeId is not null && (activeId.StartsWith("selection-", StringComparison.Ordinal)
                                     || activeId.StartsWith("input-", StringComparison.Ordinal)))
        {
            return;
        }

        player.Stop();
    }

    private void UpdateOverlayEscapeAvailability() =>
        _overlay.SetGlobalEscapeEnabled(!_selectingRegion && _selectionWindow is null && _inputWindow is null && _openSettingsWindow is null);

    private void ConfigureFollow() =>
        _autoFollow.Configure(!_selectingRegion && _overlayVisible && _settings.Overlay.AutoFollowEnabled,
            _settings.Overlay.AutoFollowDebounceMs);

    private void SetAutoFollow(bool enabled)
    {
        _settings.Overlay.AutoFollowEnabled = enabled;
        ApplyFollowPreference();
        SyncBar();
        SaveSettingsSafe();
    }

    private void ApplyFollowPreference()
    {
        if (_settings.Overlay.AutoFollowEnabled && _autoFollow.TrackedHandle == 0)
        {
            var capture = _currentDocument?.Capture;
            if (capture != null && capture.TargetWindowHandle != 0 && Win32Interop.IsWindow(capture.TargetWindowHandle))
            {
                _autoFollow.StartTracking(capture.TargetWindowHandle, capture.ScreenBounds, capture.VisualHash);
                SetOverlayVisibility(true);
                return;
            }
            _floatingBar.ShowTransientMessage("跟随将在下次整窗翻译后启动，框选区域不支持跟随");
        }
        ConfigureFollow();
    }

    private void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        _overlay.SetClickThrough(enabled);
        SyncBar();
    }

    private void SetTargetLanguage(string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(targetLanguage)
            || string.Equals(_settings.DeepSeek.TargetLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase))
            return;

        _settings.DeepSeek.TargetLanguage = targetLanguage.Trim();
        OnLanguageChanged();
        SaveSettingsSafe();
    }

    private void OnLanguageChanged()
    {
        _selectionWindow?.Close();
        CancelActiveTranslation();
        SyncBar();
        var message = $"目标语言已切换为 {_settings.DeepSeek.TargetLanguage}";
        if (_retryCapture != null)
            message += "。点击“强制重译”更新上次截图，或重新捕获当前画面";
        _floatingBar.UpdatePipelineStatus(null, isRunning: false, canRetranslate: _retryCapture != null);
        _floatingBar.ShowTransientMessage(message);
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
            var currentTts = _providers.TtsPlaybackController.Current;
            _selectionWindow?.UpdateSpeech(currentTts);
            _inputWindow?.UpdateSpeech(currentTts);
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
            StopOverlaySpeech();
            _overlay.Hide();
            _overlayVisible = false;
            SyncBar();
            return;
        }

        if (e.IsMinimized)
        {
            if (_overlayVisible && (_overlay.IsVisible || _selectingRegion))
            {
                _hiddenByTargetMinimize = true;
                _overlay.Hide();
            }

            return;
        }

        _overlay.PositionOverPixelBounds(e.Bounds, e.Dpi, preserveReader: true);
        if (_retryCapture is { } retry && retry.TargetWindowHandle == e.WindowHandle &&
            retry.PixelWidth == e.Bounds.Width && retry.PixelHeight == e.Bounds.Height && retry.Dpi == e.Dpi)
        {
            _retryCapture = retry with { ScreenBounds = e.Bounds };
        }

        if (_hiddenByTargetMinimize && _overlayVisible)
        {
            _hiddenByTargetMinimize = false;
            if (!_selectingRegion) _overlay.Show();
        }
    }

    private void ShowFloatingBar()
    {
        if (!_floatingBar.IsVisible)
        {
            _floatingBar.Show();
        }

        _floatingBar.Reveal();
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
            _providers.SettingsStore,
            _providers.TranslationProvider,
            _providers.TranslationCache,
            _providers.TtsProvider,
            _capture.OcrEngineFactory);

        _openSettingsWindow = dialog;
        UpdateOverlayEscapeAvailability();
        _inputWindow?.Close();
        _selectionWindow?.Close();
        // Let the shortcut editor receive combinations already registered by this instance.
        _hotkeys.UnregisterAll();
        try
        {
            var saved = dialog.ShowDialog();
            if (saved == true)
            {
                var languageChanged = _settings.DeepSeek.TargetLanguage != dialog.ResultSettings.DeepSeek.TargetLanguage;
                var followChanged = _settings.Overlay.AutoFollowEnabled != dialog.ResultSettings.Overlay.AutoFollowEnabled;
                _settings = dialog.ResultSettings.Clone();

                _currentTtsContentMode = _settings.DoubaoTts.DefaultContentMode;
                if (followChanged) ApplyFollowPreference();
                else ConfigureFollow();
                _floatingBar.ApplyPreferences(_settings.Overlay);
                _overlay.ApplySettings(_settings.Overlay);

                if (languageChanged) OnLanguageChanged();
                else
                {
                    SyncBar();
                    _floatingBar.ShowTransientMessage("设置已保存并立即生效");
                }
            }
        }
        finally
        {
            _openSettingsWindow = null;
            if (!_disposed)
            {
                UpdateOverlayEscapeAvailability();
                var warnings = _hotkeys.ApplySettings(_settings.Hotkeys);
                if (warnings.Count > 0)
                    _floatingBar.ShowTransientMessage($"快捷键提示：{string.Join("；", warnings)}", isError: true);
            }
        }

        if (dialog.StartRegionAfterSave) _ = TranslateRegionAsync();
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
            _floatingBar.ShowTransientMessage($"修改仅本次生效，保存配置失败：{ex.Message}", isError: true);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _inputWindow?.Close();
        _selectionWindow?.Close();
        _foregroundTracker.Stop();
        CancelActiveTranslation();

        _providers.TtsPlaybackController.StateChanged -= OnTtsStateChanged;
        _providers.TtsPlaybackController.Stop();
        _providers.TtsPlaybackController.Dispose();
        (_providers.TranslationCache as IDisposable)?.Dispose();
        (_capture.OcrEngineFactory as IDisposable)?.Dispose();

        _autoFollow.Dispose();
        _hotkeys.Dispose();
        _tray.Dispose();

        _overlay.AllowClose = true;
        _floatingBar.AllowClose = true;
        _overlay.Close();
        _floatingBar.Close();
    }
}
