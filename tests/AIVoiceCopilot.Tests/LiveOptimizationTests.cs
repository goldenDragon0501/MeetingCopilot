using System.Threading.Channels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.AI;
using AIVoiceCopilot.Infrastructure.Transcription;

namespace AIVoiceCopilot.Tests;

/// <summary>Semantic draft restarts, F8 as a publication event, adaptive timing, streaming speech, cloud options.</summary>
public class LiveOptimizationTests
{
    private static (PredictiveEngine Engine, ResponseBuffer Buffer, ManualTimeProvider Time, LatencyMetrics Metrics) LiveEngine(TimeSpan? ttft = null, bool rolling = true)
    {
        var time = new ManualTimeProvider();
        var store = new TranscriptStore(time);
        var buffer = new ResponseBuffer();
        var metrics = new LatencyMetrics();
        var provider = new MockAiProvider { TimeToFirstToken = ttft ?? TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        var engine = new PredictiveEngine(store, buffer, new Core.Memory.ConversationMemory(), () => provider, new AiSettings(),
            new PredictionSettings { LiveDrafting = true, RollingLiveDrafts = rolling }, metrics, time, TimeSpan.Zero);
        return (engine, buffer, time, metrics);
    }

    [Fact]
    public async Task Live_draft_waits_for_seven_words_of_small_talk_and_keeps_running_while_the_customer_elaborates()
    {
        var (engine, buffer, time, metrics) = LiveEngine();
        await using var _ = engine;

        await engine.PostAsync(Updates.Interim("so we run a small platform", 0, 1.5));
        await engine.FlushAsync();
        Assert.Null(buffer.Current); // 6 words, no question or signal

        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current;
        Assert.NotNull(first);

        // One more descriptive word does not change the meaning: the running draft is kept (no cancellation).
        time.Advance(TimeSpan.FromMilliseconds(500));
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers mostly", 0, 2.5));
        await engine.FlushAsync();
        engine.Tick();
        await engine.FlushAsync();
        Assert.Equal(first!.DraftId, buffer.Current!.DraftId);
        Assert.Equal(0, metrics.Counter(MetricNames.Invalidations));
    }

    [Fact]
    public async Task Live_draft_restarts_as_soon_as_the_meaning_changes_without_a_fixed_interval()
    {
        // The restart rule itself (rolling live drafts off). With rolling drafts the same change waits until the running
        // draft has written its answer: see the test below.
        var (engine, buffer, time, metrics) = LiveEngine(rolling: false);
        await using var _ = engine;
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current!.DraftId;

        time.Advance(TimeSpan.FromMilliseconds(200)); // well under the old 1.8 s refresh interval
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers and they need real time order updates in Kotlin", 0, 3));
        await engine.FlushAsync();
        Assert.NotEqual(first, buffer.Current!.DraftId);
        Assert.Contains("real time order updates", buffer.Current.BasisText);
        Assert.Equal(1, metrics.Counter(MetricNames.Invalidations));
    }

    [Fact]
    public async Task While_the_customer_is_still_speaking_a_rolling_draft_finishes_its_answer_before_it_is_replaced()
    {
        var (engine, buffer, time, _) = LiveEngine(ttft: TimeSpan.FromMilliseconds(300));
        await using var _e = engine;
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current!.DraftId;

        time.Advance(TimeSpan.FromMilliseconds(200));
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers and they need real time order updates in Kotlin", 0, 3));
        await engine.FlushAsync();
        Assert.Equal(first, buffer.Current!.DraftId); // still reading the prompt: not cancelled

        // Once it has written its answer, the next tick starts a draft on the latest words.
        Assert.True(await Updates.WaitUntil(() => { engine.Tick(); return buffer.Current!.DraftId != first; }));
        Assert.Contains("real time order updates", buffer.Current!.BasisText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_audio_signal_decides_whether_the_customer_is_still_speaking(bool voiceJustHeard)
    {
        var (engine, buffer, time, _) = LiveEngine(ttft: TimeSpan.FromMilliseconds(300));
        await using var _e = engine;
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current!.DraftId;

        // The transcript lags the audio: it still shows an unfinished utterance either way.
        engine.MarkCustomerVoice(System.Diagnostics.Stopwatch.GetTimestamp() - (voiceJustHeard ? 0 : System.Diagnostics.Stopwatch.Frequency * 2));
        time.Advance(TimeSpan.FromMilliseconds(200));
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers and they need real time order updates in Kotlin", 0, 3));
        await engine.FlushAsync();

        if (voiceJustHeard) Assert.Equal(first, buffer.Current!.DraftId); // still talking: the draft keeps going
        else Assert.NotEqual(first, buffer.Current!.DraftId);             // the microphone went quiet: restart at once
    }

    [Fact]
    public async Task A_question_starts_the_live_draft_after_four_words()
    {
        var (engine, buffer, _, _) = LiveEngine();
        await using var _e = engine;
        await engine.PostAsync(Updates.Interim("how much would it", 0, 1.2));
        await engine.FlushAsync();
        Assert.NotNull(buffer.Current);
    }

    [Fact]
    public async Task F8_rejects_a_draft_whose_meaning_is_outdated_and_counts_it()
    {
        var (engine, buffer, _, metrics) = LiveEngine(ttft: TimeSpan.FromMilliseconds(400));
        await using var _e = engine;
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current!.DraftId;

        // The meaning changes within the 150 ms restart guard: the old draft is still current when F8 arrives.
        await engine.PostAsync(Updates.Interim("so we run a small platform for drivers but actually need an Android app", 0, 3));
        await engine.FlushAsync();
        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.Revealed is { IsComplete: true }));
        Assert.NotEqual(first, buffer.Revealed!.DraftId);
        Assert.Contains("Android", buffer.Revealed.BasisText);
        Assert.Equal(1, metrics.Counter(MetricNames.StaleRejected));
        Assert.Equal(1, metrics.Summarize(MetricNames.RevealFirstText)!.Count);
    }

    [Fact]
    public async Task F8_is_a_publication_event_not_a_turn_boundary()
    {
        var (engine, buffer, time, _) = LiveEngine();
        await using var _e = engine;
        await engine.PostAsync(Updates.Final("What would the timeline look like for the dashboard?", 0, 2.5));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));
        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        var published = buffer.Revealed!.DraftId;
        var turn = engine.TurnId;

