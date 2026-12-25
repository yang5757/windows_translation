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
    private static readonly SolidColorBrush TtsAccentBrush = CreateFrozenBrush(WpfColor.FromRgb(59, 130, 246));
    private static readonly SolidColorBrush TtsReaderActiveBgBrush = CreateFrozenBrush(WpfColor.FromArgb(30, 59, 130, 246));

    private sealed class ReaderCardItem(
        Border card,
        TextBlock? sourceTextBlock,
        TextBlock? translatedTextBlock,
        string sourceText,
        string translatedText,
        bool showSource,
        bool hasTranslation,
        bool isImage)
    {
        public Border Card { get; } = card;
        public TextBlock? SourceTextBlock { get; } = sourceTextBlock;
        public TextBlock? TranslatedTextBlock { get; } = translatedTextBlock;
        public string SourceText { get; } = sourceText;
        public string TranslatedText { get; } = translatedText;
        public bool ShowSource { get; } = showSource;
        public bool HasTranslation { get; } = hasTranslation;
        public bool IsImage { get; } = isImage;
        public bool HasHighlightedInlines { get; set; }
    }

    private TranslatedDocument? _document;
    private OverlaySettings _overlaySettings = new();
    private OverlayRenderMode _mode = OverlayRenderMode.InPlaceOverlay;
    private bool _clickThrough;
    private bool _suggestionDismissed;
    private Rect? _readerBounds;
    private PixelRect _targetBounds;
    private WindowsTranslation.Core.Models.DpiScale _targetDpi;
    private string? _activeTtsBlockId;
    private string? _highlightedInPlaceBlockId;
    private string? _highlightedReaderBlockId;

    private readonly Dictionary<string, Border> _inPlaceBlockBorders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _readerBlockCards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, System.Windows.Media.Brush> _inPlaceOriginalBorders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, System.Windows.Media.Brush> _readerOriginalBorders = new(StringComparer.Ordinal);
    private readonly List<ReaderCardItem> _readerCards = [];
    private TextBlock? _emptySearchBanner;

    private static SolidColorBrush CreateFrozenBrush(WpfColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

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
        InitializeReadingControls();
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
        _overlaySettings = settings;
        if (_document is not null)
        {
            RenderCurrentMode();
        }
    }

    public void SetMode(OverlayRenderMode mode)
    {
        if (mode == _mode) return;
        StopScrolling();
        InPlaceLayer.Opacity = 1;
        if (_mode == OverlayRenderMode.BilingualReader && IsLoaded)
            _readerBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
        _mode = mode;
        ApplyWindowModeChrome();
        if (_document != null)
        {
            if (mode == OverlayRenderMode.BilingualReader && _readerBounds is { } reader)
            {
                Left = reader.Left;
                Top = reader.Top;
                Width = reader.Width;
                Height = reader.Height;
            }
            else
            {
                PositionOverPixelBounds(_targetBounds, _targetDpi);
            }
        }
        RenderCurrentMode();
    }

    public void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        ApplyClickThroughState();
    }

    public void UpdateBlockTranslation(TranslatedDocument document)
    {
        _document = document;
        RenderCurrentMode();
    }

    public void UpdatePartialDocument(TranslatedDocument document)
    {
        var scrollOffset = ReaderScrollViewer.VerticalOffset;
        _document = document;
        RenderCurrentMode();
        if (_mode == OverlayRenderMode.BilingualReader)
        {
            ReaderScrollViewer.ScrollToVerticalOffset(scrollOffset);
        }
    }

    public void ClearDocument()
    {
        RememberReadingPosition();
        StopScrolling();
        _searchDebounceTimer.Stop();
        _matches.Clear();
        _matchIndex = -1;
        _document = null;
        _readerBounds = null;
        _highlightedInPlaceBlockId = null;
        _highlightedReaderBlockId = null;
        _inPlaceBlockBorders.Clear();
        _readerBlockCards.Clear();
        _inPlaceOriginalBorders.Clear();
        _readerOriginalBorders.Clear();
        _readerCards.Clear();
        _emptySearchBanner = null;
        ReaderContentPanel.Children.Clear();
        OverlayCanvas.Children.Clear();
        ReaderSearchBox.Clear();
        ReaderScrollViewer.ScrollToTop();
    }

    public void DisplayDocument(TranslatedDocument document, OverlayRenderMode mode, OverlaySettings settings, bool preserveView = false)
    {
        if (!preserveView) ClearDocument();
        _document = document;
        _overlaySettings = settings;
        _mode = mode;
        _suggestionDismissed = false;

        ApplyWindowModeChrome();
        PositionOverPixelBounds(document.Capture.ScreenBounds, document.Capture.Dpi, preserveView);
        RenderCurrentMode();
        if (!preserveView) RestoreReadingPosition();

        if (!IsVisible)
        {
            Show();
        }

        Win32Interop.TryExcludeFromCapture(this);
        ApplyClickThroughState();
    }

    public void PositionOverPixelBounds(PixelRect bounds, WindowsTranslation.Core.Models.DpiScale dpi, bool preserveReader = false)
    {
        if (bounds.IsEmpty)
        {
            return;
        }

        _targetBounds = bounds;
        _targetDpi = dpi;
        if (preserveReader && _mode == OverlayRenderMode.BilingualReader) return;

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

        if (_highlightedInPlaceBlockId is not null
            && !string.Equals(_highlightedInPlaceBlockId, blockId, StringComparison.Ordinal)
            && _inPlaceBlockBorders.TryGetValue(_highlightedInPlaceBlockId, out var prevInPlace))
        {
            prevInPlace.BorderBrush = _inPlaceOriginalBorders.TryGetValue(_highlightedInPlaceBlockId, out var orig)
                ? orig
                : WpfBrushes.Transparent;
            prevInPlace.BorderThickness = new Thickness(1);
        }

        if (blockId is not null && _inPlaceBlockBorders.TryGetValue(blockId, out var activeInPlace))
        {
            activeInPlace.BorderBrush = TtsAccentBrush;
            activeInPlace.BorderThickness = new Thickness(2.5);
            _highlightedInPlaceBlockId = blockId;
        }
        else
        {
            _highlightedInPlaceBlockId = null;
        }

        if (_highlightedReaderBlockId is not null
            && !string.Equals(_highlightedReaderBlockId, blockId, StringComparison.Ordinal)
            && _readerBlockCards.TryGetValue(_highlightedReaderBlockId, out var prevReader))
        {
            prevReader.BorderBrush = _readerOriginalBorders.TryGetValue(_highlightedReaderBlockId, out var orig)
                ? orig
                : WpfBrushes.Transparent;
            prevReader.BorderThickness = new Thickness(3, 0, 0, 0);
            prevReader.Background = WpfBrushes.Transparent;
        }

        if (blockId is not null && _readerBlockCards.TryGetValue(blockId, out var activeReader))
        {
            activeReader.BorderBrush = TtsAccentBrush;
            activeReader.BorderThickness = new Thickness(3, 0, 0, 0);
            activeReader.Background = TtsReaderActiveBgBrush;
            if (activeReader.Visibility == Visibility.Visible)
            {
                activeReader.BringIntoView();
            }

            _highlightedReaderBlockId = blockId;
        }
        else
        {
            _highlightedReaderBlockId = null;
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
        _inPlaceOriginalBorders.Clear();
        _highlightedInPlaceBlockId = null;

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

        var hasProseContent = _document.Blocks.Any(b =>
            b.Source.Kind is DocumentBlockKind.Heading or DocumentBlockKind.Paragraph or DocumentBlockKind.ListItem);

        foreach (var block in _document.Blocks.OrderBy(b => b.Source.ReadingOrder))
        {
            if (block.Source.Kind == DocumentBlockKind.ImageRegion
                || !block.Source.IsTranslatable
                || ShouldSkipReaderNoise(block.Source, hasProseContent))
            {
                continue;
            }

            var displayText = string.IsNullOrWhiteSpace(block.TranslatedText)
                ? block.Source.SourceText
                : block.TranslatedText;

            if (string.IsNullOrWhiteSpace(block.ErrorMessage)
                && string.Equals(displayText.Trim(), block.Source.SourceText.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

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
            var hoverBorder = new SolidColorBrush(block.Source.BackgroundColor.IsDark
                ? WpfColor.FromArgb(80, 255, 255, 255)
                : WpfColor.FromArgb(55, 0, 0, 0));
            var subtleBorder = !string.IsNullOrWhiteSpace(block.ErrorMessage)
                ? new SolidColorBrush(WpfColor.FromArgb(200, 239, 68, 68))
                : WpfBrushes.Transparent;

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
                VerticalAlignment = VerticalAlignment.Top,
                LineHeight = fontSize * 1.18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            container.Children.Add(textBlock);
            textBlock.Measure(new System.Windows.Size(Math.Max(1, rect.Width - 8), double.PositiveInfinity));
            var needsSpace = textBlock.DesiredSize.Height > rect.Height - 4;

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
                IsEnabled = block.ErrorMessage is null,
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
                MaxHeight = Math.Max(rect.Height * 1.65, rect.Height + 36),
                Background = new SolidColorBrush(bgColor),
                BorderBrush = subtleBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(3, 1, 3, 1),
                Child = container,
                ContextMenu = CreateBlockMenu(block),
                ToolTip = new TextBlock { Text = tooltipText, MaxWidth = 480, TextWrapping = TextWrapping.Wrap, FontSize = 14 }
            };

            ToolTipService.SetInitialShowDelay(border, 320);
            ToolTipService.SetShowDuration(border, 60000);
            var capturedBlockId = block.Source.Id;
            border.MouseEnter += (_, _) =>
            {
                if (rect.Width >= 90 && canvasH - rect.Y > 54)
                {
                    microBar.Margin = new Thickness(0, 0, 2, 0);
                    microBar.Visibility = Visibility.Visible;
                    textBlock.Margin = new Thickness(0, 23, 0, 0);
                }
                Canvas.SetZIndex(border, 5);
                if (needsSpace)
                {
                    border.Width = Math.Min(Math.Max(rect.Width, 320), Math.Max(rect.Width, canvasW - rect.X));
                    border.MaxHeight = Math.Max(rect.Height, canvasH - rect.Y);
                    textBlock.FontSize = Math.Max(fontSize, 14);
                    textBlock.LineHeight = textBlock.FontSize * 1.4;
                }
                if (!string.Equals(_activeTtsBlockId, capturedBlockId, StringComparison.Ordinal))
                {
                    border.BorderBrush = hoverBorder;
                }
            };
            border.MouseLeave += (_, _) =>
            {
                Canvas.SetZIndex(border, 0);
                border.Width = rect.Width;
                border.MaxHeight = Math.Max(rect.Height * 1.65, rect.Height + 36);
                textBlock.FontSize = fontSize;
                textBlock.LineHeight = fontSize * 1.18;
                textBlock.Margin = default;
                microBar.Visibility = Visibility.Collapsed;
                if (!string.Equals(_activeTtsBlockId, capturedBlockId, StringComparison.Ordinal))
                {
                    border.BorderBrush = subtleBorder;
                }
            };

            Canvas.SetLeft(border, rect.X);
            Canvas.SetTop(border, rect.Y);
            OverlayCanvas.Children.Add(border);

            _inPlaceBlockBorders[block.Source.Id] = border;
            _inPlaceOriginalBorders[block.Source.Id] = subtleBorder;
        }
    }

    private void RenderBilingualReader()
    {
        _searchDebounceTimer.Stop();
        ReaderContentPanel.Children.Clear();
        _readerBlockCards.Clear();
        _readerOriginalBorders.Clear();
        _readerCards.Clear();
        _emptySearchBanner = null;
        _highlightedReaderBlockId = null;

        if (_document is null)
        {
            return;
        }

        _matches.Clear();
        _matchIndex = -1;
        LayoutStyleButton.Content = _overlaySettings.ReaderLayout switch
        {
            ReaderLayout.Parallel => "左右对照",
            ReaderLayout.TranslationOnly => "仅译文",
            _ => "上下对照"
        };
        ReaderContentPanel.MaxWidth = _overlaySettings.ReaderWidth;
        var isDark = _overlaySettings.ReaderTheme == ReaderTheme.Dark
            || (_overlaySettings.ReaderTheme == ReaderTheme.Automatic && _document.Layout.IsDarkTheme);
        var sampledBg = _overlaySettings.ReaderTheme switch
        {
            ReaderTheme.Dark => new ColorRgb(21, 28, 42),
            ReaderTheme.Light => ColorRgb.White,
            _ => _document.Layout.PageBackgroundColor
        };
        var pageBg = isDark
            ? WpfColor.FromArgb(248, sampledBg.R, sampledBg.G, sampledBg.B)
            : WpfColor.FromArgb(250, Math.Max((byte)245, sampledBg.R), Math.Max((byte)245, sampledBg.G), Math.Max((byte)247, sampledBg.B));
        var headerBg = isDark
            ? WpfColor.FromRgb((byte)Math.Min(255, sampledBg.R + 18), (byte)Math.Min(255, sampledBg.G + 20), (byte)Math.Min(255, sampledBg.B + 26))
            : WpfColor.FromRgb(244, 246, 250);
        var hoverBg = isDark
            ? WpfColor.FromArgb(24, 255, 255, 255)
            : WpfColor.FromArgb(14, 15, 23, 42);
        var borderColor = isDark ? WpfColor.FromArgb(38, 255, 255, 255) : WpfColor.FromRgb(226, 232, 240);
        var primaryInk = isDark ? WpfColor.FromRgb(245, 247, 250) : WpfColor.FromRgb(15, 23, 42);
        var sourceInk = isDark ? WpfColor.FromRgb(228, 231, 235) : WpfColor.FromRgb(30, 41, 59);
        var secondaryInk = isDark ? WpfColor.FromRgb(148, 163, 184) : WpfColor.FromRgb(100, 116, 139);

        var pageBrush = CreateFrozenBrush(pageBg);
        var headerBrush = CreateFrozenBrush(headerBg);
        var borderBrush = CreateFrozenBrush(borderColor);
        var primaryBrush = CreateFrozenBrush(primaryInk);
        var sourceBrush = CreateFrozenBrush(sourceInk);
        var secondaryBrush = CreateFrozenBrush(secondaryInk);
        var hoverBrush = CreateFrozenBrush(hoverBg);
        var searchBoxBgBrush = CreateFrozenBrush(isDark ? WpfColor.FromRgb(26, 30, 38) : WpfColor.FromRgb(255, 255, 255));
        var toolbarBgBrush = CreateFrozenBrush(isDark ? WpfColor.FromArgb(230, 24, 28, 38) : WpfColor.FromArgb(238, 248, 250, 252));
        var toolbarBorderBrush = CreateFrozenBrush(isDark ? WpfColor.FromArgb(65, 255, 255, 255) : WpfColor.FromRgb(203, 213, 225));
        var errorBrush = CreateFrozenBrush(WpfColor.FromRgb(239, 68, 68));

        BilingualLayer.Background = pageBrush;
        BilingualLayer.BorderBrush = borderBrush;
        ReaderHeaderBorder.Background = headerBrush;
        ReaderHeaderBorder.BorderBrush = borderBrush;
        ReaderTitleText.Foreground = primaryBrush;
        ReaderStatsText.Foreground = secondaryBrush;
        ReaderWarningText.Foreground = primaryBrush;
        ReaderSearchBox.Background = searchBoxBgBrush;
        ReaderSearchBox.Foreground = primaryBrush;
        ReaderSearchBox.CaretBrush = primaryBrush;
        ReaderSearchBox.BorderBrush = borderBrush;

        var title = string.IsNullOrWhiteSpace(_document.Capture.TargetWindowTitle)
            ? "区域翻译结果"
            : _document.Capture.TargetWindowTitle;
        ReaderTitleText.Text = title;

        var orderedBlocks = _document.Blocks.OrderBy(b => b.Source.ReadingOrder).ToList();
        var hasProseContent = orderedBlocks.Any(b =>
            b.Source.Kind is DocumentBlockKind.Heading or DocumentBlockKind.Paragraph or DocumentBlockKind.ListItem);
        var visibleTranslatableCount = orderedBlocks.Count(b =>
            b.Source.IsTranslatable && !ShouldSkipReaderNoise(b.Source, hasProseContent));
        ReaderStatsText.Text = _document.IsPartial
            ? $"翻译中 · 共 {visibleTranslatableCount} 段 · {_document.TargetLanguage} · 缓存 {_document.CacheHits} · API {_document.ApiCalls}"
            : $"共 {visibleTranslatableCount} 段 · {_document.TargetLanguage} · 缓存 {_document.CacheHits} · API {_document.ApiCalls}";

        if (!string.IsNullOrWhiteSpace(_document.Warning))
        {
            ReaderWarningBanner.Visibility = Visibility.Visible;
            ReaderWarningText.Text = $"提示：{_document.Warning}";
        }
        else
        {
            ReaderWarningBanner.Visibility = Visibility.Collapsed;
        }

        var fontFamily = new WpfFontFamily(string.IsNullOrWhiteSpace(_overlaySettings.ReaderFontFamily)
            ? "Microsoft YaHei UI"
            : _overlaySettings.ReaderFontFamily);

        for (var i = 0; i < orderedBlocks.Count; i++)
        {
            var block = orderedBlocks[i];
            if (block.Source.Kind == DocumentBlockKind.ImageRegion)
            {
                if (block.Source.CroppedImagePng is null || block.Source.CroppedImagePng.Length == 0)
                {
                    continue;
                }

                var imgCard = BuildImageCard(block.Source.CroppedImagePng, borderBrush);
                if (imgCard is not null)
                {
                    ReaderContentPanel.Children.Add(imgCard);
                    _readerCards.Add(new ReaderCardItem(
                        imgCard, null, null, string.Empty, string.Empty, false, false, isImage: true));
                }

                continue;
            }

            if (!block.Source.IsTranslatable || ShouldSkipReaderNoise(block.Source, hasProseContent))
            {
                continue;
            }

            var item = BuildTextCard(
                block,
                i,
                block.TranslatedText,
                fontFamily,
                primaryBrush,
                sourceBrush,
                hoverBrush,
                toolbarBgBrush,
                toolbarBorderBrush,
                errorBrush);

            ReaderContentPanel.Children.Add(item.Card);
            _readerCards.Add(item);
            _readerBlockCards[block.Source.Id] = item.Card;
            _readerOriginalBorders[block.Source.Id] = WpfBrushes.Transparent;
        }

        _emptySearchBanner = new TextBlock
        {
            Text = "没有匹配的段落。请更换关键词或清空搜索框。",
            Foreground = primaryBrush,
            Margin = new Thickness(10),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        ReaderContentPanel.Children.Add(_emptySearchBanner);

        ApplyReaderSearchFilter();
    }

    private static bool ShouldSkipReaderNoise(DocumentBlock block, bool hasProseContent)
    {
        if (!hasProseContent)
        {
            return false;
        }

        var text = block.SourceText.Trim();
        if (text.Length == 0)
        {
            return true;
        }

        var letters = 0;
        foreach (var ch in text)
        {
            if (char.IsLetter(ch))
            {
                letters++;
            }
        }

        // Skip pure punctuation / ellipsis / stray symbol blocks even if misclassified as Paragraph.
        if (letters == 0 && text.Length <= 6)
        {
            return true;
        }

        if (block.Kind != DocumentBlockKind.UiLabel)
        {
            return false;
        }

        // Skip single-token social handles like @username and tiny UI metric badges (e.g. "26", "839", "me").
        if (text.StartsWith('@') && !text.Contains(' '))
        {
            return true;
        }

        return text.Length <= 3 || (letters <= 2 && text.Length <= 10);
    }

    private static string FormatListText(string text, bool isList)
    {
        if (!isList)
        {
            return text;
        }

        var trimmed = text.TrimStart();
        if (trimmed.StartsWith("•", StringComparison.Ordinal)
            || trimmed.StartsWith("-", StringComparison.Ordinal)
            || trimmed.StartsWith("*", StringComparison.Ordinal)
            || (trimmed.Length >= 2 && char.IsDigit(trimmed[0]) && (trimmed[1] is '.' or ')' or '、' || (trimmed.Length >= 3 && char.IsDigit(trimmed[1]) && trimmed[2] is '.' or ')' or '、'))))
        {
            return trimmed;
        }

        return "• " + trimmed;
    }

    private ReaderCardItem BuildTextCard(
        TranslatedBlock block,
        int blockIndex,
        string translatedText,
        WpfFontFamily fontFamily,
        System.Windows.Media.Brush primaryBrush,
        System.Windows.Media.Brush sourceBrush,
        System.Windows.Media.Brush hoverBrush,
        System.Windows.Media.Brush toolbarBgBrush,
        System.Windows.Media.Brush toolbarBorderBrush,
        System.Windows.Media.Brush errorBrush)
    {
        var isHeading = block.Source.Kind == DocumentBlockKind.Heading;
        var isList = block.Source.Kind == DocumentBlockKind.ListItem;
        var isBold = isHeading || block.Source.IsBold;

        var translatedSize = _overlaySettings.ReaderFontSize * (isHeading ? 1.36 : 1.0);
        var sourceSize = translatedSize * 0.95;

        var formattedSource = FormatListText(block.Source.SourceText, isList);
        var formattedTranslated = FormatListText(translatedText, isList);

        var hasTranslation = !block.IsSkipped && !block.IsPending && !string.IsNullOrWhiteSpace(translatedText);
        var showSource = _overlaySettings.ReaderLayout != ReaderLayout.TranslationOnly || !hasTranslation;

        TextBlock? sourceTb = showSource
            ? new TextBlock
            {
                Text = formattedSource,
                Foreground = isBold ? primaryBrush : sourceBrush,
                FontFamily = fontFamily,
                FontSize = sourceSize,
                FontWeight = isBold ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = sourceSize * (isHeading ? 1.32 : _overlaySettings.ReaderLineSpacing)
            }
            : null;

        TextBlock? translatedTb = hasTranslation
            ? new TextBlock
            {
                Text = formattedTranslated,
                Foreground = primaryBrush,
                FontFamily = fontFamily,
                FontSize = translatedSize,
                FontWeight = isBold ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = translatedSize * (isHeading ? 1.35 : _overlaySettings.ReaderLineSpacing)
            }
            : null;

        UIElement bodyContent;
        if (block.IsPending)
        {
            var pendingTb = new TextBlock
            {
                Text = "正在翻译...",
                Foreground = sourceBrush,
                Opacity = 0.6,
                FontFamily = fontFamily,
                FontSize = Math.Max(12, translatedSize * 0.85),
                FontStyle = FontStyles.Italic,
                Margin = new Thickness(0, 4, 0, 0)
            };
            var stack = new StackPanel();
            stack.Children.Add(sourceTb!);
            stack.Children.Add(pendingTb);
            bodyContent = stack;
        }
        else if (!hasTranslation)
        {
            bodyContent = sourceTb!;
        }
        else if (_overlaySettings.ReaderLayout == ReaderLayout.TranslationOnly)
        {
            bodyContent = translatedTb!;
        }
        else if (_overlaySettings.ReaderLayout == ReaderLayout.Parallel)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star) });
            Grid.SetColumn(sourceTb!, 0);
            Grid.SetColumn(translatedTb!, 2);
            grid.Children.Add(sourceTb!);
            grid.Children.Add(translatedTb!);
            bodyContent = grid;
        }
        else
        {
            // Match editorial bilingual flow (Image 2): original text on top, translation directly below.
            var stack = new StackPanel();
            sourceTb!.Margin = new Thickness(0, 0, 0, isHeading ? 8 : 6);
            stack.Children.Add(sourceTb);
            stack.Children.Add(translatedTb!);
            bodyContent = stack;
        }

        var contentGrid = new Grid();
        contentGrid.Children.Add(bodyContent);

        var outerStack = new StackPanel();
        outerStack.Children.Add(contentGrid);

        if (!string.IsNullOrWhiteSpace(block.ErrorMessage))
        {
            outerStack.Children.Add(new TextBlock
            {
                Text = $"⚠ {block.ErrorMessage}",
                Foreground = errorBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        var card = new Border
        {
            Background = WpfBrushes.Transparent,
            BorderBrush = WpfBrushes.Transparent,
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(isList ? 14 : 10, isHeading ? 8 : 6, 10, isHeading ? 8 : 6),
            Margin = new Thickness(0, isHeading ? 6 : 0, 0, isHeading ? 12 : 14),
            Child = outerStack
        };

        // Lazily materialize hover buttons and context menu only when the user actually interacts with a card.
        Border? hoverToolbar = null;
        var blockId = block.Source.Id;
        card.PreviewMouseRightButtonDown += (_, _) =>
        {
            card.ContextMenu ??= CreateBlockMenu(block);
        };
        card.MouseEnter += (_, _) =>
        {
            if (hoverToolbar is null)
            {
                hoverToolbar = BuildCardHoverToolbar(block, blockIndex, translatedText, hasTranslation, toolbarBgBrush, toolbarBorderBrush);
                contentGrid.Children.Add(hoverToolbar);
            }

            hoverToolbar.Visibility = Visibility.Visible;
            if (!string.Equals(_activeTtsBlockId, blockId, StringComparison.Ordinal))
            {
                card.Background = hoverBrush;
            }
        };
        card.MouseLeave += (_, _) =>
        {
            if (hoverToolbar is not null)
            {
                hoverToolbar.Visibility = Visibility.Collapsed;
            }

            if (!string.Equals(_activeTtsBlockId, blockId, StringComparison.Ordinal))
            {
                card.Background = WpfBrushes.Transparent;
            }
        };

        return new ReaderCardItem(
            card,
            sourceTb,
            translatedTb,
            formattedSource,
            formattedTranslated,
            showSource,
            hasTranslation,
            isImage: false);
    }

    private Border BuildCardHoverToolbar(
        TranslatedBlock block,
        int blockIndex,
        string translatedText,
        bool hasTranslation,
        System.Windows.Media.Brush toolbarBgBrush,
        System.Windows.Media.Brush toolbarBorderBrush)
    {
        var microStyle = (Style)FindResource("MicroIconButtonStyle");
        var toolbarButtons = new StackPanel { Orientation = WpfOrientation.Horizontal };

        var speakBtn = new System.Windows.Controls.Button
        {
            Style = microStyle,
            Content = "🔊 朗读",
            ToolTip = "使用豆包 TTS 3 朗读此段",
            Margin = new Thickness(0, 0, 4, 0)
        };
        speakBtn.Click += (_, _) => SpeakSingleBlockRequested?.Invoke(this, block);

        var playFromHereBtn = new System.Windows.Controls.Button
        {
            Style = microStyle,
            Content = "▶ 连播",
            ToolTip = "从本段开始连续朗读",
            Margin = new Thickness(0, 0, 4, 0)
        };
        playFromHereBtn.Click += (_, _) => PlayFromBlockIndexRequested?.Invoke(this, blockIndex);

        toolbarButtons.Children.Add(BlockAction("原文", "复制原文", () => CopyToClipboardSafe(block.Source.SourceText, "已复制原文")));
        toolbarButtons.Children.Add(BlockAction("重译", "仅重译本段，会调用翻译服务", () => RetranslateBlockRequested?.Invoke(this, block)));
        toolbarButtons.Children.Add(speakBtn);
        toolbarButtons.Children.Add(playFromHereBtn);
        if (hasTranslation)
        {
            var copyBtn = new System.Windows.Controls.Button
            {
                Style = microStyle,
                Content = "复制",
                ToolTip = "复制译文",
                Margin = new Thickness(0, 0, 4, 0)
            };
            copyBtn.Click += (_, _) => CopyToClipboardSafe(translatedText, "已复制译文");

            var copyBilingualBtn = new System.Windows.Controls.Button
            {
                Style = microStyle,
                Content = "双语",
                ToolTip = "复制原文与译文"
            };
            copyBilingualBtn.Click += (_, _) =>
                CopyToClipboardSafe($"{block.Source.SourceText}\n{translatedText}", "已复制双语段落");

            toolbarButtons.Children.Add(copyBtn);
            toolbarButtons.Children.Add(copyBilingualBtn);
        }

        return new Border
        {
            Background = toolbarBgBrush,
            BorderBrush = toolbarBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -6, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = toolbarButtons
        };
    }

    private static Border? BuildImageCard(byte[] pngBytes, System.Windows.Media.Brush borderBrush)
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
                MaxHeight = 280,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };

            return new Border
            {
                Background = WpfBrushes.Transparent,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Padding = new Thickness(0),
                Margin = new Thickness(10, 4, 10, 14),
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
        SearchHint.Visibility = string.IsNullOrEmpty(ReaderSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_document is null || _mode != OverlayRenderMode.BilingualReader)
        {
            _searchDebounceTimer.Stop();
            return;
        }

        if (string.IsNullOrWhiteSpace(ReaderSearchBox.Text))
        {
            _searchDebounceTimer.Stop();
            ApplyReaderSearchFilter();
            return;
        }

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnToggleReaderLayoutClick(object sender, RoutedEventArgs e)
    {
        _overlaySettings.ReaderLayout = (ReaderLayout)(((int)_overlaySettings.ReaderLayout + 1) % 3);
        ApplyReadingChange();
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
                .Where(b => b.Source.IsTranslatable && b.ErrorMessage is null && !b.IsSkipped && !b.IsPending)
                .Select(b => b.TranslatedText));
        if (string.IsNullOrWhiteSpace(all))
        {
            ToastMessageRequested?.Invoke(this, "没有可复制的译文");
            return;
        }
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
