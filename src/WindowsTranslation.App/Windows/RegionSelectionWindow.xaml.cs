using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.App.Windows;

public partial class RegionSelectionWindow : Window
{
    private System.Windows.Point _startPoint;
    private bool _isSelecting;
    private System.Windows.Point? _pendingPoint;
    private (int Width, int Height) _lastSize;

    public PixelRect? SelectedPixelRegion { get; private set; }

    public RegionSelectionWindow()
    {
        InitializeComponent();

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        Loaded += OnLoaded;
        LostMouseCapture += OnLostMouseCapture;
        Closed += (_, _) => CancelPreview();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Win32Interop.TryExcludeFromCapture(this);
        FullScreenGeometry.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        Canvas.SetLeft(HintBanner, Math.Max(20, (ActualWidth - 360) / 2.0));
        Topmost = true;
        Activate();
        Focus();
        Keyboard.Focus(this);
    }

    private void OnLostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isSelecting) return;
        _isSelecting = false;
        CancelPreview();
        DimensionBadge.Visibility = Visibility.Collapsed;
        SelectionHoleGeometry.Rect = default;
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SelectedPixelRegion = null;
            DialogResult = false;
            Close();
        }
    }

    private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        SelectedPixelRegion = null;
        DialogResult = false;
        Close();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(RootGrid);
        _isSelecting = true;
        RootGrid.CaptureMouse();

        DimensionBadge.Visibility = Visibility.Visible;
        _lastSize = (-1, -1);
        UpdateSelectionVisual(_startPoint);
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        QueueSelectionVisual(e.GetPosition(RootGrid));
    }

    // Keep only the latest pointer sample for the next frame. Never render continuously at rest.
    private void QueueSelectionVisual(System.Windows.Point point)
    {
        if (_pendingPoint is null)
            System.Windows.Media.CompositionTarget.Rendering += RenderPreview;
        _pendingPoint = point;
    }

    private void RenderPreview(object? sender, EventArgs e)
    {
        if (_pendingPoint is not { } point) return;
        CancelPreview();
        UpdateSelectionVisual(point);
    }

    private void CancelPreview()
    {
        if (_pendingPoint is null) return;
        System.Windows.Media.CompositionTarget.Rendering -= RenderPreview;
        _pendingPoint = null;
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        _isSelecting = false;
        CancelPreview();
        var endPoint = e.GetPosition(RootGrid);
        RootGrid.ReleaseMouseCapture();

        var dipRect = BuildRect(_startPoint, endPoint);
        if (dipRect.Width < 12 || dipRect.Height < 12)
        {
            SelectedPixelRegion = null;
            DialogResult = false;
            Close();
            return;
        }

        var topLeftPx = PointToScreen(new System.Windows.Point(dipRect.Left, dipRect.Top));
        var bottomRightPx = PointToScreen(new System.Windows.Point(dipRect.Right, dipRect.Bottom));

        var pxX = (int)Math.Round(Math.Min(topLeftPx.X, bottomRightPx.X));
        var pxY = (int)Math.Round(Math.Min(topLeftPx.Y, bottomRightPx.Y));
        var pxW = Math.Max(1, (int)Math.Round(Math.Abs(bottomRightPx.X - topLeftPx.X)));
        var pxH = Math.Max(1, (int)Math.Round(Math.Abs(bottomRightPx.Y - topLeftPx.Y)));

        SelectedPixelRegion = new PixelRect(pxX, pxY, pxW, pxH);
        DialogResult = true;
        Close();
    }

    private void UpdateSelectionVisual(System.Windows.Point currentPoint)
    {
        var dipRect = BuildRect(_startPoint, currentPoint);
        SelectionHoleGeometry.Rect = dipRect;

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var width = (int)Math.Round(dipRect.Width * dpi.DpiScaleX);
        var height = (int)Math.Round(dipRect.Height * dpi.DpiScaleY);
        if (_lastSize != (width, height))
        {
            _lastSize = (width, height);
            DimensionText.Text = $"{width} × {height} px";
        }

        var badgeLeft = Math.Clamp(dipRect.Left, 8, Math.Max(8, ActualWidth - 130));
        var badgeTop = dipRect.Top >= 34 ? dipRect.Top - 30 : Math.Min(ActualHeight - 32, dipRect.Bottom + 6);
        BadgePosition.X = badgeLeft;
        BadgePosition.Y = badgeTop;
    }

    private static Rect BuildRect(System.Windows.Point p1, System.Windows.Point p2)
    {
        var x = Math.Min(p1.X, p2.X);
        var y = Math.Min(p1.Y, p2.Y);
        var w = Math.Abs(p2.X - p1.X);
        var h = Math.Abs(p2.Y - p1.Y);
        return new Rect(x, y, w, h);
    }
}