        // The customer keeps talking: same turn, and the new fact prepares an updated hidden answer.
        time.Advance(TimeSpan.FromMilliseconds(1500));
        await engine.PostAsync(Updates.Final("We also need it on mobile before March.", 3, 5));
        await engine.FlushAsync();
        Assert.Equal(turn, engine.TurnId);
        Assert.True(await Updates.WaitUntil(() => buffer.Current!.DraftId != published && buffer.State == BufferState.Ready));
        Assert.Contains("timeline", buffer.Current!.BasisText);
        Assert.Contains("mobile", buffer.Current.BasisText);
        // Same inquiry, more words: the published answer stays until the next F8 (only a new inquiry moves it to
        // "previous"); the updated answer never appears by itself.
        Assert.Equal(published, buffer.Revealed!.DraftId);
        Assert.Null(buffer.Previous);

        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        Assert.Contains("mobile", buffer.Revealed!.BasisText);
    }

    [Theory]
    [InlineData("How long would that take?", 300)]
    [InlineData("We need it before March.", 416)]
    [InlineData("We need it before March and", 650)]
    [InlineData("so um", 650)]
    [InlineData("we currently use", 475)]
    public void End_of_utterance_silence_adapts_to_what_was_said(string text, int expected) =>
        Assert.Equal(expected, AdaptiveEndpointing.SilenceMs(text, 300, 650));

    [Theory]
    [InlineData("Precisamos integrar o nosso ERP com a loja virtual. Você já fez algo parecido?", "pt")]
    [InlineData("¿Cuánto nos costaría mantener la plataforma cada mes?", "es")]
    [InlineData("How long would it take to build the first version?", "en")]
    [InlineData("ok", null)]
    public void Customer_language_is_detected(string text, string? expected) =>
        Assert.Equal(expected, LanguageGuess.Detect(text));

    [Fact]
    public void Prompt_names_the_customer_language_for_non_english_turns()
    {
        var turn = "Nos preocupa mucho la seguridad de los datos de nuestros pacientes. ¿Cómo manejarías eso?";
        var prompt = PromptBuilder.BuildUserPrompt(new PromptInput(turn, TurnAnalyzer.Analyze(turn, 900, true), ResponseKind.Standard,
            null, null, "auto", "", Array.Empty<Core.Knowledge.KnowledgeHit>(), null));
        Assert.Contains("The customer is speaking Spanish", prompt);
    }

    [Theory]
    [InlineData("we need a dashboard", "we need a dashboard for sales", false)]                 // one elaborating word
    [InlineData("we need a dashboard", "we need a dashboard, um, you know", false)]            // fillers
    [InlineData("we need a dashboard", "we need a dashboard. How much would it cost?", true)]  // new question
    [InlineData("we need a dashboard in React", "we need a dashboard in React, actually not React", true)] // correction
    [InlineData("we need a dashboard", "we need a dashboard by next month", true)]             // new timeline fact
    [InlineData("we need a dashboard", "we need a dashboard with Stripe", true)]               // new technology
    public void Meaning_change_detection(string draftBasis, string current, bool expected) =>
        Assert.Equal(expected, BasisComparer.ChangesMeaning(draftBasis, current));

    [Fact]
    public async Task Streaming_session_decodes_each_chunk_once_and_finalizes_after_adaptive_silence()
    {
        var recognizer = new FakeStreamingRecognizer("how", "how long", "how long would", "how long would it take?");
        var chunks = Channel.CreateUnbounded<AudioChunk>();
        foreach (var c in Speech(1000)) chunks.Writer.TryWrite(c);
        foreach (var c in Silence(1000)) chunks.Writer.TryWrite(c);
        chunks.Writer.TryComplete();
        var updates = new List<TranscriptUpdate>();
        await new IncrementalSpeechSession(Speaker.Customer, recognizer, new TranscriptionSettings(), new LatencyMetrics())
            .RunAsync(chunks.Reader, u => { updates.Add(u); return ValueTask.CompletedTask; }, CancellationToken.None);

        Assert.Contains(updates, u => !u.IsFinal && u.Text == "how long");
        var final = Assert.Single(updates, u => u.IsFinal);
        Assert.Equal("how long would it take?", final.Text);
        Assert.True(final.SpeechFinal);
        // Every chunk is decoded once (no re-transcription) and the question ended after the short 300 ms silence.
        Assert.Equal(recognizer.ChunksAccepted * 320, recognizer.SamplesAccepted);
        Assert.Equal(50 + 300 / 20, recognizer.ChunksAccepted);
    }

    [Fact]
    public async Task Clear_restarts_recognition_at_the_boundary_so_the_next_words_count_at_once()
    {
        var recognizer = new FakeStreamingRecognizer("we need", "we need a booking", "we need a booking app for clinics");
        var chunks = Channel.CreateUnbounded<AudioChunk>();
        foreach (var c in Speech(2000)) chunks.Writer.TryWrite(c); // the customer talks through the clear
        foreach (var c in Silence(1000)) chunks.Writer.TryWrite(c);
        chunks.Writer.TryComplete();
        var session = new IncrementalSpeechSession(Speaker.Customer, recognizer, new TranscriptionSettings(), new LatencyMetrics());
        session.BeginGeneration(3, TimeSpan.FromMilliseconds(1000)); // Clear pressed 1 s into the sentence
        var updates = new List<TranscriptUpdate>();
        await session.RunAsync(chunks.Reader, u => { updates.Add(u); return ValueTask.CompletedTask; }, CancellationToken.None);

        var old = updates.Where(u => u.Generation == 0).ToList();
        var fresh = updates.Where(u => u.Generation == 3).ToList();
        Assert.NotEmpty(old);
        Assert.All(old, u => Assert.False(u.IsFinal)); // the cleared utterance is dropped, never finalized
        // Partial text of the words after the clear arrives before the sentence ends, starting at the boundary.
        Assert.Contains(fresh, u => !u.IsFinal);
        Assert.All(fresh, u => Assert.Equal(TimeSpan.FromMilliseconds(1000), u.Start));
        var final = Assert.Single(updates, u => u.IsFinal);
        Assert.Equal(3, final.Generation);
    }

    private static IEnumerable<AudioChunk> Speech(int ms)
    {
        for (var i = 0; i < ms / 20; i++)
        {
            var b = new byte[640];
            for (var k = 0; k < 320; k++) { var v = (short)(8000 * Math.Sin(k * 0.3)); b[2 * k] = (byte)v; b[2 * k + 1] = (byte)(v >> 8); }
            yield return new AudioChunk(Speaker.Customer, b, b.Length, 0, 0);
        }
    }

    private static IEnumerable<AudioChunk> Silence(int ms)
    {
        for (var i = 0; i < ms / 20; i++) yield return new AudioChunk(Speaker.Customer, new byte[640], 640, 0, 0);
    }

    private sealed class FakeStreamingRecognizer(params string[] partials) : IStreamingRecognizer
    {
        public int ChunksAccepted;
        public int SamplesAccepted;
        public IStreamingDecoder CreateDecoder() => new Dec(this, partials);
        public void Dispose() { }

        private sealed class Dec(FakeStreamingRecognizer owner, string[] partials) : IStreamingDecoder
        {
            private int _speechChunks;
            public string Accept(float[] samples)
            {
                owner.ChunksAccepted++;
                owner.SamplesAccepted += samples.Length;
                if (samples.Any(s => Math.Abs(s) > 0.01)) _speechChunks++;
                return _speechChunks == 0 ? "" : partials[Math.Min(partials.Length - 1, (_speechChunks - 1) / 15)];
            }
            public string Finish() => partials[^1];
            public void Reset() => _speechChunks = 0;
            public void Dispose() { }
        }
    }

    [Fact]
    public void Deepgram_flux_turn_events_map_to_interim_and_final_updates()
    {
        var last = string.Empty;
        var u1 = DeepgramFluxSession.Parse("""{"type":"TurnInfo","event":"Update","turn_index":0,"audio_window_start":0.0,"audio_window_end":1.2,"transcript":"how long would","end_of_turn_confidence":0.2}""", Speaker.Customer, ref last, out _);
        Assert.False(u1!.IsFinal);
        var dup = DeepgramFluxSession.Parse("""{"type":"TurnInfo","event":"Update","transcript":"how long would"}""", Speaker.Customer, ref last, out _);
        Assert.Null(dup);
        var end = DeepgramFluxSession.Parse("""{"type":"TurnInfo","event":"EndOfTurn","audio_window_start":"0.0","audio_window_end":"2.1","transcript":"How long would it take?"}""", Speaker.Customer, ref last, out _);
        Assert.True(end!.IsFinal && end.SpeechFinal);
        Assert.Equal(TimeSpan.FromSeconds(2.1), end.End);
        DeepgramFluxSession.Parse("""{"type":"Error","code":"INVALID_AUTH","description":"bad key"}""", Speaker.Customer, ref last, out var err);
        Assert.Equal("bad key", err);
    }

    [Fact]
    public void Flux_uri_uses_the_multilingual_model_and_keyterms()
    {
        var uri = DeepgramFluxSession.BuildUri(new TranscriptionSettings { Language = "pt", Keyterms = { "Kubernetes", "React Native" } }).AbsoluteUri;
        Assert.Contains("model=flux-general-multi", uri);
        Assert.Contains("language_hint=pt", uri);
        Assert.Contains("keyterm=React%20Native", uri);
        Assert.Contains("model=flux-general-en", DeepgramFluxSession.BuildUri(new TranscriptionSettings { Language = "en" }).ToString());
    }

    [Fact]
    public void Local_engine_constrains_output_with_a_grammar()
    {
        var local = new OpenAiCompatibleProvider(null, "http://127.0.0.1:1/v1/", options: new OpenAiCompatibleOptions { LlamaCppExtensions = true });
        var body = local.BuildBody(new AiRequest("s", "u", "m", ModelTier.Fast, 10));
        Assert.Contains("\"grammar\"", body);
        Assert.Contains("q2", body);
        var plain = new OpenAiCompatibleProvider(null, "http://127.0.0.1:1/v1/").BuildBody(new AiRequest("s", "u", "m", ModelTier.Fast, 10));
        Assert.DoesNotContain("grammar", plain);
    }

    [Fact]
    public void Whisper_repetition_loops_are_collapsed()
    {
        var looped = "\"I think that will do,\" she continued. \"I think that will do,\" she continued. \"I think that will do,\" she continued.";
        Assert.Equal("\"I think that will do,\" she continued.", WhisperRecognizer.CollapseRepeats(looped));
        Assert.Equal("Yes. No. Yes.", WhisperRecognizer.CollapseRepeats("Yes. No. Yes."));
    }

    [Fact]
    public void Hotwords_are_tokenised_from_the_model_vocabulary()
    {
        var tokens = Path.GetTempFileName();
        File.WriteAllLines(tokens, new[] { "<blk> 0", "▁KUBER 1", "NE 2", "TES 3", "▁RE 4", "DIS 5", "▁ 6" });
        try
        {
            Assert.Equal("▁KUBER NE TES\n▁RE DIS", HotwordTokenizer.Build(tokens, new[] { "Kubernetes", "Redis", "Zzz" }, upperCase: true));
        }
        finally { File.Delete(tokens); }
    }
}
