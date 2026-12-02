using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Infrastructure.AI;

namespace AIVoiceCopilot.Tests;

/// <summary>v0.4: compact output, output budgets, turn timeline, operating modes.</summary>
public class SpeedOptimizationTests
{
    [Fact]
    public void Compact_format_streams_the_answer_first_and_completes_the_second_question_at_the_end()
    {
        var p = new StreamingResponseParser();
        Assert.Equal("That makes sense", p.Append("That makes sense").Answer);
        var partial = p.Append(". I'd start with real-time data first. -");
        Assert.Equal("That makes sense. I'd start with real-time data first.", partial.Answer); // separator fragment hidden
        Assert.Null(partial.FollowUp1);

        p.Append(" Where does the data live today? - Is mobile needed from");
        Assert.Equal("Where does the data live today?", p.Current.FollowUp1);
        Assert.Null(p.Current.FollowUp2);   // still streaming
        Assert.False(p.Current.IsValid);

        var q2 = p.Append(" day one?");
        Assert.True(q2.IsValid);            // the closing "?" completes the second question
        var done = p.Finish();
        Assert.True(done.IsValid);
        Assert.Equal("Is mobile needed from day one?", done.FollowUp2);
        Assert.True(StreamingResponseParser.Parse("Sure.\n- One?\n- Two?", final: true).IsValid); // multi-line accepted
    }

    [Fact]
    public void Tagged_format_still_parses()
    {
        var parsed = StreamingResponseParser.Parse("<answer>Sure.</answer>\n<q1>One?</q1>\n<q2>Two?</q2>");
        Assert.True(parsed.IsValid);
        Assert.Equal("Sure.", parsed.Answer);
    }

    [Fact]
    public void Local_engine_uses_the_compact_grammar_only_with_the_compact_prompt()
    {
        var local = new OpenAiCompatibleProvider(null, "http://127.0.0.1:1/v1/", options: new OpenAiCompatibleOptions { LlamaCppExtensions = true });
        var compact = local.BuildBody(new AiRequest(PromptBuilder.CompactSystemPrompt, "u", "m", ModelTier.Fast, 10));
        static string Grammar(string body) => System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("grammar").GetString()!;
        Assert.Equal(OpenAiCompatibleProvider.CompactGrammar, Grammar(compact));
        var tagged = local.BuildBody(new AiRequest(PromptBuilder.SystemPrompt, "u", "m", ModelTier.Fast, 10));
        Assert.Equal(OpenAiCompatibleProvider.ResponseGrammar, Grammar(tagged));
    }

    [Fact]
    public void Output_budget_is_short_for_simple_turns_and_larger_for_complex_ones()
    {
        Assert.Equal(150, PromptBuilder.MaxTokensFor(ResponseKind.Standard, InquiryComplexity.Simple));
        Assert.Equal(240, PromptBuilder.MaxTokensFor(ResponseKind.Standard, InquiryComplexity.Complex));
        Assert.Equal(600, PromptBuilder.MaxTokensFor(ResponseKind.Detailed));
        Assert.Contains("1 or 2 short sentences", PromptBuilder.CompactSystemPrompt);
        Assert.Contains("exactly two follow-up questions", PromptBuilder.SystemPrompt);
    }

    [Fact]
    public async Task Timeline_records_every_step_of_a_turn_and_explains_the_state_at_F8()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var provider = new MockAiProvider { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new Core.Memory.ConversationMemory(), () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings { LiveDrafting = true }, new LatencyMetrics(), time, TimeSpan.Zero);

