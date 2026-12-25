using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsTranslation.App.Helpers;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using WinForms = System.Windows.Forms;
using WpfColor = System.Windows.Media.Color;

namespace WindowsTranslation.App.Windows;

public partial class SettingsWindow : Window
{
    private readonly ISettingsStore _settingsStore;
    private readonly ITranslationProvider _translationProvider;
    private readonly ITranslationCache _translationCache;
    private readonly ITtsProvider _ttsProvider;
    private readonly IOcrEngineFactory _ocrEngineFactory;
    private readonly IReadOnlyList<TtsVoicePreset> _voicePresets;

    public AppSettings ResultSettings { get; private set; }
    public bool StartRegionAfterSave { get; private set; }

    public SettingsWindow(
        AppSettings currentSettings,
        ISettingsStore settingsStore,
        ITranslationProvider translationProvider,
        ITranslationCache translationCache,
        ITtsProvider ttsProvider,
        IOcrEngineFactory ocrEngineFactory)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        if (string.IsNullOrWhiteSpace(currentSettings.DeepSeek.ApiKey))
        {
            WelcomeTitle.Text = "开始第一次翻译";
            TranslationTab.Header = "快速开始";
        }

        _translationProvider = translationProvider;
        _translationCache = translationCache;
        _ttsProvider = ttsProvider;
        _ocrEngineFactory = ocrEngineFactory;
        ResultSettings = currentSettings.Clone();
        _voicePresets = SafeGetPresets();

