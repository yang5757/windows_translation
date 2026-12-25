namespace WindowsTranslation.Core.Models;

public sealed class DeepSeekSettings
{
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "deepseek-chat";
    public string TargetLanguage { get; set; } = "简体中文";
    public string CustomPrompt { get; set; } = string.Empty;
    public int MaxConcurrency { get; set; } = 4;
    public int MaxBatchChars { get; set; } = 1800;
    public int TimeoutSeconds { get; set; } = 45;

    public DeepSeekSettings Clone() => (DeepSeekSettings)MemberwiseClone();
}

public sealed class DoubaoTtsSettings
{
    public string Endpoint { get; set; } = "https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming";
    public DoubaoAuthMode AuthMode { get; set; } = DoubaoAuthMode.ApiKeyV3;
    public string ApiKey { get; set; } = string.Empty;
    public string AppId { get; set; } = string.Empty;
    public string AccessKey { get; set; } = string.Empty;
    public string ResourceId { get; set; } = "doubao-seed-tts-3.0";
    public string Speaker { get; set; } = "multi_female_vv_v3_uranus_bigtts";
    public int SampleRate { get; set; } = 24000;
    public int SpeechRate { get; set; } = 0;
    public int LoudnessRate { get; set; } = 0;
    public TtsTargetContent DefaultContentMode { get; set; } = TtsTargetContent.TranslatedText;

    public DoubaoTtsSettings Clone() => (DoubaoTtsSettings)MemberwiseClone();
}

public sealed class OcrSettings
{
    public OcrEngineKind PreferredEngine { get; set; } = OcrEngineKind.RapidOcrOnnx;
    public bool FallbackToWinRt { get; set; } = true;
    public string WinRtLanguageTag { get; set; } = "en-US";
    public string CustomModelDirectory { get; set; } = string.Empty;

    public OcrSettings Clone() => (OcrSettings)MemberwiseClone();
}

public sealed class OverlaySettings
{
    public bool ShowSelectionPhonetics { get; set; } = true;
    public bool AutoSpeakSelection { get; set; }
    public TtsTargetContent SelectionSpeechContent { get; set; } = TtsTargetContent.TranslatedText;
    public bool ToolbarExpanded { get; set; }
    public bool ToolbarAutoCollapse { get; set; }
    public bool ToolbarSnap { get; set; } = true;
    public bool PinPlayback { get; set; } = true;
    public bool PinVisibility { get; set; }
    public double ToolbarOpacity { get; set; } = 1;
    public int? ToolbarX { get; set; }
    public int? ToolbarY { get; set; }
    public string[] FavoriteApps { get; set; } = [];
    public int ReaderFontSize { get; set; } = 16;
    public double ReaderLineSpacing { get; set; } = 1.6;
    public int ReaderWidth { get; set; } = 880;
    public ReaderTheme ReaderTheme { get; set; }
    public ReaderLayout ReaderLayout { get; set; }
    public OverlayRenderMode DefaultMode { get; set; } = OverlayRenderMode.InPlaceOverlay;
    public bool AutoSuggestBilingualReader { get; set; } = true;
    public bool AutoFollowEnabled { get; set; } = false;
    public int AutoFollowDebounceMs { get; set; } = 600;
    public double OverlayOpacity { get; set; } = 0.96;
    public string ReaderFontFamily { get; set; } = "Microsoft YaHei UI";

    public OverlaySettings Clone()
    {
        var copy = (OverlaySettings)MemberwiseClone();
        copy.FavoriteApps = [.. FavoriteApps];
        return copy;
    }
}

public enum ReaderTheme { Automatic, Light, Dark }
public enum ReaderLayout { Stacked, Parallel, TranslationOnly }

