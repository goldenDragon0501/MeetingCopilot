using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Infrastructure.AI;

namespace AIVoiceCopilot.Tests;

/// <summary>"Clear entire conversation" (0.5) and hiding an outdated final answer.</summary>
public class ClearConversationTests
{
    private sealed record Harness(PredictiveEngine Engine, TranscriptStore Store, ResponseBuffer Buffer, ConversationMemory Memory, ManualTimeProvider Time);

    private static Harness Create(TimeSpan? ttft = null, TimeSpan? perToken = null)
    {
        var time = new ManualTimeProvider();
        var store = new TranscriptStore(time);
        var buffer = new ResponseBuffer();
        var memory = new ConversationMemory();
        var provider = new MockAiProvider { TimeToFirstToken = ttft ?? TimeSpan.Zero, PerTokenDelay = perToken ?? TimeSpan.Zero };
        var engine = new PredictiveEngine(store, buffer, memory, () => provider, new AiSettings(),
            new PredictionSettings { LiveDrafting = true }, new LatencyMetrics(), time, TimeSpan.Zero);
        return new Harness(engine, store, buffer, memory, time);
    }

    private static readonly Dictionary<Speaker, TimeSpan> ClearedAt10s = new() { [Speaker.Customer] = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task Clear_during_speech_removes_everything_and_late_results_of_old_audio_never_return()
    {
        var h = Create();
        await using var _ = h.Engine;
        await h.Engine.PostAsync(Updates.Final("We need a booking app for our clinic.", 0, 3));
        await h.Engine.PostAsync(Updates.Interim("and it should send reminders by", 4, 9.5)); // the customer is still speaking
        await h.Engine.FlushAsync();
        Assert.NotEmpty(h.Store.GetFinals());

        var through = await h.Engine.ClearConversationAsync(ClearedAt10s);

        Assert.Empty(h.Store.GetFinals());
        Assert.Null(h.Store.GetInterim(Speaker.Customer));
        Assert.Null(h.Buffer.Current);
        Assert.Null(h.Buffer.Revealed);
        Assert.Empty(h.Memory.Turns);
        Assert.Empty(h.Memory.Facts);
        Assert.True(through >= 1);

        // The recogniser finishes the utterance that started before the clear: discarded.
        await h.Engine.PostAsync(Updates.Final("and it should send reminders by SMS.", 4, 10.8));
        await h.Engine.FlushAsync();
        Assert.Empty(h.Store.GetFinals());
        Assert.Null(h.Buffer.Current);

        // New speech after the clear is heard normally, with new segment ids.
        await h.Engine.PostAsync(Updates.Final("How much does a website cost?", 11, 13));
        await h.Engine.FlushAsync();
        var finals = h.Store.GetFinals();
        Assert.Single(finals);
        Assert.True(finals[0].Id > through);
        Assert.True(await Updates.WaitUntil(() => h.Buffer.Current is { State: BufferState.Ready }));
        Assert.DoesNotContain("clinic", h.Buffer.Current!.BasisText);
    }

    [Fact]
    public async Task Clear_cancels_generation_in_progress_and_its_output_never_appears()
    {
        var h = Create(ttft: TimeSpan.FromMilliseconds(300), perToken: TimeSpan.FromMilliseconds(20));
        await using var _ = h.Engine;
        await h.Engine.PostAsync(Updates.Final("Can you integrate the app with Stripe payments?", 0, 3));
        await h.Engine.FlushAsync();
        var draft = h.Buffer.Current;
        Assert.Equal(BufferState.Generating, draft!.State);

        var live = new List<DraftSnapshot?>();
        h.Buffer.LiveChanged += d => { lock (live) live.Add(d); };
        await h.Engine.ClearConversationAsync(ClearedAt10s);
        await Task.Delay(800); // the cancelled request would have streamed by now

        Assert.Null(h.Buffer.Current);
        lock (live) Assert.All(live, d => Assert.Null(d));
        Assert.Equal(BufferState.Listening, h.Buffer.State);
    }

    [Fact]
    public async Task Clear_while_an_answer_waits_for_F8_means_F8_shows_nothing_old()
    {
        var h = Create();
        await using var _ = h.Engine;
        await h.Engine.PostAsync(Updates.Final("What would the timeline look like for the dashboard?", 0, 2.5));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Ready));

        await h.Engine.ClearConversationAsync(ClearedAt10s);
        var notices = new List<string>();
        h.Engine.Notice += notices.Add;
        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();