        _settingsStore = settingsStore;
        SettingsPathText.Text = $"配置文件（敏感密钥已由 DPAPI 加密）：{settingsStore.SettingsFilePath}";
        PopulateVoicePresets();
        BindSettingsToUi(ResultSettings);
        RefreshCacheCount();
        RefreshOcrStatuses();
    }

    private IReadOnlyList<TtsVoicePreset> SafeGetPresets()
    {
        try
        {
            return _ttsProvider.GetPresets();
        }
        catch
        {
            return [];
        }
    }

    private void PopulateVoicePresets()
    {
        TtsSpeakerCombo.Items.Clear();
        foreach (var preset in _voicePresets)
        {
            TtsSpeakerCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{preset.DisplayName} ({preset.SpeakerId})",
                Tag = preset
            });
        }
    }

    private void BindSettingsToUi(AppSettings s)
    {
        // DeepSeek
        DsBaseUrlBox.Text = s.DeepSeek.BaseUrl;
        DsApiKeyPasswordBox.Password = s.DeepSeek.ApiKey;
        DsApiKeyPlainBox.Text = s.DeepSeek.ApiKey;
        DsModelCombo.Text = s.DeepSeek.Model;
        DsTargetLangCombo.Text = s.DeepSeek.TargetLanguage;
        DsCustomPromptBox.Text = s.DeepSeek.CustomPrompt;
        DsConcurrencySlider.Value = Math.Clamp(s.DeepSeek.MaxConcurrency, 1, 8);
        DsBatchCharsSlider.Value = Math.Clamp(s.DeepSeek.MaxBatchChars, 400, 6000);
        DsTimeoutSlider.Value = Math.Clamp(s.DeepSeek.TimeoutSeconds, 10, 180);

        // Doubao TTS
        TtsEndpointBox.Text = s.DoubaoTts.Endpoint;
        TtsAdvanced.IsExpanded = s.DoubaoTts.AuthMode != DoubaoAuthMode.ApiKeyV3;
        SelectComboByTag(TtsAuthModeCombo, s.DoubaoTts.AuthMode.ToString());
        TtsApiKeyPasswordBox.Password = s.DoubaoTts.ApiKey;
        TtsApiKeyPlainBox.Text = s.DoubaoTts.ApiKey;
        TtsAppIdBox.Text = s.DoubaoTts.AppId;
        TtsAccessKeyPasswordBox.Password = s.DoubaoTts.AccessKey;
        TtsAccessKeyPlainBox.Text = s.DoubaoTts.AccessKey;
        TtsResourceIdBox.Text = s.DoubaoTts.ResourceId;
        TtsSpeakerCombo.Text = s.DoubaoTts.Speaker;
        SelectComboByContent(TtsSampleRateCombo, s.DoubaoTts.SampleRate.ToString());
        TtsSpeechRateSlider.Value = Math.Clamp(s.DoubaoTts.SpeechRate, -50, 100);
        TtsLoudnessSlider.Value = Math.Clamp(s.DoubaoTts.LoudnessRate, -50, 100);
        SelectComboByTag(TtsDefaultContentCombo, s.DoubaoTts.DefaultContentMode.ToString());
        UpdateAuthModeVisibility();

        // OCR
        SelectComboByTag(OcrEngineCombo, s.Ocr.PreferredEngine.ToString());
        OcrFallbackCheck.IsChecked = s.Ocr.FallbackToWinRt;
        OcrWinRtLangBox.Text = s.Ocr.WinRtLanguageTag;
        OcrModelDirBox.Text = s.Ocr.CustomModelDirectory;

        // Overlay & Hotkeys
        SelectComboByTag(OverlayDefaultModeCombo, s.Overlay.DefaultMode.ToString());
        OverlaySuggestReaderCheck.IsChecked = s.Overlay.AutoSuggestBilingualReader;
        OverlayAutoFollowCheck.IsChecked = s.Overlay.AutoFollowEnabled;
        OverlayDebounceSlider.Value = Math.Clamp(s.Overlay.AutoFollowDebounceMs, 250, 5000);
        OverlayOpacitySlider.Value = Math.Clamp(s.Overlay.OverlayOpacity, 0.4, 1.0);
        OverlayFontCombo.Text = s.Overlay.ReaderFontFamily;
        BarExpanded.IsChecked = s.Overlay.ToolbarExpanded;
        BarSnap.IsChecked = s.Overlay.ToolbarSnap;
        BarIdle.IsChecked = s.Overlay.ToolbarAutoCollapse;
        BarOpacity.Value = s.Overlay.ToolbarOpacity;
        BarPinPlay.IsChecked = s.Overlay.PinPlayback;
        BarPinVisibility.IsChecked = s.Overlay.PinVisibility;

        HkTranslateWindowBox.Text = s.Hotkeys.TranslateWindow;
        HkTranslateRegionBox.Text = s.Hotkeys.TranslateRegion;
        HkTranslateSelectionBox.Text = s.Hotkeys.TranslateSelection;
        HkTranslateInputBox.Text = s.Hotkeys.TranslateInput;
        SelectionShortcut.SetBinding(System.Windows.Controls.TextBox.TextProperty,
            new System.Windows.Data.Binding("Text")
            {
                Source = HkTranslateSelectionBox,
                Mode = System.Windows.Data.BindingMode.TwoWay,
                UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged
            });
        SelectionPhoneticsCheck.IsChecked = s.Overlay.ShowSelectionPhonetics;
        SelectionAuto.IsChecked = s.Overlay.AutoSpeakSelection;
        SelectionManual.IsChecked = !s.Overlay.AutoSpeakSelection;
        SelectComboByTag(SelectionContentCombo, s.Overlay.SelectionSpeechContent.ToString());
        HkToggleModeBox.Text = s.Hotkeys.ToggleMode;
        HkToggleVisibilityBox.Text = s.Hotkeys.ToggleVisibility;
        HkStopTtsBox.Text = s.Hotkeys.StopTts;

        UpdateSliderLabels();
    }

    private AppSettings ReadSettingsFromUi()
    {
        var s = ResultSettings.Clone();
        s.Overlay.ToolbarExpanded = BarExpanded.IsChecked == true;
        s.Overlay.ToolbarSnap = BarSnap.IsChecked == true;
        s.Overlay.ToolbarAutoCollapse = BarIdle.IsChecked == true;
        s.Overlay.ToolbarOpacity = BarOpacity.Value;
        s.Overlay.PinPlayback = BarPinPlay.IsChecked == true;
        s.Overlay.PinVisibility = BarPinVisibility.IsChecked == true;
        s.Overlay.ShowSelectionPhonetics = SelectionPhoneticsCheck.IsChecked == true;
        s.Overlay.AutoSpeakSelection = SelectionAuto.IsChecked == true;
        s.Overlay.SelectionSpeechContent = ParseSelectedTag(SelectionContentCombo, TtsTargetContent.TranslatedText);

        s.DeepSeek.BaseUrl = DsBaseUrlBox.Text.Trim();
        s.DeepSeek.ApiKey = ShowDsKeyCheck.IsChecked == true ? DsApiKeyPlainBox.Text.Trim() : DsApiKeyPasswordBox.Password.Trim();
        s.DeepSeek.Model = DsModelCombo.Text.Trim();
        s.DeepSeek.TargetLanguage = DsTargetLangCombo.Text.Trim();
        s.DeepSeek.CustomPrompt = DsCustomPromptBox.Text.Trim();
        s.DeepSeek.MaxConcurrency = (int)Math.Round(DsConcurrencySlider.Value);
        s.DeepSeek.MaxBatchChars = (int)Math.Round(DsBatchCharsSlider.Value);
        s.DeepSeek.TimeoutSeconds = (int)Math.Round(DsTimeoutSlider.Value);

        s.DoubaoTts.Endpoint = TtsEndpointBox.Text.Trim();
        s.DoubaoTts.AuthMode = ParseSelectedTag(TtsAuthModeCombo, DoubaoAuthMode.ApiKeyV3);
        s.DoubaoTts.ApiKey = ShowTtsSecretCheck.IsChecked == true ? TtsApiKeyPlainBox.Text.Trim() : TtsApiKeyPasswordBox.Password.Trim();
        s.DoubaoTts.AppId = TtsAppIdBox.Text.Trim();
        s.DoubaoTts.AccessKey = ShowTtsSecretCheck.IsChecked == true ? TtsAccessKeyPlainBox.Text.Trim() : TtsAccessKeyPasswordBox.Password.Trim();
        s.DoubaoTts.ResourceId = TtsResourceIdBox.Text.Trim();
        s.DoubaoTts.Speaker = ExtractSpeakerId(TtsSpeakerCombo.Text);
        if (int.TryParse((TtsSampleRateCombo.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var sr))
        {
            s.DoubaoTts.SampleRate = sr;
        }
        s.DoubaoTts.SpeechRate = (int)Math.Round(TtsSpeechRateSlider.Value);
        s.DoubaoTts.LoudnessRate = (int)Math.Round(TtsLoudnessSlider.Value);
        s.DoubaoTts.DefaultContentMode = ParseSelectedTag(TtsDefaultContentCombo, TtsTargetContent.TranslatedText);

        s.Ocr.PreferredEngine = ParseSelectedTag(OcrEngineCombo, OcrEngineKind.RapidOcrOnnx);
        s.Ocr.FallbackToWinRt = OcrFallbackCheck.IsChecked == true;
        s.Ocr.WinRtLanguageTag = string.IsNullOrWhiteSpace(OcrWinRtLangBox.Text) ? "en-US" : OcrWinRtLangBox.Text.Trim();
        s.Ocr.CustomModelDirectory = OcrModelDirBox.Text.Trim();

        s.Overlay.DefaultMode = ParseSelectedTag(OverlayDefaultModeCombo, OverlayRenderMode.InPlaceOverlay);
        s.Overlay.AutoSuggestBilingualReader = OverlaySuggestReaderCheck.IsChecked == true;
        s.Overlay.AutoFollowEnabled = OverlayAutoFollowCheck.IsChecked == true;
        s.Overlay.AutoFollowDebounceMs = (int)Math.Round(OverlayDebounceSlider.Value);
        s.Overlay.OverlayOpacity = Math.Round(OverlayOpacitySlider.Value, 2);
        s.Overlay.ReaderFontFamily = string.IsNullOrWhiteSpace(OverlayFontCombo.Text) ? "Microsoft YaHei UI" : OverlayFontCombo.Text.Trim();

        s.Hotkeys.TranslateWindow = HkTranslateWindowBox.Text.Trim();
        s.Hotkeys.TranslateRegion = HkTranslateRegionBox.Text.Trim();
        s.Hotkeys.TranslateSelection = HkTranslateSelectionBox.Text.Trim();
        s.Hotkeys.TranslateInput = HkTranslateInputBox.Text.Trim();
        s.Hotkeys.ToggleMode = HkToggleModeBox.Text.Trim();
        s.Hotkeys.ToggleVisibility = HkToggleVisibilityBox.Text.Trim();
        s.Hotkeys.StopTts = HkStopTtsBox.Text.Trim();

        s.Normalize();
        return s;
    }

    private string ExtractSpeakerId(string rawText)
    {
        var trimmed = rawText.Trim();
        if (TtsSpeakerCombo.SelectedItem is ComboBoxItem { Tag: TtsVoicePreset preset } &&
            string.Equals(trimmed, $"{preset.DisplayName} ({preset.SpeakerId})", StringComparison.Ordinal))
        {
            return preset.SpeakerId;
        }

        var openParen = trimmed.LastIndexOf('(');
        var closeParen = trimmed.LastIndexOf(')');
        if (openParen >= 0 && closeParen > openParen + 1)
        {
            return trimmed[(openParen + 1)..closeParen].Trim();
        }

        return trimmed;
    }

    private void UpdateSliderLabels()
    {
        if (!IsInitialized || OverlayOpacityValueText is null) return;
        DsConcurrencyValueText.Text = $"{(int)Math.Round(DsConcurrencySlider.Value)} 路并发";
        DsBatchCharsValueText.Text = $"{(int)Math.Round(DsBatchCharsSlider.Value)} 字符";
        DsTimeoutValueText.Text = $"{(int)Math.Round(DsTimeoutSlider.Value)} 秒";
        TtsSpeechRateValueText.Text = $"{(int)Math.Round(TtsSpeechRateSlider.Value):+0;-0;0}";
        TtsLoudnessValueText.Text = $"{(int)Math.Round(TtsLoudnessSlider.Value):+0;-0;0}";
        OverlayDebounceValueText.Text = $"{(int)Math.Round(OverlayDebounceSlider.Value)} ms";
        OverlayOpacityValueText.Text = $"{(int)Math.Round(OverlayOpacitySlider.Value * 100)}%";
    }

    private void OnSliderLabelRefresh(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void OnToggleDsKeyVisibility(object sender, RoutedEventArgs e)
    {
        if (ShowDsKeyCheck.IsChecked == true)
        {
            DsApiKeyPlainBox.Text = DsApiKeyPasswordBox.Password;
            DsApiKeyPlainBox.Visibility = Visibility.Visible;
            DsApiKeyPasswordBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            DsApiKeyPasswordBox.Password = DsApiKeyPlainBox.Text;
            DsApiKeyPasswordBox.Visibility = Visibility.Visible;
            DsApiKeyPlainBox.Visibility = Visibility.Collapsed;
        }
    }

    private void OnToggleTtsSecretVisibility(object sender, RoutedEventArgs e)
    {
        if (ShowTtsSecretCheck.IsChecked == true)
        {
            TtsApiKeyPlainBox.Text = TtsApiKeyPasswordBox.Password;
            TtsApiKeyPlainBox.Visibility = Visibility.Visible;
            TtsApiKeyPasswordBox.Visibility = Visibility.Collapsed;

            TtsAccessKeyPlainBox.Text = TtsAccessKeyPasswordBox.Password;
            TtsAccessKeyPlainBox.Visibility = Visibility.Visible;
            TtsAccessKeyPasswordBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            TtsApiKeyPasswordBox.Password = TtsApiKeyPlainBox.Text;
            TtsApiKeyPasswordBox.Visibility = Visibility.Visible;
            TtsApiKeyPlainBox.Visibility = Visibility.Collapsed;

            TtsAccessKeyPasswordBox.Password = TtsAccessKeyPlainBox.Text;
            TtsAccessKeyPasswordBox.Visibility = Visibility.Visible;
            TtsAccessKeyPlainBox.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTtsAuthModeChanged(object sender, SelectionChangedEventArgs e) => UpdateAuthModeVisibility();

    private void UpdateAuthModeVisibility()
    {
        if (!IsInitialized || TtsAccessKeyRow is null) return;
        var mode = ParseSelectedTag(TtsAuthModeCombo, DoubaoAuthMode.ApiKeyV3);
        var useApiKey = mode == DoubaoAuthMode.ApiKeyV3;

        TtsApiKeyLabel.Opacity = useApiKey ? 1.0 : 0.45;
        TtsApiKeyRow.IsEnabled = useApiKey;

        TtsAppIdLabel.Opacity = useApiKey ? 0.45 : 1.0;
        TtsAppIdBox.IsEnabled = !useApiKey;
        TtsAccessKeyLabel.Opacity = useApiKey ? 0.45 : 1.0;
        TtsAccessKeyRow.IsEnabled = !useApiKey;
    }

    private void OnTtsSpeakerPresetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TtsSpeakerCombo.SelectedItem is ComboBoxItem { Tag: TtsVoicePreset preset })
        {
            if (!string.IsNullOrWhiteSpace(preset.RecommendedResourceId))
            {
                TtsResourceIdBox.Text = preset.RecommendedResourceId;
                var isV3Model = preset.RecommendedResourceId.Contains("3.0", StringComparison.OrdinalIgnoreCase);
                TtsEndpointBox.Text = isV3Model
                    ? "https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming"
                    : "https://openspeech.bytedance.com/api/v3/tts/unidirectional";
                if (isV3Model)
                {
                    SelectComboByTag(TtsAuthModeCombo, DoubaoAuthMode.ApiKeyV3.ToString());
                }
            }
        }
    }

    private async void OnTestDeepSeekClick(object sender, RoutedEventArgs e)
    {
        TestDeepSeekButton.IsEnabled = false;
        DeepSeekTestResultText.Foreground = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105));
        DeepSeekTestResultText.Text = "正在测试 DeepSeek 连接...";

        try
        {
            var settings = ReadSettingsFromUi();
            var result = await _translationProvider.TestConnectionAsync(settings.DeepSeek);
            DeepSeekTestResultText.Foreground = new SolidColorBrush(result.Success
                ? WpfColor.FromRgb(5, 150, 105)
                : WpfColor.FromRgb(220, 38, 38));
            DeepSeekTestResultText.Text = $"{(result.Success ? "✓ 连接成功" : "✕ 连接失败")}（{result.Latency.TotalMilliseconds:F0} ms）：{result.Message}";
        }
        catch (Exception ex)
        {
            DeepSeekTestResultText.Foreground = new SolidColorBrush(WpfColor.FromRgb(220, 38, 38));
            DeepSeekTestResultText.Text = $"✕ 测试异常：{ex.Message}";
        }
        finally
        {
            TestDeepSeekButton.IsEnabled = true;
        }
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        _translationCache.Clear();
        RefreshCacheCount();
        DeepSeekTestResultText.Foreground = new SolidColorBrush(WpfColor.FromRgb(5, 150, 105));
        DeepSeekTestResultText.Text = "✓ 已清空翻译缓存";
    }

    private void RefreshCacheCount()
    {
        CacheCountText.Text = $"当前缓存条目：{_translationCache.Count}";
    }

    private async void OnTestTtsClick(object sender, RoutedEventArgs e)
    {
        TestTtsButton.IsEnabled = false;
        TtsTestResultText.Foreground = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105));
        TtsTestResultText.Text = "正在测试豆包 TTS 3.0 连接...";

        try
        {
            var settings = ReadSettingsFromUi();
            var result = await _ttsProvider.TestConnectionAsync(settings.DoubaoTts);
            TtsTestResultText.Foreground = new SolidColorBrush(result.Success
                ? WpfColor.FromRgb(5, 150, 105)
                : WpfColor.FromRgb(220, 38, 38));
            TtsTestResultText.Text = $"{(result.Success ? "✓ 连接成功" : "✕ 连接失败")}（{result.Latency.TotalMilliseconds:F0} ms）：{result.Message}";
        }
        catch (Exception ex)
        {
            TtsTestResultText.Foreground = new SolidColorBrush(WpfColor.FromRgb(220, 38, 38));
            TtsTestResultText.Text = $"✕ 测试异常：{ex.Message}";
        }
        finally
        {
            TestTtsButton.IsEnabled = true;
        }
    }

    private void OnBrowseModelDirClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "选择 RapidOCR ONNX 模型目录",
            UseDescriptionForTitle = true,
            SelectedPath = OcrModelDirBox.Text
        };

        if (dialog.ShowDialog() == WinForms.DialogResult.OK)
        {
            OcrModelDirBox.Text = dialog.SelectedPath;
            RefreshOcrStatuses();
        }
    }

    private void OnOpenOcr(object sender, RoutedEventArgs e) => SettingsTabs.SelectedItem = OcrTab;

    private void OnTryRegion(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ReadSettingsFromUi().DeepSeek.ApiKey))
        {
            DeepSeekTestResultText.Foreground = System.Windows.Media.Brushes.Firebrick;
            DeepSeekTestResultText.Text = "请先填写 API Key，再尝试框选翻译。";
            if (ShowDsKeyCheck.IsChecked == true) DsApiKeyPlainBox.Focus();
            else DsApiKeyPasswordBox.Focus();
            return;
        }
        OnSaveClick(sender, e);
        StartRegionAfterSave = DialogResult == true;
    }

    private void OnRefreshOcrStatusClick(object sender, RoutedEventArgs e) => RefreshOcrStatuses();

    private async void OnDownloadChineseOcrClick(object sender, RoutedEventArgs e)
    {
        DownloadChineseOcrButton.IsEnabled = false;
        OcrDownloadStatusText.Visibility = Visibility.Visible;
        OcrDownloadStatusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(51, 65, 85));
        OcrDownloadStatusText.Text = "正在从 ModelScope 下载 PP-OCRv5 中英双语模型...";

        try
        {
            var progress = new Progress<string>(msg => OcrDownloadStatusText.Text = msg);
            var dir = await WindowsTranslation.Capture.Ocr.RapidOcrModelLocator.DownloadChineseV5ModelsAsync(progress);
            OcrDownloadStatusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(5, 150, 105));
            OcrDownloadStatusText.Text = $"✓ 下载完成：{dir}（已自动启用中英双语识别）";
            RefreshOcrStatuses();
        }
        catch (Exception ex)
        {
            OcrDownloadStatusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(220, 38, 38));
            OcrDownloadStatusText.Text = $"✕ 下载失败：{ex.Message}";
        }
        finally
        {
            DownloadChineseOcrButton.IsEnabled = true;
        }
    }

    private void RefreshOcrStatuses()
    {
        OcrStatusPanel.Children.Clear();
        try
        {
            var settings = ReadSettingsFromUi();
            var statuses = _ocrEngineFactory.GetEngineStatuses(settings.Ocr);
            var ready = statuses.Where(s => s.Available).Select(s => s.Kind == OcrEngineKind.WinRtOcr ? "Windows OCR" : "RapidOCR");
            QuickOcrStatus.Text = statuses.Any(s => s.Available)
                ? $"可用引擎 · {string.Join("、", ready)}"
                : "没有可用的识别引擎，请检查模型。";
            if (settings.Ocr.PreferredEngine == OcrEngineKind.RapidOcrOnnx)
            {
                var models = WindowsTranslation.Capture.Ocr.RapidOcrModelLocator.Locate(settings.Ocr.CustomModelDirectory);
                if (models.IsComplete && models.RecPath.Contains("latin_", StringComparison.OrdinalIgnoreCase))
                    QuickOcrStatus.Text += "。识别中文建议下载中英双语模型。";
                else if (models.IsComplete && models.RecPath.Contains("ch_PP-", StringComparison.OrdinalIgnoreCase))
                    QuickOcrStatus.Text += " · 中英双语模型已安装";
            }
            foreach (var (kind, available, detail) in statuses)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var badge = new Border
                {
                    Background = new SolidColorBrush(available
                        ? WpfColor.FromRgb(209, 250, 229)
                        : WpfColor.FromRgb(254, 226, 226)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 10, 0),
                    Child = new TextBlock
                    {
                        Text = available ? "可用" : "不可用",
                        Foreground = new SolidColorBrush(available
                            ? WpfColor.FromRgb(4, 120, 87)
                            : WpfColor.FromRgb(185, 28, 28)),
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold
                    }
                };
                DockPanel.SetDock(badge, Dock.Left);
                row.Children.Add(badge);

                row.Children.Add(new TextBlock
                {
                    Text = $"{kind} — {detail}",
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(30, 41, 59))
                });
                OcrStatusPanel.Children.Add(row);
            }
        }
        catch (Exception ex)
        {
            QuickOcrStatus.Text = "无法检测本地模型，请打开文字识别页检查。";
            OcrStatusPanel.Children.Add(new TextBlock
            {
                Text = $"无法查询 OCR 引擎状态：{ex.Message}",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(185, 28, 28)),
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private void OnSpeechSettingsClick(object sender, RoutedEventArgs e) => SettingsTabs.SelectedItem = SpeechTab;

    private void OnHotkeyBoxPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Back || key == Key.Delete)
        {
            tb.Text = string.Empty;
            return;
        }

        var formatted = HotkeyParser.FormatFromWpfKey(Keyboard.Modifiers, key);
        if (!string.IsNullOrEmpty(formatted))
        {
            tb.Text = formatted;
        }
    }

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        var prefix = (string)((System.Windows.Controls.Button)sender).Tag;
        var boxes = new[] { HkTranslateWindowBox, HkTranslateRegionBox, HkToggleModeBox, HkToggleVisibilityBox, HkStopTtsBox, HkTranslateSelectionBox, HkTranslateInputBox };
        for (var i = 0; i < boxes.Length; i++)
            boxes[i].Text = prefix + (prefix == "Ctrl+" ? $"F{i + 6}" : "TRBHSGI"[i].ToString());
        HotkeyValidationText.Text = string.Empty;
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        var defaults = new HotkeySettings();
        HkTranslateWindowBox.Text = defaults.TranslateWindow;
        HkTranslateRegionBox.Text = defaults.TranslateRegion;
        HkTranslateSelectionBox.Text = defaults.TranslateSelection;
        HkTranslateInputBox.Text = defaults.TranslateInput;
        HkToggleModeBox.Text = defaults.ToggleMode;
        HkToggleVisibilityBox.Text = defaults.ToggleVisibility;
        HkStopTtsBox.Text = defaults.StopTts;
        HotkeyValidationText.Text = string.Empty;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        SaveErrorText.Visibility = Visibility.Collapsed;
        var candidate = ReadSettingsFromUi();

        var errors = new List<string>();
        var seenHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        System.Windows.Controls.TextBox? firstInvalid = null;
        void Check(string name, System.Windows.Controls.TextBox field)
        {
            ValidateHotkey(name, field.Text.Trim(), seenHotkeys, errors);
            if (errors.Count > 0) firstInvalid ??= field;
        }

        Check("整窗翻译", HkTranslateWindowBox);
        Check("框选翻译", HkTranslateRegionBox);
        Check("切换模式", HkToggleModeBox);
        Check("显示/隐藏覆盖层", HkToggleVisibilityBox);
        Check("停止朗读", HkStopTtsBox);
        Check("划词翻译", HkTranslateSelectionBox);
        Check("输入翻译", HkTranslateInputBox);

        if (errors.Count > 0)
        {
            HotkeyValidationText.Text = string.Join(Environment.NewLine, errors);
            SettingsTabs.SelectedItem = HotkeysTab;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                firstInvalid?.Focus();
                HotkeyValidationText.BringIntoView();
            });
            return;
        }

        HotkeyValidationText.Text = string.Empty;
        try
        {
            _settingsStore.Save(candidate);
        }
        catch (Exception ex)
        {
            SaveErrorText.Text = $"保存失败，请检查配置文件的写入权限后重试。{ex.Message}";
            SaveErrorText.Visibility = Visibility.Visible;
            return;
        }

        ResultSettings = candidate;
        DialogResult = true;
        Close();
    }

    private static void ValidateHotkey(
        string name,
        string text,
        Dictionary<string, string> seenHotkeys,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!HotkeyParser.TryParse(text, out var parsed, out var error))
        {
            errors.Add($"{name}：{error}");
            return;
        }

        if (seenHotkeys.TryGetValue(parsed.NormalizedText, out var existing))
        {
            errors.Add($"{name} 与 {existing} 快捷键冲突（{parsed.NormalizedText}）");
        }
        else
        {
            seenHotkeys[parsed.NormalizedText] = name;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private static void SelectComboByContent(System.Windows.Controls.ComboBox combo, string content)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Content?.ToString(), content, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private static TEnum ParseSelectedTag<TEnum>(System.Windows.Controls.ComboBox combo, TEnum fallback)
        where TEnum : struct, Enum
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<TEnum>(item.Tag?.ToString(), out var parsed))
        {
            return parsed;
        }

        return fallback;
    }
}
