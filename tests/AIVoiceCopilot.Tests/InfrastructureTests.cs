using System.Net;
using System.Text;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.AI;
using AIVoiceCopilot.Infrastructure.Storage;
using AIVoiceCopilot.Infrastructure.Transcription;

namespace AIVoiceCopilot.Tests;

public class DeepgramParsingTests
{
    private static DeepgramStreamingSession Session(TranscriptionSettings? s = null) =>
        new(Speaker.Customer, "test-key", s ?? new TranscriptionSettings(), new LatencyMetrics());

    private static byte[] Results(string text, bool isFinal, bool speechFinal, double start, double duration) =>
        Encoding.UTF8.GetBytes(
            "{\"type\":\"Results\",\"channel_index\":[0,1]," +
            $"\"duration\":{duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"start\":{start.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"is_final\":{(isFinal ? "true" : "false")},\"speech_final\":{(speechFinal ? "true" : "false")}," +
            "\"channel\":{\"alternatives\":[{\"transcript\":\"" + text + "\",\"confidence\":0.97,\"languages\":[\"en\"],\"words\":[]}]}}");

    [Fact]
    public void Parses_interim_and_final_results_with_timestamps()
    {
        var s = Session();
        var interim = s.Parse(Results("how would you", false, false, 1.0, 0.8))!;
        var final = s.Parse(Results("How would you scale it?", true, true, 1.0, 1.6))!;

        Assert.False(interim.IsFinal);
        Assert.True(final.IsFinal);
        Assert.True(final.SpeechFinal);
        Assert.Equal(TimeSpan.FromSeconds(1.0), final.Start);
        Assert.Equal(TimeSpan.FromSeconds(2.6), final.End);
        Assert.Equal("en", final.Language);
    }

    [Fact]
    public void Final_ending_before_last_delivered_final_is_dropped()
    {
        var s = Session();
        Assert.NotNull(s.Parse(Results("first sentence", true, true, 0, 2)));
        Assert.Null(s.Parse(Results("first sentence", true, true, 0, 2)));
        Assert.NotNull(s.Parse(Results("second sentence", true, true, 2.1, 1.5)));
    }

    [Fact]
    public void Utterance_end_becomes_text_less_speech_final_marker()
    {
        var u = Session().Parse(Encoding.UTF8.GetBytes("""{"type":"UtteranceEnd","channel":[0,1],"last_word_end":3.1}"""))!;
        Assert.True(u.IsFinal);
        Assert.True(u.SpeechFinal);
        Assert.Equal(string.Empty, u.Text);
    }

    [Fact]
    public void Metadata_messages_are_ignored() =>
        Assert.Null(Session().Parse(Encoding.UTF8.GetBytes("""{"type":"Metadata","request_id":"x"}""")));

    [Fact]
    public void Url_contains_streaming_options_and_keyterms()
    {
        var uri = Session(new TranscriptionSettings { Language = "multi", Keyterms = { "Kubernetes", "Stripe" } }).BuildUri().ToString();
        Assert.Contains("interim_results=true", uri);
        Assert.Contains("language=multi", uri);
        Assert.Contains("encoding=linear16", uri);
        Assert.Contains("sample_rate=16000", uri);
        Assert.Contains("keyterm=Kubernetes", uri);
    }
}

