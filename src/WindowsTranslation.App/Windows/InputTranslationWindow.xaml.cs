using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WindowsTranslation.App.Helpers;
using WindowsTranslation.App.Interop;
using WindowsTranslation.Core.Models;
using WindowsTranslation.Core.Services;

namespace WindowsTranslation.App.Windows;

public sealed record InputTranslationRequest(string Text, string TargetLanguage);
public sealed record InputSpeechRequest(string SourceText, string TranslatedText, TtsTargetContent ContentMode);

public partial class InputTranslationWindow : Window
{
    private const int EscapeHotkeyId = 3;
    private readonly bool _showPhonetics;
    private bool _moved;
    private bool _isTranslating;
    private string _lastSourceText = string.Empty;
    private string _lastTranslatedText = string.Empty;
    private TtsTargetContent? _activeSpeechMode;
    private HwndSource? _hwndSource;
    private bool _escapeRegistered;

    public string SpeechId { get; } = $"input-{Guid.NewGuid():N}";
    public string SelectedTargetLanguage =>
        string.IsNullOrWhiteSpace(TargetLanguageCombo.Text) ? "简体中文" : TargetLanguageCombo.Text.Trim();

    public event EventHandler<InputTranslationRequest>? TranslateRequested;
    public event EventHandler<InputSpeechRequest>? SpeechRequested;
    public event EventHandler? OpenSettingsRequested;

    public InputTranslationWindow(string targetLanguage, OverlaySettings preferences)
    {
        InitializeComponent();
        _showPhonetics = preferences.ShowSelectionPhonetics;
        TargetLanguageCombo.Text = string.IsNullOrWhiteSpace(targetLanguage) ? "简体中文" : targetLanguage.Trim();

        SourceInitialized += (_, _) =>
        {
            Win32Interop.SetToolWindowStyle(this);
            Win32Interop.TryExcludeFromCapture(this);
            RegisterGlobalEscape();
        };
        Loaded += (_, _) =>
        {
            PositionOnActiveScreen();
            Activate();
            FocusInput();
        };
        SizeChanged += (_, _) =>
        {
            if (IsLoaded) PositionOnActiveScreen();
        };
        Closed += (_, _) => UnregisterGlobalEscape();
    }

    public void FocusInput(bool selectAll = false)
    {
        Activate();
        InputBox.Focus();
        Keyboard.Focus(InputBox);
        if (selectAll && InputBox.Text.Length > 0)
        {
            InputBox.SelectAll();
        }
    }

    public void ShowTranslating()
    {
        _isTranslating = true;
        TranslateButton.IsEnabled = false;
        ErrorBanner.Visibility = Visibility.Collapsed;
        SpeechErrorText.Visibility = Visibility.Collapsed;
        StatusText.Text = "正在翻译…";
    }

    public async Task ShowResultAsync(string sourceText, string translatedText, string targetLanguage)
    {
        _isTranslating = false;
        TranslateButton.IsEnabled = true;
        _lastSourceText = sourceText;
        _lastTranslatedText = translatedText;

        ErrorBanner.Visibility = Visibility.Collapsed;
        SpeechErrorText.Visibility = Visibility.Collapsed;
        ResultBox.Text = translatedText;
        ResultSection.Visibility = Visibility.Visible;
        StatusText.Text = $"已翻译为 {targetLanguage} · 按 Esc 关闭";

        PhoneticPanel.Visibility = Visibility.Collapsed;
        Phonetics.ItemsSource = null;

        if (!_showPhonetics) return;
        var isEnglishTarget = targetLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            || targetLanguage.Contains("英文") || targetLanguage.Contains("英语");
        var englishText = isEnglishTarget ? translatedText : sourceText;
        try
        {
            var ipa = await Task.Run(() => EnglishPhonetics.Lookup(englishText));
            if (!IsVisible || !string.Equals(_lastTranslatedText, translatedText, StringComparison.Ordinal) || ipa.Count == 0)
            {
                return;
            }

            Phonetics.ItemsSource = ipa;
            PhoneticPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException)
        {
            // Ignore optional phonetics dictionary errors.
        }
    }

    public void ShowError(string message, bool showSettingsAction = false)
    {
        _isTranslating = false;
        TranslateButton.IsEnabled = true;
        ErrorText.Text = message;
        ErrorSettingsButton.Visibility = showSettingsAction ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Visible;
        StatusText.Text = "翻译未完成 · 按 Esc 关闭";
    }

