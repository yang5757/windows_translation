using WindowsTranslation.Core.Interfaces;

namespace WindowsTranslation.Providers;

public sealed record ProviderServices(
    ISettingsStore SettingsStore,
    ITranslationCache TranslationCache,
    ITranslationProvider TranslationProvider,
    ITtsProvider TtsProvider,
    ITtsPlaybackController TtsPlaybackController);

public static class ProvidersModule
{
    public static ProviderServices CreateDefault() =>
        throw new NotImplementedException("Pending implementation by providers module.");
}
