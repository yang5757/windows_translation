using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.App.Windows;

public partial class WindowPickerWindow : Window
{
    private readonly IReadOnlyList<WindowInfo> _windows;
    private readonly List<nint> _recent;
    private readonly HashSet<string> _favorites;
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private nint _thumbnail;
    public string[] Favorites => _favorites.ToArray();
    public WindowInfo? SelectedWindow => (Results.SelectedItem as Entry)?.Window;

    private sealed record Entry(WindowInfo Window, ImageSource? Icon, string Badge)
    {
        public string Subtitle => Window.ProcessName + (Window.IsElevated ? " · 管理员" : "");
    }

    public WindowPickerWindow(IReadOnlyList<WindowInfo> windows, List<nint> recent, IEnumerable<string> favorites)
    {
        _windows = windows;
        _recent = recent;
        _favorites = new HashSet<string>(favorites, StringComparer.OrdinalIgnoreCase);
        InitializeComponent();
        Loaded += (_, _) => { RefreshList(); Query.Focus(); };
        Closed += (_, _) => ReleaseThumbnail();
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) RefreshList();
    }

    private void RefreshList(nint keep = 0)
    {
        var term = Query.Text.Trim();
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var matches = _windows.Where(w => w.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || w.ProcessName.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => _favorites.Contains(w.ProcessName))
            .ThenBy(w => _recent.Contains(w.Handle) ? _recent.IndexOf(w.Handle) : int.MaxValue)
            .Select(w => new Entry(w, AppIcon(w), _favorites.Contains(w.ProcessName) ? "★ 收藏"
                : _recent.Contains(w.Handle) ? "最近" : "")).ToList();
        Results.ItemsSource = matches;
        Results.SelectedIndex = matches.Count == 0 ? -1 : Math.Max(0, matches.FindIndex(e => e.Window.Handle == keep));
        CountText.Text = $"{matches.Count} / {_windows.Count} 个窗口";
        Empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreview();
    }

    private ImageSource? AppIcon(WindowInfo window)
    {
        if (_icons.TryGetValue(window.ProcessName, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            using var process = Process.GetProcessById(window.ProcessId);
            if (process.MainModule?.FileName is { } path)
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                    image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(24, 24));
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or ArgumentException or System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Elevated or closed windows may not expose their executable.
        }
        return _icons[window.ProcessName] = image;
    }

    private void OnPickerKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Results.Items.Count == 0 || e.Key is not (Key.Up or Key.Down)) return;
        Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
        e.Handled = true;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, e.OriginalSource as DependencyObject) is ListBoxItem)
            OnAccept(sender, e);
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (SelectedWindow is { } w && Win32Interop.IsWindow(w.Handle)) DialogResult = true;
        else CountText.Text = "窗口已关闭，请重新选择";
    }

    private void OnFavorite(object sender, RoutedEventArgs e)
    {
        if (SelectedWindow is not { } w) return;
        if (!_favorites.Add(w.ProcessName)) _favorites.Remove(w.ProcessName);
        RefreshList(w.Handle);
        Results.ScrollIntoView(Results.SelectedItem);
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e) => UpdatePreview();
    private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e) => UpdatePreview();

    private void ReleaseThumbnail()
    {
        if (_thumbnail != 0) DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = 0;
    }

    private void UpdatePreview()
    {
        if (!IsLoaded) return;
        ReleaseThumbnail();
        var window = SelectedWindow;
        Star.IsEnabled = Accept.IsEnabled = window != null;
        Star.Content = window != null && _favorites.Contains(window.ProcessName) ? "★ 取消收藏应用" : "☆ 收藏应用";
        PreviewHint.Visibility = Visibility.Visible;
        if (window == null || window.Bounds.IsEmpty || PreviewBox.ActualWidth < 1) return;
        var host = Win32Interop.GetHandle(this);
        if (DwmRegisterThumbnail(host, window.Handle, out _thumbnail) != 0) return;

        // DWM draws into the dialog's client area. No screenshot is copied or cached.
        var origin = PreviewBox.TranslatePoint(new System.Windows.Point(), this);
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = Math.Min(PreviewBox.ActualWidth / window.Bounds.Width, PreviewBox.ActualHeight / window.Bounds.Height);
        var width = window.Bounds.Width * scale;
        var height = window.Bounds.Height * scale;
        var x = origin.X + (PreviewBox.ActualWidth - width) / 2;
        var y = origin.Y + (PreviewBox.ActualHeight - height) / 2;
        var props = new ThumbnailProperties
        {
            Flags = 0x1 | 0x8, Visible = true,
            Destination = new Win32Interop.NativeRect
            {
                Left = (int)(x * dpi.DpiScaleX), Top = (int)(y * dpi.DpiScaleY),
                Right = (int)((x + width) * dpi.DpiScaleX), Bottom = (int)((y + height) * dpi.DpiScaleY)
            }
        };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref props) == 0) PreviewHint.Visibility = Visibility.Collapsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public Win32Interop.NativeRect Destination;
        public Win32Interop.NativeRect Source;
        public byte Opacity;
        public bool Visible;
        public bool ClientOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
