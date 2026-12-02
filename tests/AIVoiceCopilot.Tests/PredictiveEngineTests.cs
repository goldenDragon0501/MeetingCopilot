using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;
using static AIVoiceCopilot.Tests.Updates;

namespace AIVoiceCopilot.Tests;

public class PredictiveEngineTests
{
    private sealed class Harness : IAsyncDisposable
    {
        public readonly ManualTimeProvider Time = new();
        public readonly TranscriptStore Store;
        public readonly ResponseBuffer Buffer = new();
        public readonly ConversationMemory Memory = new();
        public readonly MockAiProvider Provider;
        public readonly LatencyMetrics Metrics = new();
        public readonly PredictiveEngine Engine;

        public Harness(TimeSpan? ttft = null, bool speculative = true, bool live = false)
        {
            Store = new TranscriptStore(Time);
            Provider = new MockAiProvider { TimeToFirstToken = ttft ?? TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
            Engine = new PredictiveEngine(Store, Buffer, Memory, () => Provider, new AiSettings(),
                new PredictionSettings { SpeculativeGeneration = speculative, LiveDrafting = live }, Metrics, Time, tickInterval: TimeSpan.Zero);
        }

        public async Task Say(params TranscriptUpdate[] updates)
        {
            foreach (var u in updates) await Engine.PostAsync(u);
            await Engine.FlushAsync();
        }

        public async Task Silence(int ms)
        {
            Time.Advance(TimeSpan.FromMilliseconds(ms));
            Engine.Tick();
            await Engine.FlushAsync();
        }

        public ValueTask DisposeAsync() => Engine.DisposeAsync();
    }

