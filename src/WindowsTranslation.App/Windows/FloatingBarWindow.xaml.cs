using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.App.Windows;

public partial class FloatingBarWindow : Window
{
    private bool _suppressEvents;
    private ComboBoxItem? _customLanguage;
    private TtsPlaybackStatus _ttsStatus = TtsPlaybackStatus.Idle;

    public event EventHandler? TranslateWindowRequested;
    public event EventHandler<nint>? TranslateSpecificWindowRequested;
    public event EventHandler? TranslateRegionRequested;
    public event EventHandler? TranslateInputRequested;
    public event EventHandler<OverlayRenderMode>? ModeSelected;
    public event EventHandler<bool>? OverlayVisibilityChanged;
    public event EventHandler<bool>? AutoFollowChanged;
    public event EventHandler<bool>? ClickThroughChanged;
    public event EventHandler? TtsPlayPauseRequested;
    public event EventHandler? TtsStopRequested;
    public event EventHandler? TtsNextRequested;
    public event EventHandler? TtsPreviousRequested;
    public event EventHandler<string>? TargetLanguageChanged;
    public event EventHandler<TtsTargetContent>? TtsContentModeChanged;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? CancelTranslationRequested;
    public event EventHandler? RetranslateRequested;

    public Func<IReadOnlyList<WindowInfo>>? WindowEnumerator { get; set; }
    public bool AllowClose { get; set; }

    public FloatingBarWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        _idle.Tick += CollapseIfIdle;
        MouseEnter += (_, _) => Reveal();
        PreviewKeyDown += (_, _) => Reveal();
        MouseLeave += (_, _) => { if (_preferences.ToolbarAutoCollapse) _idle.Start(); };
        SizeChanged += (_, _) => { if (IsLoaded) Dispatcher.InvokeAsync(() => PositionBar()); };
        Closed += (_, _) => _idle.Stop();
        Closing += (_, e) =>
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    private OverlaySettings _preferences = new();
    private readonly System.Windows.Threading.DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly List<nint> _recent = [];
    public event EventHandler? PreferencesChanged;

    public void ApplyPreferences(OverlaySettings settings)
    {
        _preferences = settings;
        Opacity = settings.ToolbarOpacity;
        ExpandToggle.IsChecked = settings.ToolbarExpanded;
        ExtraPanel.Visibility = settings.ToolbarExpanded ? Visibility.Visible : Visibility.Collapsed;
        PlaceAction(TtsPlayPauseButton, settings.PinPlayback);
        PlaceAction(VisibilityToggle, settings.PinVisibility);
        Reveal();
    }