        engine.MarkCustomerSpeechStart();
        await engine.PostAsync(Updates.Interim("how long would the first", 0, 1));
        await engine.PostAsync(Updates.Final("How long would the first version take?", 0, 2));
        await engine.FlushAsync();
        // The question mark changes the meaning: the restart waits for the 150 ms guard, then the next tick.
        time.Advance(TimeSpan.FromMilliseconds(200));
        engine.Tick();
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready && buffer.Current!.BasisText.Contains("version")));
        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();

        var entries = engine.Timeline.For(engine.TurnId);
        var events = entries.Select(e => e.Event).ToList();
        foreach (var ev in new[] { TimelineEvent.FirstCustomerAudio, TimelineEvent.FirstPartialTranscript, TimelineEvent.IntentDetected,
                     TimelineEvent.TranscriptRevision, TimelineEvent.DraftStarted, TimelineEvent.FirstToken, TimelineEvent.DraftCompleted,
                     TimelineEvent.F8, TimelineEvent.FirstRenderedAnswer })
            Assert.True(events.Contains(ev), $"missing {ev}; recorded: {string.Join(", ", events)}");
        Assert.Single(entries, e => e.Event == TimelineEvent.FirstPartialTranscript);
        Assert.Equal("complete answer was ready at F8", TurnTimeline.ExplainF8(entries));
        Assert.Contains("DraftStarted", TurnTimeline.Format(entries));
    }

    [Fact]
    public void Explains_a_draft_still_generating_at_F8()
    {
        var t = new TurnTimeline();
        t.Record(1, TimelineEvent.TranscriptRevision, timestamp: 1000);
        t.Record(1, TimelineEvent.DraftStarted, 7, timestamp: 2000);
        t.Record(1, TimelineEvent.F8, timestamp: 3000);
        Assert.StartsWith("last draft (#7) started", TurnTimeline.ExplainF8(t.For(1)));
        Assert.Equal("no draft had started before F8", TurnTimeline.ExplainF8(new[] { new TimelineEntry(2, TimelineEvent.F8, 5) }));
    }

    [Theory]
    [InlineData("our postgress date of ba", "our postgress date of bay", false)]          // the last word was completed
    [InlineData("our postgress date of bay", "our postgress date of bay slow", false)]   // early elaboration
    [InlineData("our postgress date of bay", "our database is slow. Would you shard it?", true)] // new question
    [InlineData("we run a small logistics platform with forty drivers and many daily orders",
                "we run a small logistics company with forty drivers and many daily orders", false)]
    public void Early_interim_revisions_do_not_restart_the_draft(string basis, string current, bool expected) =>
        Assert.Equal(expected, BasisComparer.ChangesMeaning(basis, current));

    [Theory]
    [InlineData("The last agency we hired missed every deadline. How do you make sure that doesn't happen again?", true)]
    [InlineData("That's a fair worry. I work in two-week milestones with a demo at the end of each, so you always see progress.", false)]
    [InlineData("Sure.", false)]
    public void Echoed_answers_are_detected(string answer, bool echo) =>
        Assert.Equal(echo, EchoGuard.IsEcho(answer, "The last agency we hired missed every deadline. How do you make sure that doesn't happen again?"));

    private sealed class EchoThenAnswerProvider : IAiProvider
    {
        public int Calls;
        public string Name => "echo-then-answer";
        public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            var text = Interlocked.Increment(ref Calls) == 1
                ? "How long would the first version of the dashboard take? - One? - Two?"
                : "Usually four to six weeks for a first version, depending on scope. - What data sources do you use? - Who will use it day to day?";
            yield return new AiStreamEvent(AiStreamEventKind.TextDelta, text);
            yield return new AiStreamEvent(AiStreamEventKind.Completed);
        }
    }

    [Fact]
    public async Task An_echoed_answer_is_regenerated_and_never_prepared()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var provider = new EchoThenAnswerProvider();
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new Core.Memory.ConversationMemory(), () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings(), new LatencyMetrics(), time, TimeSpan.Zero);
        await engine.PostAsync(Updates.Final("How long would the first version of the dashboard take?", 0, 2));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));
        Assert.Equal(2, provider.Calls);
        Assert.StartsWith("Usually four to six weeks", buffer.Current!.Answer);
    }

    [Fact]
    public void Speculative_decoding_adds_the_draft_model_only_when_configured()
    {
        var plain = LocalLlmEngine.BuildArguments("m.gguf", 1, new AiSettings());
        Assert.DoesNotContain("-md", plain);
        var spec = LocalLlmEngine.BuildArguments("m.gguf", 1, new AiSettings(), @"C:\models\draft.gguf");
        Assert.Contains("-md \"C:\\models\\draft.gguf\" --spec-draft-n-max 8", spec);
    }

    [Theory]
    [InlineData(OperatingMode.MaximumSpeed)]
    [InlineData(OperatingMode.Balanced)]
    [InlineData(OperatingMode.MaximumQuality)]
    public void Every_operating_mode_is_local_and_free(OperatingMode mode)
    {
        var s = new AppSettings();
        OperatingModes.Apply(s, mode);
        Assert.Equal(mode, s.Mode);
        Assert.Equal(AiProviderKind.LocalEngine, s.Ai.Provider);
        Assert.False(s.Ai.CloudForComplex);
        Assert.NotEqual(Core.Transcription.TranscriptionProviderKind.DeepgramFlux, s.Transcription.Provider);
        Assert.False(string.IsNullOrWhiteSpace(s.Ai.LocalFastModelFile));
    }
}
