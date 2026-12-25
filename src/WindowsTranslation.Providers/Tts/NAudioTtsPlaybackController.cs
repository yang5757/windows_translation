using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Providers.Tts;

public interface ITtsAudioSink : IDisposable
{
    void Configure(int sampleRate, int channels = 1, int bitsPerSample = 16);
    void WritePcm(byte[] buffer, int offset, int count, CancellationToken ct = default);
    void Start();
    void Pause();
    void Resume();
    void Stop();
    int BufferedBytes { get; }
    Task WaitForDrainAsync(CancellationToken ct);
}

public sealed class NAudioWaveOutSink : ITtsAudioSink
{
    private const int HardwareDesiredLatencyMs = 180;
    private const int HardwareBufferCount = 3;

    private readonly object _sync = new();
    private WaveOutEvent? _waveOut;
    private BufferedWaveProvider? _buffer;
    private int _sampleRate;
    private int _channels;
    private int _bitsPerSample;
    private bool _disposed;

    public int BufferedBytes
    {
        get
        {
            lock (_sync)
            {
                return _buffer?.BufferedBytes ?? 0;
            }
        }
    }

    public void Configure(int sampleRate, int channels = 1, int bitsPerSample = 16)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_waveOut is not null &&
                _buffer is not null &&
                _sampleRate == sampleRate &&
                _channels == channels &&
                _bitsPerSample == bitsPerSample)
            {
                _waveOut.Stop();
                _buffer.ClearBuffer();
                return;
            }

            DisposeOutputLocked();

            var format = new WaveFormat(sampleRate, bitsPerSample, channels);
            var provider = new BufferedWaveProvider(format)
            {
                BufferDuration = TimeSpan.FromSeconds(60),
                DiscardOnBufferOverflow = false,
                ReadFully = true
            };

            var waveOut = new WaveOutEvent
            {
                DesiredLatency = HardwareDesiredLatencyMs,
                NumberOfBuffers = HardwareBufferCount
            };

            try
            {
                waveOut.Init(provider);
            }
            catch
            {
                waveOut.Dispose();
                throw;
            }

            _waveOut = waveOut;
            _buffer = provider;
            _sampleRate = sampleRate;
            _channels = channels;
            _bitsPerSample = bitsPerSample;
        }
    }

    public void WritePcm(byte[] buffer, int offset, int count, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (count <= 0)
        {
            return;
        }

        var remaining = count;
        var cursor = offset;

        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();

            int writable;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_buffer is null)
                {
                    throw new InvalidOperationException("音频输出尚未初始化。");
                }

                var free = _buffer.BufferLength - _buffer.BufferedBytes;
                writable = Math.Min(remaining, free);
                if (writable > 0)
                {
                    _buffer.AddSamples(buffer, cursor, writable);
                    cursor += writable;
                    remaining -= writable;
                    continue;
                }
            }

            if (ct.WaitHandle.WaitOne(20))
            {
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _waveOut?.Play();
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_waveOut?.PlaybackState == PlaybackState.Playing)
            {
                _waveOut.Pause();
            }
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_waveOut?.PlaybackState == PlaybackState.Paused)
            {
                _waveOut.Play();
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            _waveOut?.Stop();
            _buffer?.ClearBuffer();
        }
    }

    public async Task WaitForDrainAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool done;
            var waitHardwareTail = false;
            lock (_sync)
            {
                if (_disposed || _waveOut is null || _buffer is null)
                {
                    done = true;
                }
                else if (_waveOut.PlaybackState == PlaybackState.Stopped)
                {
                    done = true;
                }
                else if (_waveOut.PlaybackState == PlaybackState.Playing && _buffer.BufferedBytes == 0)
                {
                    done = true;
                    waitHardwareTail = true;
                }
                else
                {
                    done = false;
                }
            }

            if (done)
            {
                if (waitHardwareTail)
                {
                    // Allow the sound driver's queued hardware buffers to finish playing out
                    // instead of clipping the end of the utterance on Stop/Configure.
                    await Task.Delay(HardwareDesiredLatencyMs, ct).ConfigureAwait(false);
                }

                return;
            }

            await Task.Delay(10, ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisposeOutputLocked();
        }
    }

    private void DisposeOutputLocked()
    {
        if (_waveOut is not null)
        {
            try
            {
                _waveOut.Stop();
            }
            catch
            {
                // Ignore device errors during disposal.
            }

            _waveOut.Dispose();
            _waveOut = null;
        }

        _buffer?.ClearBuffer();
        _buffer = null;
    }
}

