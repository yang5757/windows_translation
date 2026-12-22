using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace WindowsTranslation.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _generatedIcon;
    private bool _disposed;

    public event EventHandler? TranslateWindowRequested;
    public event EventHandler? TranslateRegionRequested;
    public event EventHandler? ToggleModeRequested;
    public event EventHandler? ToggleVisibilityRequested;
    public event EventHandler? ShowFloatingBarRequested;
    public event EventHandler? StopTranslationRequested;
    public event EventHandler? StopTtsRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService()
    {
        _generatedIcon = CreateAppIcon();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("翻译当前窗口", null, (_, _) => TranslateWindowRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("框选区域翻译", null, (_, _) => TranslateRegionRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("停止 / 暂停翻译", null, (_, _) => StopTranslationRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("切换原位覆盖 / 双语阅读", null, (_, _) => ToggleModeRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("显示 / 隐藏覆盖层", null, (_, _) => ToggleVisibilityRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("显示悬浮工具条", null, (_, _) => ShowFloatingBarRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("停止语音朗读", null, (_, _) => StopTtsRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("设置...", null, (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("退出", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _generatedIcon,
            Text = "Windows 窗口实时翻译",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ShowFloatingBarRequested?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public void ShowBalloon(string title, string message, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        if (_disposed) return;
        _notifyIcon.ShowBalloonTip(3000, title, message, icon);
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new LinearGradientBrush(
            new Rectangle(2, 2, 28, 28),
            Color.FromArgb(255, 37, 99, 235),
            Color.FromArgb(255, 79, 70, 229),
            45f);
        using var path = new GraphicsPath();
        const int r = 7;
        path.AddArc(2, 2, r * 2, r * 2, 180, 90);
        path.AddArc(30 - r * 2, 2, r * 2, r * 2, 270, 90);
        path.AddArc(30 - r * 2, 30 - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(2, 30 - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        g.FillPath(bgBrush, path);

        using var font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.White);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("译", font, textBrush, new RectangleF(1, 2, 30, 29), sf);

        var hIcon = bmp.GetHicon();
        using var tempIcon = Icon.FromHandle(hIcon);
        var cloned = (Icon)tempIcon.Clone();
        DestroyIcon(hIcon);
        return cloned;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _generatedIcon.Dispose();
    }
}
