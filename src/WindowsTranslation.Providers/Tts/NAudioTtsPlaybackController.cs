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
                DesiredLatency = 120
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
                }
                else
                {
                    done = false;
                }
            }

            if (done)
            {
                return;
            }

            await Task.Delay(25, ct).ConfigureAwait(false);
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
    private readonly ITtsProvider _ttsProvider;
    private readonly ITtsAudioSink _audioSink;
    private readonly object _stateLock = new();

    private List<TranslatedBlock> _queue = [];
    private int _activeIndex = -1;
    private TtsTargetContent _contentMode = TtsTargetContent.TranslatedText;
    private DoubaoTtsSettings? _lastSettings;
    private CancellationTokenSource? _activeCts;
    private long _generation;
    private bool _disposed;

    public TtsPlaybackSnapshot Current { get; private set; } = TtsPlaybackSnapshot.IdleDefault;

    public event EventHandler<TtsPlaybackSnapshot>? StateChanged;

    public NAudioTtsPlaybackController(ITtsProvider ttsProvider)
        : this(ttsProvider, new NAudioWaveOutSink())
    {
    }

    public NAudioTtsPlaybackController(ITtsProvider ttsProvider, ITtsAudioSink audioSink)
    {
        _ttsProvider = ttsProvider ?? throw new ArgumentNullException(nameof(ttsProvider));
        _audioSink = audioSink ?? throw new ArgumentNullException(nameof(audioSink));
    }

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

                var playbackStarted = false;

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

                    if (!playbackStarted)
                    {
                        _audioSink.Configure(chunk.SampleRate, chunk.Channels, chunk.BitsPerSample);
                        _audioSink.WritePcm(chunk.Data, 0, chunk.Data.Length, token);
                        _audioSink.Start();
                        playbackStarted = true;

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
                            return;
                        }
                    }
                    else
                    {
                        _audioSink.WritePcm(chunk.Data, 0, chunk.Data.Length, token);
                    }
                }

                if (playbackStarted)
                {
                    await _audioSink.WaitForDrainAsync(token).ConfigureAwait(false);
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