public class OpenAiStreamingTests
{
    private sealed class SseHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public string? LastBody;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        }
    }

    [Fact]
    public async Task Streams_text_deltas_and_usage_from_sse()
    {
        const string sse = """
            data: {"choices":[{"delta":{"role":"assistant"}}]}

            data: {"choices":[{"delta":{"content":"<answer>Hi"}}]}

            data: {"choices":[{"delta":{"content":" there</answer><q1>A?</q1><q2>B?</q2>"},"finish_reason":"stop"}]}

            data: {"choices":[],"usage":{"prompt_tokens":120,"completion_tokens":18,"prompt_tokens_details":{"cached_tokens":64}}}

            data: [DONE]

            """;
        var handler = new SseHandler(sse);
        var provider = new OpenAiCompatibleProvider("sk-test", "https://example.invalid/v1", handler);
        var parser = new StreamingResponseParser();
        AiStreamEvent? completed = null;

        await foreach (var ev in provider.StreamAsync(new AiRequest("sys", "user", "gpt-test", ModelTier.Fast, 300), CancellationToken.None))
        {
            if (ev.Kind == AiStreamEventKind.TextDelta) parser.Append(ev.Text!);
            else completed = ev;
        }

        Assert.True(parser.Current.IsValid);
        Assert.Equal("Hi there", parser.Current.Answer);
        Assert.Equal(120, completed!.Value.InputTokens);
        Assert.Equal(18, completed.Value.OutputTokens);
        Assert.Equal(64, completed.Value.CachedInputTokens);
        Assert.Equal("stop", completed.Value.StopReason);
        Assert.Equal("Bearer", handler.Last!.Headers.Authorization!.Scheme);
        Assert.Contains("\"stream\":true", handler.LastBody);
        Assert.EndsWith("/v1/chat/completions", handler.Last.RequestUri!.ToString());
    }

    [Fact]
    public async Task Rate_limit_is_reported_as_retryable()
    {
        var provider = new OpenAiCompatibleProvider("sk-test", "https://example.invalid/v1", new SseHandler("{\"error\":\"slow down\"}", HttpStatusCode.TooManyRequests));
        var ex = await Assert.ThrowsAsync<AiProviderException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(new AiRequest("s", "u", "m", ModelTier.Fast, 10), CancellationToken.None)) { }
        });
        Assert.True(ex.Retryable);
    }

    [Theory]
    [InlineData("claude-opus-5-5", true)]
    [InlineData("claude-sonnet-5-5", true)]
    [InlineData("claude-haiku-5-5", false)]
    public void Server_side_fallback_only_on_supported_claude_models(string model, bool expected) =>
        Assert.Equal(expected, AnthropicProvider.SupportsServerFallback(model));
}

public class SessionRepositoryTests
{
    [Fact]
    public async Task Stores_segments_without_duplicates_and_deletes_sessions()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aivc-test-{Guid.NewGuid():N}.db");
        try
        {
            using var repo = new SessionRepository(path);
            var id = await repo.StartSessionAsync("Test call");
            var seg = new TranscriptSegment
            {
                Id = 1, Speaker = Speaker.Customer, Text = "Hello", Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(1),
                WallClock = DateTimeOffset.UtcNow, IsFinal = true,
            };
            await repo.SaveSegmentAsync(id, seg);
            await repo.SaveSegmentAsync(id, seg);
            seg.Text = "Hello there";
            await repo.SaveSegmentAsync(id, seg);
            await repo.SaveResponseAsync(id, "Hello there", "Hi!", new[] { "Q1?", "Q2?" }, "mock");

            Assert.Equal(1, await repo.CountSegmentsAsync(id));
            Assert.Single(await repo.ListSessionsAsync());

            await repo.DeleteSessionAsync(id);
            Assert.Empty(await repo.ListSessionsAsync());
            Assert.Equal(0, await repo.CountSegmentsAsync(id));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var f in new[] { path, path + "-wal", path + "-shm" }) if (File.Exists(f)) File.Delete(f);
        }
    }

    [Fact]
    public void Settings_round_trip_without_secrets()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aivc-settings-{Guid.NewGuid():N}.json");
        try
        {
            var s = new Core.Settings.AppSettings();
            s.Ai.Provider = AiProviderKind.Anthropic;
            s.Hotkeys.Reveal = "Ctrl+Shift+R";
            SettingsStore.Save(s, path);
            var json = File.ReadAllText(path);
            Assert.DoesNotContain("ApiKey", json, StringComparison.OrdinalIgnoreCase);
            var loaded = SettingsStore.Load(path);
            Assert.Equal(AiProviderKind.Anthropic, loaded.Ai.Provider);
            Assert.Equal("Ctrl+Shift+R", loaded.Hotkeys.Reveal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
