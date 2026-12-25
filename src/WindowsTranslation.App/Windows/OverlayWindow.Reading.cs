using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WindowsTranslation.App.Helpers;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace WindowsTranslation.App.Windows;

public partial class OverlayWindow
{
    private const int EscapeHotkeyId = 2;
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _searchDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly List<Run> _matches = [];
    private readonly Dictionary<(nint, ulong), double> _positions = [];
    private int _matchIndex = -1;
    private bool _globalEscapeAllowed = true;
    private bool _escapeHotkeyRegistered;
    private HwndSource? _escapeHwndSource;
    private ContextMenu? _openContextMenu;
    public event EventHandler? ReadingPreferencesChanged;
    public event EventHandler<TranslatedBlock>? RetranslateBlockRequested;

    public void SetGlobalEscapeEnabled(bool enabled)
    {
        _globalEscapeAllowed = enabled;
        SyncGlobalEscapeHotkey();
    }

    private void InitializeReadingControls()
    {
        _scrollTimer.Tick += (_, _) =>
        {
            var reader = ReaderScrollViewer;
            if (reader.VerticalOffset >= reader.ScrollableHeight) StopScrolling();
            else reader.ScrollToVerticalOffset(reader.VerticalOffset + 1);
        };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (_document is not null && _mode == OverlayRenderMode.BilingualReader)
            {
                ApplyReaderSearchFilter();
            }
        };
        SourceInitialized += (_, _) => SyncGlobalEscapeHotkey();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                StopScrolling();
                _searchDebounceTimer.Stop();
                if (_openContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
            }

