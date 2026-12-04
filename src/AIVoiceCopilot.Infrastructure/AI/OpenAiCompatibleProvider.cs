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
    private readonly string? _apiKey;
    private readonly OpenAiCompatibleOptions _options;

    public OpenAiCompatibleProvider(string? apiKey, string baseUrl, HttpMessageHandler? handler = null, OpenAiCompatibleOptions? options = null)
    {
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _options = options ?? new OpenAiCompatibleOptions();
        _http = new HttpClient(handler ?? SharedHandler, disposeHandler: handler is not null)
        {
            BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/"),
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
        };
    }

    public string Name => _options.Name;

    /// <summary>Request body (public for tests).</summary>
    public string BuildBody(AiRequest request)
    {
        var user = request.UserPrompt;
        // Qwen3-family models think before answering unless told not to; thinking adds seconds of latency.
        if (_options.DisableThinkingHint && request.Model.Contains("qwen3", StringComparison.OrdinalIgnoreCase))
            user += "\n/no_think";

        var body = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true },
            ["max_tokens"] = request.MaxOutputTokens,
            ["temperature"] = _options.Temperature,
            ["messages"] = new object[]
            {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = user },
            },
        };
        if (_options.LlamaCppExtensions)
        {
            body["cache_prompt"] = true; // reuse the KV cache for the shared system-prompt prefix
            body["chat_template_kwargs"] = new { enable_thinking = false };
            // Constrain decoding to the three-tag format. Without it, Qwen2.5 1.5B produced a valid answer plus two
            // questions in only 8 of 24 benchmark turns (it copied placeholders or wrote free text).
            if (_options.ConstrainOutput)
                body["grammar"] = request.SystemPrompt != PromptBuilder.CompactSystemPrompt ? ResponseGrammar
                    : _options.LegacyGrammar ? LegacyCompactGrammar : CompactGrammar;
        }
        return JsonSerializer.Serialize(body);
    }

    /// <summary>GBNF grammar for llama.cpp: one answer line, then exactly two question lines.</summary>
    public const string ResponseGrammar =
        "root ::= \"<answer>\" line \"</answer>\\n<q1>\" line \"</q1>\\n<q2>\" line \"</q2>\"\n" +
        "line ::= [^<>\\n] [^<>\\n]*\n";

    /// <summary>
    /// GBNF grammar for the compact format, one line: <c>answer - question? - question?</c>.
    /// <para>
    /// This is the shape small Qwen models produce by themselves, so they keep their natural stopping point (measured
    /// on Qwen2.5 1.5B: 46-57 output tokens, stop by end-of-text). A dash is only allowed inside a word, so " - "
    /// cannot appear inside a part: after the second question nothing can follow. Multi-line formats made the model
    /// keep appending " - question" items until the token limit (100-150 tokens).
    /// </para>
    /// </summary>
    /// <remarks>
    /// Parts are bounded by word count (answer up to 56 words, questions up to 23), so a model that starts chaining
    /// questions inside the answer is moved on to the follow-ups instead of running into the token limit. Bounding
    /// word length as well made sampling several times slower (measured 1.3-2 tok/s), so only word counts are bounded.
    /// </remarks>
    public const string CompactGrammar =
        "root ::= answer \" - \" question \" - \" question\n" +
        "answer ::= word (\" \" word){0,55}\n" +
        "question ::= qword (\" \" qword){0,22} \"?\"\n" +
        // 0.5: punctuation inside a word is bounded (at most 3 joiners, each followed by a letter, plus up to 3
        // trailing marks). In 0.4 a "word" could be "Maps,IFTTT,IFTTT,…" without spaces, which escaped the word
        // limit: Qwen2.5 1.5B looped like that until the token cap (33 s) in a benchmark.
        "word ::= wchar+ (joiner wchar+){0,3} [,.;:]{0,3}\n" +
        "qword ::= \"¿\"? qchar+ (joiner qchar+){0,3} [,.;:]{0,3}\n" +
        "joiner ::= [-,.;:/]\n" +
        "wchar ::= [^\\n<>\\-,.;:/ ]\n" +
        "qchar ::= [^\\n<>\\-,.;:/?¿ ]\n";

    /// <summary>The 0.4 compact grammar (unbounded punctuation inside words), kept for before/after benchmarks.</summary>
    public const string LegacyCompactGrammar =
        "root ::= answer \" - \" question \" - \" question\n" +
        "answer ::= word (\" \" word){0,55}\n" +
        "question ::= qword (\" \" qword){0,22} \"?\"\n" +
        "word ::= [^\\n<>\\- ]+ (\"-\" [^\\n<>\\- ]+)*\n" +
        "qword ::= \"¿\"? [^\\n<>\\-?¿ ]+ (\"-\" [^\\n<>\\-?¿ ]+)*\n";

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var body = BuildBody(request);

        using var msg = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (_apiKey is not null) msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException($"Could not reach the AI server at {_http.BaseAddress}. Is it running?", ex, retryable: true);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(ct);
                var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                throw new AiProviderException($"AI server error {(int)response.StatusCode}: {Truncate(error, 300)}", retryable: retryable);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            int inputTokens = 0, outputTokens = 0, cachedTokens = 0;
            double promptMs = 0, generationMs = 0;
            string? finish = null;

            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line.AsSpan(5).Trim();
                if (data.SequenceEqual("[DONE]")) break;

                var json = data.ToString();
                foreach (var ev in ParseChunk(json, ref inputTokens, ref outputTokens, ref cachedTokens, ref finish))
                    yield return ev;
                if (json.Contains("\"timings\"", StringComparison.Ordinal)) ParseTimings(json, ref promptMs, ref generationMs);
            }

            yield return new AiStreamEvent(AiStreamEventKind.Completed, StopReason: finish,
                InputTokens: inputTokens, OutputTokens: outputTokens, CachedInputTokens: cachedTokens,
                PromptMs: promptMs, GenerationMs: generationMs);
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

    /// <summary>
    /// llama-server's own timing of a request ("timings": prompt_ms for reading the uncached prompt, predicted_ms for
    /// generating). Separates prompt processing from generation in the benchmarks. Public for unit testing.
    /// </summary>
    public static void ParseTimings(string json, ref double promptMs, ref double generationMs)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("timings", out var t) || t.ValueKind != JsonValueKind.Object) return;
        if (t.TryGetProperty("prompt_ms", out var p) && p.ValueKind == JsonValueKind.Number) promptMs = p.GetDouble();
        if (t.TryGetProperty("predicted_ms", out var g) && g.ValueKind == JsonValueKind.Number) generationMs = g.GetDouble();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose() => _http.Dispose();
}

public sealed record OpenAiCompatibleOptions
{
    public string Name { get; init; } = "OpenAI-compatible server";
    public double Temperature { get; init; } = 0.6;

    /// <summary>Adds llama.cpp server options (prompt cache reuse, thinking disabled in the chat template).</summary>
    public bool LlamaCppExtensions { get; init; }

    /// <summary>Appends Qwen3's "/no_think" switch for servers that do not support chat-template options.</summary>
    public bool DisableThinkingHint { get; init; } = true;

    /// <summary>With <see cref="LlamaCppExtensions"/>: constrain output to the answer/q1/q2 format with a grammar.</summary>
    public bool ConstrainOutput { get; init; } = true;

    /// <summary>Benchmarks only: use the 0.4 compact grammar (<see cref="OpenAiCompatibleProvider.LegacyCompactGrammar"/>).</summary>
    public bool LegacyGrammar { get; init; }
}
