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
    private TtsPlaybackStatus _ttsStatus = TtsPlaybackStatus.Idle;

    public event EventHandler? TranslateWindowRequested;
    public event EventHandler<nint>? TranslateSpecificWindowRequested;
    public event EventHandler? TranslateRegionRequested;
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

    public Func<IReadOnlyList<WindowInfo>>? WindowEnumerator { get; set; }
    public bool AllowClose { get; set; }

    public FloatingBarWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += (_, e) =>
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Win32Interop.TryExcludeFromCapture(this);
        Win32Interop.SetToolWindowStyle(this);

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + Math.Max(16, (workArea.Width - ActualWidth) / 2.0);
        Top = workArea.Top + 18;
    }

    public void SyncState(
        OverlayRenderMode mode,
        bool overlayVisible,
        bool autoFollow,
        bool clickThrough,
        TtsTargetContent ttsContentMode,
        string? targetLanguage = null)
    {
        _suppressEvents = true;
        try
        {
            InPlaceModeToggle.IsChecked = mode == OverlayRenderMode.InPlaceOverlay;
            BilingualModeToggle.IsChecked = mode == OverlayRenderMode.BilingualReader;
            VisibilityToggle.IsChecked = overlayVisible;
            VisibilityToggle.Content = overlayVisible ? "显示" : "已隐藏";
            AutoFollowToggle.IsChecked = autoFollow;
            ClickThroughToggle.IsChecked = clickThrough;
            ClickThroughToggle.IsEnabled = mode == OverlayRenderMode.InPlaceOverlay;

            if (!string.IsNullOrWhiteSpace(targetLanguage))
            {
                var matchedLang = false;
                for (var i = 0; i < TargetLanguageCombo.Items.Count; i++)
                {
                    if (TargetLanguageCombo.Items[i] is ComboBoxItem langItem &&
                        string.Equals(langItem.Tag?.ToString(), targetLanguage.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        TargetLanguageCombo.SelectedIndex = i;
                        matchedLang = true;
                        break;
                    }
                }

                if (!matchedLang && TargetLanguageCombo.SelectedIndex < 0)
                {
                    TargetLanguageCombo.SelectedIndex = 0;
                }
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

    public void UpdatePipelineStatus(PipelineProgress? progress, bool isRunning, bool isError = false)
    {
        if (progress is null)
        {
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

        if (isError || progress.Stage == PipelineStage.Failed)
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
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            TaskProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    public void ShowTransientMessage(string message, bool isError = false)
    {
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

        var windows = WindowEnumerator();
        var menu = new ContextMenu();

        if (windows.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "（未找到可翻译的可见窗口）", IsEnabled = false });
        }
        else
        {
            foreach (var win in windows.Take(16))
            {
                var title = string.IsNullOrWhiteSpace(win.Title) ? win.ProcessName : win.Title;
                if (title.Length > 48)
                {
                    title = title[..48] + "…";
                }

                var suffix = win.IsElevated ? " [管理员]" : string.Empty;
                var item = new MenuItem { Header = $"{title} ({win.ProcessName}){suffix}" };
                var hwnd = win.Handle;
                item.Click += (_, _) => TranslateSpecificWindowRequested?.Invoke(this, hwnd);
                menu.Items.Add(item);
            }
        }

        menu.PlacementTarget = WindowPickerButton;
        menu.IsOpen = true;
    }

    private void OnTranslateRegionClick(object sender, RoutedEventArgs e) =>
        TranslateRegionRequested?.Invoke(this, EventArgs.Empty);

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
}
