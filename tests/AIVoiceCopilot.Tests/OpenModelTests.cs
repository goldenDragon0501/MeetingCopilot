using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading.Channels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.AI;
using AIVoiceCopilot.Infrastructure.Models;
using AIVoiceCopilot.Infrastructure.Storage;
using AIVoiceCopilot.Infrastructure.Transcription;
using Xunit.Abstractions;

namespace AIVoiceCopilot.Tests;

/// <summary>Streaming transcription on top of a batch recognizer (segmentation logic, no model needed).</summary>
public class StreamingSpeechSessionTests
{
    private sealed class FakeRecognizer : ISpeechRecognizer
    {
        public int Calls;
        public Func<float[], string> Text { get; init; } = s => s.Length < 16000 ? "we need a" : "we need a dashboard for sales";

        public Task<RecognitionResult> RecognizeAsync(float[] samples, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new RecognitionResult(Text(samples), "en"));
        }
    }

    private static AudioChunk Chunk(bool speech, int index)
    {
        var pcm = new byte[640]; // 20 ms at 16 kHz mono PCM16
        if (speech)
            for (var i = 0; i < 320; i++)
            {
                var v = (short)(Math.Sin((index * 320 + i) * 2 * Math.PI * 220 / 16000) * 9000);
                pcm[2 * i] = (byte)v;
                pcm[2 * i + 1] = (byte)(v >> 8);
            }
        return new AudioChunk(Speaker.Customer, pcm, pcm.Length, 0, 0);
    }

    private static IEnumerable<AudioChunk> Pattern(params (bool Speech, int Ms)[] parts)
    {
        var n = 0;
        foreach (var (speech, ms) in parts)
            for (var t = 0; t < ms; t += 20) yield return Chunk(speech, n++);
    }

    private static async Task<List<TranscriptUpdate>> Run(ISpeechRecognizer recognizer, IEnumerable<AudioChunk> chunks, bool realTime)
    {
        var channel = Channel.CreateUnbounded<AudioChunk>();
        var updates = new List<TranscriptUpdate>();
        var session = new StreamingSpeechSession(Speaker.Customer, recognizer, new TranscriptionSettings(), new LatencyMetrics());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var run = session.RunAsync(channel.Reader, u => { lock (updates) updates.Add(u); return ValueTask.CompletedTask; }, cts.Token);
        foreach (var c in chunks)
        {
            channel.Writer.TryWrite(c);
            // Real time: the next chunk arrives only after the session has consumed the previous one.
            if (realTime) while (channel.Reader.Count > 0) await Task.Delay(1);
        }
        channel.Writer.Complete();
        await run;
        return updates;
    }

    [Fact]
    public async Task Speech_then_pause_gives_live_interims_and_one_final()
    {
        var recognizer = new FakeRecognizer();
        var updates = await Run(recognizer, Pattern((false, 400), (true, 2000), (false, 1000)), realTime: true);

        var finals = updates.Where(u => u.IsFinal).ToList();
        Assert.Single(finals);
        Assert.True(finals[0].SpeechFinal);
        Assert.Equal("we need a dashboard for sales", finals[0].Text);
        Assert.Contains(updates, u => !u.IsFinal); // live text while speaking
        Assert.True(finals[0].Start >= TimeSpan.FromMilliseconds(100) && finals[0].Start <= TimeSpan.FromMilliseconds(400));
        Assert.True(finals[0].End <= TimeSpan.FromMilliseconds(2500));
    }

    [Fact]
    public async Task Silence_never_calls_the_recognizer()
    {
        var recognizer = new FakeRecognizer();
        var updates = await Run(recognizer, Pattern((false, 3000)), realTime: false);
        Assert.Empty(updates);
        Assert.Equal(0, recognizer.Calls);
    }

    [Fact]
    public async Task Falling_behind_skips_live_passes_but_keeps_the_final()
    {
        var recognizer = new FakeRecognizer();
        var updates = await Run(recognizer, Pattern((true, 3000), (false, 1000)), realTime: false);
        Assert.Single(updates, u => u.IsFinal);
        Assert.DoesNotContain(updates, u => !u.IsFinal);
    }

    [Fact]
    public async Task Noise_annotations_are_not_published()
    {
        var recognizer = new FakeRecognizer { Text = _ => "[BLANK_AUDIO]" };
        var updates = await Run(recognizer, Pattern((true, 1200), (false, 1000)), realTime: true);
        Assert.DoesNotContain(updates, u => u.Text.Length > 0);
    }

    [Fact]
    public async Task Long_monologue_is_split_without_marking_end_of_speech()
    {
        var recognizer = new FakeRecognizer();
        var updates = await Run(recognizer, Pattern((true, 13000), (false, 1000)), realTime: false);
        var finals = updates.Where(u => u.IsFinal).ToList();
        Assert.Equal(2, finals.Count);
        Assert.False(finals[0].SpeechFinal);
        Assert.True(finals[1].SpeechFinal);
    }

    [Theory]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData(" Hello (music) there ", "Hello there")]
    public void Clean_removes_annotations(string raw, string expected) =>
        Assert.Equal(expected, StreamingSpeechSession.Clean(raw));

    [Theory]
    [InlineData(32000, 256)]
    [InlineData(16000 * 10, 640)]
    [InlineData(16000 * 30, 0)]
    public void Whisper_context_shrinks_for_short_audio(int samples, int expected) =>
        Assert.Equal(expected, WhisperRecognizer.AudioContextFor(samples));
}

