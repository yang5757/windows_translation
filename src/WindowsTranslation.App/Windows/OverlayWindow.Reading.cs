using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsTranslation.Core.Models;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace WindowsTranslation.App.Windows;

public partial class OverlayWindow
{
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly List<Run> _matches = [];
    private readonly Dictionary<(nint, ulong), double> _positions = [];
    private int _matchIndex = -1;
    public event EventHandler? ReadingPreferencesChanged;
    public event EventHandler<TranslatedBlock>? RetranslateBlockRequested;

    private void InitializeReadingControls()
    {
        _scrollTimer.Tick += (_, _) =>
        {
            var reader = ReaderScrollViewer;
            if (reader.VerticalOffset >= reader.ScrollableHeight) StopScrolling();
            else reader.ScrollToVerticalOffset(reader.VerticalOffset + 1);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopScrolling();
        };
        Deactivated += (_, _) => InPlaceLayer.Opacity = 1;
        ReaderScrollViewer.PreviewMouseWheel += (_, _) => StopScrolling();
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

    private void HighlightMatches(TextBlock paragraph)
    {
        var query = ReaderSearchBox.Text.Trim();
        if (query.Length == 0) return;
        var text = paragraph.Text;
        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return;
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
            if (_mode == OverlayRenderMode.BilingualReader && ReaderSearchBox.Text.Length > 0) ReaderSearchBox.Clear();
            else HideRequested?.Invoke(this, EventArgs.Empty);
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