public sealed class HotkeySettings
{
    public string TranslateWindow { get; set; } = "Ctrl+Shift+T";
    public string TranslateRegion { get; set; } = "Ctrl+Shift+R";
    public string TranslateSelection { get; set; } = "Ctrl+Alt+G";
    public string TranslateInput { get; set; } = "Ctrl+Alt+I";
    public string ToggleMode { get; set; } = "Ctrl+Shift+B";
    public string ToggleVisibility { get; set; } = "Ctrl+Shift+H";
    public string StopTts { get; set; } = "Ctrl+Shift+S";

    public HotkeySettings Clone() => (HotkeySettings)MemberwiseClone();
}

public sealed class AppSettings
{
    public DeepSeekSettings DeepSeek { get; set; } = new();
    public DoubaoTtsSettings DoubaoTts { get; set; } = new();
    public OcrSettings Ocr { get; set; } = new();
    public OverlaySettings Overlay { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();

    public AppSettings Clone() => new()
    {
        DeepSeek = DeepSeek.Clone(),
        DoubaoTts = DoubaoTts.Clone(),
        Ocr = Ocr.Clone(),
        Overlay = Overlay.Clone(),
        Hotkeys = Hotkeys.Clone()
    };

    public void Normalize()
    {
        DeepSeek.BaseUrl = string.IsNullOrWhiteSpace(DeepSeek.BaseUrl)
            ? "https://api.deepseek.com"
            : DeepSeek.BaseUrl.Trim().TrimEnd('/');
        DeepSeek.Model = string.IsNullOrWhiteSpace(DeepSeek.Model) ? "deepseek-chat" : DeepSeek.Model.Trim();
        DeepSeek.TargetLanguage = string.IsNullOrWhiteSpace(DeepSeek.TargetLanguage) ? "简体中文" : DeepSeek.TargetLanguage.Trim();
        DeepSeek.MaxConcurrency = Math.Clamp(DeepSeek.MaxConcurrency, 1, 8);
        DeepSeek.MaxBatchChars = Math.Clamp(DeepSeek.MaxBatchChars, 400, 6000);
        DeepSeek.TimeoutSeconds = Math.Clamp(DeepSeek.TimeoutSeconds, 10, 180);

        DoubaoTts.Endpoint = string.IsNullOrWhiteSpace(DoubaoTts.Endpoint)
            ? "https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming"
            : DoubaoTts.Endpoint.Trim();
        DoubaoTts.ResourceId = string.IsNullOrWhiteSpace(DoubaoTts.ResourceId) ? "doubao-seed-tts-3.0" : DoubaoTts.ResourceId.Trim();
        DoubaoTts.Speaker = string.IsNullOrWhiteSpace(DoubaoTts.Speaker) ? "multi_female_vv_v3_uranus_bigtts" : DoubaoTts.Speaker.Trim();
        DoubaoTts.SampleRate = DoubaoTts.SampleRate is 8000 or 16000 or 22050 or 24000 or 32000 or 44100 or 48000
            ? DoubaoTts.SampleRate
            : 24000;
        DoubaoTts.SpeechRate = Math.Clamp(DoubaoTts.SpeechRate, -50, 100);
        DoubaoTts.LoudnessRate = Math.Clamp(DoubaoTts.LoudnessRate, -50, 100);

        Overlay.AutoFollowDebounceMs = Math.Clamp(Overlay.AutoFollowDebounceMs, 250, 5000);
        Overlay.FavoriteApps ??= [];
        Overlay.ToolbarOpacity = Math.Clamp(Overlay.ToolbarOpacity, 0.55, 1);
        Overlay.ReaderFontSize = Math.Clamp(Overlay.ReaderFontSize, 12, 28);
        Overlay.ReaderLineSpacing = Math.Clamp(Overlay.ReaderLineSpacing, 1.3, 2.1);
        Overlay.ReaderWidth = Math.Clamp(Overlay.ReaderWidth, 560, 1440);
        Overlay.OverlayOpacity = Math.Clamp(Overlay.OverlayOpacity, 0.4, 1.0);
    }
}
