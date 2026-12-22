using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowsTranslation.App.Helpers;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfImage = System.Windows.Controls.Image;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace WindowsTranslation.App.Windows;

public partial class OverlayWindow : Window
{
    private TranslatedDocument? _document;
    private OverlaySettings _overlaySettings = new();
    private OverlayRenderMode _mode = OverlayRenderMode.InPlaceOverlay;
    private bool _clickThrough;
    private bool _sideBySideReader;
    private bool _suggestionDismissed;
    private string? _activeTtsBlockId;

    private readonly Dictionary<string, Border> _inPlaceBlockBorders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _readerBlockCards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, System.Windows.Media.Brush> _originalCardBorders = new(StringComparer.Ordinal);

    public event EventHandler<TranslatedBlock>? SpeakSingleBlockRequested;
    public event EventHandler<int>? PlayFromBlockIndexRequested;
    public event EventHandler<OverlayRenderMode>? ModeSwitchRequested;
    public event EventHandler? HideRequested;
    public event EventHandler<string>? ToastMessageRequested;

    public OverlayRenderMode CurrentMode => _mode;
    public bool IsClickThrough => _clickThrough;
    public TranslatedDocument? CurrentDocument => _document;
    public bool AllowClose { get; set; }

    public OverlayWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += (_, e) =>
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                HideRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        SizeChanged += (_, _) =>
        {
            if (_mode == OverlayRenderMode.InPlaceOverlay && _document is not null)
            {
                RenderInPlaceBlocks();
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Win32Interop.TryExcludeFromCapture(this);
        Win32Interop.SetToolWindowStyle(this);
        ApplyClickThroughState();
    }

    public void ApplySettings(OverlaySettings settings)
    {
        _overlaySettings = settings.Clone();
        if (_document is not null)
        {
            RenderCurrentMode();
        }
    }

    public void SetMode(OverlayRenderMode mode)
    {
        _mode = mode;
        ApplyWindowModeChrome();
        RenderCurrentMode();
    }

    public void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        ApplyClickThroughState();
    }

    public void DisplayDocument(TranslatedDocument document, OverlayRenderMode mode, OverlaySettings settings)
    {
        _document = document;
        _overlaySettings = settings.Clone();
        _mode = mode;
        _suggestionDismissed = false;

        PositionOverPixelBounds(document.Capture.ScreenBounds, document.Capture.Dpi);
        ApplyWindowModeChrome();
        RenderCurrentMode();

        if (!IsVisible)
        {
            Show();
        }

        Win32Interop.TryExcludeFromCapture(this);
        ApplyClickThroughState();
    }

    public void PositionOverPixelBounds(PixelRect bounds, WindowsTranslation.Core.Models.DpiScale dpi)
    {
        if (bounds.IsEmpty)
        {
            return;
        }

        if (IsLoaded && _mode == OverlayRenderMode.InPlaceOverlay && Win32Interop.TrySetWindowPhysicalBounds(this, bounds))
        {
            return;
        }

        var dip = bounds.ToDip(dpi);
        if (_mode == OverlayRenderMode.BilingualReader)
        {
            Width = Math.Max(520, dip.Width);
            Height = Math.Max(420, dip.Height);
        }
        else
        {
            Width = Math.Max(40, dip.Width);
            Height = Math.Max(30, dip.Height);
        }

        Left = dip.X;
        Top = dip.Y;
    }

    public void HighlightTtsBlock(string? blockId)
    {
        _activeTtsBlockId = blockId;
        var accentBrush = new SolidColorBrush(WpfColor.FromRgb(59, 130, 246));

        foreach (var (id, border) in _inPlaceBlockBorders)
        {
            if (string.Equals(id, blockId, StringComparison.Ordinal))
            {
                border.BorderBrush = accentBrush;
                border.BorderThickness = new Thickness(2.5);
            }
            else
            {
                border.BorderBrush = _originalCardBorders.TryGetValue("inplace:" + id, out var orig)
                    ? orig
                    : WpfBrushes.Transparent;
                border.BorderThickness = new Thickness(1);
            }
        }

        foreach (var (id, card) in _readerBlockCards)
        {
            if (string.Equals(id, blockId, StringComparison.Ordinal))
            {
                card.BorderBrush = accentBrush;
                card.BorderThickness = new Thickness(2);
                card.BringIntoView();
            }
            else
            {
                card.BorderBrush = _originalCardBorders.TryGetValue("reader:" + id, out var orig)
                    ? orig
                    : WpfBrushes.Transparent;
                card.BorderThickness = new Thickness(1);
            }
        }
    }

