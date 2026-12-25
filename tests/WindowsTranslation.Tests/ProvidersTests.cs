using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;
using WindowsTranslation.Providers;
using WindowsTranslation.Providers.Storage;
using WindowsTranslation.Providers.Translation;
using WindowsTranslation.Providers.Tts;
using Xunit;

namespace WindowsTranslation.Tests;

public sealed class ProvidersTests
{
    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class FakeTtsProvider : ITtsProvider
    {
        private readonly Func<TtsRequest, DoubaoTtsSettings, CancellationToken, Task<PcmAudioChunk>> _chunkFactory;

        public ConcurrentQueue<TtsRequest> ReceivedRequests { get; } = new();

        public FakeTtsProvider(Func<TtsRequest, DoubaoTtsSettings, CancellationToken, Task<PcmAudioChunk>> chunkFactory)
        {
            _chunkFactory = chunkFactory;
        }

        public async IAsyncEnumerable<PcmAudioChunk> StreamSynthesizeAsync(
            TtsRequest request,
            DoubaoTtsSettings settings,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            ReceivedRequests.Enqueue(request);
            yield return await _chunkFactory(request, settings, ct).ConfigureAwait(false);
        }

        public Task<ProviderTestResult> TestConnectionAsync(DoubaoTtsSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ProviderTestResult(true, "OK", TimeSpan.FromMilliseconds(1)));

        public IReadOnlyList<TtsVoicePreset> GetPresets() => [];
    }

    private sealed class MockAudioSink : ITtsAudioSink
    {
        private readonly bool _blockDrain;
        private readonly bool _throwOnConfigure;
        private TaskCompletionSource _drainGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int ConfigureCount { get; private set; }
        public int StartCount { get; private set; }
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }
        public int StopCount { get; private set; }
        public int TotalBytesWritten { get; private set; }
        public int BufferedBytes => 0;

        public MockAudioSink(bool blockDrain = false, bool throwOnConfigure = false)
        {
            _blockDrain = blockDrain;
            _throwOnConfigure = throwOnConfigure;
        }

        public void Configure(int sampleRate, int channels = 1, int bitsPerSample = 16)
        {
            if (_throwOnConfigure)
            {
                throw new InvalidOperationException("No audio output device found");
            }

            ConfigureCount++;
            _drainGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void WritePcm(byte[] buffer, int offset, int count, CancellationToken ct = default)
        {
            TotalBytesWritten += count;
        }

        public void Start() => StartCount++;
        public void Pause() => PauseCount++;
        public void Resume() => ResumeCount++;

        public void Stop()
        {
            StopCount++;
            _drainGate.TrySetCanceled();
        }

        public async Task WaitForDrainAsync(CancellationToken ct)
        {
            if (!_blockDrain)
            {
                return;
            }

            using var reg = ct.Register(() => _drainGate.TrySetCanceled(ct));
            await _drainGate.Task;
        }

        public void ReleaseDrain() => _drainGate.TrySetResult();

        public void Dispose()
        {
            _drainGate.TrySetCanceled();
        }
    }

    private static string CreateTempFilePath(string fileName)
    {
        var dir = Path.Combine(Path.GetTempPath(), "WindowsTranslationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, fileName);
    }

    private static void CleanupTempFile(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup errors.
        }
    }

    [Fact]
    public void Settings_PreserveDesktopPreferencesAndReadOlderFiles()
    {
        var path = CreateTempFilePath("preferences.json");
        try
        {
            File.WriteAllText(path, """{"Overlay":{"ReaderFontFamily":"Segoe UI"},"Hotkeys":{"TranslateWindow":"F9"}}""");
            var store = new DpapiSettingsStore(path);
            var settings = store.Load();
            Assert.Equal("F9", settings.Hotkeys.TranslateWindow);
            Assert.Equal("Ctrl+Alt+G", settings.Hotkeys.TranslateSelection);
            Assert.Equal("Ctrl+Alt+I", settings.Hotkeys.TranslateInput);
            Assert.False(settings.Overlay.AutoSpeakSelection);
            Assert.True(settings.Overlay.ShowSelectionPhonetics);
            Assert.Equal(TtsTargetContent.TranslatedText, settings.Overlay.SelectionSpeechContent);
            settings.Overlay.AutoSpeakSelection = true;
            settings.Overlay.ShowSelectionPhonetics = false;
            settings.Overlay.SelectionSpeechContent = TtsTargetContent.SourceText;
            settings.Hotkeys.TranslateSelection = "F8";
            settings.Hotkeys.TranslateInput = "F7";
            Assert.Equal("Segoe UI", settings.Overlay.ReaderFontFamily);
            Assert.Equal(1, settings.Overlay.ToolbarOpacity);
            settings.Overlay.ToolbarOpacity = 0.1;
            settings.Overlay.ToolbarX = -850;
            settings.Overlay.FavoriteApps = ["editor"];
            settings.Overlay.ReaderFontSize = 80;
            var clone = settings.Clone();
            clone.Overlay.FavoriteApps[0] = "other";
            store.Save(settings);
            var read = store.Load();
            Assert.Equal("editor", Assert.Single(read.Overlay.FavoriteApps));
            Assert.Equal("F8", read.Hotkeys.TranslateSelection);
            Assert.Equal("F7", read.Hotkeys.TranslateInput);
            Assert.True(read.Overlay.AutoSpeakSelection);
            Assert.False(read.Overlay.ShowSelectionPhonetics);
            Assert.Equal(TtsTargetContent.SourceText, read.Overlay.SelectionSpeechContent);
            read.Hotkeys.TranslateSelection = "";
            read.Hotkeys.TranslateInput = "";
            store.Save(read);
            var cleared = store.Load();
            Assert.Empty(cleared.Hotkeys.TranslateSelection);
            Assert.Empty(cleared.Hotkeys.TranslateInput);
            Assert.Equal(-850, read.Overlay.ToolbarX);
            Assert.Equal(0.55, read.Overlay.ToolbarOpacity);
            Assert.Equal(28, read.Overlay.ReaderFontSize);
        }
        finally
        {
            CleanupTempFile(path);
        }
    }

