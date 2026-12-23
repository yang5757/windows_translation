using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WindowsTranslation.App.Helpers;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;
using WindowsTranslation.Core.Services;

namespace WindowsTranslation.App.Windows;

public partial class SelectionWindow : Window
{
    private const int EscapeHotkeyId = 1;
    private readonly System.Drawing.Point _anchor = System.Windows.Forms.Cursor.Position;
    private Action? _action;
    private bool _moved;
    private readonly string _speakLabel;
    private readonly bool _showPhonetics;
    private readonly bool _englishTarget;
    private readonly bool _autoSpeak;
    public string SpeechId { get; } = $"selection-{Guid.NewGuid():N}";
    public event EventHandler? SpeechRequested;

    public SelectionWindow(string language, OverlaySettings preferences)
    {
        InitializeComponent();
        _showPhonetics = preferences.ShowSelectionPhonetics;
        _englishTarget = language.StartsWith("en", StringComparison.OrdinalIgnoreCase) || language.Contains("英文") || language.Contains("英语");
        _autoSpeak = preferences.AutoSpeakSelection;
        _speakLabel = preferences.SelectionSpeechContent switch
        {
            TtsTargetContent.SourceText => "▶ 朗读原文",
            TtsTargetContent.Bilingual => "▶ 双语朗读",
            _ => "▶ 朗读译文"
        };
        Target.Text = "→ " + language;
        Translation.Text = "正在读取选中文字…";
        Hint.Text = "关闭窗口可取消";
        SourceInitialized += (_, _) =>
        {
            Win32Interop.SetToolWindowStyle(this);
            Win32Interop.TryExcludeFromCapture(this);
            // ShowActivated is false so the source application keeps its selection.
            var hwnd = Win32Interop.GetHandle(this);
            var source = HwndSource.FromHwnd(hwnd);
            if (source is not null && Win32Interop.RegisterHotKey(hwnd, EscapeHotkeyId,
                    HotkeyParser.ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.Escape)))
            {
                Hint.Text = "按 Esc 取消";
                source.AddHook(OnWindowMessage);
                Closing += (_, _) =>
                {
                    Win32Interop.UnregisterHotKey(hwnd, EscapeHotkeyId);
                    source.RemoveHook(OnWindowMessage);
                };
            }
        };
        SizeChanged += (_, _) => PositionByCursor();
    }

    private void PositionByCursor()
    {
        if (_moved) return;
        var area = System.Windows.Forms.Screen.FromPoint(_anchor).WorkingArea;
        var dpi = Win32Interop.GetWindowDpiScale(Win32Interop.GetHandle(this));
        var width = (int)Math.Ceiling(ActualWidth * dpi.ScaleX);
        var height = (int)Math.Ceiling(ActualHeight * dpi.ScaleY);
        var x = Math.Clamp(_anchor.X + 12, area.Left, Math.Max(area.Left, area.Right - width));
        var y = _anchor.Y + 20;
        if (y + height > area.Bottom) y = _anchor.Y - height - 12;
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));
        Win32Interop.TrySetWindowPhysicalBounds(this, new PixelRect(x, y, width, height));
    }

    public void ShowSource(string text)
    {
        Original.Text = text;
        Original.Visibility = Visibility.Visible;
        Translation.Text = "正在翻译…";
    }

    public async Task ShowTranslationAsync(string text)
    {
        Translation.Text = text;
        Hint.Text = _autoSpeak ? "自动朗读已开启" : "按快捷键可重新划词";
        SpeakButton.Content = _speakLabel;
        SpeakButton.Visibility = Visibility.Visible;
        SetAction("复制译文", () =>
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                Hint.Text = "译文已复制";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Hint.Text = "剪贴板被占用，请重试";
            }
        });
        if (_autoSpeak) SpeechRequested?.Invoke(this, EventArgs.Empty);

        if (!_showPhonetics) return;
        var english = _englishTarget ? text : Original.Text;
        try
        {
            var ipa = await Task.Run(() => EnglishPhonetics.Lookup(english));
            if (!IsVisible || ipa.Count == 0) return;
            Phonetics.ItemsSource = ipa;
            PhoneticPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException)
        {
            Hint.Text = "音标词典暂不可用";
        }
    }

    public void UpdateSpeech(TtsPlaybackSnapshot state)
    {
        if (state.ActiveBlockId != SpeechId || state.Status == TtsPlaybackStatus.Error)
        {
            SpeakButton.Content = _speakLabel;
            if (state.ActiveBlockId == SpeechId && state.Status == TtsPlaybackStatus.Error)
            {
                SpeechError.Text = state.ErrorMessage ?? "朗读失败，请检查语音朗读设置。";
                SpeechError.Visibility = Visibility.Visible;
            }
            return;
        }

        SpeechError.Visibility = Visibility.Collapsed;
        SpeakButton.Content = "■ 停止朗读";
    }

    public void ShowError(string message, string label, Action? action = null)
    {
        Translation.Text = message;
        Translation.Foreground = System.Windows.Media.Brushes.Firebrick;
        Hint.Text = "划词翻译未完成";
        SetAction(label, () => { Close(); action?.Invoke(); });
    }

    private void SetAction(string label, Action action)
    {
        _action = action;
        ActionButton.Content = label;
        ActionButton.Visibility = Visibility.Visible;
    }

    private void OnAction(object sender, RoutedEventArgs e) => _action?.Invoke();
    private void OnSpeak(object sender, RoutedEventArgs e) => SpeechRequested?.Invoke(this, EventArgs.Empty);
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        _moved = true;
        DragMove();
    }

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Win32Interop.WmHotkey && wParam == EscapeHotkeyId)
        {
            handled = true;
            Close();
        }
        return 0;
    }

    private void OnKeyPressed(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        Close();
    }
}
