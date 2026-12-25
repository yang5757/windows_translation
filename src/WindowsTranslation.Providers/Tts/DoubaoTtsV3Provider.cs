using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Providers.Tts;

public sealed class DoubaoTtsV3Provider : ITtsProvider
{
    public const string SeedTts3Endpoint = "https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming";
    public const string LegacyV3Endpoint = "https://openspeech.bytedance.com/api/v3/tts/unidirectional";
    public const string DefaultEndpoint = SeedTts3Endpoint;
    public const string DefaultSeedTts3Model = "doubao-seed-tts-3.0";
    private const int StreamEndCode = 20000000;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly IReadOnlyList<TtsVoicePreset> CuratedPresets =
    [
        new TtsVoicePreset("multi_female_vv_v3_uranus_bigtts", "Vivi 3.0（多语种自然女声）", "zh-CN", "doubao-seed-tts-3.0"),
        new TtsVoicePreset("multi_male_m191_v3_uranus_bigtts", "云舟 3.0（沉稳自然男声）", "zh-CN", "doubao-seed-tts-3.0"),
        new TtsVoicePreset("multi_female_xiaohe_v3_uranus_bigtts", "小何 3.0（温柔自然女声）", "zh-CN", "doubao-seed-tts-3.0"),
        new TtsVoicePreset("multi_female_tuanzi_v3_uranus_bigtts", "团子 3.0（清新女声）", "zh-CN", "doubao-seed-tts-3.0"),
        new TtsVoicePreset("multi_female_xiaoxue_v3_uranus_bigtts", "有声阅读 3.0（自然讲述女声）", "zh-CN", "doubao-seed-tts-3.0"),
        new TtsVoicePreset("zh_female_vv_uranus_bigtts", "Vivi 2.0（旧版 2.0 接口）", "zh-CN", "seed-tts-2.0"),
        new TtsVoicePreset("zh_male_m191_uranus_bigtts", "云舟 2.0（旧版 2.0 接口）", "zh-CN", "seed-tts-2.0"),
        new TtsVoicePreset("zh_female_xiaohe_uranus_bigtts", "小何 2.0（旧版 2.0 接口）", "zh-CN", "seed-tts-2.0"),
        new TtsVoicePreset("en_female_dacey_uranus_bigtts", "Dacey 2.0（旧版英文 2.0）", "en-US", "seed-tts-2.0"),
        new TtsVoicePreset("zh_female_cancan_mars_bigtts", "灿灿 1.0（旧版 1.0 接口）", "zh-CN", "seed-tts-1.0")
    ];

    private readonly HttpClient _httpClient;

    public DoubaoTtsV3Provider()
        : this(CreateDefaultHttpClient())
    {
    }

    public DoubaoTtsV3Provider(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public IReadOnlyList<TtsVoicePreset> GetPresets() => CuratedPresets;

    public async IAsyncEnumerable<PcmAudioChunk> StreamSynthesizeAsync(
        TtsRequest request,
        DoubaoTtsSettings settings,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            yield break;
        }

        var resourceId = string.IsNullOrWhiteSpace(settings.ResourceId)
            ? DefaultSeedTts3Model
            : settings.ResourceId.Trim();
        var isSeedTts3 = IsSeedTts3Mode(settings.Endpoint, resourceId);

        ValidateCredentials(settings, isSeedTts3);

        var defaultSpeaker = isSeedTts3 ? "multi_female_vv_v3_uranus_bigtts" : "zh_female_vv_uranus_bigtts";
        var speaker = string.IsNullOrWhiteSpace(request.Speaker)
            ? (string.IsNullOrWhiteSpace(settings.Speaker) ? defaultSpeaker : settings.Speaker.Trim())
            : request.Speaker.Trim();
        var sampleRate = request.SampleRate > 0
            ? request.SampleRate
            : (settings.SampleRate > 0 ? settings.SampleRate : 24000);
        var speechRate = Math.Clamp(request.SpeechRate, -50, 100);
        var loudnessRate = Math.Clamp(request.LoudnessRate, -50, 100);

        var targetUrl = ResolveRequestUrl(settings.Endpoint, speaker, isSeedTts3);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, targetUrl);