    private void ApplyWindowModeChrome()
    {
        if (_mode == OverlayRenderMode.InPlaceOverlay)
        {
            InPlaceLayer.Visibility = Visibility.Visible;
            BilingualLayer.Visibility = Visibility.Collapsed;
            ResizeMode = ResizeMode.NoResize;
            MinWidth = 40;
            MinHeight = 30;
        }
        else
        {
            InPlaceLayer.Visibility = Visibility.Collapsed;
            BilingualLayer.Visibility = Visibility.Visible;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            MinWidth = 480;
            MinHeight = 340;
        }

        ApplyClickThroughState();
    }

    private void ApplyClickThroughState()
    {
        if (!IsLoaded)
        {
            return;
        }

        var effectiveClickThrough = _clickThrough && _mode == OverlayRenderMode.InPlaceOverlay;
        Win32Interop.SetClickThrough(this, effectiveClickThrough);
    }

    private void RenderCurrentMode()
    {
        if (_document is null)
        {
            return;
        }

        if (_mode == OverlayRenderMode.InPlaceOverlay)
        {
            RenderInPlaceBlocks();
        }
        else
        {
            RenderBilingualReader();
        }

        HighlightTtsBlock(_activeTtsBlockId);
    }

    private void RenderInPlaceBlocks()
    {
        OverlayCanvas.Children.Clear();
        _inPlaceBlockBorders.Clear();

        if (_document is null)
        {
            return;
        }

        var showSuggestion = _document.Layout.RecommendBilingualReader
                             && _overlaySettings.AutoSuggestBilingualReader
                             && !_suggestionDismissed;
        RecommendBanner.Visibility = showSuggestion ? Visibility.Visible : Visibility.Collapsed;

        var canvasW = ActualWidth > 0 ? ActualWidth : Width;
        var canvasH = ActualHeight > 0 ? ActualHeight : Height;
        var imgW = _document.Layout.ImageWidth > 0 ? _document.Layout.ImageWidth : _document.Capture.PixelWidth;
        var imgH = _document.Layout.ImageHeight > 0 ? _document.Layout.ImageHeight : _document.Capture.PixelHeight;
        var dpiY = _document.Capture.Dpi.ScaleY > 0 ? _document.Capture.Dpi.ScaleY : 1.0;
        var alpha = (byte)Math.Round(Math.Clamp(_overlaySettings.OverlayOpacity, 0.4, 1.0) * 255);
        var fontFamily = new WpfFontFamily(string.IsNullOrWhiteSpace(_overlaySettings.ReaderFontFamily)
            ? "Microsoft YaHei UI"
            : _overlaySettings.ReaderFontFamily);

        foreach (var block in _document.Blocks.OrderBy(b => b.Source.ReadingOrder))
        {
            if (block.Source.Kind == DocumentBlockKind.ImageRegion || !block.Source.IsTranslatable)
            {
                continue;
            }

            var displayText = string.IsNullOrWhiteSpace(block.TranslatedText)
                ? block.Source.SourceText
                : block.TranslatedText;

            var rect = OverlayGeometryHelper.ToCanvasDipRect(block.Source.Bounds, imgW, imgH, canvasW, canvasH);
            if (rect.IsEmpty)
            {
                continue;
            }

            var bgColor = OverlayGeometryHelper.ToWpfColor(block.Source.BackgroundColor, alpha);
            var safeFgRgb = OverlayGeometryHelper.EnsureReadableForeground(
                block.Source.BackgroundColor,
                block.Source.ForegroundColor);
            var fgBrush = new SolidColorBrush(OverlayGeometryHelper.ToWpfColor(safeFgRgb));
            var subtleBorder = new SolidColorBrush(block.Source.BackgroundColor.IsDark
                ? WpfColor.FromArgb(65, 255, 255, 255)
                : WpfColor.FromArgb(45, 0, 0, 0));

            if (!string.IsNullOrWhiteSpace(block.ErrorMessage))
            {
                subtleBorder = new SolidColorBrush(WpfColor.FromArgb(200, 239, 68, 68));
            }

            var fontSize = OverlayGeometryHelper.EstimateFittedFontSize(
                displayText,
                rect.Width,
                rect.Height,
                block.Source.EstimatedFontSizePx,
                dpiY,
                block.Source.Kind);

            var container = new Grid();
            var textBlock = new TextBlock
            {
                Text = displayText,
                Foreground = fgBrush,
                FontFamily = fontFamily,
                FontSize = fontSize,
                FontWeight = block.Source.IsBold || block.Source.Kind == DocumentBlockKind.Heading
                    ? FontWeights.SemiBold
                    : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                LineHeight = fontSize * 1.26,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            container.Children.Add(textBlock);

            var microBar = new StackPanel
            {
                Orientation = WpfOrientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -10, 2, 0),
                Visibility = Visibility.Collapsed
            };

            var capturedBlock = block;
            var speakBtn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("MicroIconButtonStyle"),
                Content = "🔊",
                ToolTip = "朗读此段",
                Margin = new Thickness(0, 0, 3, 0)
            };
            speakBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                SpeakSingleBlockRequested?.Invoke(this, capturedBlock);
            };