    public void UpdateSpeech(TtsPlaybackSnapshot state)
    {
        if (state.ActiveBlockId != SpeechId || state.Status is TtsPlaybackStatus.Idle or TtsPlaybackStatus.Error)
        {
            _activeSpeechMode = null;
            SpeakTranslationButton.Content = "▶ 朗读译文";
            SpeakSourceButton.Content = "▶ 朗读原文";
            if (state.ActiveBlockId == SpeechId && state.Status == TtsPlaybackStatus.Error)
            {
                SpeechErrorText.Text = state.ErrorMessage ?? "朗读失败，请检查语音朗读设置。";
                SpeechErrorText.Visibility = Visibility.Visible;
            }

            return;
        }

        SpeechErrorText.Visibility = Visibility.Collapsed;
        _activeSpeechMode = state.ContentMode;
        SpeakTranslationButton.Content = state.ContentMode == TtsTargetContent.TranslatedText ? "■ 停止朗读" : "▶ 朗读译文";
        SpeakSourceButton.Content = state.ContentMode == TtsTargetContent.SourceText ? "■ 停止朗读" : "▶ 朗读原文";
    }

    private void TriggerTranslate()
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0)
        {
            ShowError("请输入要翻译的文字。");
            InputBox.Focus();
            return;
        }

        TranslateRequested?.Invoke(this, new InputTranslationRequest(text, SelectedTargetLanguage));
    }

    private void PositionOnActiveScreen()
    {
        if (_moved) return;
        var cursor = System.Windows.Forms.Cursor.Position;
        var area = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        var dpi = Win32Interop.GetWindowDpiScale(Win32Interop.GetHandle(this));
        var width = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.ScaleX));
        var height = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.ScaleY));
        var x = area.Left + Math.Max(0, (area.Width - width) / 2);
        var y = area.Top + Math.Max(24, (area.Height - height) / 4);
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));
        Win32Interop.TrySetWindowPhysicalBounds(this, new PixelRect(x, y, width, height));
    }

    private void RegisterGlobalEscape()
    {
        var hwnd = Win32Interop.GetHandle(this);
        if (hwnd == 0 || _escapeRegistered) return;
        var source = HwndSource.FromHwnd(hwnd);
        if (source is null) return;
        if (_hwndSource is null)
        {
            _hwndSource = source;
            _hwndSource.AddHook(OnWindowMessage);
        }

        if (Win32Interop.RegisterHotKey(hwnd, EscapeHotkeyId,
                HotkeyParser.ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.Escape)))
        {
            _escapeRegistered = true;
        }
    }

    private void UnregisterGlobalEscape()
    {
        if (_escapeRegistered)
        {
            var hwnd = Win32Interop.GetHandle(this);
            if (hwnd != 0)
            {
                Win32Interop.UnregisterHotKey(hwnd, EscapeHotkeyId);
            }

            _escapeRegistered = false;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(OnWindowMessage);
            _hwndSource = null;
        }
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

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (TargetLanguageCombo.IsDropDownOpen)
            {
                TargetLanguageCombo.IsDropDownOpen = false;
                e.Handled = true;
                return;
            }

            e.Handled = true;
            Close();
        }
    }

    private void OnInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var caret = InputBox.CaretIndex;
            InputBox.Text = InputBox.Text.Insert(caret, Environment.NewLine);
            InputBox.CaretIndex = caret + Environment.NewLine.Length;
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            e.Handled = true;
            TriggerTranslate();
        }
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        InputPlaceholder.Visibility = string.IsNullOrEmpty(InputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (!_isTranslating)
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isTranslating) return;
        if (!string.IsNullOrWhiteSpace(InputBox.Text) && ResultSection.Visibility == Visibility.Visible)
        {
            Dispatcher.InvokeAsync(TriggerTranslate);
        }
    }

    private void OnTranslateClick(object sender, RoutedEventArgs e) => TriggerTranslate();

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        InputBox.Clear();
        ResultBox.Clear();
        ResultSection.Visibility = Visibility.Collapsed;
        PhoneticPanel.Visibility = Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Collapsed;
        SpeechErrorText.Visibility = Visibility.Collapsed;
        _lastSourceText = string.Empty;
        _lastTranslatedText = string.Empty;
        StatusText.Text = "按 Enter 翻译 · Esc 关闭";
        InputBox.Focus();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastTranslatedText)) return;
        try
        {
            System.Windows.Clipboard.SetText(_lastTranslatedText);
            StatusText.Text = "译文已复制";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            StatusText.Text = "剪贴板被占用，请重试";
        }
    }

    private void OnSpeakTranslationClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastTranslatedText) && _activeSpeechMode != TtsTargetContent.TranslatedText) return;
        SpeechRequested?.Invoke(this, new InputSpeechRequest(_lastSourceText, _lastTranslatedText, TtsTargetContent.TranslatedText));
    }

    private void OnSpeakSourceClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastSourceText) && _activeSpeechMode != TtsTargetContent.SourceText) return;
        SpeechRequested?.Invoke(this, new InputSpeechRequest(_lastSourceText, _lastTranslatedText, TtsTargetContent.SourceText));
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        Close();
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            _moved = true;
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

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
