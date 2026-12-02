using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AIVoiceCopilot.Core.AI;

namespace AIVoiceCopilot.Infrastructure.AI;

/// <summary>
/// OpenAI Chat Completions streaming (server-sent events) over a pooled, persistent HTTP/2-capable connection.
/// Any provider exposing an OpenAI-compatible <c>/chat/completions</c> endpoint can be used by changing the base URL.
/// </summary>
public sealed class OpenAiCompatibleProvider : IAiProvider, IDisposable
{
    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
        EnableMultipleHttp2Connections = true,
        AutomaticDecompression = DecompressionMethods.All,
    };

    private readonly HttpClient _http;
    private readonly string _apiKey;

    public OpenAiCompatibleProvider(string apiKey, string baseUrl, HttpMessageHandler? handler = null)
    {
        _apiKey = apiKey;
        _http = new HttpClient(handler ?? SharedHandler, disposeHandler: handler is not null)
        {
            BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/"),
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
    }

    public string Name => "OpenAI-compatible";

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            model = request.Model,
            stream = true,
            stream_options = new { include_usage = true },
            max_completion_tokens = request.MaxOutputTokens,
            messages = new object[]
            {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = request.UserPrompt },
            },
        });

        using var msg = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException("Network error contacting the OpenAI-compatible endpoint.", ex, retryable: true);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(ct);
                var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                throw new AiProviderException($"OpenAI API error {(int)response.StatusCode}: {Truncate(error, 300)}", retryable: retryable);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            int inputTokens = 0, outputTokens = 0, cachedTokens = 0;
            string? finish = null;

            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line.AsSpan(5).Trim();
                if (data.SequenceEqual("[DONE]")) break;

                foreach (var ev in ParseChunk(data.ToString(), ref inputTokens, ref outputTokens, ref cachedTokens, ref finish))
                    yield return ev;
            }

            yield return new AiStreamEvent(AiStreamEventKind.Completed, StopReason: finish,
                InputTokens: inputTokens, OutputTokens: outputTokens, CachedInputTokens: cachedTokens);
        }
    }

    /// <summary>Parses one SSE data payload. Public for unit testing.</summary>
    public static List<AiStreamEvent> ParseChunk(string json, ref int inputTokens, ref int outputTokens, ref int cachedTokens, ref string? finish)
    {
        var events = new List<AiStreamEvent>(1);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array)
        {
            foreach (var choice in choices.EnumerateArray())
            {
                if (choice.TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    var text = content.GetString();
                    if (!string.IsNullOrEmpty(text)) events.Add(new AiStreamEvent(AiStreamEventKind.TextDelta, text));
                }
                if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                    finish = fr.GetString();
            }
        }
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("prompt_tokens", out var pt)) inputTokens = pt.GetInt32();
            if (usage.TryGetProperty("completion_tokens", out var cpt)) outputTokens = cpt.GetInt32();
            if (usage.TryGetProperty("prompt_tokens_details", out var d) && d.ValueKind == JsonValueKind.Object &&
                d.TryGetProperty("cached_tokens", out var cached))
                cachedTokens = cached.GetInt32();
        }
        return events;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose() => _http.Dispose();
}