    [Fact]
    public async Task Prepares_response_speculatively_and_keeps_it_hidden()
    {
        await using var h = new Harness();
        var revealedEvents = 0;
        h.Buffer.RevealedChanged += _ => revealedEvents++;

        await h.Say(Interim("How long would", 0, 0.6), Final("How long would the first version take?", 0, 2));

        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));
        Assert.Equal(0, revealedEvents);
        Assert.Null(h.Buffer.Revealed);
    }

    [Fact]
    public async Task F8_reveals_prepared_response_without_a_new_api_request()
    {
        await using var h = new Harness();
        await h.Say(Final("What would the timeline look like for this project?", 0, 2.5));
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));
        var callsBefore = h.Provider.Calls;

        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();

        Assert.Equal(callsBefore, h.Provider.Calls);
        var shown = h.Buffer.Revealed!;
        Assert.False(string.IsNullOrWhiteSpace(shown.Answer));
        Assert.Equal(2, shown.FollowUps.Count);
        Assert.Equal(1, h.Metrics.Counter(MetricNames.RevealHit));
    }

    [Fact]
    public async Task New_relevant_information_invalidates_and_regenerates()
    {
        await using var h = new Harness();
        await h.Say(Final("How much would the admin dashboard cost?", 0, 2));
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));
        var firstDraft = h.Buffer.Current!.DraftId;

        h.Time.Advance(TimeSpan.FromMilliseconds(600));
        await h.Say(Final("It also needs Stripe payments and multi-language support.", 2.2, 5));
        // A statement (not a question) waits for the debounce period before regenerating.
        Assert.NotEqual(BufferState.Ready, h.Buffer.State);
        await h.Silence(300);

        Assert.True(await WaitUntil(() => h.Buffer.Current!.DraftId != firstDraft && h.Buffer.State == BufferState.Ready));
        Assert.Contains("Stripe", h.Buffer.Current!.BasisText);
        Assert.True(h.Metrics.Counter(MetricNames.Invalidations) >= 1);
    }

    [Fact]
    public async Task Filler_after_question_keeps_prepared_draft()
    {
        await using var h = new Harness();
        await h.Say(Final("Can you integrate with our CRM?", 0, 2));
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));
        var draft = h.Buffer.Current!.DraftId;

        h.Time.Advance(TimeSpan.FromMilliseconds(600));
        await h.Say(Final("Um, yeah.", 2.3, 2.8));

        Assert.Equal(draft, h.Buffer.Current!.DraftId);
        Assert.Equal(BufferState.Ready, h.Buffer.State);
    }

    [Fact]
    public async Task Outdated_response_is_never_revealed()
    {
        // Slow provider: the first draft is still running when the customer changes the question.
        await using var h = new Harness(ttft: TimeSpan.FromMilliseconds(300));
        await h.Say(Final("Can you build an iOS app?", 0, 1.5));
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Generating));
        var first = h.Buffer.Current!.DraftId;

        // Customer adds new content; the restart interval has not elapsed, so the draft is invalidated.
        await h.Say(Final("Actually we need Android and a web admin portal too.", 1.6, 4));
        Assert.NotEqual(BufferState.Ready, h.Buffer.State);

        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();
        var shown = h.Buffer.Revealed;
        Assert.NotNull(shown);
        Assert.NotEqual(first, shown!.DraftId);
        Assert.Contains("Android", shown.BasisText);
    }

    [Fact]
    public async Task F8_with_nothing_prepared_generates_and_streams_visibly()
    {
        await using var h = new Harness(speculative: false);
        await h.Say(Final("Could you explain your testing process?", 0, 2));
        Assert.Equal(0, h.Provider.Calls);

        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();

        Assert.True(await WaitUntil(() => h.Buffer.Revealed is { IsComplete: true }));
        Assert.Equal(1, h.Provider.Calls);
        Assert.Equal(1, h.Metrics.Counter(MetricNames.RevealMiss));
    }

    [Fact]
    public async Task Same_final_segment_is_processed_once()
    {
        await using var h = new Harness();
        var final = Final("What is your availability next month?", 0, 2);
        await h.Say(final, final, final);
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));
        Assert.Single(h.Store.GetFinals());
        Assert.Equal(1, h.Provider.Calls);
        Assert.Equal(2, h.Metrics.Counter(MetricNames.DuplicatesIgnored));
    }

    [Fact]
    public async Task User_speech_is_not_a_trigger_and_closes_the_customer_turn()
    {
        await using var h = new Harness();
        await h.Say(Final("I'll explain our approach.", 0, 2, Speaker.User));
        Assert.Equal(0, h.Provider.Calls);

        await h.Say(Final("Do you have experience with Kafka?", 3, 5));
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));
        await h.Say(Final("Yes, I have used it for event streaming.", 6, 8, Speaker.User));
        var turn = h.Engine.TurnId;

        await h.Say(Final("Great. And what about monitoring?", 9, 11));
        Assert.Equal(turn + 1, h.Engine.TurnId);
        Assert.Single(h.Memory.Turns);
    }

    [Fact]
    public async Task Pause_stops_speculative_generation()
    {
        await using var h = new Harness();
        h.Engine.Send(EngineCommand.TogglePause);
        await h.Engine.FlushAsync();
        Assert.True(h.Engine.IsPaused);

        await h.Say(Final("How do you price maintenance?", 0, 2));
        await Task.Delay(100);
        Assert.Equal(0, h.Provider.Calls);
    }

    [Fact]
    public async Task Silence_after_statement_eventually_triggers_preparation()
    {
        await using var h = new Harness();
        await h.Say(Interim("we currently run everything on a single server", 0, 2));
        Assert.Equal(0, h.Provider.Calls);
        await h.Silence(1600);
        Assert.True(await WaitUntil(() => h.Provider.Calls == 1));
    }

    [Fact]
    public async Task Detailed_and_alternative_requests_auto_reveal()
    {
        await using var h = new Harness();
        await h.Say(Final("What stack do you recommend?", 0, 2));
        Assert.True(await WaitUntil(() => h.Buffer.State == BufferState.Ready));

        h.Engine.Send(EngineCommand.Detailed);
        await h.Engine.FlushAsync();
        Assert.True(await WaitUntil(() => h.Buffer.Revealed is { IsComplete: true, Kind: ResponseKind.Detailed }));

        h.Engine.Send(EngineCommand.Alternative);
        await h.Engine.FlushAsync();
        Assert.True(await WaitUntil(() => h.Buffer.Revealed is { IsComplete: true, Kind: ResponseKind.Alternative }));
        Assert.Equal(2, h.Buffer.Revealed!.FollowUps.Count);
    }
}