            var copyBtn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("MicroIconButtonStyle"),
                Content = "复制",
                ToolTip = "复制译文"
            };
            copyBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                CopyToClipboardSafe(displayText, "已复制该段译文");
            };

            microBar.Children.Add(speakBtn);
            microBar.Children.Add(copyBtn);
            container.Children.Add(microBar);

            var tooltipText = string.IsNullOrWhiteSpace(block.ErrorMessage)
                ? $"原文：\n{block.Source.SourceText}\n\n译文：\n{displayText}"
                : $"原文：\n{block.Source.SourceText}\n\n错误：{block.ErrorMessage}";

            var border = new Border
            {
                Width = rect.Width,
                MinHeight = rect.Height,
                MaxHeight = Math.Max(rect.Height * 1.45, rect.Height + 28),
                Background = new SolidColorBrush(bgColor),
                BorderBrush = subtleBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 2, 4, 2),
                Child = container,
                ToolTip = tooltipText
            };

            border.MouseEnter += (_, _) => microBar.Visibility = Visibility.Visible;
            border.MouseLeave += (_, _) => microBar.Visibility = Visibility.Collapsed;

            Canvas.SetLeft(border, rect.X);
            Canvas.SetTop(border, rect.Y);
            OverlayCanvas.Children.Add(border);

            _inPlaceBlockBorders[block.Source.Id] = border;
            _originalCardBorders["inplace:" + block.Source.Id] = subtleBorder;
        }
    }

    private void RenderBilingualReader()
    {
        ReaderContentPanel.Children.Clear();
        _readerBlockCards.Clear();

        if (_document is null)
        {
            return;
        }

        var isDark = _document.Layout.IsDarkTheme;
        var pageBg = isDark ? WpfColor.FromArgb(245, 22, 25, 34) : WpfColor.FromArgb(248, 250, 251, 253);
        var headerBg = isDark ? WpfColor.FromRgb(29, 34, 46) : WpfColor.FromRgb(241, 245, 249);
        var cardBg = isDark ? WpfColor.FromRgb(33, 38, 52) : WpfColor.FromRgb(255, 255, 255);
        var borderColor = isDark ? WpfColor.FromArgb(55, 255, 255, 255) : WpfColor.FromRgb(226, 232, 240);
        var primaryInk = isDark ? WpfColor.FromRgb(241, 245, 249) : WpfColor.FromRgb(15, 23, 42);
        var secondaryInk = isDark ? WpfColor.FromRgb(148, 163, 184) : WpfColor.FromRgb(100, 116, 139);

        BilingualLayer.Background = new SolidColorBrush(pageBg);
        BilingualLayer.BorderBrush = new SolidColorBrush(borderColor);
        ReaderHeaderBorder.Background = new SolidColorBrush(headerBg);
        ReaderHeaderBorder.BorderBrush = new SolidColorBrush(borderColor);
        ReaderTitleText.Foreground = new SolidColorBrush(primaryInk);
        ReaderStatsText.Foreground = new SolidColorBrush(secondaryInk);
        ReaderWarningText.Foreground = new SolidColorBrush(primaryInk);

        var title = string.IsNullOrWhiteSpace(_document.Capture.TargetWindowTitle)
            ? "区域翻译结果"
            : _document.Capture.TargetWindowTitle;
        ReaderTitleText.Text = title;

        var translatableCount = _document.Blocks.Count(b => b.Source.IsTranslatable);
        ReaderStatsText.Text =
            $"共 {translatableCount} 段 · 目标语言 {_document.TargetLanguage} · 缓存命中 {_document.CacheHits} · API 调用 {_document.ApiCalls}";

        if (!string.IsNullOrWhiteSpace(_document.Warning))
        {
            ReaderWarningBanner.Visibility = Visibility.Visible;
            ReaderWarningText.Text = $"提示：{_document.Warning}";
        }
        else
        {
            ReaderWarningBanner.Visibility = Visibility.Collapsed;
        }

        var query = ReaderSearchBox.Text?.Trim() ?? string.Empty;
        var fontFamily = new WpfFontFamily(string.IsNullOrWhiteSpace(_overlaySettings.ReaderFontFamily)
            ? "Microsoft YaHei UI"
            : _overlaySettings.ReaderFontFamily);

        var orderedBlocks = _document.Blocks.OrderBy(b => b.Source.ReadingOrder).ToList();
        var cardBorderBrush = new SolidColorBrush(borderColor);
        var primaryBrush = new SolidColorBrush(primaryInk);
        var secondaryBrush = new SolidColorBrush(secondaryInk);

        for (var i = 0; i < orderedBlocks.Count; i++)
        {
            var block = orderedBlocks[i];
            if (block.Source.Kind == DocumentBlockKind.ImageRegion)
            {
                if (!string.IsNullOrEmpty(query) || block.Source.CroppedImagePng is null || block.Source.CroppedImagePng.Length == 0)
                {
                    continue;
                }

                var imgCard = BuildImageCard(block.Source.CroppedImagePng, cardBg, cardBorderBrush);
                if (imgCard is not null)
                {
                    ReaderContentPanel.Children.Add(imgCard);
                }

                continue;
            }

            if (!block.Source.IsTranslatable)
            {
                continue;
            }

            var translated = string.IsNullOrWhiteSpace(block.TranslatedText)
                ? block.Source.SourceText
                : block.TranslatedText;

            if (!string.IsNullOrEmpty(query)
                && !block.Source.SourceText.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !translated.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var blockIndex = i;
            var card = BuildTextCard(
                block,
                blockIndex,
                translated,
                fontFamily,
                cardBg,
                cardBorderBrush,
                primaryBrush,
                secondaryBrush);

            ReaderContentPanel.Children.Add(card);
            _readerBlockCards[block.Source.Id] = card;
            _originalCardBorders["reader:" + block.Source.Id] = cardBorderBrush;
        }
    }

    private Border BuildTextCard(
        TranslatedBlock block,
        int blockIndex,
        string translatedText,
        WpfFontFamily fontFamily,
        WpfColor cardBg,
        System.Windows.Media.Brush cardBorderBrush,
        System.Windows.Media.Brush primaryBrush,
        System.Windows.Media.Brush secondaryBrush)
    {
        var isHeading = block.Source.Kind == DocumentBlockKind.Heading;
        var isList = block.Source.Kind == DocumentBlockKind.ListItem;

        var translatedSize = isHeading ? 18.0 : 14.5;
        var sourceSize = isHeading ? 13.5 : 12.5;

        var sourceTb = new TextBlock
        {
            Text = (isList ? "• " : string.Empty) + block.Source.SourceText,
            Foreground = secondaryBrush,
            FontFamily = fontFamily,
            FontSize = sourceSize,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = sourceSize * 1.45
        };

        var translatedTb = new TextBlock
        {
            Text = (isList ? "• " : string.Empty) + translatedText,
            Foreground = primaryBrush,
            FontFamily = fontFamily,
            FontSize = translatedSize,
            FontWeight = isHeading || block.Source.IsBold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = translatedSize * 1.5
        };

        UIElement bodyContent;
        if (_sideBySideReader)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            Grid.SetColumn(sourceTb, 0);
            Grid.SetColumn(translatedTb, 2);
            grid.Children.Add(sourceTb);
            grid.Children.Add(translatedTb);
            bodyContent = grid;
        }
        else
        {
            var stack = new StackPanel();
            translatedTb.Margin = new Thickness(0, 0, 0, 5);
            stack.Children.Add(translatedTb);
            stack.Children.Add(sourceTb);
            bodyContent = stack;
        }

        var actionRow = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };

        if (!string.IsNullOrWhiteSpace(block.ErrorMessage))
        {
            actionRow.Children.Add(new TextBlock
            {
                Text = $"⚠ {block.ErrorMessage}",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(239, 68, 68)),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });
        }

        var speakBtn = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("DialogSecondaryButtonStyle"),
            Content = "🔊 朗读此段",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 6, 0)
        };
        speakBtn.Click += (_, _) => SpeakSingleBlockRequested?.Invoke(this, block);

        var playFromHereBtn = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("DialogSecondaryButtonStyle"),
            Content = "▶ 从此处连播",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 6, 0)
        };
        playFromHereBtn.Click += (_, _) => PlayFromBlockIndexRequested?.Invoke(this, blockIndex);

        var copyBtn = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("DialogSecondaryButtonStyle"),
            Content = "复制译文",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 6, 0)
        };
        copyBtn.Click += (_, _) => CopyToClipboardSafe(translatedText, "已复制译文");

        var copyBilingualBtn = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("DialogSecondaryButtonStyle"),
            Content = "复制双语",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11.5
        };
        copyBilingualBtn.Click += (_, _) =>
            CopyToClipboardSafe($"{block.Source.SourceText}\n{translatedText}", "已复制双语段落");

        actionRow.Children.Add(speakBtn);
        actionRow.Children.Add(playFromHereBtn);
        actionRow.Children.Add(copyBtn);
        actionRow.Children.Add(copyBilingualBtn);

        var outerStack = new StackPanel();
        outerStack.Children.Add(bodyContent);
        outerStack.Children.Add(actionRow);

        return new Border
        {
            Background = new SolidColorBrush(cardBg),
            BorderBrush = cardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 10),
            Margin = new Thickness(0, 0, 0, 10),
            Child = outerStack
        };
    }

    private static Border? BuildImageCard(byte[] pngBytes, WpfColor cardBg, System.Windows.Media.Brush borderBrush)
    {
        try
        {
            using var ms = new MemoryStream(pngBytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();

            var image = new WpfImage
            {
                Source = bitmap,
                MaxHeight = 320,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };

            return new Border
            {
                Background = new SolidColorBrush(cardBg),
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10),
                Child = image
            };
        }
        catch
        {
            return null;
        }
    }

    private void CopyToClipboardSafe(string text, string feedback)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            ToastMessageRequested?.Invoke(this, feedback);
        }
        catch
        {
            ToastMessageRequested?.Invoke(this, "剪贴板忙，复制失败");
        }
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnReaderHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is DependencyObject dep)
        {
            while (dep is not null)
            {
                if (dep is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.TextBox)
                {
                    return;
                }

                dep = VisualTreeHelper.GetParent(dep);
            }

            try
            {
                DragMove();
            }
            catch
            {
                // Ignore interrupted drag.
            }
        }
    }

    private void OnReaderSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_mode == OverlayRenderMode.BilingualReader)
        {
            RenderBilingualReader();
            HighlightTtsBlock(_activeTtsBlockId);
        }
    }

    private void OnToggleReaderLayoutClick(object sender, RoutedEventArgs e)
    {
        _sideBySideReader = !_sideBySideReader;
        LayoutStyleButton.Content = _sideBySideReader ? "左右对照" : "上下对照";
        RenderBilingualReader();
        HighlightTtsBlock(_activeTtsBlockId);
    }

    private void OnReaderPlayAllClick(object sender, RoutedEventArgs e) =>
        PlayFromBlockIndexRequested?.Invoke(this, 0);

    private void OnCopyAllTranslationsClick(object sender, RoutedEventArgs e)
    {
        if (_document is null) return;
        var all = string.Join(
            Environment.NewLine + Environment.NewLine,
            _document.Blocks
                .OrderBy(b => b.Source.ReadingOrder)
                .Where(b => b.Source.IsTranslatable)
                .Select(b => string.IsNullOrWhiteSpace(b.TranslatedText) ? b.Source.SourceText : b.TranslatedText));
        CopyToClipboardSafe(all, "已复制全部译文");
    }

    private void OnSwitchToInPlaceClick(object sender, RoutedEventArgs e) =>
        ModeSwitchRequested?.Invoke(this, OverlayRenderMode.InPlaceOverlay);

    private void OnHideOverlayClick(object sender, RoutedEventArgs e) =>
        HideRequested?.Invoke(this, EventArgs.Empty);

    private void OnAcceptBilingualSuggestionClick(object sender, RoutedEventArgs e)
    {
        RecommendBanner.Visibility = Visibility.Collapsed;
        ModeSwitchRequested?.Invoke(this, OverlayRenderMode.BilingualReader);
    }

    private void OnDismissBilingualSuggestionClick(object sender, RoutedEventArgs e)
    {
        _suggestionDismissed = true;
        RecommendBanner.Visibility = Visibility.Collapsed;
    }
}
