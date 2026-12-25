using System.Windows.Interop;
using WindowsTranslation.App.Helpers;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.App.Services;

public enum HotkeyAction
{
    TranslateWindow = 1001,
    TranslateRegion = 1002,
    ToggleMode = 1003,
    ToggleVisibility = 1004,
    StopTts = 1005,
    TranslateSelection = 1006,
    TranslateInput = 1007
}

public sealed class GlobalHotkeyService : IDisposable
{
    private readonly HwndSource _messageWindow;
    private readonly HashSet<int> _registeredIds = [];
    private bool _disposed;

    public event EventHandler<HotkeyAction>? HotkeyPressed;

    public GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters("WindowsTranslationHotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };

        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
    }

    public IReadOnlyList<string> ApplySettings(HotkeySettings settings)
    {
        UnregisterAll();
        var warnings = new List<string>();

        TryRegister(HotkeyAction.TranslateWindow, "整窗翻译", settings.TranslateWindow, warnings);
        TryRegister(HotkeyAction.TranslateRegion, "框选翻译", settings.TranslateRegion, warnings);
        TryRegister(HotkeyAction.ToggleMode, "切换模式", settings.ToggleMode, warnings);
        TryRegister(HotkeyAction.ToggleVisibility, "显示/隐藏覆盖层", settings.ToggleVisibility, warnings);
        TryRegister(HotkeyAction.StopTts, "停止朗读", settings.StopTts, warnings);
        TryRegister(HotkeyAction.TranslateSelection, "划词翻译", settings.TranslateSelection, warnings);
        TryRegister(HotkeyAction.TranslateInput, "输入翻译", settings.TranslateInput, warnings);

        return warnings;
    }

    private void TryRegister(HotkeyAction action, string displayName, string shortcutText, List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(shortcutText))
        {
            return;
        }

        if (!HotkeyParser.TryParse(shortcutText, out var parsed, out var error))
        {
            warnings.Add($"{displayName}快捷键({shortcutText})无效: {error}");
            return;
        }

        var id = (int)action;
        var ok = Win32Interop.RegisterHotKey(
            _messageWindow.Handle,
            id,
            parsed.Modifiers | HotkeyParser.ModNoRepeat,
            parsed.VirtualKey);

        if (ok)
        {
            _registeredIds.Add(id);
        }
        else
        {
            warnings.Add($"{displayName}快捷键({parsed.NormalizedText})已被其他程序占用");
        }
    }

    public void UnregisterAll()
    {
        foreach (var id in _registeredIds)
        {
            Win32Interop.UnregisterHotKey(_messageWindow.Handle, id);
        }

        _registeredIds.Clear();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Interop.WmHotkey)
        {
            var id = wParam.ToInt32();
            if (_registeredIds.Contains(id))
            {
                HotkeyPressed?.Invoke(this, (HotkeyAction)id);
                handled = true;
            }
        }

        return nint.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterAll();
        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();
    }
}