        Assert.Null(h.Buffer.Revealed);
        Assert.Null(h.Buffer.Current); // no generation from the deleted conversation either
        Assert.Contains(notices, n => n.Contains("Nothing to answer"));
    }

    [Fact]
    public async Task Clear_removes_a_published_answer_that_is_still_streaming()
    {
        var h = Create(ttft: TimeSpan.FromMilliseconds(50), perToken: TimeSpan.FromMilliseconds(30));
        await using var _ = h.Engine;
        await h.Engine.PostAsync(Updates.Final("Do you build mobile apps?", 0, 2));
        await h.Engine.FlushAsync();
        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();
        Assert.NotNull(h.Buffer.Revealed);

        await h.Engine.ClearConversationAsync(ClearedAt10s);
        await Task.Delay(400);
        Assert.Null(h.Buffer.Revealed);
    }

    [Fact]
    public async Task After_clear_words_from_the_restarted_recogniser_count_at_once_and_old_audio_does_not()
    {
        var h = Create();
        await using var _ = h.Engine;
        await h.Engine.ClearConversationAsync(ClearedAt10s, generation: 1);

        // Old audio decoded late (generation 0, started before the boundary): dropped.
        await h.Engine.PostAsync(Updates.Interim("and it should also send", 8, 10.2));
        // The recogniser restarted exactly at the boundary (generation 1): accepted at once, mid-sentence.
        await h.Engine.PostAsync(Updates.Interim("reminders by SMS", 9.9, 10.8) with { Generation = 1 });
        await h.Engine.FlushAsync();

        Assert.Equal("reminders by SMS", h.Store.GetInterim(Speaker.Customer)!.Text);
        Assert.Equal(1, h.Engine.ConversationGeneration);
    }

    [Fact]
    public void Store_clear_keeps_ids_increasing_and_resets_duplicate_detection()
    {
        var store = new TranscriptStore();
        store.Apply(Updates.Final("Hello there", 0, 1));
        store.Apply(Updates.Final("Hello there", 0, 1)); // duplicate
        Assert.Equal(1, store.DuplicatesIgnored);
        var before = store.LastIssuedId;

        store.Clear();
        Assert.Equal(0, store.DuplicatesIgnored);
        Assert.Equal(before, store.LastIssuedId);

        // Duplicate detection starts fresh: the same words said again after a clear are new speech.
        var change = store.Apply(Updates.Final("Hello there", 0, 1));
        Assert.Equal(TranscriptChangeKind.Finalized, change.Kind);
        Assert.True(change.Segment!.Id > before);
    }

    [Fact]
    public void Retiring_the_revealed_answer_keeps_it_readable_as_previous_and_stops_its_stream()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "a", 1, "m", ModelTier.Fast, revealWhenAvailable: true);
        buffer.Update(d, new ParsedResponse("We can start next week.", null, null, false));
        DraftSnapshot? previous = null;
        buffer.PreviousChanged += p => previous = p;
        DraftSnapshot? last = new(0, 0, BufferState.Ready, ResponseKind.Standard, "x", Array.Empty<string>(), false, null, ModelTier.Fast, null, 0, "");
        buffer.RevealedChanged += s => last = s;

        Assert.True(buffer.RetireRevealed());
        Assert.Null(buffer.Revealed);
        Assert.Null(last);
        Assert.True(d.Token.IsCancellationRequested);
        buffer.Update(d, new ParsedResponse("late words", null, null, false));
        Assert.Null(buffer.Revealed);
        Assert.False(buffer.RetireRevealed());
        Assert.Equal("We can start next week.", previous!.Answer);
        Assert.Equal("We can start next week.", buffer.Previous!.Answer); // late stream words did not change it

        // A new reveal replaces it; Clear removes it.
        var next = buffer.Begin(ResponseKind.Standard, 2, "b", 2, "m", ModelTier.Fast, revealWhenAvailable: true);
        Assert.Null(buffer.Previous);
        buffer.Update(next, new ParsedResponse("Yes.", null, null, false));
        buffer.RetireRevealed();
        Assert.NotNull(buffer.Previous);
        buffer.Clear();
        Assert.Null(buffer.Previous);
    }

    [Fact]
    public async Task A_new_inquiry_hides_the_old_final_answer_until_F8()
    {
        var h = Create();
        await using var _ = h.Engine;
        await h.Engine.PostAsync(Updates.Final("How much would the website cost?", 0, 2));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Ready));
        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();
        Assert.NotNull(h.Buffer.Revealed);

        // A pause, then a different question: new turn. A short acknowledgement alone would not hide the answer.
        h.Time.Advance(TimeSpan.FromSeconds(9));
        await h.Engine.PostAsync(Updates.Final("ok", 11, 11.3));
        await h.Engine.FlushAsync();
        Assert.NotNull(h.Buffer.Revealed);

        await h.Engine.PostAsync(Updates.Final("And can you also host it for us on AWS?", 12, 14));
        await h.Engine.FlushAsync();
        Assert.Null(h.Buffer.Revealed); // no longer the final response: it answered the previous inquiry
        Assert.Contains("website", h.Buffer.Previous!.BasisText); // still readable, marked as previous
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Ready));
        Assert.Null(h.Buffer.Revealed); // the new answer is prepared but never shown by itself

        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();
        Assert.Contains("AWS", h.Buffer.Revealed!.BasisText);
        Assert.Null(h.Buffer.Previous);
    }
}