    [Fact]
    public void DpapiSettingsStore_EncryptsSecretsOnDiskAndRoundTripsPlaintext()
    {
        var path = CreateTempFilePath("settings.json");
        try
        {
            var store = new DpapiSettingsStore(path);
            var settings = new AppSettings
            {
                DeepSeek = new DeepSeekSettings
                {
                    BaseUrl = "https://api.deepseek.com/",
                    ApiKey = "sk-deepseek-secret-999",
                    Model = "deepseek-chat",
                    TargetLanguage = "简体中文"
                },
                DoubaoTts = new DoubaoTtsSettings
                {
                    AuthMode = DoubaoAuthMode.AppIdAccessKeyV3,
                    ApiKey = "doubao-apikey-secret-111",
                    AppId = "app-id-12345",
                    AccessKey = "doubao-accesskey-secret-222",
                    ResourceId = "seed-tts-2.0",
                    Speaker = "zh_female_vv_uranus_bigtts"
                }
            };

            store.Save(settings);

            Assert.Equal("sk-deepseek-secret-999", settings.DeepSeek.ApiKey);
            Assert.Equal("doubao-apikey-secret-111", settings.DoubaoTts.ApiKey);
            Assert.Equal("doubao-accesskey-secret-222", settings.DoubaoTts.AccessKey);

            var rawJson = File.ReadAllText(path, Encoding.UTF8);
            Assert.DoesNotContain("sk-deepseek-secret-999", rawJson);
            Assert.DoesNotContain("doubao-apikey-secret-111", rawJson);
            Assert.DoesNotContain("doubao-accesskey-secret-222", rawJson);
            Assert.Contains("dpapi:", rawJson);

            var loaded = store.Load();
            Assert.Equal("sk-deepseek-secret-999", loaded.DeepSeek.ApiKey);
            Assert.Equal("doubao-apikey-secret-111", loaded.DoubaoTts.ApiKey);
            Assert.Equal("doubao-accesskey-secret-222", loaded.DoubaoTts.AccessKey);
            Assert.Equal("app-id-12345", loaded.DoubaoTts.AppId);
            Assert.Equal(DoubaoAuthMode.AppIdAccessKeyV3, loaded.DoubaoTts.AuthMode);
            Assert.Equal("https://api.deepseek.com", loaded.DeepSeek.BaseUrl);
        }
        finally
        {
            CleanupTempFile(path);
        }
    }

    [Fact]
    public void DpapiSettingsStore_CorruptJsonAndCorruptCiphertext_FallbackSafely()
    {
        var path = CreateTempFilePath("corrupt-settings.json");
        try
        {
            File.WriteAllText(path, "{ not valid json !!!", Encoding.UTF8);
            var store = new DpapiSettingsStore(path);

            var fallback = store.Load();
            Assert.NotNull(fallback);
            Assert.Equal("https://api.deepseek.com", fallback.DeepSeek.BaseUrl);
            Assert.Equal("doubao-seed-tts-3.0", fallback.DoubaoTts.ResourceId);
            Assert.Equal(string.Empty, fallback.DeepSeek.ApiKey);

            File.WriteAllText(
                path,
                """{"DeepSeek":{"ApiKey":"dpapi:!!!invalid-base64!!!"},"DoubaoTts":{"ApiKey":"dpapi:AAECAw=="}}""",
                Encoding.UTF8);

            var partial = store.Load();
            Assert.Equal(string.Empty, partial.DeepSeek.ApiKey);
            Assert.Equal(string.Empty, partial.DoubaoTts.ApiKey);
        }
        finally
        {
            CleanupTempFile(path);
        }
    }

    [Fact]
    public void FileBackedTranslationCache_LruEvictionAndPersistenceReload()
    {
        var path = CreateTempFilePath("translation-cache.json");
        try
        {
            using (var cache = new FileBackedTranslationCache(path, maxCapacity: 2, debounceDelay: TimeSpan.FromSeconds(5)))
            {
                cache.Set("k1", "v1");
                cache.Set("k2", "v2");
                Assert.Equal(2, cache.Count);

                Assert.True(cache.TryGet("k1", out var val1));
                Assert.Equal("v1", val1);

                cache.Set("k3", "v3");
                Assert.Equal(2, cache.Count);
                Assert.False(cache.TryGet("k2", out _));
                Assert.True(cache.TryGet("k1", out _));
                Assert.True(cache.TryGet("k3", out _));

                cache.Flush();
            }

            using var reloaded = new FileBackedTranslationCache(path, maxCapacity: 2);
            Assert.Equal(2, reloaded.Count);
            Assert.True(reloaded.TryGet("k1", out var r1));
            Assert.Equal("v1", r1);
            Assert.True(reloaded.TryGet("k3", out var r3));
            Assert.Equal("v3", r3);
            Assert.False(reloaded.TryGet("k2", out _));
        }
        finally
        {
            CleanupTempFile(path);
        }
    }