public sealed class NAudioTtsPlaybackController : ITtsPlaybackController
{
    public const long DefaultMaxCacheBytes = 16 * 1024 * 1024;
    public const int DefaultMaxEntryBytes = 4 * 1024 * 1024;
    public const int DefaultMaxCacheEntries = 64;
    public const int DefaultStreamPrebufferMs = 240;

    private sealed record CachedAudio(byte[] PcmBytes, int SampleRate, int Channels, int BitsPerSample);

    private sealed class PrefetchHandle(string cacheKey, CancellationTokenSource cts)
    {
        private readonly object _sync = new();
        private readonly TaskCompletionSource<CachedAudio?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _disposed;

        public string CacheKey { get; } = cacheKey;
        public Task<CachedAudio?> Task => _tcs.Task;
        public CancellationToken Token => cts.Token;

        public void SetResult(CachedAudio? audio) => _tcs.TrySetResult(audio);

        public void Cancel()
        {
            lock (_sync)
            {
                if (_disposed) return;
                cts.Cancel();
            }
        }

        public void DisposeCts()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                cts.Dispose();
            }
        }
    }

    private sealed class BoundedAudioCache
    {
        private sealed record CacheNode(string Key, CachedAudio Audio);

        private readonly object _sync = new();
        private readonly long _maxBytes;
        private readonly int _maxEntryBytes;
        private readonly int _maxEntries;
        private readonly Dictionary<string, LinkedListNode<CacheNode>> _map = new(StringComparer.Ordinal);
        private readonly LinkedList<CacheNode> _lru = new();
        private long _totalBytes;
        private int _hits;
        private int _misses;
        private bool _disposed;

        public BoundedAudioCache(long maxBytes, int maxEntries, int maxEntryBytes)
        {
            _maxBytes = Math.Max(0, maxBytes);
            _maxEntries = Math.Max(0, maxEntries);
            _maxEntryBytes = Math.Max(0, maxEntryBytes);
        }

        public int MaxEntryBytes => _maxEntryBytes;

        public bool Contains(string key)
        {
            if (_maxBytes == 0 || _maxEntries == 0) return false;
            lock (_sync)
            {
                return _map.ContainsKey(key);
            }
        }

        public bool TryGet(string key, out CachedAudio? audio)
        {
            if (_maxBytes == 0 || _maxEntries == 0)
            {
                audio = null;
                return false;
            }

            lock (_sync)
            {
                if (_disposed)
                {
                    audio = null;
                    return false;
                }

                if (_map.TryGetValue(key, out var node))
                {
                    if (node != _lru.First)
                    {
                        _lru.Remove(node);
                        _lru.AddFirst(node);
                    }

                    _hits++;
                    audio = node.Value.Audio;
                    return true;
                }
            }

            audio = null;
            return false;
        }

        public void RecordMiss() => Interlocked.Increment(ref _misses);

        public void Set(string key, CachedAudio audio)
        {
            if (_maxBytes == 0 || _maxEntries == 0) return;
            var size = audio.PcmBytes.Length;
            if (size <= 0 || size > _maxEntryBytes || size > _maxBytes) return;

            lock (_sync)
            {
                if (_disposed) return;
                if (_map.TryGetValue(key, out var existing))
                {
                    _totalBytes -= existing.Value.Audio.PcmBytes.Length;
                    existing.Value = new CacheNode(key, audio);
                    _totalBytes += size;
                    if (existing != _lru.First)
                    {
                        _lru.Remove(existing);
                        _lru.AddFirst(existing);
                    }
                }
                else
                {
                    var node = new LinkedListNode<CacheNode>(new CacheNode(key, audio));
                    _lru.AddFirst(node);
                    _map[key] = node;
                    _totalBytes += size;
                }

                while ((_totalBytes > _maxBytes || _map.Count > _maxEntries) && _lru.Last is { } oldest)
                {
                    _lru.RemoveLast();
                    _map.Remove(oldest.Value.Key);
                    _totalBytes -= oldest.Value.Audio.PcmBytes.Length;
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _map.Clear();
                _lru.Clear();
                _totalBytes = 0;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                _map.Clear();
                _lru.Clear();
                _totalBytes = 0;
            }
        }

        public (int Hits, int Misses, int Entries, long Bytes) Snapshot()
        {
            lock (_sync)
            {
                return (_hits, Volatile.Read(ref _misses), _map.Count, _totalBytes);
            }
        }
    }

    private readonly ITtsProvider _ttsProvider;
    private readonly ITtsAudioSink _audioSink;
    private readonly BoundedAudioCache _audioCache;
    private readonly bool _enablePrefetch;
    private readonly int _streamPrebufferMs;
    private readonly object _stateLock = new();

    private List<TranslatedBlock> _queue = [];
    private int _activeIndex = -1;
    private TtsTargetContent _contentMode = TtsTargetContent.TranslatedText;
    private DoubaoTtsSettings? _lastSettings;
    private CancellationTokenSource? _activeCts;
    private long _generation;
    private int _prefetchRequests;
    private int _prefetchHits;
    private bool _disposed;

    public TtsPlaybackSnapshot Current { get; private set; } = TtsPlaybackSnapshot.IdleDefault;
    public TtsSegmentTiming? LastSegmentTiming { get; private set; }

    public event EventHandler<TtsPlaybackSnapshot>? StateChanged;
    public event EventHandler<TtsSegmentTiming>? SegmentTimingRecorded;

    public NAudioTtsPlaybackController(ITtsProvider ttsProvider)
        : this(ttsProvider, new NAudioWaveOutSink())
    {
    }

    public NAudioTtsPlaybackController(
        ITtsProvider ttsProvider,
        ITtsAudioSink audioSink,
        long maxCacheBytes = DefaultMaxCacheBytes,
        int maxCacheEntries = DefaultMaxCacheEntries,
        bool enablePrefetch = true,
        int streamPrebufferMs = DefaultStreamPrebufferMs)
    {
        _ttsProvider = ttsProvider ?? throw new ArgumentNullException(nameof(ttsProvider));
        _audioSink = audioSink ?? throw new ArgumentNullException(nameof(audioSink));
        _audioCache = new BoundedAudioCache(maxCacheBytes, maxCacheEntries, Math.Min(DefaultMaxEntryBytes, (int)Math.Min(int.MaxValue, Math.Max(0, maxCacheBytes))));
        _enablePrefetch = enablePrefetch;
        _streamPrebufferMs = Math.Clamp(streamPrebufferMs, 0, 1000);
    }

    public TtsCacheStats GetCacheStats()
    {
        var (hits, misses, entries, bytes) = _audioCache.Snapshot();
        return new TtsCacheStats(
            Hits: hits,
            Misses: misses,
            PrefetchRequests: Volatile.Read(ref _prefetchRequests),
            PrefetchHits: Volatile.Read(ref _prefetchHits),
            CachedEntries: entries,
            CachedBytes: bytes);
    }

    public void ClearAudioCache() => _audioCache.Clear();

    public Task SpeakSingleBlockAsync(
        TranslatedBlock block,
        TtsTargetContent contentMode,
        DoubaoTtsSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(settings);

        var text = BuildSpeakText(block, contentMode);
        if (string.IsNullOrWhiteSpace(text))
        {
            Stop();
            return Task.CompletedTask;
        }

        return StartQueuePlaybackAsync([block], 0, contentMode, settings.Clone(), ct);
    }

    public Task PlayDocumentAsync(
        TranslatedDocument document,
        int startIndex,
        TtsTargetContent contentMode,
        DoubaoTtsSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);

        if (document.Blocks.Count == 0)
        {
            Stop();
            return Task.CompletedTask;
        }

        var clampedStart = Math.Clamp(startIndex, 0, document.Blocks.Count - 1);
        var playable = new List<TranslatedBlock>(document.Blocks.Count);
        var mappedStartIndex = -1;

        for (var i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (string.IsNullOrWhiteSpace(BuildSpeakText(block, contentMode)))
            {
                continue;
            }

            if (mappedStartIndex < 0 && i >= clampedStart)
            {
                mappedStartIndex = playable.Count;
            }

            playable.Add(block);
        }

        if (playable.Count == 0 || mappedStartIndex < 0)
        {
            Stop();
            return Task.CompletedTask;
        }

        return StartQueuePlaybackAsync(playable, mappedStartIndex, contentMode, settings.Clone(), ct);
    }

    public void Pause()
    {
        TtsPlaybackSnapshot? snapshotToPublish = null;

        lock (_stateLock)
        {
            if (_disposed || Current.Status != TtsPlaybackStatus.Playing)
            {
                return;
            }

            try
            {
                _audioSink.Pause();
                Current = Current with { Status = TtsPlaybackStatus.Paused };
                snapshotToPublish = Current;
            }
            catch (Exception ex)
            {
                Current = Current with
                {
                    Status = TtsPlaybackStatus.Error,
                    ErrorMessage = $"暂停朗读失败：{ex.Message}"
                };
                snapshotToPublish = Current;
            }
        }

        if (snapshotToPublish is not null)
        {
            StateChanged?.Invoke(this, snapshotToPublish);
        }
    }

    public void Resume()
    {
        TtsPlaybackSnapshot? snapshotToPublish = null;

        lock (_stateLock)
        {
            if (_disposed || Current.Status != TtsPlaybackStatus.Paused)
            {
                return;
            }

            try
            {
                _audioSink.Resume();
                Current = Current with { Status = TtsPlaybackStatus.Playing };
                snapshotToPublish = Current;
            }
            catch (Exception ex)
            {
                Current = Current with
                {
                    Status = TtsPlaybackStatus.Error,
                    ErrorMessage = $"恢复朗读失败：{ex.Message}"
                };
                snapshotToPublish = Current;
            }
        }

        if (snapshotToPublish is not null)
        {
            StateChanged?.Invoke(this, snapshotToPublish);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? oldCts;
        TtsPlaybackSnapshot snapshot;

        lock (_stateLock)
        {
            _generation++;
            oldCts = _activeCts;
            _activeCts = null;
            _activeIndex = -1;

            snapshot = new TtsPlaybackSnapshot(
                Status: TtsPlaybackStatus.Idle,
                ActiveBlockId: null,
                ActiveIndex: -1,
                TotalBlocks: _queue.Count,
                ContentMode: _contentMode,
                SpeedMultiplier: Current.SpeedMultiplier,
                ErrorMessage: null);
            Current = snapshot;
        }

        CancelAndDisposeSafely(oldCts);
        StopSinkSafely();
        StateChanged?.Invoke(this, snapshot);
    }

    public Task NextAsync()
    {
        List<TranslatedBlock> queueCopy;
        int nextIndex;
        TtsTargetContent contentMode;
        DoubaoTtsSettings? settings;

        lock (_stateLock)
        {
            if (_disposed || _queue.Count == 0 || _lastSettings is null)
            {
                return Task.CompletedTask;
            }

            var currentIdx = _activeIndex < 0 ? -1 : _activeIndex;
            nextIndex = currentIdx + 1;
            if (nextIndex >= _queue.Count)
            {
                return Task.CompletedTask;
            }

            queueCopy = [.. _queue];
            contentMode = _contentMode;
            settings = _lastSettings.Clone();
        }

        return StartQueuePlaybackAsync(queueCopy, nextIndex, contentMode, settings, CancellationToken.None);
    }

    public Task PreviousAsync()
    {
        List<TranslatedBlock> queueCopy;
        int prevIndex;
        TtsTargetContent contentMode;
        DoubaoTtsSettings? settings;

        lock (_stateLock)
        {
            if (_disposed || _queue.Count == 0 || _lastSettings is null)
            {
                return Task.CompletedTask;
            }

            prevIndex = _activeIndex <= 0 ? 0 : _activeIndex - 1;
            queueCopy = [.. _queue];
            contentMode = _contentMode;
            settings = _lastSettings.Clone();
        }

        return StartQueuePlaybackAsync(queueCopy, prevIndex, contentMode, settings, CancellationToken.None);
    }

    public void Dispose()
    {
        CancellationTokenSource? oldCts;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            oldCts = _activeCts;
            _activeCts = null;
        }

        CancelAndDisposeSafely(oldCts);
        _audioCache.Dispose();
        try
        {
            _audioSink.Dispose();
        }
        catch
        {
            // Ignore disposal errors.
        }
    }

    public static string BuildSpeakText(TranslatedBlock block, TtsTargetContent contentMode)
    {
        if (block.Source.Kind == DocumentBlockKind.ImageRegion)
        {
            return string.Empty;
        }

        var source = block.Source.SourceText?.Trim() ?? string.Empty;
        var translated = block.TranslatedText?.Trim() ?? string.Empty;

        return contentMode switch
        {
            TtsTargetContent.TranslatedText => translated,
            TtsTargetContent.SourceText => source,
            TtsTargetContent.Bilingual => BuildBilingualText(source, translated),
            _ => translated
        };
    }

    private static string BuildBilingualText(string source, string translated)
    {
        if (string.IsNullOrEmpty(source))
        {
            return translated;
        }

        if (string.IsNullOrEmpty(translated))
        {
            return source;
        }

        if (string.Equals(source, translated, StringComparison.Ordinal))
        {
            return translated;
        }

        return $"{source}\n{translated}";
    }

    private async Task StartQueuePlaybackAsync(
        List<TranslatedBlock> queue,
        int startIndex,
        TtsTargetContent contentMode,
        DoubaoTtsSettings settings,
        CancellationToken externalCt)
    {
        long myGeneration;
        CancellationTokenSource? oldCts;
        CancellationTokenSource runCts;
        var speedMultiplier = CalculateSpeedMultiplier(settings.SpeechRate);

        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            myGeneration = ++_generation;
            oldCts = _activeCts;
            runCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            _activeCts = runCts;
            _queue = queue;
            _contentMode = contentMode;
            _lastSettings = settings;
            _activeIndex = startIndex;
        }

        CancelAndDisposeSafely(oldCts);
        StopSinkSafely();

        var token = runCts.Token;
        PrefetchHandle? pendingPrefetch = null;
        long? lastDrainEndTimestamp = null;
        try
        {
            for (var index = startIndex; index < queue.Count; index++)
            {
                if (token.IsCancellationRequested || !IsCurrentGeneration(myGeneration))
                {
                    return;
                }

                var block = queue[index];
                var text = BuildSpeakText(block, contentMode);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var segmentSw = Stopwatch.StartNew();

                if (!PublishStateIfCurrent(
                        myGeneration,
                        index,
                        new TtsPlaybackSnapshot(
                            TtsPlaybackStatus.Synthesizing,
                            block.Source.Id,
                            index,
                            queue.Count,
                            contentMode,
                            speedMultiplier)))
                {
                    return;
                }

                var ttsRequest = new TtsRequest(
                    Text: text,
                    Speaker: settings.Speaker,
                    SampleRate: settings.SampleRate,
                    SpeechRate: settings.SpeechRate,
                    LoudnessRate: settings.LoudnessRate);
                var cacheKey = BuildAudioCacheKey(ttsRequest, settings);
                var requestDispatchMs = segmentSw.Elapsed.TotalMilliseconds;

                CachedAudio? readyAudio = null;
                var fromCache = false;
                var fromPrefetch = false;

                if (pendingPrefetch is not null)
                {
                    var prefetch = pendingPrefetch;
                    pendingPrefetch = null;
                    if (string.Equals(prefetch.CacheKey, cacheKey, StringComparison.Ordinal))
                    {
                        readyAudio = await prefetch.Task.WaitAsync(token).ConfigureAwait(false);
                        if (readyAudio is not null)
                        {
                            fromPrefetch = true;
                            Interlocked.Increment(ref _prefetchHits);
                        }
                    }
                    else
                    {
                        prefetch.Cancel();
                    }
                }

                if (readyAudio is null && _audioCache.TryGet(cacheKey, out var cachedAudio))
                {
                    readyAudio = cachedAudio;
                    fromCache = true;
                }

                var playbackStarted = false;
                double firstAudioChunkMs = 0;
                double playbackStartMs = 0;
                double? interSegmentGapMs = null;
                var totalPcmBytes = 0;

                if (readyAudio is not null)
                {
                    var audio = readyAudio;
                    var segIndex = index;
                    var cachedFlag = fromCache;
                    var prefetchedFlag = fromPrefetch;
                    var prevDrain = lastDrainEndTimestamp;

                    // Offload sink configure and WritePcm off the caller (UI) thread while keeping ActiveBlockId synchronous above.
                    var started = await Task.Run(() =>
                    {
                        if (token.IsCancellationRequested || !IsCurrentGeneration(myGeneration))
                        {
                            return false;
                        }

                        firstAudioChunkMs = segmentSw.Elapsed.TotalMilliseconds;
                        totalPcmBytes = audio.PcmBytes.Length;
                        _audioSink.Configure(audio.SampleRate, audio.Channels, audio.BitsPerSample);
                        // Start playback after priming an initial slice so large cached clips never block WritePcm before Start().
                        var initialWrite = Math.Min(audio.PcmBytes.Length, 32768);
                        _audioSink.WritePcm(audio.PcmBytes, 0, initialWrite, token);
                        _audioSink.Start();
                        playbackStartMs = segmentSw.Elapsed.TotalMilliseconds;
                        if (prevDrain is { } prevDrainEnd)
                        {
                            interSegmentGapMs = Stopwatch.GetElapsedTime(prevDrainEnd).TotalMilliseconds;
                        }

                        if (!PublishStateIfCurrent(
                                myGeneration,
                                segIndex,
                                new TtsPlaybackSnapshot(
                                    TtsPlaybackStatus.Playing,
                                    block.Source.Id,
                                    segIndex,
                                    queue.Count,
                                    contentMode,
                                    speedMultiplier)))
                        {
                            StopSinkSafely();
                            return false;
                        }

                        RecordTiming(new TtsSegmentTiming(
                            block.Source.Id, segIndex, cachedFlag, prefetchedFlag,
                            requestDispatchMs, firstAudioChunkMs, playbackStartMs,
                            interSegmentGapMs, totalPcmBytes));

                        pendingPrefetch = TryStartPrefetch(queue, segIndex + 1, contentMode, settings, token);
                        if (initialWrite < audio.PcmBytes.Length)
                        {
                            _audioSink.WritePcm(audio.PcmBytes, initialWrite, audio.PcmBytes.Length - initialWrite, token);
                        }

                        return true;
                    }, token).ConfigureAwait(false);

                    if (!started)
                    {
                        return;
                    }

                    playbackStarted = true;
                }
                else
                {
                    _audioCache.RecordMiss();
                    MemoryStream? cacheBuffer = _audioCache.MaxEntryBytes > 0 ? new MemoryStream() : null;
                    var sampleRate = settings.SampleRate;
                    var channels = 1;
                    var bitsPerSample = 16;
                    var sinkConfigured = false;
                    var prebufferTargetBytes = 0;
                    var prebufferedBytes = 0;

                    bool TryStartStreamPlayback()
                    {
                        _audioSink.Start();
                        playbackStarted = true;
                        playbackStartMs = segmentSw.Elapsed.TotalMilliseconds;
                        if (lastDrainEndTimestamp is { } prevDrainEnd)
                        {
                            interSegmentGapMs = Stopwatch.GetElapsedTime(prevDrainEnd).TotalMilliseconds;
                        }

                        if (!PublishStateIfCurrent(
                                myGeneration,
                                index,
                                new TtsPlaybackSnapshot(
                                    TtsPlaybackStatus.Playing,
                                    block.Source.Id,
                                    index,
                                    queue.Count,
                                    contentMode,
                                    speedMultiplier)))
                        {
                            StopSinkSafely();
                            return false;
                        }

                        return true;
                    }

                    try
                    {
                        await foreach (var chunk in _ttsProvider.StreamSynthesizeAsync(ttsRequest, settings, token).ConfigureAwait(false))
                        {
                            if (token.IsCancellationRequested || !IsCurrentGeneration(myGeneration))
                            {
                                return;
                            }

                            if (chunk.Data.Length == 0)
                            {
                                continue;
                            }

                            totalPcmBytes += chunk.Data.Length;
                            if (cacheBuffer is not null)
                            {
                                if (cacheBuffer.Length + chunk.Data.Length <= _audioCache.MaxEntryBytes)
                                {
                                    cacheBuffer.Write(chunk.Data, 0, chunk.Data.Length);
                                }
                                else
                                {
                                    cacheBuffer.Dispose();
                                    cacheBuffer = null;
                                }
                            }

                            if (!sinkConfigured)
                            {
                                firstAudioChunkMs = segmentSw.Elapsed.TotalMilliseconds;
                                sampleRate = chunk.SampleRate;
                                channels = chunk.Channels;
                                bitsPerSample = chunk.BitsPerSample;
                                var bytesPerSec = Math.Max(1L, (long)sampleRate * Math.Max(1, channels) * Math.Max(1, bitsPerSample / 8));
                                prebufferTargetBytes = _streamPrebufferMs <= 0
                                    ? 0
                                    : (int)Math.Min(int.MaxValue, bytesPerSec * _streamPrebufferMs / 1000);
                                _audioSink.Configure(sampleRate, channels, bitsPerSample);
                                sinkConfigured = true;
                            }

                            _audioSink.WritePcm(chunk.Data, 0, chunk.Data.Length, token);

                            if (!playbackStarted)
                            {
                                prebufferedBytes += chunk.Data.Length;
                                if (prebufferedBytes >= prebufferTargetBytes && !TryStartStreamPlayback())
                                {
                                    return;
                                }
                            }
                        }

                        // Flush short clips whose total length is smaller than the jitter pre-buffer.
                        if (sinkConfigured && !playbackStarted)
                        {
                            if (token.IsCancellationRequested || !IsCurrentGeneration(myGeneration) || !TryStartStreamPlayback())
                            {
                                return;
                            }
                        }

                        if (playbackStarted)
                        {
                            RecordTiming(new TtsSegmentTiming(
                                block.Source.Id, index, FromCache: false, FromPrefetch: false,
                                requestDispatchMs, firstAudioChunkMs, playbackStartMs,
                                interSegmentGapMs, totalPcmBytes));

                            if (cacheBuffer is not null && cacheBuffer.Length > 0 && !token.IsCancellationRequested && IsCurrentGeneration(myGeneration))
                            {
                                _audioCache.Set(cacheKey, new CachedAudio(cacheBuffer.ToArray(), sampleRate, channels, bitsPerSample));
                            }

                            pendingPrefetch = TryStartPrefetch(queue, index + 1, contentMode, settings, token);
                        }
                    }
                    finally
                    {
                        cacheBuffer?.Dispose();
                    }
                }

                if (playbackStarted)
                {
                    await _audioSink.WaitForDrainAsync(token).ConfigureAwait(false);
                    lastDrainEndTimestamp = Stopwatch.GetTimestamp();
                }
            }

            if (IsCurrentGeneration(myGeneration))
            {
                StopSinkSafely();
                PublishStateIfCurrent(
                    myGeneration,
                    -1,
                    new TtsPlaybackSnapshot(
                        TtsPlaybackStatus.Idle,
                        null,
                        -1,
                        queue.Count,
                        contentMode,
                        speedMultiplier));
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGeneration(myGeneration))
            {
                StopSinkSafely();
                PublishStateIfCurrent(
                    myGeneration,
                    -1,
                    new TtsPlaybackSnapshot(
                        TtsPlaybackStatus.Idle,
                        null,
                        -1,
                        queue.Count,
                        contentMode,
                        speedMultiplier));
            }
        }
        catch (Exception ex)
        {
            StopSinkSafely();
            if (IsCurrentGeneration(myGeneration))
            {
                var failedIndex = Current.ActiveIndex;
                var failedBlockId = failedIndex >= 0 && failedIndex < queue.Count
                    ? queue[failedIndex].Source.Id
                    : null;

                PublishStateIfCurrent(
                    myGeneration,
                    failedIndex,
                    new TtsPlaybackSnapshot(
                        TtsPlaybackStatus.Error,
                        failedBlockId,
                        failedIndex,
                        queue.Count,
                        contentMode,
                        speedMultiplier,
                        $"语音朗读失败：{ex.Message}"));
            }
        }
        finally
        {
            pendingPrefetch?.Cancel();
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeCts, runCts))
                {
                    _activeCts = null;
                }
            }

            runCts.Dispose();
        }
    }

    private PrefetchHandle? TryStartPrefetch(
        List<TranslatedBlock> queue,
        int startIndex,
        TtsTargetContent contentMode,
        DoubaoTtsSettings settings,
        CancellationToken parentToken)
    {
        if (!_enablePrefetch || parentToken.IsCancellationRequested || startIndex >= queue.Count)
        {
            return null;
        }

        for (var i = startIndex; i < queue.Count; i++)
        {
            var text = BuildSpeakText(queue[i], contentMode);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var nextRequest = new TtsRequest(
                Text: text,
                Speaker: settings.Speaker,
                SampleRate: settings.SampleRate,
                SpeechRate: settings.SpeechRate,
                LoudnessRate: settings.LoudnessRate);
            var nextKey = BuildAudioCacheKey(nextRequest, settings);
            if (_audioCache.Contains(nextKey))
            {
                return null;
            }

            var prefetchCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            Interlocked.Increment(ref _prefetchRequests);
            var handle = new PrefetchHandle(nextKey, prefetchCts);
            _ = RunPrefetchAsync(nextRequest, nextKey, settings, handle);
            return handle;
        }

        return null;
    }

    private async Task RunPrefetchAsync(
        TtsRequest request,
        string cacheKey,
        DoubaoTtsSettings settings,
        PrefetchHandle handle)
    {
        CachedAudio? result = null;
        try
        {
            using var buffer = new MemoryStream();
            var sampleRate = settings.SampleRate;
            var channels = 1;
            var bitsPerSample = 16;
            var hasFormat = false;
            var maxPrefetchBytes = _audioCache.MaxEntryBytes > 0 ? _audioCache.MaxEntryBytes : DefaultMaxEntryBytes;

            await foreach (var chunk in _ttsProvider.StreamSynthesizeAsync(request, settings, handle.Token).ConfigureAwait(false))
            {
                if (handle.Token.IsCancellationRequested)
                {
                    return;
                }

                if (chunk.Data.Length == 0)
                {
                    continue;
                }

                if (!hasFormat)
                {
                    sampleRate = chunk.SampleRate;
                    channels = chunk.Channels;
                    bitsPerSample = chunk.BitsPerSample;
                    hasFormat = true;
                }

                if (buffer.Length + chunk.Data.Length > maxPrefetchBytes)
                {
                    return;
                }

                buffer.Write(chunk.Data, 0, chunk.Data.Length);
            }

            if (handle.Token.IsCancellationRequested || buffer.Length == 0)
            {
                return;
            }

            var audio = new CachedAudio(buffer.ToArray(), sampleRate, channels, bitsPerSample);
            _audioCache.Set(cacheKey, audio);
            result = audio;
        }
        catch
        {
            // Prefetch failures are ignored; foreground playback will synthesize and report errors normally.
            result = null;
        }
        finally
        {
            handle.SetResult(result);
            handle.DisposeCts();
        }
    }

    private void RecordTiming(TtsSegmentTiming timing)
    {
        LastSegmentTiming = timing;
        SegmentTimingRecorded?.Invoke(this, timing);
    }

    internal static string BuildAudioCacheKey(TtsRequest request, DoubaoTtsSettings settings)
    {
        var resourceId = string.IsNullOrWhiteSpace(settings.ResourceId)
            ? DoubaoTtsV3Provider.DefaultSeedTts3Model
            : settings.ResourceId.Trim();
        var isSeedTts3 = DoubaoTtsV3Provider.IsSeedTts3Mode(settings.Endpoint, resourceId);
        var defaultSpeaker = isSeedTts3 ? "multi_female_vv_v3_uranus_bigtts" : "zh_female_vv_uranus_bigtts";
        var speaker = string.IsNullOrWhiteSpace(request.Speaker)
            ? (string.IsNullOrWhiteSpace(settings.Speaker) ? defaultSpeaker : settings.Speaker.Trim())
            : request.Speaker.Trim();
        var resolvedUrl = DoubaoTtsV3Provider.ResolveRequestUrl(settings.Endpoint, speaker, isSeedTts3);
        var sampleRate = request.SampleRate > 0 ? request.SampleRate : (settings.SampleRate > 0 ? settings.SampleRate : 24000);
        var speechRate = Math.Clamp(request.SpeechRate, -50, 100);
        var loudnessRate = Math.Clamp(request.LoudnessRate, -50, 100);
        var authScope = isSeedTts3 || settings.AuthMode == DoubaoAuthMode.ApiKeyV3
            ? $"k:{(settings.ApiKey ?? string.Empty).Trim()}"
            : $"a:{(settings.AppId ?? string.Empty).Trim()}:{(settings.AccessKey ?? string.Empty).Trim()}";
        var payload = $"{resolvedUrl}\0{resourceId}\0{speaker}\0{sampleRate}\0{speechRate}\0{loudnessRate}\0{authScope}\0{request.Text.Trim()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private bool IsCurrentGeneration(long generation)
    {
        lock (_stateLock)
        {
            return !_disposed && _generation == generation;
        }
    }

    private bool PublishStateIfCurrent(long generation, int activeIndex, TtsPlaybackSnapshot snapshot)
    {
        lock (_stateLock)
        {
            if (_disposed || _generation != generation)
            {
                return false;
            }

            _activeIndex = activeIndex;
            Current = snapshot;
        }

        StateChanged?.Invoke(this, snapshot);
        return true;
    }

    private static double CalculateSpeedMultiplier(int speechRate) =>
        Math.Round(1.0 + Math.Clamp(speechRate, -50, 100) / 100.0, 2);

    private void StopSinkSafely()
    {
        try
        {
            _audioSink.Stop();
        }
        catch
        {
            // Ignore sink stop failures when audio device is unavailable.
        }
    }

    private static void CancelAndDisposeSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by completing task.
        }
    }
}
