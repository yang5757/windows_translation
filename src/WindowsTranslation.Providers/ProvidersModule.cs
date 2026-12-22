using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Providers.Storage;
using WindowsTranslation.Providers.Translation;
using WindowsTranslation.Providers.Tts;

namespace WindowsTranslation.Providers;

public sealed record ProviderServices(
    ISettingsStore SettingsStore,
    ITranslationCache TranslationCache,
    ITranslationProvider TranslationProvider,
    ITtsProvider TtsProvider,
    ITtsPlaybackController TtsPlaybackController);

public static class ProvidersModule
{
    public static ProviderServices CreateDefault()
    {
        var settingsStore = new DpapiSettingsStore();
        var translationCache = new FileBackedTranslationCache();
        var translationProvider = new DeepSeekTranslationProvider();
        var ttsProvider = new DoubaoTtsV3Provider();
        var ttsPlaybackController = new NAudioTtsPlaybackController(ttsProvider);

        return new ProviderServices(
            settingsStore,
            translationCache,
            translationProvider,
            ttsProvider,
            ttsPlaybackController);
    }
}