            SyncGlobalEscapeHotkey();
        };
        Closed += (_, _) =>
        {
            UnregisterGlobalEscapeHotkey();
            if (_escapeHwndSource is not null)
            {
                _escapeHwndSource.RemoveHook(OnEscapeWindowMessage);
                _escapeHwndSource = null;
            }
        };
        Deactivated += (_, _) => InPlaceLayer.Opacity = 1;
        ReaderScrollViewer.PreviewMouseWheel += (_, _) => StopScrolling();
    }

    private void SyncGlobalEscapeHotkey()
    {
        var hwnd = Win32Interop.GetHandle(this);
        if (hwnd == 0)
        {
            return;
        }

        if (IsVisible && _globalEscapeAllowed)
        {
            if (_escapeHotkeyRegistered) return;
            var source = HwndSource.FromHwnd(hwnd);
            if (source is null) return;
            if (_escapeHwndSource is null)
            {
                _escapeHwndSource = source;
                _escapeHwndSource.AddHook(OnEscapeWindowMessage);
            }

            if (Win32Interop.RegisterHotKey(hwnd, EscapeHotkeyId,
                    HotkeyParser.ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.Escape)))
            {
                _escapeHotkeyRegistered = true;
            }
        }
        else
        {
            UnregisterGlobalEscapeHotkey();
        }
    }

    private void UnregisterGlobalEscapeHotkey()
    {
        if (_escapeHotkeyRegistered)
        {
            var hwnd = Win32Interop.GetHandle(this);
            if (hwnd != 0)
            {
                Win32Interop.UnregisterHotKey(hwnd, EscapeHotkeyId);
            }

            _escapeHotkeyRegistered = false;
        }
    }

    private nint OnEscapeWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Win32Interop.WmHotkey && wParam == EscapeHotkeyId && IsVisible)
        {
            handled = true;
            HandleEscapeAction();
        }

        return 0;
    }

    private void HandleEscapeAction()
    {
        if (_openContextMenu is { IsOpen: true } menu)
        {
            menu.IsOpen = false;
            return;
        }

        if (_mode == OverlayRenderMode.BilingualReader && ReaderSearchBox.Text.Length > 0)
        {
            ReaderSearchBox.Clear();
            return;
        }

        HideRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnToggleScroll(object sender, RoutedEventArgs e)
    {
        if (_scrollTimer.IsEnabled) { StopScrolling(); return; }
        if (ReaderScrollViewer.ScrollableHeight <= 0)
        {
            ToastMessageRequested?.Invoke(this, "本页已完整显示，无需滚动");
            return;
        }
        if (ReaderScrollViewer.VerticalOffset >= ReaderScrollViewer.ScrollableHeight)
            ReaderScrollViewer.ScrollToTop();
        ScrollButton.Content = "暂停滚动";
        _scrollTimer.Start();
    }

    private void StopScrolling()
    {
        _scrollTimer.Stop();
        ScrollButton.Content = "自动滚动";
    }

    private void RememberReadingPosition()
    {
        if (_document?.Capture is not { VisualHash: not 0 } capture || ReaderSearchBox.Text.Length != 0) return;
        if (_positions.Count >= 30) _positions.Remove(_positions.Keys.First());
        _positions[(capture.TargetWindowHandle, capture.VisualHash)] = ReaderScrollViewer.VerticalOffset;
    }

    private void RestoreReadingPosition()
    {
        if (_document?.Capture is { } capture && _positions.TryGetValue((capture.TargetWindowHandle, capture.VisualHash), out var offset))
            ReaderScrollViewer.ScrollToVerticalOffset(offset);
    }

    private void OnReadingOptions(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ReadingOptions, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var settings = _overlaySettings;
        void AddGroup<T>(string label, T selected, IEnumerable<(string Name, T Value)> choices, Action<T> update)
        {
            var group = new MenuItem { Header = label };
            foreach (var (name, value) in choices)
            {
                var item = new MenuItem { Header = name, IsChecked = Equals(selected, value) };
                item.Click += (_, _) => { update(value); ApplyReadingChange(); };
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }

        AddGroup($"字号    {settings.ReaderFontSize}", settings.ReaderFontSize,
            new[] { 12, 14, 16, 18, 20, 24, 28 }.Select(n => (n.ToString(), n)), n => settings.ReaderFontSize = n);
        AddGroup("行距", settings.ReaderLineSpacing,
            [("紧凑   1.3", 1.3), ("标准   1.6", 1.6), ("宽松   1.9", 1.9), ("加宽   2.1", 2.1)], n => settings.ReaderLineSpacing = n);
        AddGroup("正文宽度", settings.ReaderWidth,
            [("窄   560", 560), ("标准   880", 880), ("宽   1120", 1120), ("加宽   1440", 1440)], n => settings.ReaderWidth = n);
        AddGroup("主题", settings.ReaderTheme,
            [("跟随原文", ReaderTheme.Automatic), ("浅色", ReaderTheme.Light), ("深色", ReaderTheme.Dark)], n => settings.ReaderTheme = n);
        AddGroup("显示内容", settings.ReaderLayout,
            [("上下对照", ReaderLayout.Stacked), ("左右对照", ReaderLayout.Parallel), ("仅译文", ReaderLayout.TranslationOnly)],
            n => settings.ReaderLayout = n);
        menu.Closed += (_, _) => { if (ReferenceEquals(_openContextMenu, menu)) _openContextMenu = null; };
        _openContextMenu = menu;
        menu.IsOpen = true;
    }

    private void ApplyReadingChange()
    {
        var offset = ReaderScrollViewer.VerticalOffset;
        RenderBilingualReader();
        HighlightTtsBlock(_activeTtsBlockId);
        if (ReaderSearchBox.Text.Length == 0) ReaderScrollViewer.ScrollToVerticalOffset(offset);
        ReadingPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool FlushReaderSearch()
    {
        if (!_searchDebounceTimer.IsEnabled) return false;
        _searchDebounceTimer.Stop();
        if (_document is not null && _mode == OverlayRenderMode.BilingualReader)
        {
            ApplyReaderSearchFilter();
            return true;
        }

        return false;
    }

    private void ApplyReaderSearchFilter()
    {
        _matches.Clear();
        _matchIndex = -1;

        var rawText = ReaderSearchBox.Text ?? string.Empty;
        var query = rawText.Trim();
        SearchHint.Visibility = rawText.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchTools.Visibility = query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var visibleTextCards = 0;
        foreach (var item in _readerCards)
        {
            if (item.IsImage)
            {
                item.Card.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                continue;
            }

            if (query.Length == 0)
            {
                item.Card.Visibility = Visibility.Visible;
                visibleTextCards++;
                if (item.HasHighlightedInlines)
                {
                    RestorePlainText(item);
                }

                continue;
            }

            var sourceMatches = item.ShowSource && item.SourceText.Contains(query, StringComparison.OrdinalIgnoreCase);
            var translatedMatches = item.HasTranslation && item.TranslatedText.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (!sourceMatches && !translatedMatches)
            {
                item.Card.Visibility = Visibility.Collapsed;
                if (item.HasHighlightedInlines)
                {
                    RestorePlainText(item);
                }

                continue;
            }

            item.Card.Visibility = Visibility.Visible;
            visibleTextCards++;

            if (item.SourceTextBlock is not null)
            {
                if (sourceMatches)
                {
                    HighlightMatchesInPlace(item.SourceTextBlock, item.SourceText, query);
                }
                else if (item.HasHighlightedInlines)
                {
                    item.SourceTextBlock.Inlines.Clear();
                    item.SourceTextBlock.Text = item.SourceText;
                }
            }

            if (item.TranslatedTextBlock is not null)
            {
                if (translatedMatches)
                {
                    HighlightMatchesInPlace(item.TranslatedTextBlock, item.TranslatedText, query);
                }
                else if (item.HasHighlightedInlines)
                {
                    item.TranslatedTextBlock.Inlines.Clear();
                    item.TranslatedTextBlock.Text = item.TranslatedText;
                }
            }

            item.HasHighlightedInlines = true;
        }

        if (_emptySearchBanner is not null)
        {
            _emptySearchBanner.Visibility = query.Length > 0 && visibleTextCards == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        SearchCount.Text = _matches.Count == 0 ? "0/0" : $"1/{_matches.Count}";
        if (_matches.Count > 0) MoveToMatch(1);
    }

    private static void RestorePlainText(ReaderCardItem item)
    {
        if (item.SourceTextBlock is not null)
        {
            item.SourceTextBlock.Inlines.Clear();
            item.SourceTextBlock.Text = item.SourceText;
        }

        if (item.TranslatedTextBlock is not null)
        {
            item.TranslatedTextBlock.Inlines.Clear();
            item.TranslatedTextBlock.Text = item.TranslatedText;
        }

        item.HasHighlightedInlines = false;
    }

    private void HighlightMatchesInPlace(TextBlock paragraph, string text, string query)
    {
        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            paragraph.Inlines.Clear();
            paragraph.Text = text;
            return;
        }

        paragraph.Inlines.Clear();
        var start = 0;
        while (index >= 0)
        {
            if (index > start) paragraph.Inlines.Add(new Run(text[start..index]));
            var run = new Run(text.Substring(index, query.Length)) { Foreground = Brushes.Black, Background = Brushes.Khaki };
            paragraph.Inlines.Add(run);
            _matches.Add(run);
            start = index + query.Length;
            index = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
        }

        if (start < text.Length) paragraph.Inlines.Add(new Run(text[start..]));
    }

    private void MoveToMatch(int direction)
    {
        if (FlushReaderSearch() && direction >= 0) return;
        if (_matches.Count == 0) return;
        StopScrolling();
        if (_matchIndex >= 0) _matches[_matchIndex].Background = Brushes.Khaki;
        _matchIndex = (_matchIndex + direction + _matches.Count) % _matches.Count;
        var selected = _matches[_matchIndex];
        selected.Background = Brushes.Orange;
        SearchCount.Text = $"{_matchIndex + 1}/{_matches.Count}";
        Dispatcher.InvokeAsync(() =>
        {
            if (_matchIndex >= 0 && _matchIndex < _matches.Count && _matches[_matchIndex] == selected)
                selected.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void OnNextMatch(object sender, RoutedEventArgs e) => MoveToMatch(1);
    private void OnPreviousMatch(object sender, RoutedEventArgs e) => MoveToMatch(-1);
    private void OnClearSearch(object sender, RoutedEventArgs e) => ReaderSearchBox.Clear();

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HandleEscapeAction();
        }
        else if (_mode == OverlayRenderMode.InPlaceOverlay && e.Key == Key.Space)
            InPlaceLayer.Opacity = 0;
        else if (_mode == OverlayRenderMode.BilingualReader && e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ReaderSearchBox.Focus();
            ReaderSearchBox.SelectAll();
        }
        else if (_mode == OverlayRenderMode.BilingualReader && (e.Key == Key.F3 || (ReaderSearchBox.IsKeyboardFocused && e.Key == Key.Enter)))
            MoveToMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        else return;
        e.Handled = true;
    }

    private void OnWindowKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) InPlaceLayer.Opacity = 1;
    }

    private Button BlockAction(string label, string hint, Action action)
    {
        var button = new Button
        {
            Content = label, ToolTip = hint, Style = (Style)FindResource("MicroIconButtonStyle"),
            Margin = new Thickness(0, 0, 4, 0)
        };
        button.Click += (_, _) => action();
        return button;
    }

    private ContextMenu CreateBlockMenu(TranslatedBlock block)
    {
        var menu = new ContextMenu();
        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("复制原文", () => CopyToClipboardSafe(block.Source.SourceText, "已复制原文"));
        if (!block.IsSkipped && !block.IsPending && block.ErrorMessage == null)
            Add("复制译文", () => CopyToClipboardSafe(block.TranslatedText, "已复制译文"));
        Add("仅重译本段", () => RetranslateBlockRequested?.Invoke(this, block));
        Add("朗读本段", () => SpeakSingleBlockRequested?.Invoke(this, block));
        menu.Opened += (_, _) => _openContextMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(_openContextMenu, menu)) _openContextMenu = null; };
        return menu;
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (_document is not { } document) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出全文", FileName = "翻译结果", Filter = "纯文本 (*.txt)|*.txt|Markdown (*.md)|*.md",
            AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var text = ReadingExport.Format(document, _overlaySettings.ReaderLayout == ReaderLayout.TranslationOnly,
                Path.GetExtension(dialog.FileName).Equals(".md", StringComparison.OrdinalIgnoreCase));
            File.WriteAllText(dialog.FileName, text);
            ToastMessageRequested?.Invoke(this, "已导出全文");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ToastMessageRequested?.Invoke(this, $"导出失败，{ex.Message}");
        }
    }
}