        string jsonBody;
        if (isSeedTts3)
        {
            httpRequest.Headers.TryAddWithoutValidation("X-Api-Key", settings.ApiKey.Trim());
            var modelId = string.Equals(resourceId, "seed-tts-3.0", StringComparison.OrdinalIgnoreCase)
                ? DefaultSeedTts3Model
                : resourceId;
            var speed = Math.Round(Math.Clamp(1.0 + speechRate / 100.0, 0.5, 2.0), 2);
            var volume = Math.Round(Math.Clamp(1.0 + loudnessRate / 100.0, 0.5, 2.0), 2);

            var payload3 = new
            {
                text = request.Text,
                model_id = modelId,
                output_format = new
                {
                    format = "pcm",
                    sample_rate = sampleRate
                },
                voice_settings = new
                {
                    speed,
                    volume
                },
                enable_subtitle = false
            };
            jsonBody = JsonSerializer.Serialize(payload3, SerializerOptions);
        }
        else
        {
            httpRequest.Headers.TryAddWithoutValidation("X-Api-Resource-Id", resourceId);
            httpRequest.Headers.TryAddWithoutValidation("X-Api-Request-Id", Guid.NewGuid().ToString());

            if (settings.AuthMode == DoubaoAuthMode.ApiKeyV3)
            {
                httpRequest.Headers.TryAddWithoutValidation("X-Api-Key", settings.ApiKey.Trim());
            }
            else
            {
                httpRequest.Headers.TryAddWithoutValidation("X-Api-App-Id", settings.AppId.Trim());
                httpRequest.Headers.TryAddWithoutValidation("X-Api-Access-Key", settings.AccessKey.Trim());
            }

            var payloadLegacy = new
            {
                user = new { uid = "windows-translation" },
                req_params = new
                {
                    text = request.Text,
                    speaker,
                    audio_params = new
                    {
                        format = "pcm",
                        sample_rate = sampleRate,
                        speech_rate = speechRate,
                        loudness_rate = loudnessRate
                    }
                }
            };
            jsonBody = JsonSerializer.Serialize(payloadLegacy, SerializerOptions);
        }