/// <summary>Real speech recognition with the open Whisper model (runs when the model has been downloaded).</summary>
public class WhisperRecognitionTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Transcribes_a_spoken_question_end_to_end()
    {
        var model = ModelStore.PathFor(ModelCatalog.WhisperBase.FileName);
        if (!File.Exists(model))
        {
            output.WriteLine($"Skipped: {model} not downloaded.");
            return;
        }

        // 16 kHz mono PCM16 WAV made with Windows text-to-speech.
        var wav = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "question-tts.wav"));
        var pcm = wav[44..];
        var channel = Channel.CreateUnbounded<AudioChunk>();
        for (var i = 0; i + 640 <= pcm.Length; i += 640) channel.Writer.TryWrite(new AudioChunk(Speaker.Customer, pcm[i..(i + 640)], 640, 0, 0));
        for (var i = 0; i < 60; i++) channel.Writer.TryWrite(new AudioChunk(Speaker.Customer, new byte[640], 640, 0, 0)); // 1.2 s pause
        channel.Writer.Complete();

        var settings = new TranscriptionSettings { Language = "en" };
        await using var recognizer = new WhisperRecognizer(model, settings);
        var finals = new List<TranscriptUpdate>();
        var sw = Stopwatch.StartNew();
        await new StreamingSpeechSession(Speaker.Customer, recognizer, settings, new LatencyMetrics())
            .RunAsync(channel.Reader, u => { if (u.IsFinal) finals.Add(u); return ValueTask.CompletedTask; }, CancellationToken.None);

        var text = string.Join(' ', finals.Select(f => f.Text));
        output.WriteLine($"{sw.ElapsedMilliseconds} ms for {pcm.Length / 32000.0:0.0} s of audio: {text}");
        Assert.Contains("dashboard", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("first version", text, StringComparison.OrdinalIgnoreCase);
    }
}

