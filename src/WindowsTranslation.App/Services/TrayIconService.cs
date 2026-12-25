using System.Drawing;
using WinForms = System.Windows.Forms;

namespace WindowsTranslation.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private bool _disposed;

    public event EventHandler? TranslateWindowRequested;
    public event EventHandler? TranslateRegionRequested;
    public event EventHandler? TranslateInputRequested;
    public event EventHandler? ToggleModeRequested;
    public event EventHandler? ToggleVisibilityRequested;
    public event EventHandler? ShowFloatingBarRequested;
    public event EventHandler? StopTranslationRequested;
    public event EventHandler? StopTtsRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService()
    {
        _trayIcon = LoadTrayIcon();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("翻译当前窗口", null, (_, _) => TranslateWindowRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("框选区域翻译", null, (_, _) => TranslateRegionRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("输入文字翻译", null, (_, _) => TranslateInputRequested?.Invoke(this, EventArgs.Empty));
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
            Icon = _trayIcon,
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

    private static Icon LoadTrayIcon()
    {
        var uri = new Uri("/WindowsTranslation.App;component/Resources/AppIcon.ico", UriKind.Relative);
        using var stream = System.Windows.Application.GetResourceStream(uri).Stream;
        return new Icon(stream, WinForms.SystemInformation.SmallIconSize);
    }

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
        _trayIcon.Dispose();
    }
}