    private void PlaceAction(FrameworkElement control, bool pinned)
    {
        var panel = pinned ? PinnedActions : ExtraActions;
        if (control.Parent == panel) return;
        ((StackPanel)control.Parent).Children.Remove(control);
        panel.Children.Add(control);
    }

    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        _preferences.ToolbarExpanded = ExpandToggle.IsChecked == true;
        ExtraPanel.Visibility = _preferences.ToolbarExpanded ? Visibility.Visible : Visibility.Collapsed;
        PreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Reveal()
    {
        _idle.Stop();
        MainActions.Visibility = Visibility.Visible;
        ExtraPanel.Visibility = _preferences.ToolbarExpanded ? Visibility.Visible : Visibility.Collapsed;
        StatusStrip.Visibility = StatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_preferences.ToolbarAutoCollapse && !IsMouseOver && IsVisible) _idle.Start();
    }

    private void CollapseIfIdle(object? sender, EventArgs e)
    {
        if (IsMouseOver || TargetLanguageCombo.IsDropDownOpen || TtsContentModeCombo.IsDropDownOpen
            || !TranslateWindowButton.IsEnabled || !IsEnabled || _ttsStatus is TtsPlaybackStatus.Playing or TtsPlaybackStatus.Synthesizing) return;
        _idle.Stop();
        MainActions.Visibility = ExtraPanel.Visibility = StatusStrip.Visibility = Visibility.Collapsed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Win32Interop.TryExcludeFromCapture(this);
        Win32Interop.SetToolWindowStyle(this);
        PositionBar(restore: true);
        Reveal();
    }

    private void PositionBar(bool restore = false, bool dragged = false)
    {
        var handle = Win32Interop.GetHandle(this);
        if (!IsLoaded || !Win32Interop.GetWindowRect(handle, out var rect)) return;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var x = restore ? _preferences.ToolbarX : rect.Left;
        var y = restore ? _preferences.ToolbarY : rect.Top;
        var area = x.HasValue && y.HasValue
            ? System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x.Value, y.Value)).WorkingArea
            : System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var left = Math.Clamp(x ?? area.Left + (area.Width - width) / 2, area.Left, Math.Max(area.Left, area.Right - width));
        var top = Math.Clamp(y ?? area.Top + 12, area.Top, Math.Max(area.Top, area.Bottom - height));
        if (dragged && _preferences.ToolbarSnap)
        {
            if (left - area.Left < 24) left = area.Left;
            else if (area.Right - left - width < 24) left = area.Right - width;
            if (top - area.Top < 24) top = area.Top;
            else if (area.Bottom - top - height < 24) top = area.Bottom - height;
        }
        if (left != rect.Left || top != rect.Top)
            Win32Interop.TrySetWindowPhysicalBounds(this, new PixelRect(left, top, width, height));
        if (dragged)
        {
            _preferences.ToolbarX = left;
            _preferences.ToolbarY = top;
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RememberWindow(nint handle)
    {
        _recent.Remove(handle);
        _recent.Insert(0, handle);
        if (_recent.Count > 10) _recent.RemoveAt(10);
    }

    public void SyncState(
        OverlayRenderMode mode,
        bool overlayVisible,
        bool autoFollow,
        bool clickThrough,
        TtsTargetContent ttsContentMode,
        string? targetLanguage = null,
        bool trackingWindow = false)
    {
        _suppressEvents = true;
        try
        {
            InPlaceModeToggle.IsChecked = mode == OverlayRenderMode.InPlaceOverlay;
            BilingualModeToggle.IsChecked = mode == OverlayRenderMode.BilingualReader;
            VisibilityToggle.IsChecked = overlayVisible;
            VisibilityToggle.Content = overlayVisible ? "显示" : "已隐藏";
            AutoFollowToggle.IsChecked = autoFollow;
            AutoFollowToggle.Content = !autoFollow ? "跟随"
                : !trackingWindow ? "待跟随" : !overlayVisible ? "跟随暂停" : "跟随中";
            AutoFollowToggle.ToolTip = !autoFollow ? "目标窗口内容变化时自动重译"
                : !trackingWindow ? "请先整窗翻译，框选区域不支持跟随"
                : !overlayVisible ? "显示覆盖层后恢复自动重译" : "正在跟随目标窗口，点击关闭";
            ClickThroughToggle.IsChecked = clickThrough;
            ClickThroughToggle.IsEnabled = mode == OverlayRenderMode.InPlaceOverlay;

            if (!string.IsNullOrWhiteSpace(targetLanguage))
            {
                var selected = TargetLanguageCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                    string.Equals(item.Tag?.ToString(), targetLanguage.Trim(), StringComparison.OrdinalIgnoreCase));
                if (selected is null)
                {
                    if (_customLanguage != null) TargetLanguageCombo.Items.Remove(_customLanguage);
                    _customLanguage = new ComboBoxItem { Content = $"→ {targetLanguage}", Tag = targetLanguage };
                    TargetLanguageCombo.Items.Add(_customLanguage);
                    selected = _customLanguage;
                }
                TargetLanguageCombo.SelectedItem = selected;
                TargetLanguageCombo.ToolTip = $"目标语言：{targetLanguage}";
            }

            var targetTag = ttsContentMode.ToString();
            for (var i = 0; i < TtsContentModeCombo.Items.Count; i++)
            {
                if (TtsContentModeCombo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), targetTag, StringComparison.Ordinal))
                {
                    TtsContentModeCombo.SelectedIndex = i;
                    break;
                }
            }
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void UpdatePipelineStatus(PipelineProgress? progress, bool isRunning, bool canRetranslate = false)
    {
        Reveal();
        RetranslateButton.Visibility = canRetranslate && !isRunning ? Visibility.Visible : Visibility.Collapsed;
        if (progress is null)
        {
            StatusText.Text = string.Empty;
            StatusStrip.Visibility = Visibility.Collapsed;
            TaskProgressBar.Visibility = Visibility.Collapsed;
            CancelTaskButton.Visibility = Visibility.Collapsed;
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            TranslateWindowButton.IsEnabled = true;
            TranslateRegionButton.IsEnabled = true;
            return;
        }

        StatusStrip.Visibility = Visibility.Visible;
        StatusText.Text = progress.Message;
        CancelTaskButton.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        TranslateWindowButton.IsEnabled = !isRunning;
        TranslateRegionButton.IsEnabled = !isRunning;

        if (progress.Stage == PipelineStage.Failed)
        {
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("DangerBrush");
            TaskProgressBar.Visibility = Visibility.Collapsed;
        }
        else if (isRunning)
        {
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("WarningBrush");
            TaskProgressBar.Visibility = Visibility.Visible;
            if (progress.TotalBlocks > 0)
            {
                TaskProgressBar.IsIndeterminate = false;
                TaskProgressBar.Maximum = progress.TotalBlocks;
                TaskProgressBar.Value = Math.Clamp(progress.CompletedBlocks, 0, progress.TotalBlocks);
            }
            else
            {
                TaskProgressBar.IsIndeterminate = true;
            }
        }
        else
        {
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource(
                progress.Stage == PipelineStage.Completed ? "SuccessBrush" : "WarningBrush");
            TaskProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    public void ShowTransientMessage(string message, bool isError = false)
    {
        Reveal();
        StatusStrip.Visibility = Visibility.Visible;
        StatusText.Text = message;
        TaskProgressBar.Visibility = Visibility.Collapsed;
        CancelTaskButton.Visibility = Visibility.Collapsed;
        StatusDot.Fill = (System.Windows.Media.Brush)FindResource(isError ? "DangerBrush" : "SuccessBrush");
    }

    public void UpdateTtsSnapshot(TtsPlaybackSnapshot snapshot)
    {
        _ttsStatus = snapshot.Status;

        TtsPlayPauseButton.Content = snapshot.Status switch
        {
            TtsPlaybackStatus.Synthesizing => "⏳ 合成中",
            TtsPlaybackStatus.Playing => "⏸ 暂停",
            TtsPlaybackStatus.Paused => "▶ 继续",
            _ => "▶ 朗读"
        };

        var hasActiveSession = snapshot.Status is TtsPlaybackStatus.Playing or TtsPlaybackStatus.Paused or TtsPlaybackStatus.Synthesizing;
        TtsStopButton.IsEnabled = hasActiveSession;
        TtsPrevButton.IsEnabled = hasActiveSession && snapshot.TotalBlocks > 1;
        TtsNextButton.IsEnabled = hasActiveSession && snapshot.TotalBlocks > 1;

        if (snapshot.Status == TtsPlaybackStatus.Error && !string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
        {
            ShowTransientMessage($"朗读失败: {snapshot.ErrorMessage}", isError: true);
        }
        else if (snapshot.Status is TtsPlaybackStatus.Playing or TtsPlaybackStatus.Synthesizing)
        {
            var indexLabel = snapshot.TotalBlocks > 0 ? $" ({snapshot.ActiveIndex + 1}/{snapshot.TotalBlocks})" : string.Empty;
            var prefix = snapshot.Status == TtsPlaybackStatus.Synthesizing ? "正在合成语音" : "正在朗读";
            ShowTransientMessage($"{prefix}{indexLabel}");
        }
        else if (snapshot.Status == TtsPlaybackStatus.Paused)
        {
            ShowTransientMessage("朗读已暂停");
        }
    }

    public TtsPlaybackStatus CurrentTtsStatus => _ttsStatus;

    private void OnDragAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is DependencyObject source)
        {
            if (IsInteractiveControl(source))
            {
                return;
            }

            try
            {
                DragMove();
                PositionBar(dragged: true);
            }
            catch
            {
                // Ignore drag interruptions.
            }
        }
    }

    private static bool IsInteractiveControl(DependencyObject dep)
    {
        while (dep is not null)
        {
            if (dep is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.ComboBox)
            {
                return true;
            }

            dep = VisualTreeHelper.GetParent(dep);
        }

        return false;
    }

    private void OnTranslateWindowClick(object sender, RoutedEventArgs e) =>
        TranslateWindowRequested?.Invoke(this, EventArgs.Empty);

    private void OnWindowPickerClick(object sender, RoutedEventArgs e)
    {
        if (WindowEnumerator is null)
        {
            return;
        }

        var picker = new WindowPickerWindow(WindowEnumerator(), _recent, _preferences.FavoriteApps) { Owner = this };
        var accepted = picker.ShowDialog();
        if (!picker.Favorites.SequenceEqual(_preferences.FavoriteApps))
        {
            _preferences.FavoriteApps = picker.Favorites;
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
        }
        if (accepted == true && picker.SelectedWindow is { } window)
            TranslateSpecificWindowRequested?.Invoke(this, window.Handle);
    }

    private void OnTranslateRegionClick(object sender, RoutedEventArgs e) =>
        TranslateRegionRequested?.Invoke(this, EventArgs.Empty);

    private void OnTranslateInputClick(object sender, RoutedEventArgs e) =>
        TranslateInputRequested?.Invoke(this, EventArgs.Empty);

    private void OnInPlaceModeClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        InPlaceModeToggle.IsChecked = true;
        BilingualModeToggle.IsChecked = false;
        ModeSelected?.Invoke(this, OverlayRenderMode.InPlaceOverlay);
    }

    private void OnBilingualModeClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        InPlaceModeToggle.IsChecked = false;
        BilingualModeToggle.IsChecked = true;
        ModeSelected?.Invoke(this, OverlayRenderMode.BilingualReader);
    }

    private void OnVisibilityToggleClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        OverlayVisibilityChanged?.Invoke(this, VisibilityToggle.IsChecked == true);
    }

    private void OnAutoFollowToggleClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        AutoFollowChanged?.Invoke(this, AutoFollowToggle.IsChecked == true);
    }

    private void OnClickThroughToggleClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        ClickThroughChanged?.Invoke(this, ClickThroughToggle.IsChecked == true);
    }

    private void OnTtsPlayPauseClick(object sender, RoutedEventArgs e) =>
        TtsPlayPauseRequested?.Invoke(this, EventArgs.Empty);

    private void OnTtsStopClick(object sender, RoutedEventArgs e) =>
        TtsStopRequested?.Invoke(this, EventArgs.Empty);

    private void OnTtsNextClick(object sender, RoutedEventArgs e) =>
        TtsNextRequested?.Invoke(this, EventArgs.Empty);

    private void OnTtsPrevClick(object sender, RoutedEventArgs e) =>
        TtsPreviousRequested?.Invoke(this, EventArgs.Empty);

    private void OnTargetLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (TargetLanguageCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string lang &&
            !string.IsNullOrWhiteSpace(lang))
        {
            TargetLanguageChanged?.Invoke(this, lang);
        }
    }

    private void OnTtsContentModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (TtsContentModeCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<TtsTargetContent>(item.Tag?.ToString(), out var mode))
        {
            TtsContentModeChanged?.Invoke(this, mode);
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnHideBarClick(object sender, RoutedEventArgs e) => Hide();

    private void OnCancelTaskClick(object sender, RoutedEventArgs e) =>
        CancelTranslationRequested?.Invoke(this, EventArgs.Empty);

    private void OnRetranslateClick(object sender, RoutedEventArgs e) =>
        RetranslateRequested?.Invoke(this, EventArgs.Empty);
}