    [Fact]
    public async Task DeepSeekTranslationProvider_NormalizesUrl_SendsAuth_StripsFences_AlignsBatch()
    {
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", DeepSeekTranslationProvider.NormalizeEndpoint("https://api.deepseek.com"));
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", DeepSeekTranslationProvider.NormalizeEndpoint("https://api.deepseek.com/"));
        Assert.Equal("https://proxy.example.com/v1/chat/completions", DeepSeekTranslationProvider.NormalizeEndpoint("https://proxy.example.com/v1"));
        Assert.Equal("https://proxy.example.com/v1/chat/completions", DeepSeekTranslationProvider.NormalizeEndpoint("https://proxy.example.com/v1/"));

        Uri? capturedUri = null;
        string? capturedAuth = null;
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            var assistantContent = """
                ```json
                {
                  "translations": [
                    { "id": "b-2", "text": "使用人工智能赚钱。" },
                    { "id": "b-1", "text": "文件" }
                  ]
                }
                ```
                """;

            var responsePayload = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new { message = new { content = assistantContent } }
                }
            });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responsePayload, Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var provider = new DeepSeekTranslationProvider(httpClient, retryBaseDelay: TimeSpan.Zero);

        var settings = new DeepSeekSettings
        {
            BaseUrl = "https://proxy.example.com/v1",
            ApiKey = "sk-test-key",
            Model = "deepseek-chat",
            TargetLanguage = "简体中文",
            CustomPrompt = "保留英文专有名词"
        };

        var items = new[]
        {
            new TranslationBatchItem("b-1", "File", DocumentBlockKind.UiLabel),
            new TranslationBatchItem("b-2", "Earn money with AI.", DocumentBlockKind.Paragraph)
        };

        var result = await provider.TranslateBatchAsync(items, settings);

        Assert.Equal("https://proxy.example.com/v1/chat/completions", capturedUri?.ToString());
        Assert.Equal("Bearer sk-test-key", capturedAuth);
        Assert.NotNull(capturedBody);
        Assert.Contains("保留英文专有名词", capturedBody);
        Assert.Contains("json_object", capturedBody);

        Assert.Null(result.Warning);
        Assert.Equal("文件", result.Translations["b-1"]);
        Assert.Equal("使用人工智能赚钱。", result.Translations["b-2"]);
    }

    [Fact]
    public async Task DeepSeekTranslationProvider_RetriesOn429_AndReports401InChinese()
    {
        var attempts = 0;
        var retryHandler = new StubHttpMessageHandler((_, _) =>
        {
            attempts++;
            if (attempts <= 2)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"error":{"message":"rate limited"}}""", Encoding.UTF8, "application/json")
                });
            }

            var okJson = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new { message = new { content = """{"translations":[{"id":"b-1","text":"你好"}]}""" } }
                }
            });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(okJson, Encoding.UTF8, "application/json")
            });
        });

        using var retryClient = new HttpClient(retryHandler);
        var retryProvider = new DeepSeekTranslationProvider(retryClient, retryBaseDelay: TimeSpan.Zero);
        var settings = new DeepSeekSettings { ApiKey = "sk-valid" };

        var okResult = await retryProvider.TranslateBatchAsync(
            [new TranslationBatchItem("b-1", "Hello", DocumentBlockKind.UiLabel)],
            settings);

        Assert.Equal(3, attempts);
        Assert.Equal("你好", okResult.Translations["b-1"]);

        var authAttempts = 0;
        var authHandler = new StubHttpMessageHandler((_, _) =>
        {
            authAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"error":{"message":"Authentication Fails"}}""", Encoding.UTF8, "application/json")
            });
        });

        using var authClient = new HttpClient(authHandler);
        var authProvider = new DeepSeekTranslationProvider(authClient, retryBaseDelay: TimeSpan.Zero);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authProvider.TranslateBatchAsync(
                [new TranslationBatchItem("b-1", "Hello", DocumentBlockKind.UiLabel)],
                settings));

        Assert.Equal(1, authAttempts);
        Assert.Contains("401", ex.Message);

        var testResult = await authProvider.TestConnectionAsync(settings);
        Assert.False(testResult.Success);
        Assert.Contains("401", testResult.Message);
    }

    [Fact]
    public async Task DoubaoTtsV3Provider_SeedTts3Protocol_Url_Headers_Body_JsonlAudioAndError()
    {
        var captured = new List<(Uri Uri, Dictionary<string, string> Headers, string Body)>();
        var pcm1 = new byte[] { 10, 20, 30, 40 };
        var pcm2 = new byte[] { 50, 60, 70, 80 };

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            var headers = req.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            var body = await req.Content!.ReadAsStringAsync(ct);
            captured.Add((req.RequestUri!, headers, body));

            if (body.Contains("ERR_30", StringComparison.Ordinal))
            {
                var err = """{"event":"error","code":4001,"message":"voice not found"}""" + "\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(err, Encoding.UTF8, "text/plain")
                };
            }

            var jsonl = new StringBuilder();
            jsonl.AppendLine("""{"event":"ready"}""");
            jsonl.AppendLine($$"""{"event":"audio","audio":"{{Convert.ToBase64String(pcm1)}}"}""");
            jsonl.AppendLine($$"""{"event":"audio","audio":"{{Convert.ToBase64String(pcm2)}}"}""");
            jsonl.AppendLine("""{"event":"final","reason":"TTS_STREAM_FINAL_REASON_CLOSED","is_final":true}""");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonl.ToString(), Encoding.UTF8, "text/plain")
            };
        });

        using var httpClient = new HttpClient(handler);
        var provider = new DoubaoTtsV3Provider(httpClient);

        Assert.Contains(provider.GetPresets(), p => p.SpeakerId == "multi_female_vv_v3_uranus_bigtts" && p.RecommendedResourceId == "doubao-seed-tts-3.0");

        var settings = new DoubaoTtsSettings
        {
            ApiKey = "seed3-key-xyz",
            ResourceId = "doubao-seed-tts-3.0",
            Speaker = "multi_female_vv_v3_uranus_bigtts",
            SampleRate = 24000,
            SpeechRate = 20,
            LoudnessRate = -10
        };

        var chunks = new List<PcmAudioChunk>();
        await foreach (var c in provider.StreamSynthesizeAsync(new TtsRequest("测试 3.0 合成", "multi_female_vv_v3_uranus_bigtts", 24000, 20, -10), settings))
        {
            chunks.Add(c);
        }

        Assert.Equal(2, chunks.Count);
        Assert.Equal(pcm1, chunks[0].Data);
        Assert.Equal(pcm2, chunks[1].Data);

        Assert.Equal("https://voice.cn-beijing.volces.com/api/v3/text-to-speech/multi_female_vv_v3_uranus_bigtts/streaming", captured[0].Uri.ToString());
        Assert.Equal("seed3-key-xyz", captured[0].Headers["X-Api-Key"]);
        Assert.False(captured[0].Headers.ContainsKey("X-Api-Resource-Id"));

        using (var doc = JsonDocument.Parse(captured[0].Body))
        {
            Assert.Equal("测试 3.0 合成", doc.RootElement.GetProperty("text").GetString());
            Assert.Equal("doubao-seed-tts-3.0", doc.RootElement.GetProperty("model_id").GetString());
            Assert.Equal("pcm", doc.RootElement.GetProperty("output_format").GetProperty("format").GetString());
            Assert.Equal(24000, doc.RootElement.GetProperty("output_format").GetProperty("sample_rate").GetInt32());
            Assert.Equal(1.2, doc.RootElement.GetProperty("voice_settings").GetProperty("speed").GetDouble(), 2);
            Assert.Equal(0.9, doc.RootElement.GetProperty("voice_settings").GetProperty("volume").GetDouble(), 2);
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in provider.StreamSynthesizeAsync(new TtsRequest("ERR_30", "multi_female_vv_v3_uranus_bigtts"), settings))
            {
            }
        });
        Assert.Contains("voice not found", ex.Message);
    }

    [Fact]
    public async Task DoubaoTtsV3Provider_AuthModes_BodyShape_NdjsonStreamingAndErrorHandling()
    {
        var capturedRequests = new List<(Dictionary<string, string> Headers, string Body)>();
        var chunk1 = new byte[] { 1, 2, 3, 4 };
        var chunk2 = new byte[] { 5, 6, 7, 8 };

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            var headers = req.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            var body = await req.Content!.ReadAsStringAsync(ct);
            capturedRequests.Add((headers, body));

            if (body.Contains("TRIGGER_ERROR", StringComparison.Ordinal))
            {
                var errStream = """{"code":3001,"message":"invalid speaker"}""" + "\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(errStream, Encoding.UTF8, "application/json")
                };
            }

            var ndjson = new StringBuilder();
            ndjson.AppendLine($$"""{"code":0,"message":"","data":"{{Convert.ToBase64String(chunk1)}}"}""");
            ndjson.AppendLine($$"""data: {"code":0,"message":"","data":"{{Convert.ToBase64String(chunk2)}}"}""");
            ndjson.AppendLine("""{"code":20000000,"message":"ok"}""");
            ndjson.AppendLine($$"""{"code":0,"message":"","data":"{{Convert.ToBase64String(new byte[] { 9, 9 })}}"}""");

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ndjson.ToString(), Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var provider = new DoubaoTtsV3Provider(httpClient);

        var presets = provider.GetPresets();
        Assert.Contains(presets, p => p.SpeakerId == "zh_female_vv_uranus_bigtts");
        Assert.Contains(presets, p => p.SpeakerId == "zh_female_cancan_mars_bigtts");

        var apiKeySettings = new DoubaoTtsSettings
        {
            AuthMode = DoubaoAuthMode.ApiKeyV3,
            ApiKey = "doubao-v3-api-key",
            ResourceId = "seed-tts-2.0",
            Speaker = "zh_female_vv_uranus_bigtts",
            SampleRate = 24000
        };

        var received = new List<PcmAudioChunk>();
        await foreach (var c in provider.StreamSynthesizeAsync(new TtsRequest("你好世界", "zh_female_vv_uranus_bigtts", 24000, 10, -5), apiKeySettings))
        {
            received.Add(c);
        }

        Assert.Equal(2, received.Count);
        Assert.Equal(chunk1, received[0].Data);
        Assert.Equal(chunk2, received[1].Data);
        Assert.Equal(24000, received[0].SampleRate);
        Assert.Equal(1, received[0].Channels);
        Assert.Equal(16, received[0].BitsPerSample);

        var (headers1, body1) = capturedRequests[0];
        Assert.Equal("seed-tts-2.0", headers1["X-Api-Resource-Id"]);
        Assert.True(Guid.TryParse(headers1["X-Api-Request-Id"], out _));
        Assert.Equal("doubao-v3-api-key", headers1["X-Api-Key"]);
        Assert.False(headers1.ContainsKey("X-Api-App-Id"));
        Assert.False(headers1.ContainsKey("X-Api-Access-Key"));

        using (var doc = JsonDocument.Parse(body1))
        {
            Assert.Equal("windows-translation", doc.RootElement.GetProperty("user").GetProperty("uid").GetString());
            var reqParams = doc.RootElement.GetProperty("req_params");
            Assert.Equal("你好世界", reqParams.GetProperty("text").GetString());
            Assert.Equal("zh_female_vv_uranus_bigtts", reqParams.GetProperty("speaker").GetString());
            var audioParams = reqParams.GetProperty("audio_params");
            Assert.Equal("pcm", audioParams.GetProperty("format").GetString());
            Assert.Equal(24000, audioParams.GetProperty("sample_rate").GetInt32());
            Assert.Equal(10, audioParams.GetProperty("speech_rate").GetInt32());
            Assert.Equal(-5, audioParams.GetProperty("loudness_rate").GetInt32());
        }

        var appIdSettings = new DoubaoTtsSettings
        {
            AuthMode = DoubaoAuthMode.AppIdAccessKeyV3,
            AppId = "my-app-id",
            AccessKey = "my-access-key",
            ResourceId = "seed-tts-1.0",
            Speaker = "zh_female_cancan_mars_bigtts"
        };

        var testConn = await provider.TestConnectionAsync(appIdSettings);
        Assert.True(testConn.Success);

        var (headers2, _) = capturedRequests[1];
        Assert.Equal("seed-tts-1.0", headers2["X-Api-Resource-Id"]);
        Assert.Equal("my-app-id", headers2["X-Api-App-Id"]);
        Assert.Equal("my-access-key", headers2["X-Api-Access-Key"]);
        Assert.False(headers2.ContainsKey("X-Api-Key"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in provider.StreamSynthesizeAsync(new TtsRequest("TRIGGER_ERROR", "bad_speaker"), apiKeySettings))
            {
            }
        });
        Assert.Contains("3001", ex.Message);
        Assert.Contains("invalid speaker", ex.Message);
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_QueueStateTransitions_NextPreviousStopAndBilingual()
    {
        var sink = new MockAudioSink(blockDrain: true);
        var fakeTts = new FakeTtsProvider(static async (req, _, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            return new PcmAudioChunk([1, 2, 3, 4], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);

        var history = new ConcurrentQueue<TtsPlaybackSnapshot>();
        var playingBlock0 = new TaskCompletionSource<TtsPlaybackSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playingBlock1 = new TaskCompletionSource<TtsPlaybackSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var returnedToBlock0 = new TaskCompletionSource<TtsPlaybackSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedBlock1Once = false;

        controller.StateChanged += (_, snap) =>
        {
            history.Enqueue(snap);
            if (snap.Status == TtsPlaybackStatus.Playing && snap.ActiveBlockId == "b-1" && !reachedBlock1Once)
            {
                playingBlock0.TrySetResult(snap);
            }
            else if (snap.Status == TtsPlaybackStatus.Playing && snap.ActiveBlockId == "b-2")
            {
                reachedBlock1Once = true;
                playingBlock1.TrySetResult(snap);
            }
            else if (snap.Status == TtsPlaybackStatus.Playing && snap.ActiveBlockId == "b-1" && reachedBlock1Once)
            {
                returnedToBlock0.TrySetResult(snap);
            }
        };

        var capture = new CaptureResult(true, [1], 100, 100, new PixelRect(0, 0, 100, 100), DpiScale.Identity, 1, "Win", 1);
        var imgBlock = new DocumentBlock("img-0", DocumentBlockKind.ImageRegion, new PixelRect(0, 0, 10, 10), "", [1], ColorRgb.Black, ColorRgb.White, 0, false, 0);
        var block1 = new DocumentBlock("b-1", DocumentBlockKind.Heading, new PixelRect(0, 10, 100, 20), "Hello", null, ColorRgb.Black, ColorRgb.White, 20, true, 1);
        var block2 = new DocumentBlock("b-2", DocumentBlockKind.Paragraph, new PixelRect(0, 40, 100, 20), "World", null, ColorRgb.Black, ColorRgb.White, 14, false, 2);

        var doc = new TranslatedDocument(
            capture,
            new LayoutDocument([imgBlock, block1, block2], 100, 100, ColorRgb.Black, ColorRgb.White, true, false),
            [
                new TranslatedBlock(imgBlock, "", false),
                new TranslatedBlock(block1, "你好", false),
                new TranslatedBlock(block2, "世界", false)
            ],
            "简体中文",
            DateTimeOffset.UtcNow,
            0,
            1);

        var settings = new DoubaoTtsSettings { SpeechRate = 20 };

        var playTask = controller.PlayDocumentAsync(doc, 0, TtsTargetContent.Bilingual, settings);

        var snap0 = await playingBlock0.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, snap0.ActiveIndex);
        Assert.Equal(2, snap0.TotalBlocks);
        Assert.Equal(1.2, snap0.SpeedMultiplier);

        controller.Pause();
        Assert.Equal(TtsPlaybackStatus.Paused, controller.Current.Status);
        Assert.Equal(1, sink.PauseCount);

        controller.Resume();
        Assert.Equal(TtsPlaybackStatus.Playing, controller.Current.Status);
        Assert.Equal(1, sink.ResumeCount);

        var nextTask = controller.NextAsync();
        var snap1 = await playingBlock1.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("b-2", snap1.ActiveBlockId);
        Assert.Equal(1, snap1.ActiveIndex);

        var prevTask = controller.PreviousAsync();
        var snapBack = await returnedToBlock0.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("b-1", snapBack.ActiveBlockId);
        Assert.Equal(0, snapBack.ActiveIndex);

        controller.Stop();
        Assert.Equal(TtsPlaybackStatus.Idle, controller.Current.Status);
        Assert.Null(controller.Current.ActiveBlockId);

        await Task.WhenAll(playTask, nextTask, prevTask).WaitAsync(TimeSpan.FromSeconds(5));

        var snapshots = history.ToArray();
        Assert.Contains(snapshots, s => s.Status == TtsPlaybackStatus.Synthesizing && s.ActiveBlockId == "b-1");
        Assert.Contains(snapshots, s => s.Status == TtsPlaybackStatus.Playing && s.ActiveBlockId == "b-1");
        Assert.Contains(snapshots, s => s.Status == TtsPlaybackStatus.Playing && s.ActiveBlockId == "b-2");

        Assert.Contains(fakeTts.ReceivedRequests, r => r.Text == "Hello\n你好");
        Assert.Contains(fakeTts.ReceivedRequests, r => r.Text == "World\n世界");
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_AudioDeviceError_TransitionsToErrorWithoutCrashing()
    {
        var failingSink = new MockAudioSink(blockDrain: false, throwOnConfigure: true);
        var fakeTts = new FakeTtsProvider(static async (req, _, _) =>
        {
            await Task.Yield();
            return new PcmAudioChunk([1, 2], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, failingSink);
        var block = new TranslatedBlock(
            new DocumentBlock("b-1", DocumentBlockKind.Paragraph, new PixelRect(0, 0, 50, 20), "Hi", null, ColorRgb.Black, ColorRgb.White, 14, false, 0),
            "你好",
            false);

        await controller.SpeakSingleBlockAsync(block, TtsTargetContent.TranslatedText, new DoubaoTtsSettings());

        Assert.Equal(TtsPlaybackStatus.Error, controller.Current.Status);
        Assert.Contains("No audio output device found", controller.Current.ErrorMessage);
    }

    [Fact]
    public void ProvidersModule_CreateDefault_WiresAllServices()
    {
        var services = ProvidersModule.CreateDefault();
        try
        {
            Assert.IsType<DpapiSettingsStore>(services.SettingsStore);
            Assert.IsType<FileBackedTranslationCache>(services.TranslationCache);
            Assert.IsType<DeepSeekTranslationProvider>(services.TranslationProvider);
            Assert.IsType<DoubaoTtsV3Provider>(services.TtsProvider);
            Assert.IsType<NAudioTtsPlaybackController>(services.TtsPlaybackController);
        }
        finally
        {
            services.TtsPlaybackController.Dispose();
            (services.TranslationCache as IDisposable)?.Dispose();
        }
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_AudioCacheDistinguishesParamsAndEnforcesByteCap()
    {
        var sink = new MockAudioSink(blockDrain: false);
        var fakeTts = new FakeTtsProvider(static async (req, _, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            return new PcmAudioChunk(new byte[1024], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink, maxCacheBytes: 2048, maxCacheEntries: 4);
        var b1 = new TranslatedBlock(new DocumentBlock("b-1", DocumentBlockKind.Paragraph, default, "One", null, ColorRgb.Black, ColorRgb.White, 14, false, 0), "第一句", false);
        var b2 = new TranslatedBlock(new DocumentBlock("b-2", DocumentBlockKind.Paragraph, default, "Two", null, ColorRgb.Black, ColorRgb.White, 14, false, 1), "第二句", false);
        var b3 = new TranslatedBlock(new DocumentBlock("b-3", DocumentBlockKind.Paragraph, default, "Three", null, ColorRgb.Black, ColorRgb.White, 14, false, 2), "第三句", false);

        var settings = new DoubaoTtsSettings { ApiKey = "k1", Speaker = "voice-a", SpeechRate = 0 };
        await controller.SpeakSingleBlockAsync(b1, TtsTargetContent.TranslatedText, settings);
        await controller.SpeakSingleBlockAsync(b1, TtsTargetContent.TranslatedText, settings);
        Assert.Single(fakeTts.ReceivedRequests);
        Assert.True(controller.LastSegmentTiming!.FromCache);

        // Changing speaker or speech rate must miss cache and call provider again.
        var voiceB = settings.Clone();
        voiceB.Speaker = "voice-b";
        await controller.SpeakSingleBlockAsync(b1, TtsTargetContent.TranslatedText, voiceB);
        Assert.Equal(2, fakeTts.ReceivedRequests.Count);
        Assert.False(controller.LastSegmentTiming!.FromCache);

        var faster = settings.Clone();
        faster.SpeechRate = 25;
        await controller.SpeakSingleBlockAsync(b1, TtsTargetContent.TranslatedText, faster);
        Assert.Equal(3, fakeTts.ReceivedRequests.Count);

        // Byte cap (2048 bytes = max 2 entries of 1024 bytes) evicts oldest entries.
        await controller.SpeakSingleBlockAsync(b2, TtsTargetContent.TranslatedText, settings);
        await controller.SpeakSingleBlockAsync(b3, TtsTargetContent.TranslatedText, settings);
        var stats = controller.GetCacheStats();
        Assert.True(stats.CachedBytes <= 2048);
        Assert.Equal(2, stats.CachedEntries);
        Assert.Equal(1, stats.Hits);
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_PrefetchesNextSegmentAndRecordsTimings()
    {
        var sink = new MockAudioSink(blockDrain: true);
        var prefetchedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeTts = new FakeTtsProvider(async (req, _, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (req.Text == "第二段") prefetchedSecond.TrySetResult();
            return new PcmAudioChunk([1, 2, 3, 4], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);
        var timings = new ConcurrentQueue<TtsSegmentTiming>();
        controller.SegmentTimingRecorded += (_, t) => timings.Enqueue(t);

        var capture = new CaptureResult(true, [1], 100, 100, new PixelRect(0, 0, 100, 100), DpiScale.Identity, 1, "Doc", 1);
        var blocks = new[]
        {
            new TranslatedBlock(new DocumentBlock("b-1", DocumentBlockKind.Paragraph, default, "One", null, ColorRgb.Black, ColorRgb.White, 14, false, 0), "第一段", false),
            new TranslatedBlock(new DocumentBlock("b-2", DocumentBlockKind.Paragraph, default, "Two", null, ColorRgb.Black, ColorRgb.White, 14, false, 1), "第二段", false)
        };
        var doc = new TranslatedDocument(capture, new LayoutDocument(blocks.Select(b => b.Source).ToList(), 100, 100, ColorRgb.Black, ColorRgb.White, false, false),
            blocks, "简体中文", DateTimeOffset.UtcNow, 0, 1);

        var playTask = controller.PlayDocumentAsync(doc, 0, TtsTargetContent.TranslatedText, new DoubaoTtsSettings { ApiKey = "k1" });
        await prefetchedSecond.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sink.ReleaseDrain();

        // Wait for second segment to reach Playing (after Configure creates its drain gate).
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((controller.Current.ActiveBlockId != "b-2" || controller.Current.Status != TtsPlaybackStatus.Playing)
               && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        sink.ReleaseDrain();
        await playTask.WaitAsync(TimeSpan.FromSeconds(5));

        var recorded = timings.ToArray();
        Assert.Equal(2, recorded.Length);
        Assert.False(recorded[0].FromPrefetch);
        Assert.Null(recorded[0].InterSegmentGapMs);
        Assert.True(recorded[1].FromPrefetch);
        Assert.NotNull(recorded[1].InterSegmentGapMs);
        var stats = controller.GetCacheStats();
        Assert.Equal(1, stats.PrefetchRequests);
        Assert.Equal(1, stats.PrefetchHits);
        Assert.Equal(2, fakeTts.ReceivedRequests.Count);
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_StopCancelsPrefetchAndPreventsStalePlayback()
    {
        var sink = new MockAudioSink(blockDrain: true);
        var prefetchCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeTts = new FakeTtsProvider(async (req, _, ct) =>
        {
            if (req.Text == "第二段")
            {
                prefetchStarted.TrySetResult();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                }
                catch (OperationCanceledException)
                {
                    prefetchCancelled.TrySetResult();
                    throw;
                }
            }

            return new PcmAudioChunk([1, 2, 3, 4], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);
        var capture = new CaptureResult(true, [1], 100, 100, new PixelRect(0, 0, 100, 100), DpiScale.Identity, 1, "Doc", 1);
        var blocks = new[]
        {
            new TranslatedBlock(new DocumentBlock("b-1", DocumentBlockKind.Paragraph, default, "One", null, ColorRgb.Black, ColorRgb.White, 14, false, 0), "第一段", false),
            new TranslatedBlock(new DocumentBlock("b-2", DocumentBlockKind.Paragraph, default, "Two", null, ColorRgb.Black, ColorRgb.White, 14, false, 1), "第二段", false)
        };
        var doc = new TranslatedDocument(capture, new LayoutDocument(blocks.Select(b => b.Source).ToList(), 100, 100, ColorRgb.Black, ColorRgb.White, false, false),
            blocks, "简体中文", DateTimeOffset.UtcNow, 0, 1);

        var playTask = controller.PlayDocumentAsync(doc, 0, TtsTargetContent.TranslatedText, new DoubaoTtsSettings { ApiKey = "k1" });
        await prefetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var startsBeforeStop = sink.StartCount;

        controller.Stop();
        await prefetchCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await playTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TtsPlaybackStatus.Idle, controller.Current.Status);
        Assert.Equal(startsBeforeStop, sink.StartCount);
        Assert.Equal(4, sink.TotalBytesWritten);
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_SelectionPopupCloseStopNeverPlaysLateAudio()
    {
        var sink = new MockAudioSink(blockDrain: false);
        var synthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLateChunk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeTts = new FakeTtsProvider(async (req, _, ct) =>
        {
            synthesisStarted.TrySetResult();
            await releaseLateChunk.Task;
            return new PcmAudioChunk([9, 8, 7, 6], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);
        var selectionBlock = new TranslatedBlock(
            new DocumentBlock("selection-123", DocumentBlockKind.Paragraph, default, "Hi", null, ColorRgb.Black, ColorRgb.White, 14, false, 0),
            "你好",
            false);

        var speakTask = controller.SpeakSingleBlockAsync(selectionBlock, TtsTargetContent.TranslatedText, new DoubaoTtsSettings { ApiKey = "k1" });
        await synthesisStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("selection-123", controller.Current.ActiveBlockId);

        // Simulate SelectionWindow.Closed calling Stop() when ActiveBlockId matches.
        if (controller.Current.ActiveBlockId == "selection-123")
        {
            controller.Stop();
        }

        releaseLateChunk.TrySetResult();
        await speakTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(TtsPlaybackStatus.Idle, controller.Current.Status);
        Assert.Equal(0, sink.StartCount);
        Assert.Equal(0, sink.TotalBytesWritten);
        Assert.Equal(0, controller.GetCacheStats().CachedEntries);
    }

    private sealed class OrderTrackingSink : ITtsAudioSink
    {
        public List<string> Events { get; } = [];
        public int BufferedBytes => 0;

        public void Configure(int sampleRate, int channels = 1, int bitsPerSample = 16) => Events.Add("configure");
        public void WritePcm(byte[] buffer, int offset, int count, CancellationToken ct = default) => Events.Add($"write:{count}");
        public void Start() => Events.Add("start");
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public Task WaitForDrainAsync(CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_LargeCachedClip_StartsBeforeWritingRemainder()
    {
        var sink = new OrderTrackingSink();
        var largePcm = new byte[48000];
        var fakeTts = new FakeTtsProvider(async (req, _, ct) =>
        {
            await Task.Yield();
            return new PcmAudioChunk(largePcm, req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);
        var block = new TranslatedBlock(
            new DocumentBlock("b-large", DocumentBlockKind.Paragraph, default, "Long", null, ColorRgb.Black, ColorRgb.White, 14, false, 0),
            "较长缓存音频段落",
            false);
        var settings = new DoubaoTtsSettings { ApiKey = "k1" };

        await controller.SpeakSingleBlockAsync(block, TtsTargetContent.TranslatedText, settings);
        sink.Events.Clear();

        await controller.SpeakSingleBlockAsync(block, TtsTargetContent.TranslatedText, settings);
        Assert.Single(fakeTts.ReceivedRequests);
        Assert.Equal(["configure", "write:32768", "start", "write:15232"], sink.Events);
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_NextReusesPrefetchedAudioAndVoiceSwitchNeverPlaysOldVoice()
    {
        var sink = new MockAudioSink(blockDrain: true);
        var secondPrefetched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var voiceBPlaying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeTts = new FakeTtsProvider(async (req, _, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (req.Text == "第二段") secondPrefetched.TrySetResult();
            return new PcmAudioChunk([1, 2, 3, 4], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);
        controller.StateChanged += (_, s) =>
        {
            if (s.Status == TtsPlaybackStatus.Playing && s.ActiveBlockId == "b-1" && s.ContentMode == TtsTargetContent.SourceText)
                voiceBPlaying.TrySetResult();
        };

        var capture = new CaptureResult(true, [1], 100, 100, new PixelRect(0, 0, 100, 100), DpiScale.Identity, 1, "Doc", 1);
        var blocks = new[]
        {
            new TranslatedBlock(new DocumentBlock("b-1", DocumentBlockKind.Paragraph, default, "Hello", null, ColorRgb.Black, ColorRgb.White, 14, false, 0), "第一段", false),
            new TranslatedBlock(new DocumentBlock("b-2", DocumentBlockKind.Paragraph, default, "World", null, ColorRgb.Black, ColorRgb.White, 14, false, 1), "第二段", false)
        };
        var doc = new TranslatedDocument(capture, new LayoutDocument(blocks.Select(b => b.Source).ToList(), 100, 100, ColorRgb.Black, ColorRgb.White, false, false),
            blocks, "简体中文", DateTimeOffset.UtcNow, 0, 1);

        var settingsA = new DoubaoTtsSettings { ApiKey = "k1", Speaker = "voice-a" };
        var play1 = controller.PlayDocumentAsync(doc, 0, TtsTargetContent.TranslatedText, settingsA);
        await secondPrefetched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Wait briefly for prefetch task to commit into cache before skipping with NextAsync.
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (controller.GetCacheStats().CachedEntries < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        var nextTask = controller.NextAsync();
        deadline = DateTime.UtcNow.AddSeconds(2);
        while (controller.Current.ActiveBlockId != "b-2" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        // Jumping via NextAsync hit the prefetched cache entry without a 3rd provider request.
        Assert.Equal(2, fakeTts.ReceivedRequests.Count);

        // Switching content mode & voice mid-playback stops old playback and requests new voice.
        var settingsB = new DoubaoTtsSettings { ApiKey = "k1", Speaker = "voice-b" };
        var switchTask = controller.SpeakSingleBlockAsync(blocks[0], TtsTargetContent.SourceText, settingsB);
        await voiceBPlaying.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, fakeTts.ReceivedRequests.Count);
        Assert.Equal("voice-b", fakeTts.ReceivedRequests.Last().Speaker);
        Assert.Equal("Hello", fakeTts.ReceivedRequests.Last().Text);

        controller.Stop();
        await Task.WhenAll(play1, nextTask, switchTask).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_HandlesNullCredentialsWithoutNullReference()
    {
        var sink = new MockAudioSink(blockDrain: false);
        var fakeTts = new FakeTtsProvider(static async (req, _, ct) =>
        {
            await Task.Yield();
            return new PcmAudioChunk([1, 2], req.SampleRate, 1, 16);
        });

        using var controller = new NAudioTtsPlaybackController(fakeTts, sink);
        var block = new TranslatedBlock(
            new DocumentBlock("b-null", DocumentBlockKind.Paragraph, default, "Hello", null, ColorRgb.Black, ColorRgb.White, 14, false, 0),
            "你好",
            false);
        var settings = new DoubaoTtsSettings
        {
            AuthMode = DoubaoAuthMode.AppIdAccessKeyV3,
            Endpoint = DoubaoTtsV3Provider.LegacyV3Endpoint,
            ResourceId = "seed-tts-2.0",
            ApiKey = null!,
            AppId = null!,
            AccessKey = null!
        };

        await controller.SpeakSingleBlockAsync(block, TtsTargetContent.TranslatedText, settings);
        Assert.Equal(TtsPlaybackStatus.Idle, controller.Current.Status);
        Assert.Single(fakeTts.ReceivedRequests);
    }

    private sealed class MultiChunkFakeTtsProvider(IReadOnlyList<int> chunkSizes) : ITtsProvider
    {
        public async IAsyncEnumerable<PcmAudioChunk> StreamSynthesizeAsync(
            TtsRequest request,
            DoubaoTtsSettings settings,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var size in chunkSizes)
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                yield return new PcmAudioChunk(new byte[size], request.SampleRate, 1, 16);
            }
        }

        public Task<ProviderTestResult> TestConnectionAsync(DoubaoTtsSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ProviderTestResult(true, "OK", TimeSpan.Zero));

        public IReadOnlyList<TtsVoicePreset> GetPresets() => [];
    }

    [Fact]
    public async Task NAudioTtsPlaybackController_StreamPrebuffer_DelaysStartUntilThresholdAndFlushesShortClips()
    {
        // 24kHz 16-bit mono = 48,000 B/s -> 240ms jitter pre-buffer = 11,520 bytes.
        // With 4,000 B chunks, Start() must wait until 3rd chunk (12,000 B >= 11,520 B), then stream 4th chunk.
        var sink = new OrderTrackingSink();
        var tts = new MultiChunkFakeTtsProvider([4000, 4000, 4000, 4000]);
        using var controller = new NAudioTtsPlaybackController(tts, sink);
        var block = new TranslatedBlock(
            new DocumentBlock("b-stream", DocumentBlockKind.Paragraph, default, "Stream", null, ColorRgb.Black, ColorRgb.White, 14, false, 0),
            "流式预缓冲测试",
            false);

        await controller.SpeakSingleBlockAsync(block, TtsTargetContent.TranslatedText, new DoubaoTtsSettings { ApiKey = "k1", SampleRate = 24000 });
        Assert.Equal(["configure", "write:4000", "write:4000", "write:4000", "start", "write:4000"], sink.Events);

        // Short clip (< 11,520 B) must still start immediately on stream end without hanging.
        var shortSink = new OrderTrackingSink();
        var shortTts = new MultiChunkFakeTtsProvider([2000]);
        using var shortController = new NAudioTtsPlaybackController(shortTts, shortSink);
        await shortController.SpeakSingleBlockAsync(block, TtsTargetContent.TranslatedText, new DoubaoTtsSettings { ApiKey = "k1", SampleRate = 24000 });
        Assert.Equal(["configure", "write:2000", "start"], shortSink.Events);
    }
}


