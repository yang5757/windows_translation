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
    public const string DefaultEndpoint = "https://openspeech.bytedance.com/api/v3/tts/unidirectional";
    private const int StreamEndCode = 20000000;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly IReadOnlyList<TtsVoicePreset> CuratedPresets =
    [
        new TtsVoicePreset("zh_female_vv_uranus_bigtts", "Vivi 2.0（中英自然女声）", "zh-CN", "seed-tts-2.0"),
        new TtsVoicePreset("zh_male_m191_uranus_bigtts", "云舟 2.0（沉稳自然男声）", "zh-CN", "seed-tts-2.0"),
        new TtsVoicePreset("zh_female_xiaohe_uranus_bigtts", "小何 2.0（温柔女声）", "zh-CN", "seed-tts-2.0"),
        new TtsVoicePreset("en_female_dacey_uranus_bigtts", "Dacey 2.0（自然英文女声）", "en-US", "seed-tts-2.0"),
        new TtsVoicePreset("zh_female_cancan_mars_bigtts", "灿灿 1.0（通用女声）", "zh-CN", "seed-tts-1.0")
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

        ValidateCredentials(settings);

        var endpoint = string.IsNullOrWhiteSpace(settings.Endpoint)
            ? DefaultEndpoint
            : settings.Endpoint.Trim();
        var resourceId = string.IsNullOrWhiteSpace(settings.ResourceId)
            ? "seed-tts-2.0"
            : settings.ResourceId.Trim();
        var speaker = string.IsNullOrWhiteSpace(request.Speaker)
            ? (string.IsNullOrWhiteSpace(settings.Speaker) ? "zh_female_vv_uranus_bigtts" : settings.Speaker.Trim())
            : request.Speaker.Trim();
        var sampleRate = request.SampleRate > 0
            ? request.SampleRate
            : (settings.SampleRate > 0 ? settings.SampleRate : 24000);
        var speechRate = Math.Clamp(request.SpeechRate, -50, 100);
        var loudnessRate = Math.Clamp(request.LoudnessRate, -50, 100);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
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

        var payload = new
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

        var jsonBody = JsonSerializer.Serialize(payload, SerializerOptions);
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
                    var base64 = dataElem.GetString();
                    if (!string.IsNullOrWhiteSpace(base64))
                    {
                        byte[] pcmBytes;
                        try
                        {
                            pcmBytes = Convert.FromBase64String(base64);
                        }
                        catch (FormatException ex)
                        {
                            throw new InvalidOperationException("豆包 TTS 返回的音频 Base64 数据无效。", ex);
                        }

                        if (pcmBytes.Length > 0)
                        {
                            chunk = new PcmAudioChunk(pcmBytes, sampleRate, 1, 16);
                        }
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
            ValidateCredentials(settings);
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

    private static HttpClient CreateDefaultHttpClient() => new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private static void ValidateCredentials(DoubaoTtsSettings settings)
    {
        if (settings.AuthMode == DoubaoAuthMode.ApiKeyV3)
        {
            if (string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                throw new InvalidOperationException("豆包 TTS API Key 未配置，请先在设置中填写。");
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
