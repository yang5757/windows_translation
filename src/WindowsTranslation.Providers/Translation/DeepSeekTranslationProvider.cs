using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Providers.Translation;

public sealed class DeepSeekTranslationProvider : ITranslationProvider
{
    private const int MaxRetries = 2;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _httpClient;
    private readonly TimeSpan _retryBaseDelay;

    public DeepSeekTranslationProvider()
        : this(CreateDefaultHttpClient(), TimeSpan.FromMilliseconds(500))
    {
    }

    public DeepSeekTranslationProvider(HttpClient httpClient, TimeSpan? retryBaseDelay = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _retryBaseDelay = retryBaseDelay ?? TimeSpan.FromMilliseconds(500);
        if (_retryBaseDelay < TimeSpan.Zero)
        {
            _retryBaseDelay = TimeSpan.Zero;
        }
    }

    public static string NormalizeEndpoint(string? baseUrl)
    {
        var trimmed = string.IsNullOrWhiteSpace(baseUrl)
            ? "https://api.deepseek.com"
            : baseUrl.Trim().TrimEnd('/');

        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return $"{trimmed}/chat/completions";
        }

        return $"{trimmed}/v1/chat/completions";
    }

    public async Task<TranslationBatchResult> TranslateBatchAsync(
        IReadOnlyList<TranslationBatchItem> items,
        DeepSeekSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(settings);

        if (items.Count == 0)
        {
            return new TranslationBatchResult(new Dictionary<string, string>(StringComparer.Ordinal));
        }

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            throw new InvalidOperationException("DeepSeek API Key 未配置，请先在设置中填写。");
        }

        var endpoint = NormalizeEndpoint(settings.BaseUrl);
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "deepseek-chat" : settings.Model.Trim();
        var targetLanguage = string.IsNullOrWhiteSpace(settings.TargetLanguage) ? "简体中文" : settings.TargetLanguage.Trim();
        var timeoutSeconds = Math.Clamp(settings.TimeoutSeconds, 10, 180);

        var requestJson = BuildRequestJson(items, model, targetLanguage, settings.CustomPrompt);

        Exception? lastTransientError = null;
        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            HttpResponseMessage? response = null;
            try
            {
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                var responseText = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    return ParseChatCompletionResponse(responseText, items);
                }

                var statusCode = response.StatusCode;
                if (IsRetryableStatusCode(statusCode) && attempt < MaxRetries)
                {
                    var delay = GetRetryDelay(attempt, response);
                    response.Dispose();
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    }

                    continue;
                }

                throw CreateHttpStatusException(statusCode, responseText);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"DeepSeek 请求超时（{timeoutSeconds} 秒），请检查网络或适当增大超时时间。");
            }
            catch (HttpRequestException ex) when (attempt < MaxRetries)
            {
                lastTransientError = ex;
                var delay = GetRetryDelay(attempt, null);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"DeepSeek 网络请求失败：{ex.Message}", ex);
            }
            finally
            {
                response?.Dispose();
            }
        }

        throw new InvalidOperationException(
            $"DeepSeek 请求在多次重试后仍然失败：{lastTransientError?.Message ?? "未知网络错误"}",
            lastTransientError);
    }

    public async Task<ProviderTestResult> TestConnectionAsync(
        DeepSeekSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            return new ProviderTestResult(false, "DeepSeek API Key 未配置，请先在设置中填写。", sw.Elapsed);
        }

        try
        {
            var probe = new[]
            {
                new TranslationBatchItem("probe-1", "Hello", DocumentBlockKind.UiLabel)
            };

            var result = await TranslateBatchAsync(probe, settings, ct).ConfigureAwait(false);
            sw.Stop();

            if (result.Translations.TryGetValue("probe-1", out var translated) &&
                !string.IsNullOrWhiteSpace(translated))
            {
                return new ProviderTestResult(true, $"连接成功（测试译文：{translated}）", sw.Elapsed);
            }

            return new ProviderTestResult(false, "DeepSeek 已响应，但未返回有效的测试译文。", sw.Elapsed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderTestResult(false, ex.Message, sw.Elapsed);
        }
    }

    private static HttpClient CreateDefaultHttpClient() => new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 8
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static string BuildRequestJson(
        IReadOnlyList<TranslationBatchItem> items,
        string model,
        string targetLanguage,
        string? customPrompt)
    {
        var systemPromptBuilder = new StringBuilder();
        systemPromptBuilder.Append("你是一个专业的桌面软件与文档翻译引擎。请将用户提供的文本块准确翻译为");
        systemPromptBuilder.Append(targetLanguage);
        systemPromptBuilder.AppendLine("。");
        systemPromptBuilder.AppendLine("严格要求：");
        systemPromptBuilder.AppendLine("1. 仅输出一个合法的 JSON 对象，格式必须为 {\"translations\":[{\"id\":\"原始id\",\"text\":\"译文\"}]}，不要输出任何额外说明或 Markdown 代码块。");
        systemPromptBuilder.AppendLine("2. 必须完整保留输入中的每一个 id，逐项一一对应，不得合并、拆分或遗漏。");
        systemPromptBuilder.AppendLine("3. kind 为 UiLabel 时采用简洁地道的软件界面术语；Heading/Paragraph/ListItem 保持完整、自然流畅的语意与标点。");
        systemPromptBuilder.Append("4. 专有名词、代码片段、快捷键、URL 与占位符按语境保留原样。");

        if (!string.IsNullOrWhiteSpace(customPrompt))
        {
            systemPromptBuilder.AppendLine();
            systemPromptBuilder.Append("附加指令：");
            systemPromptBuilder.Append(customPrompt.Trim());
        }

        var userPayload = JsonSerializer.Serialize(new
        {
            targetLanguage,
            items = items.Select(i => new
            {
                id = i.BlockId,
                kind = i.Kind.ToString(),
                text = i.SourceText
            })
        }, SerializerOptions);

        var body = new
        {
            model,
            temperature = 0.2,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = systemPromptBuilder.ToString() },
                new { role = "user", content = userPayload }
            }
        };

        return JsonSerializer.Serialize(body, SerializerOptions);
    }

    private static TranslationBatchResult ParseChatCompletionResponse(
        string responseJson,
        IReadOnlyList<TranslationBatchItem> requestedItems)
    {
        string? content;
        try
        {
            using var outerDoc = JsonDocument.Parse(responseJson);
            if (!outerDoc.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                throw new InvalidOperationException("DeepSeek 响应中缺少 choices 内容。");
            }

            var firstChoice = choices[0];
            if (!firstChoice.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("content", out var contentElement))
            {
                throw new InvalidOperationException("DeepSeek 响应中缺少 message.content 字段。");
            }

            content = contentElement.GetString();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("DeepSeek 返回了无法解析的 HTTP JSON 响应。", ex);
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("DeepSeek 返回了空的翻译内容。");
        }

        var cleanedJson = StripCodeFences(content);
        var parsedMap = ParseTranslationsPayload(cleanedJson);

        var requestedIds = new HashSet<string>(requestedItems.Select(i => i.BlockId), StringComparer.Ordinal);
        var matched = new Dictionary<string, string>(StringComparer.Ordinal);
        var missingCount = 0;

        foreach (var item in requestedItems)
        {
            if (parsedMap.TryGetValue(item.BlockId, out var translated) && !string.IsNullOrWhiteSpace(translated))
            {
                matched[item.BlockId] = translated;
            }
            else
            {
                missingCount++;
            }
        }

        if (matched.Count == 0 && requestedIds.Count > 0)
        {
            throw new InvalidOperationException("DeepSeek 译文结果与请求的文本块 ID 不匹配。");
        }

        string? warning = missingCount > 0
            ? $"部分文本块缺少译文（缺失 {missingCount}/{requestedItems.Count} 项）"
            : null;

        return new TranslationBatchResult(matched, warning);
    }

    internal static string StripCodeFences(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = trimmed.IndexOf('\n');
            if (firstNewLine >= 0)
            {
                trimmed = trimmed[(firstNewLine + 1)..];
            }
            else
            {
                trimmed = trimmed[3..];
            }

            var closingFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (closingFence >= 0)
            {
                trimmed = trimmed[..closingFence];
            }

            trimmed = trimmed.Trim();
        }

        return trimmed;
    }

    private static Dictionary<string, string> ParseTranslationsPayload(string jsonText)
    {
        JsonDocument? doc = null;
        try
        {
            try
            {
                doc = JsonDocument.Parse(jsonText);
            }
            catch (JsonException)
            {
                var start = jsonText.IndexOf('{');
                var end = jsonText.LastIndexOf('}');
                if (start >= 0 && end > start)
                {
                    doc = JsonDocument.Parse(jsonText[start..(end + 1)]);
                }
                else
                {
                    throw;
                }
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("translations", out var translationsElem))
            {
                if (translationsElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in translationsElem.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        var id = TryReadStringProperty(entry, "id");
                        var text = TryReadStringProperty(entry, "text");
                        if (!string.IsNullOrWhiteSpace(id) && text is not null)
                        {
                            result[id] = text;
                        }
                    }

                    return result;
                }

                if (translationsElem.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in translationsElem.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            result[prop.Name] = prop.Value.GetString() ?? string.Empty;
                        }
                    }

                    return result;
                }
            }

            throw new InvalidOperationException("DeepSeek 返回的 JSON 缺少 translations 数组。");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("DeepSeek 返回的译文内容不是有效的 JSON。", ex);
        }
        finally
        {
            doc?.Dispose();
        }
    }

    private static string? TryReadStringProperty(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var value))
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }

        return null;
    }

    private static bool IsRetryableStatusCode(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.TooManyRequests ||
        statusCode == HttpStatusCode.RequestTimeout ||
        (int)statusCode >= 500;

    private TimeSpan GetRetryDelay(int attempt, HttpResponseMessage? response)
    {
        if (_retryBaseDelay == TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (response?.Headers.RetryAfter?.Delta is { } retryAfter && retryAfter > TimeSpan.Zero)
        {
            var capped = retryAfter > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : retryAfter;
            return capped;
        }

        var factor = Math.Pow(2, attempt);
        return TimeSpan.FromMilliseconds(_retryBaseDelay.TotalMilliseconds * factor);
    }

    private static InvalidOperationException CreateHttpStatusException(HttpStatusCode statusCode, string responseBody)
    {
        var detail = ExtractApiErrorMessage(responseBody);
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $"（{detail}）";

        var message = statusCode switch
        {
            HttpStatusCode.Unauthorized => $"DeepSeek API Key 无效或未授权（401），请检查设置中的密钥{suffix}。",
            HttpStatusCode.PaymentRequired => $"DeepSeek 账户余额不足（402），请先充值后再试{suffix}。",
            HttpStatusCode.Forbidden => $"DeepSeek API 拒绝访问（403），请检查账户权限{suffix}。",
            HttpStatusCode.NotFound => $"DeepSeek 接口地址或模型不存在（404），请检查 BaseUrl 与模型名称{suffix}。",
            HttpStatusCode.TooManyRequests => $"DeepSeek 请求触发限流（429），多次重试后仍失败，请稍后再试{suffix}。",
            >= HttpStatusCode.InternalServerError => $"DeepSeek 服务端异常（{(int)statusCode}），请稍后重试{suffix}。",
            _ => $"DeepSeek API 调用失败（HTTP {(int)statusCode}）{suffix}。"
        };

        return new InvalidOperationException(message);
    }

    private static string? ExtractApiErrorMessage(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errorObj))
            {
                if (errorObj.ValueKind == JsonValueKind.Object &&
                    errorObj.TryGetProperty("message", out var msgElem) &&
                    msgElem.ValueKind == JsonValueKind.String)
                {
                    return msgElem.GetString();
                }

                if (errorObj.ValueKind == JsonValueKind.String)
                {
                    return errorObj.GetString();
                }
            }

            if (doc.RootElement.TryGetProperty("message", out var topMsg) &&
                topMsg.ValueKind == JsonValueKind.String)
            {
                return topMsg.GetString();
            }
        }
        catch (JsonException)
        {
            // Fall back to trimmed snippet below.
        }

        var trimmed = responseBody.Trim();
        return trimmed.Length > 160 ? trimmed[..160] + "..." : trimmed;
    }
}