        httpRequest.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        using var response = await _httpClient
            .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw CreateHttpStatusException(response.StatusCode, errBody);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!ct.IsCancellationRequested)
        {
            var rawLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (rawLine is null)
            {
                break;
            }

            var line = rawLine.Trim();
            if (line.Length == 0 ||
                line.StartsWith(':') ||
                line.StartsWith("event:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("id:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("retry:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                line = line[5..].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (string.Equals(line, "[DONE]", StringComparison.OrdinalIgnoreCase))
                {
                    yield break;
                }
            }

            PcmAudioChunk? chunk = null;
            var reachedEnd = false;

            using (var doc = ParseStreamLine(line))
            {
                var root = doc.RootElement;
                if (isSeedTts3 || root.TryGetProperty("event", out _))
                {
                    var evt = root.TryGetProperty("event", out var evtElem) && evtElem.ValueKind == JsonValueKind.String
                        ? evtElem.GetString()
                        : null;

                    if (string.Equals(evt, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        var errCode = root.TryGetProperty("code", out var cElem) ? cElem.ToString() : "unknown";
                        var errMsg = root.TryGetProperty("message", out var mElem) && mElem.ValueKind == JsonValueKind.String
                            ? mElem.GetString()
                            : (root.TryGetProperty("error", out var eElem) ? eElem.ToString() : "未知错误");
                        throw new InvalidOperationException($"豆包 TTS 3.0 合成失败（code={errCode}）：{errMsg}");
                    }

                    if (string.Equals(evt, "final", StringComparison.OrdinalIgnoreCase))
                    {
                        var reason = root.TryGetProperty("reason", out var rElem) && rElem.ValueKind == JsonValueKind.String
                            ? rElem.GetString()
                            : null;
                        var isFinal = root.TryGetProperty("is_final", out var fElem) && fElem.ValueKind == JsonValueKind.True;
                        if (isFinal || string.Equals(reason, "TTS_STREAM_FINAL_REASON_CLOSED", StringComparison.OrdinalIgnoreCase))
                        {
                            reachedEnd = true;
                        }
                    }
                    else if (string.Equals(evt, "audio", StringComparison.OrdinalIgnoreCase)
                             && root.TryGetProperty("audio", out var audioElem)
                             && audioElem.ValueKind == JsonValueKind.String)
                    {
                        chunk = DecodePcmChunk(audioElem.GetString(), sampleRate);
                    }
                }
                else
                {
                    var code = 0;
                    if (root.TryGetProperty("code", out var codeElem) && codeElem.ValueKind == JsonValueKind.Number)
                    {
                        code = codeElem.GetInt32();
                    }

                    if (code == StreamEndCode)
                    {
                        reachedEnd = true;
                    }
                    else if (code != 0)
                    {
                        var message = root.TryGetProperty("message", out var msgElem) && msgElem.ValueKind == JsonValueKind.String
                            ? msgElem.GetString()
                            : "未知错误";
                        throw new InvalidOperationException($"豆包 TTS 合成失败（code={code}）：{message}");
                    }
                    else if (root.TryGetProperty("data", out var dataElem) && dataElem.ValueKind == JsonValueKind.String)
                    {
                        chunk = DecodePcmChunk(dataElem.GetString(), sampleRate);
                    }
                }
            }

            if (reachedEnd)
            {
                yield break;
            }

            if (chunk is not null)
            {
                yield return chunk;
            }
        }
    }

    public async Task<ProviderTestResult> TestConnectionAsync(
        DoubaoTtsSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var sw = Stopwatch.StartNew();
        try
        {
            var resId = string.IsNullOrWhiteSpace(settings.ResourceId) ? DefaultSeedTts3Model : settings.ResourceId.Trim();
            ValidateCredentials(settings, IsSeedTts3Mode(settings.Endpoint, resId));
        }
        catch (InvalidOperationException ex)
        {
            return new ProviderTestResult(false, ex.Message, sw.Elapsed);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            var probeRequest = new TtsRequest(
                Text: "语音合成测试成功",
                Speaker: settings.Speaker,
                SampleRate: settings.SampleRate,
                SpeechRate: settings.SpeechRate,
                LoudnessRate: settings.LoudnessRate);

            await foreach (var chunk in StreamSynthesizeAsync(probeRequest, settings, linkedCts.Token).ConfigureAwait(false))
            {
                if (chunk.Data.Length > 0)
                {
                    sw.Stop();
                    linkedCts.Cancel();
                    return new ProviderTestResult(
                        true,
                        $"连接成功，已收到首包 PCM 音频（{chunk.Data.Length} 字节，{chunk.SampleRate} Hz）",
                        sw.Elapsed);
                }
            }

            sw.Stop();
            return new ProviderTestResult(false, "豆包 TTS 已响应，但未返回任何有效音频数据。", sw.Elapsed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new ProviderTestResult(false, "豆包 TTS 测试连接超时，请检查网络或配置。", sw.Elapsed);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderTestResult(false, ex.Message, sw.Elapsed);
        }
    }

    private static HttpClient CreateDefaultHttpClient() => new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 4
    })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    public static bool IsSeedTts3Mode(string? endpoint, string? resourceId)
    {
        var res = resourceId?.Trim() ?? string.Empty;
        if (res.StartsWith("seed-tts-1.", StringComparison.OrdinalIgnoreCase)
            || res.StartsWith("seed-tts-2.", StringComparison.OrdinalIgnoreCase)
            || res.StartsWith("seed-icl-", StringComparison.OrdinalIgnoreCase)
            || res.StartsWith("volc.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (res.Contains("3.0", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ep = endpoint?.Trim() ?? string.Empty;
        if (ep.Contains("/text-to-speech", StringComparison.OrdinalIgnoreCase)
            || ep.Contains("voice.cn-beijing.volces.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.IsNullOrWhiteSpace(ep);
    }

    internal static string ResolveRequestUrl(string? configuredEndpoint, string speaker, bool isSeedTts3)
    {
        var ep = configuredEndpoint?.Trim() ?? string.Empty;
        if (!isSeedTts3)
        {
            if (string.IsNullOrWhiteSpace(ep)
                || ep.Contains("/text-to-speech", StringComparison.OrdinalIgnoreCase)
                || ep.Contains("voice.cn-beijing.volces.com", StringComparison.OrdinalIgnoreCase))
            {
                return LegacyV3Endpoint;
            }

            return ep;
        }

        if (string.IsNullOrWhiteSpace(ep) || ep.Contains("openspeech.bytedance.com/api/v3/tts/unidirectional", StringComparison.OrdinalIgnoreCase))
        {
            ep = SeedTts3Endpoint;
        }

        var escapedVoice = Uri.EscapeDataString(speaker);
        if (ep.Contains("{voice_id}", StringComparison.OrdinalIgnoreCase))
        {
            return ep.Replace("{voice_id}", escapedVoice, StringComparison.OrdinalIgnoreCase);
        }

        if (ep.Contains("/text-to-speech/", StringComparison.OrdinalIgnoreCase))
        {
            return ep;
        }

        return $"{ep.TrimEnd('/')}/api/v3/text-to-speech/{escapedVoice}/streaming";
    }

    private static PcmAudioChunk? DecodePcmChunk(string? base64, int sampleRate)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        byte[] pcmBytes;
        try
        {
            pcmBytes = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("豆包 TTS 返回的音频 Base64 数据无效。", ex);
        }

        return pcmBytes.Length > 0 ? new PcmAudioChunk(pcmBytes, sampleRate, 1, 16) : null;
    }

    private static void ValidateCredentials(DoubaoTtsSettings settings, bool isSeedTts3)
    {
        if (isSeedTts3 || settings.AuthMode == DoubaoAuthMode.ApiKeyV3)
        {
            if (string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                throw new InvalidOperationException("豆包 TTS API Key 未配置，请先在设置中填写（语音合成 3.0 仅需填写控制台 API Key）。");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(settings.AppId) || string.IsNullOrWhiteSpace(settings.AccessKey))
            {
                throw new InvalidOperationException("豆包 TTS AppId 或 AccessKey 未配置，请先在设置中填写。");
            }
        }
    }

    private static JsonDocument ParseStreamLine(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"豆包 TTS 流式响应 JSON 解析失败：{ex.Message}", ex);
        }
    }

    private static InvalidOperationException CreateHttpStatusException(HttpStatusCode statusCode, string body)
    {
        var snippet = string.IsNullOrWhiteSpace(body)
            ? string.Empty
            : $"（{(body.Length > 160 ? body[..160] + "..." : body.Trim())}）";

        var message = statusCode switch
        {
            HttpStatusCode.Unauthorized => $"豆包 TTS 鉴权失败（401），请检查 API Key 或 AppId/AccessKey{snippet}。",
            HttpStatusCode.Forbidden => $"豆包 TTS 拒绝访问（403），请确认音色与 ResourceId 权限已开通{snippet}。",
            HttpStatusCode.NotFound => $"豆包 TTS 接口地址不存在（404），请检查 Endpoint 配置{snippet}。",
            HttpStatusCode.TooManyRequests => $"豆包 TTS 请求过于频繁（429），请稍后重试{snippet}。",
            _ => $"豆包 TTS HTTP 请求失败（{(int)statusCode}）{snippet}。"
        };

        return new InvalidOperationException(message);
    }
}
