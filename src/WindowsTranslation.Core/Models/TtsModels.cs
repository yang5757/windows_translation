namespace WindowsTranslation.Core.Models;

public enum DoubaoAuthMode
{
    ApiKeyV3,
    AppIdAccessKeyV3
}

public enum TtsTargetContent
{
    TranslatedText,
    SourceText,
    Bilingual
}

public sealed record TtsVoicePreset(
    string SpeakerId,
    string DisplayName,
    string LanguageTag,
    string RecommendedResourceId);

public enum TtsPlaybackStatus
{
    Idle,
    Synthesizing,
    Playing,
    Paused,
    Error
}

public sealed record TtsPlaybackSnapshot(
    TtsPlaybackStatus Status,
    string? ActiveBlockId,
    int ActiveIndex,
    int TotalBlocks,
    TtsTargetContent ContentMode,
    double SpeedMultiplier,
    string? ErrorMessage = null)
{
    public static TtsPlaybackSnapshot IdleDefault =>
        new(TtsPlaybackStatus.Idle, null, -1, 0, TtsTargetContent.TranslatedText, 1.0);
}

public sealed record TtsRequest(
    string Text,
    string Speaker,
    int SampleRate = 24000,
    int SpeechRate = 0,
    int LoudnessRate = 0);

public sealed record PcmAudioChunk(
    byte[] Data,
    int SampleRate,
    int Channels = 1,
    int BitsPerSample = 16);

public sealed record TtsSegmentTiming(
    string BlockId,
    int SegmentIndex,
    bool FromCache,
    bool FromPrefetch,
    double RequestDispatchMs,
    double FirstAudioChunkMs,
    double PlaybackStartMs,
    double? InterSegmentGapMs,
    int TotalPcmBytes);

public sealed record TtsCacheStats(
    int Hits,
    int Misses,
    int PrefetchRequests,
    int PrefetchHits,
    int CachedEntries,
    long CachedBytes);