public class LocalEngineTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public string? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"<answer>Hi</answer><q1>A?</q1><q2>B?</q2>\"}}]}\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream"),
            };
        }
    }

    [Fact]
    public void Engine_listens_on_loopback_with_requested_options()
    {
        var args = LocalLlmEngine.BuildArguments(@"C:\models\a model.gguf", 5555, new AiSettings { EngineGpuLayers = 99, EngineThreads = 4, EngineContextSize = 4096 });
        Assert.Contains("-m \"C:\\models\\a model.gguf\"", args);
        Assert.Contains("--host 127.0.0.1", args);
        Assert.Contains("--port 5555", args);
        Assert.Contains("-c 4096", args);
        Assert.Contains("-ngl 99", args);
        Assert.Contains("-t 4", args);
    }

    [Fact]
    public void Cpu_defaults_add_no_gpu_or_thread_flags()
    {
        var args = LocalLlmEngine.BuildArguments("m.gguf", 1, new AiSettings());
        Assert.DoesNotContain("-ngl", args);
        Assert.DoesNotContain(" -t ", args);
    }

    [Fact]
    public async Task Local_engine_requests_disable_thinking_and_send_no_key()
    {
        var handler = new CaptureHandler();
        var provider = new OpenAiCompatibleProvider(null, "http://127.0.0.1:1/v1/", handler,
            new OpenAiCompatibleOptions { LlamaCppExtensions = true, DisableThinkingHint = false });
        await foreach (var _ in provider.StreamAsync(new AiRequest("sys", "user", "Qwen3-4B-Q4_K_M.gguf", ModelTier.Fast, 50), CancellationToken.None)) { }

        Assert.Null(handler.Last!.Headers.Authorization);
        Assert.Contains("\"enable_thinking\":false", handler.Body);
        Assert.Contains("\"cache_prompt\":true", handler.Body);
        Assert.DoesNotContain("/no_think", handler.Body);
    }

    [Fact]
    public void Self_hosted_qwen3_gets_the_no_think_switch()
    {
        var provider = new OpenAiCompatibleProvider(null, "http://127.0.0.1:1/v1/");
        Assert.Contains("/no_think", provider.BuildBody(new AiRequest("s", "u", "qwen3:4b", ModelTier.Fast, 10)));
        Assert.DoesNotContain("/no_think", provider.BuildBody(new AiRequest("s", "u", "qwen2.5:1.5b", ModelTier.Fast, 10)));
        Assert.DoesNotContain("chat_template_kwargs", provider.BuildBody(new AiRequest("s", "u", "qwen2.5:1.5b", ModelTier.Fast, 10)));
    }

    [Fact]
    public void Catalog_lists_only_open_licenses_and_pinned_urls()
    {
        foreach (var m in ModelCatalog.SpeechModels.Concat(ModelCatalog.LanguageModels).Concat(ModelCatalog.Engines))
        {
            Assert.Contains(m.License, new[] { "MIT", "Apache-2.0" });
            Assert.StartsWith("https://", m.Url);
            Assert.True(m.SizeBytes > 0);
        }
        Assert.All(ModelCatalog.Engines, e => Assert.Contains(ModelCatalog.EngineVersion, e.Url));
    }

    [Fact]
    public void Version_1_settings_migrate_to_open_models_and_keep_preferences()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aivc-migrate-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"Ai":{"Provider":"Anthropic","AnthropicFastModel":"x"},
                 "Transcription":{"Provider":"Deepgram","Language":"en","DeepgramModel":"nova-3"},
                 "Audio":{"CustomerProcessName":"chrome"},"Hotkeys":{"Reveal":"F7"},
                 "Ui":{"ShowUserSpeechInTranscript":false}}
                """);
            var s = SettingsStore.Load(path);
            Assert.Equal(AiProviderKind.LocalEngine, s.Ai.Provider);
            Assert.Equal(TranscriptionProviderKind.Whisper, s.Transcription.Provider);
            Assert.Equal("en", s.Transcription.Language);
            Assert.Equal("chrome", s.Audio.CustomerProcessName);
            Assert.Equal("F7", s.Hotkeys.Reveal);
            Assert.True(s.Ui.ShowUserSpeechInTranscript);
            Assert.Equal(Core.Settings.AppSettings.CurrentSchemaVersion, s.SchemaVersion);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Reasoning_block_is_never_part_of_the_answer()
    {
        Assert.Equal(string.Empty, StreamingResponseParser.Parse("<think>Let me consider").Answer);
        var p = StreamingResponseParser.Parse("<think>plan</think>\n<answer>Sure thing.</answer><q1>A?</q1><q2>B?</q2>");
        Assert.True(p.IsValid);
        Assert.Equal("Sure thing.", p.Answer);
    }
}

public class TranscriptFlowTests
{
    [Fact]
    public void Same_speaker_flows_into_one_paragraph_and_turns_alternate_sides()
    {
        var store = new TranscriptStore();
        var flow = new TranscriptFlow();
        store.Changed += c => flow.Apply(c);

        store.Apply(Updates.Interim("We run a", 0, 0.5));
        store.Apply(Updates.Final("We run a logistics platform.", 0, 2));
        store.Apply(Updates.Final("Drivers need live updates.", 2.2, 4));
        Assert.Single(flow.Blocks);
        Assert.Equal("We run a logistics platform. Drivers need live updates.", flow.Blocks[0].Text);

        store.Apply(Updates.Final("Got it, thanks.", 4.5, 5.5, Speaker.User));
        store.Apply(Updates.Interim("How long", 6, 6.5));
        Assert.Equal(3, flow.Blocks.Count);
        Assert.Equal(Speaker.User, flow.Blocks[1].Speaker);
        Assert.Equal("How long", flow.Blocks[2].InterimText);
    }

    [Fact]
    public void Withdrawn_interim_disappears()
    {
        var store = new TranscriptStore();
        var flow = new TranscriptFlow();
        store.Changed += c => flow.Apply(c);

        store.Apply(Updates.Interim("uh", 0, 0.3));
        store.Apply(new TranscriptUpdate(Speaker.Customer, string.Empty, true, TimeSpan.Zero, TimeSpan.FromSeconds(0.5), true));
        Assert.True(flow.Blocks.All(b => b.IsEmpty));

        store.Apply(Updates.Final("Hello there.", 1, 2));
        Assert.Equal("Hello there.", flow.Blocks.Single(b => !b.IsEmpty).Text);
    }
}

public class LiveUnderstandingTests
{
    [Fact]
    public void Summarises_intent_focus_signals_and_terms()
    {
        var a = TurnAnalyzer.Analyze("Our budget is around forty thousand dollars. What timeline would you propose for the dashboard?", 900, true);
        var u = LiveUnderstanding.Build(a);

        Assert.StartsWith("Asking", u.Headline);
        Assert.Equal("What timeline would you propose for the dashboard?", u.Focus);
        Assert.Contains("Question", u.Signals);
        Assert.Contains("Budget", u.Signals);
        Assert.Contains("dashboard", u.KeyTerms);
        Assert.DoesNotContain("would", u.KeyTerms);
    }

    [Fact]
    public void Empty_turn_is_listening() =>
        Assert.Equal("Listening", LiveUnderstanding.Build(null).Headline);
}

public class LiveDraftTests
{
    [Fact]
    public void Live_draft_streams_before_reveal_while_final_stays_hidden()
    {
        var buffer = new ResponseBuffer();
        var live = new List<DraftSnapshot?>();
        var revealed = 0;
        buffer.LiveChanged += d => live.Add(d);
        buffer.RevealedChanged += _ => revealed++;

        var draft = buffer.Begin(ResponseKind.Standard, 1, "basis", 1, "m", ModelTier.Fast, revealWhenAvailable: false);
        buffer.Update(draft, StreamingResponseParser.Parse("<answer>Sure, we"));

        Assert.Equal("Sure, we", live[^1]!.Answer);
        Assert.Equal(0, revealed);

        buffer.Invalidate();
        Assert.Equal(BufferState.Invalidated, live[^1]!.State);
        Assert.Equal("Sure, we", live[^1]!.Answer); // stays readable (dimmed) until the refresh streams in

        buffer.BeginNewTurn();
        Assert.Null(live[^1]);
    }

    [Fact]
    public async Task Drafting_starts_mid_sentence_and_refreshes_at_a_calm_pace()
    {
        var time = new ManualTimeProvider();
        var store = new TranscriptStore(time);
        var buffer = new ResponseBuffer();
        var provider = new MockAiProvider { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(store, buffer, new Core.Memory.ConversationMemory(), () => provider, new AiSettings(),
            new PredictionSettings { LiveDrafting = true, LiveMinWords = 7, LiveRefreshIntervalMs = 1800 }, new LatencyMetrics(), time, TimeSpan.Zero);

        // Mid-sentence, no end of turn yet: a live draft starts anyway.
        await engine.PostAsync(Updates.Interim("so we run a logistics platform and our drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current;
        Assert.NotNull(first);

        // New details inside the refresh interval: the draft is kept on screen (not cancelled yet).
        await engine.PostAsync(Updates.Interim("so we run a logistics platform and our drivers need real time order updates", 0, 3));
        await engine.FlushAsync();
        Assert.Equal(first!.DraftId, buffer.Current!.DraftId);

        // F8 now must not publish the outdated draft: it generates from the current words instead.
        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.Revealed is { IsComplete: true }));
        Assert.Contains("real time order updates", buffer.Revealed!.BasisText);
    }

    [Fact]
    public async Task Live_draft_refreshes_after_the_interval_while_still_talking()
    {
        var time = new ManualTimeProvider();
        var store = new TranscriptStore(time);
        var buffer = new ResponseBuffer();
        var provider = new MockAiProvider { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(store, buffer, new Core.Memory.ConversationMemory(), () => provider, new AiSettings(),
            new PredictionSettings { LiveDrafting = true, LiveMinWords = 7, LiveRefreshIntervalMs = 1800 }, new LatencyMetrics(), time, TimeSpan.Zero);

        await engine.PostAsync(Updates.Interim("so we run a logistics platform and our drivers", 0, 2));
        await engine.FlushAsync();
        var first = buffer.Current!.DraftId;
        await engine.PostAsync(Updates.Interim("so we run a logistics platform and our drivers need real time order updates", 0, 3));
        await engine.FlushAsync();

        time.Advance(TimeSpan.FromMilliseconds(1900));
        engine.Tick();
        await engine.FlushAsync();
        Assert.NotEqual(first, buffer.Current!.DraftId);
        Assert.Contains("real time order updates", buffer.Current.BasisText);
    }
}
