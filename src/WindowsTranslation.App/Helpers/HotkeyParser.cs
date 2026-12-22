namespace WindowsTranslation.App.Helpers;

public readonly record struct ParsedHotkey(uint Modifiers, uint VirtualKey, string NormalizedText);

public static class HotkeyParser
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;

    public static bool TryParse(string? text, out ParsedHotkey hotkey, out string error)
    {
        hotkey = default;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "快捷键不能为空";
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            error = "快捷键格式无效";
            return false;
        }

        uint modifiers = 0;
        uint? vk = null;
        string? keyLabel = null;

        foreach (var rawPart in parts)
        {
            var token = rawPart.ToUpperInvariant();
            switch (token)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= ModControl;
                    break;
                case "SHIFT":
                    modifiers |= ModShift;
                    break;
                case "ALT":
                    modifiers |= ModAlt;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= ModWin;
                    break;
                default:
                    if (vk is not null)
                    {
                        error = $"包含多个主键: {rawPart}";
                        return false;
                    }

                    if (!TryParseVirtualKey(token, out var parsedVk, out var normalizedKey))
                    {
                        error = $"不支持的按键: {rawPart}";
                        return false;
                    }

                    vk = parsedVk;
                    keyLabel = normalizedKey;
                    break;
            }
        }

        if (vk is null || keyLabel is null)
        {
            error = "缺少主键（如 T、R、F9）";
            return false;
        }

        if (modifiers == 0 && (vk.Value < 0x70 || vk.Value > 0x87))
        {
            error = "非功能键必须配合 Ctrl/Alt/Shift/Win 使用";
            return false;
        }

        var labels = new List<string>(5);
        if ((modifiers & ModControl) != 0) labels.Add("Ctrl");
        if ((modifiers & ModShift) != 0) labels.Add("Shift");
        if ((modifiers & ModAlt) != 0) labels.Add("Alt");
        if ((modifiers & ModWin) != 0) labels.Add("Win");
        labels.Add(keyLabel);

        hotkey = new ParsedHotkey(modifiers, vk.Value, string.Join("+", labels));
        return true;
    }

    public static string FormatFromWpfKey(System.Windows.Input.ModifierKeys modifiers, System.Windows.Input.Key key)
    {
        var realKey = key == System.Windows.Input.Key.System ? System.Windows.Input.Key.None : key;
        if (realKey is System.Windows.Input.Key.None
            or System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
            or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
            or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin)
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Windows)) parts.Add("Win");

        var keyName = realKey switch
        {
            >= System.Windows.Input.Key.D0 and <= System.Windows.Input.Key.D9 => ((char)('0' + (realKey - System.Windows.Input.Key.D0))).ToString(),
            System.Windows.Input.Key.OemTilde => "`",
            System.Windows.Input.Key.Space => "Space",
            System.Windows.Input.Key.Escape => "Esc",
            _ => realKey.ToString()
        };

        parts.Add(keyName);
        return string.Join("+", parts);
    }

    private static bool TryParseVirtualKey(string token, out uint vk, out string label)
    {
        if (token.Length == 1)
        {
            var c = token[0];
            if (c is >= 'A' and <= 'Z')
            {
                vk = c;
                label = c.ToString();
                return true;
            }

            if (c is >= '0' and <= '9')
            {
                vk = c;
                label = c.ToString();
                return true;
            }
        }

        if (token.StartsWith('F') && int.TryParse(token[1..], out var fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + (fNum - 1));
            label = $"F{fNum}";
            return true;
        }

        switch (token)
        {
            case "SPACE":
                vk = 0x20;
                label = "Space";
                return true;
            case "TAB":
                vk = 0x09;
                label = "Tab";
                return true;
            case "ENTER":
            case "RETURN":
                vk = 0x0D;
                label = "Enter";
                return true;
            case "ESC":
            case "ESCAPE":
                vk = 0x1B;
                label = "Esc";
                return true;
            case "INSERT":
                vk = 0x2D;
                label = "Insert";
                return true;
            case "DELETE":
            case "DEL":
                vk = 0x2E;
                label = "Delete";
                return true;
            case "HOME":
                vk = 0x24;
                label = "Home";
                return true;
            case "END":
                vk = 0x23;
                label = "End";
                return true;
            case "PAGEUP":
            case "PGUP":
                vk = 0x21;
                label = "PageUp";
                return true;
            case "PAGEDOWN":
            case "PGDN":
                vk = 0x22;
                label = "PageDown";
                return true;
            case "`":
            case "OEM3":
            case "OEMTILDE":
                vk = 0xC0;
                label = "`";
                return true;
            default:
                vk = 0;
                label = string.Empty;
                return false;
        }
    }
}
