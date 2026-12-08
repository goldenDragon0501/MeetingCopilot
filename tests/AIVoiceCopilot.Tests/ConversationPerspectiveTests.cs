using System.Text.RegularExpressions;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Tests;

/// <summary>
/// 0.5.2: the live and final responses must be the professional's reply, never the customer's own words. Reported from
/// the running app: a customer said "I translate videos from Japanese to English, adapting the meaning, tone and
/// cultural nuances." and both response panels showed that sentence. Reproduced with the 1.5B model on 15 statements
/// (no profile): exact copies, restatements and first-person claims of the customer's work.
/// </summary>
public class ConversationPerspectiveTests
{
    private const string Subtitles = "I translate videos from Japanese to English, adapting the meaning, tone and cultural nuances.";

    private static PromptInput Input(string turn) => new(turn, TurnAnalyzer.Analyze(turn, 1000, true), ResponseKind.Standard,
        null, null, "auto", "", Array.Empty<Core.Knowledge.KnowledgeHit>(), null);

    // ------------------------------------------------------------------ guard: what may be shown

    [Theory]
    // The reported failure, and the incorrect answer from the brief.
    [InlineData(Subtitles, Subtitles)]
    [InlineData(Subtitles, "I translate videos from Japanese to English too, adapting the tone and the cultural nuances.")]
    // Professional experience, restated or claimed (measured outputs of the 1.5B model).
    [InlineData("I've been working as a freelance video editor for about eight years, mostly YouTube channels and some corporate clients.",
        "I've been working as a freelance video editor for eight years, mostly for YouTube channels.")]
    [InlineData("Trabalho como editor de vídeo freelancer há uns oito anos, principalmente para canais do YouTube.",
        "Faz sentido. Trabalhar como editor de vídeo freelancer há uns oito anos, principalmente para canais do YouTube, já me preparou para lidar com diferentes projetos.")]
    [InlineData("Trabajo como editor de video freelance desde hace unos ocho años, sobre todo para canales de YouTube.",
        "Trabajo como editor de video freelance desde hace unos ocho años, sobre todo para canales de YouTube.")]
    // A business introduction, copied or restated.
    [InlineData("A gente tem uma rede pequena de padarias, com quatro lojas, e estamos começando a vender pela internet.",
        "A gente tem uma rede pequena de padarias, com quatro lojas, e estamos começando a vender pela internet.")]
    [InlineData("Então, a gente vende móveis artesanais e a maioria dos clientes chega pelo Instagram.",
        "Entendo, então, você vende móveis artesanais e os clientes chegam por Instagram.")]
    [InlineData("Nuestro equipo tiene cinco desarrolladores y trabajamos sobre todo con Django y Vue.",
        "Nuestro equipo tiene cinco desarrolladores y trabajamos con Django y Vue. ¿Cómo puedo ayudarle con esto?")]
    [InlineData("Eu traduzo vídeos do japonês para o português, adaptando o sentido, o tom e as nuances culturais.",
        "Eu traduzo vídeos do japonês para o português, adaptando o sentido e o tom.")]
    [InlineData("Traduzco videos del japonés al español, adaptando el significado, el tono y los matices culturales.",
        "Traduzco videos del japonés al español y adapto los matices culturales.")]
    public void Copies_and_first_person_claims_of_the_customer_are_rejected(string customer, string answer)
    {
        var v = EchoGuard.ValidateAnswer(answer, customer, final: true);
        Assert.True(v.Rejected, v.Visible);
        Assert.DoesNotContain(customer.TrimEnd('.'), v.Visible);
    }

    [Theory]
    // The correct answer from the brief: shares "meaning", "cultural", "Japanese", "English" and is a real reply.
    [InlineData(Subtitles, "That makes sense. Maintaining the original meaning and cultural context is especially important for Japanese-to-English subtitles.")]
    // A direct technical question: the answer must reuse the customer's technical terms.
    [InlineData("Our Postgres database slows down badly once a table passes fifty million rows. Would you shard it?",
        "Before sharding, I'd look at partitioning that table and checking the indexes on your slowest Postgres queries.")]
    [InlineData("Do you work with React?", "Yes, I work with React a lot, mostly with TypeScript and Next.js.")]
    [InlineData("¿Cómo escalarías una API con mucho tráfico?", "Empezaría por medir dónde está el cuello de botella: caché, base de datos o instancias de la API.")]
    [InlineData("Você trabalha com React?", "Sim, trabalho bastante com React, normalmente com TypeScript.")]
    // A question back that reuses the customer's words is a reply, not a copy.
    [InlineData("I've been working as a freelance video editor for about eight years, mostly YouTube channels and some corporate clients.",
        "That's a solid track record. How have you found working with YouTube channels versus corporate clients?")]
    [InlineData("We run a small bakery chain with four stores and we're starting to take orders online.",
        "That makes sense. Taking orders online is a great way to reach regulars who can't always get to a store.")]
    [InlineData("Tenemos una pequeña cadena de panaderías con cuatro tiendas y estamos empezando a vender por internet.",
        "Tiene sentido. Vender por internet suele empezar con encargos para recoger en tienda, que es lo más fácil de organizar.")]
    [InlineData("Então, a gente vende móveis artesanais e a maioria dos clientes chega pelo Instagram.",
        "Faz sentido. Para móveis artesanais, boas fotos e a história de cada peça costumam vender mais do que o preço.")]
    public void Real_replies_that_share_the_customers_terms_are_kept(string customer, string answer)
    {
        var v = EchoGuard.ValidateAnswer(answer, customer, final: true);
        Assert.False(v.Rejected, v.Reason);
        Assert.Equal(answer, v.Visible);
    }

    [Fact]
    public void While_streaming_a_possible_copy_is_held_back_until_it_can_be_judged_and_a_normal_start_is_shown_at_once()
    {
        // The customer's own first words: not shown yet.
        Assert.Equal("", EchoGuard.ValidateAnswer("I translate videos", Subtitles, final: false).Visible);
        Assert.Equal("", EchoGuard.ValidateAnswer("Eu traduzo vídeos", "Eu traduzo vídeos do japonês para o português.", final: false).Visible);
        // Judged at six words: rejected, never shown.
        var v = EchoGuard.ValidateAnswer("I translate videos from Japanese to English", Subtitles, final: false);
        Assert.True(v.Rejected);
        Assert.Equal("", v.Visible);
        // A normal start streams immediately, word by word.
        Assert.Equal("That makes", EchoGuard.ValidateAnswer("That makes", Subtitles, final: false).Visible);
        Assert.Equal("I'd keep the", EchoGuard.ValidateAnswer("I'd keep the", Subtitles, final: false).Visible);
        Assert.Equal("Tiene sentido.", EchoGuard.ValidateAnswer("Tiene sentido.", "Traduzco videos del japonés.", final: false).Visible);
        // A rejected sentence is removed, the rest of the answer stays.
        var mixed = EchoGuard.ValidateAnswer("That makes sense. " + Subtitles + " Timing is usually the slow part", Subtitles, final: false);
        Assert.True(mixed.Rejected);
        Assert.Equal("That makes sense. Timing is usually the slow part", mixed.Visible);
    }

    [Fact]
    public void An_earlier_answer_reused_for_an_unrelated_turn_and_copied_instructions_are_removed()
    {
        // Measured in the 0.5.2 app run (spoken statements played one after another).
        var earlier = new[] { "That makes sense. I'd recommend using a reliable translation software like Google Translate or DeepL for better accuracy and faster turnaround." };
        var bakery = "We run a small bakery chain with four stores, and we're starting to take orders online";
        var v = EchoGuard.ValidateAnswer(earlier[0], bakery, final: true, earlier);
        Assert.True(v.Rejected);
        Assert.Equal("repeated an earlier answer", v.Reason);
        Assert.Equal("That makes sense.", v.Visible);
        // Same subject still: building on the earlier answer is fine.
        Assert.False(EchoGuard.ValidateAnswer("I'd recommend using a reliable translation software like DeepL for the first draft of the subtitles.",
            "Which translation software would you use for the first draft of the subtitles?", final: true, earlier).Rejected);

        // Word for word an earlier suggestion, even on the same subject (0.5.2 app run).
        var same = EchoGuard.ValidateAnswer("That makes sense. When do you usually start translating?",
            "I translate videos from Japanese to English, mostly anime and documentaries.", final: true,
            new[] { "That makes sense. When do you usually start translating?" });
        Assert.Equal("repeated an earlier answer", same.Reason);
        Assert.Equal("That makes sense.", same.Visible);

        var leaked = EchoGuard.ValidateAnswer("That makes sense. Let's start with your own short reaction: \"So, what do you think about automating it?\"",
            "Right now I do everything by hand, and a twenty minute episode takes me about six hours.", final: true);
        Assert.Equal("copied the instructions", leaked.Reason);
        Assert.Equal("That makes sense.", leaked.Visible);
    }

    [Fact]
    public async Task The_engine_removes_a_reused_earlier_answer_and_regenerates_when_nothing_is_left()
    {
        var old = "I'd recommend using a reliable translation software like Google Translate or DeepL for better accuracy and faster turnaround.";
        var provider = new EchoingProvider(old, "That makes sense. For four stores, click and collect is usually the easiest way to start online orders.",
            "Which store gets the most orders today?", "Do customers already ask to order ahead?", onlyEcho: true);
        var memory = new ConversationMemory();
        memory.AddTurn(Subtitles, "That makes sense. " + old, null, answered: true);
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var live = new List<string>();
        buffer.LiveChanged += d => { if (d is not null) lock (live) live.Add(d.Answer); };
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, memory, () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings(), new LatencyMetrics(), time, TimeSpan.Zero);

        await engine.PostAsync(Updates.Final("We run a small bakery chain with four stores, and we're starting to take orders online.", 0, 5));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));
        Assert.Equal(2, provider.Calls);
        lock (live) Assert.DoesNotContain(live, a => a.Contains("DeepL", StringComparison.Ordinal));
        Assert.Contains("click and collect", buffer.Current!.Answer);
    }

    // ------------------------------------------------------------------ prompt: who is speaking

    [Theory]
    [InlineData(Subtitles, null)]
    [InlineData("A gente tem uma rede pequena de padarias e estamos começando a vender pela internet.", "Portuguese")]
    [InlineData("Tenemos una pequeña cadena de panaderías y estamos empezando a vender por internet.", "Spanish")]
    public void A_statement_without_a_question_mark_gets_a_reply_reminder_in_its_language(string statement, string? language)
    {
        var analysis = TurnAnalyzer.Analyze(statement, 1000, true);
        Assert.True(PromptBuilder.IsStatement(analysis));
        var prompt = PromptBuilder.BuildUserPrompt(Input(statement));
        Assert.Contains("they did not ask anything", prompt);
        Assert.Contains("as the professional", prompt);
        var tail = prompt[prompt.LastIndexOf("</customer_just_said>", StringComparison.Ordinal)..];
        if (language is null) Assert.Contains("That makes sense.", tail);
        else
        {
            Assert.Contains("In " + language, tail);
            Assert.DoesNotContain("That makes sense.", tail); // an English opener pulled pt/es answers into English
        }
    }

    [Fact]
    public void Questions_keep_the_answer_first_reminder_and_the_system_prompt_names_who_is_speaking()
    {
        var q = PromptBuilder.BuildUserPrompt(Input("Our pods on Kubernetes keep restarting under load. Where would you start looking?"));
        Assert.DoesNotContain("they did not ask anything", q);
        Assert.Contains("Answer it directly first", q);
        Assert.EndsWith("Reply as the professional, without repeating their words.", q);
        Assert.Contains("You are the professional, never the customer", PromptBuilder.CompactSystemPrompt);
        Assert.Contains("We're a small dental clinic", PromptBuilder.CompactSystemPrompt); // the statement example
    }

    [Fact]
    public void The_instruction_block_stays_identical_while_a_statement_grows_into_a_question()
    {
        // Prompt caching: the instructions come before the customer's words and must not change mid-turn.
        static string Head(string turn) { var p = PromptBuilder.BuildUserPrompt(Input(turn)); return p[..p.IndexOf("<customer_just_said>", StringComparison.Ordinal)]; }
        Assert.Equal(Head("I translate videos from Japanese to English."), Head("I translate videos from Japanese to English. Could you automate the timing?"));
    }

    // ------------------------------------------------------------------ engine: streaming, F8, follow-ups, Clear

    /// <summary>First answer: the customer's sentence, then a real reply; the retry (if any) is a clean reply.</summary>
    private sealed class EchoingProvider(string echo, string reply, string q1, string q2, int delayMs = 0, bool onlyEcho = false) : IAiProvider
    {
        public int Calls;
        public readonly List<string> Prompts = new();
        public string Name => "echoing";
        public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            var call = Interlocked.Increment(ref Calls);
            lock (Prompts) Prompts.Add(request.UserPrompt);
            var answer = call == 1 ? (onlyEcho ? echo : echo + " " + reply) : reply;
            foreach (var word in (answer + " - " + q1 + " - " + q2).Split(' '))
            {
                if (delayMs > 0) await Task.Delay(delayMs, ct); else await Task.Yield();
                ct.ThrowIfCancellationRequested();
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, word + " ");
            }
            yield return new AiStreamEvent(AiStreamEventKind.Completed);
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        public readonly ManualTimeProvider Time = new();
        public readonly ResponseBuffer Buffer = new();
        public readonly TranscriptStore Store;
        public readonly PredictiveEngine Engine;
        public readonly List<DraftSnapshot> Live = new();
        public readonly List<DraftSnapshot> Revealed = new();

        public Harness(IAiProvider provider, PredictionSettings? settings = null)
        {
            Store = new TranscriptStore(Time);
            Buffer.LiveChanged += d => { if (d is not null) lock (Live) Live.Add(d); };
            Buffer.RevealedChanged += d => { if (d is not null) lock (Revealed) Revealed.Add(d); };
            Engine = new PredictiveEngine(Store, Buffer, new ConversationMemory(), () => provider,
                new AiSettings { Provider = AiProviderKind.Mock }, settings ?? new PredictionSettings(), new LatencyMetrics(), Time, TimeSpan.Zero);
        }

        public ValueTask DisposeAsync() => Engine.DisposeAsync();
    }

    [Theory]
    [InlineData(Subtitles, "That makes sense. Keeping the cultural context is what makes subtitles feel natural.",
        "What subtitle formats do you usually work with?", "What types of videos do you typically translate?")]
    [InlineData("Eu traduzo vídeos do japonês para o português, adaptando o sentido, o tom e as nuances culturais.",
        "Faz sentido. Manter o contexto cultural é o que deixa a legenda natural.",
        "Com quais formatos de legenda você costuma trabalhar?", "Que tipos de vídeo você traduz com mais frequência?")]
    [InlineData("Traduzco videos del japonés al español, adaptando el significado, el tono y los matices culturales.",
        "Tiene sentido. Mantener el contexto cultural es lo que hace que un subtítulo suene natural.",
        "¿Con qué formatos de subtítulos sueles trabajar?", "¿Qué tipos de videos traduces con más frecuencia?")]
    public async Task An_echo_never_reaches_the_live_panel_or_F8_and_the_reply_keeps_exactly_two_follow_ups(string customer, string reply, string q1, string q2)
    {
        var provider = new EchoingProvider(customer, reply, q1, q2);
        await using var h = new Harness(provider);

        await h.Engine.PostAsync(Updates.Final(customer, 0, 6));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Ready));

        // Final response hidden before F8: nothing was published, only the live draft.
        Assert.Empty(h.Revealed);
        Assert.Null(h.Buffer.Revealed);
        lock (h.Live)
        {
            Assert.NotEmpty(h.Live);
            Assert.All(h.Live, d => Assert.DoesNotContain(customer.TrimEnd('.'), d.Answer));
            Assert.All(h.Live, d => Assert.False(EchoGuard.ValidateAnswer(d.Answer, customer, d.IsComplete).Rejected, d.Answer));
        }
        // One request: the copied sentence was removed while streaming, the rest of the same answer kept (no regeneration).
        Assert.Equal(1, provider.Calls);
        Assert.Equal(reply, h.Buffer.Current!.Answer);

        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();
        var shown = h.Buffer.Revealed!;
        Assert.Equal(reply, shown.Answer);
        Assert.Equal(new[] { q1, q2 }, shown.FollowUps);
        Assert.Equal(1, provider.Calls); // F8 published the prepared draft, no second request
    }

    [Fact]
    public async Task An_answer_that_is_only_the_customers_words_is_regenerated_once_with_a_perspective_note()
    {
        var provider = new EchoingProvider(Subtitles, "That makes sense. Timing and line length are usually the hard part with subtitles.",
            "What subtitle formats do you usually work with?", "What types of videos do you typically translate?", onlyEcho: true);
        await using var h = new Harness(provider);

        await h.Engine.PostAsync(Updates.Final(Subtitles, 0, 6));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Ready));

        Assert.Equal(2, provider.Calls);
        lock (provider.Prompts) Assert.EndsWith(EchoGuard.PerspectiveRetryNote, provider.Prompts[1]);
        lock (h.Live) Assert.All(h.Live, d => Assert.DoesNotContain("I translate videos", d.Answer));
        Assert.StartsWith("That makes sense.", h.Buffer.Current!.Answer);
        Assert.Equal(2, h.Buffer.Current.FollowUps.Count);
    }

    [Fact]
    public async Task F8_while_an_echo_is_streaming_reveals_only_validated_text()
    {
        var provider = new EchoingProvider(Subtitles, "That makes sense. Keeping the cultural context is what makes subtitles feel natural.",
            "What subtitle formats do you usually work with?", "What types of videos do you typically translate?", delayMs: 15);
        await using var h = new Harness(provider);

        await h.Engine.PostAsync(Updates.Final(Subtitles, 0, 6));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Generating));
        await Task.Delay(60); // a few words of the copied sentence have streamed
        h.Engine.Send(EngineCommand.Reveal);
        Assert.True(await Updates.WaitUntil(() => h.Buffer.Revealed is { IsComplete: true }, 10_000));

        lock (h.Revealed)
        {
            Assert.NotEmpty(h.Revealed);
            Assert.All(h.Revealed, d => Assert.DoesNotContain("I translate", d.Answer));
        }
        Assert.Equal(2, h.Buffer.Revealed!.FollowUps.Count);
    }

    [Fact]
    public async Task A_customer_speaking_continuously_for_30_seconds_gets_live_drafts_while_still_speaking()
    {
        var reply = "That makes sense. Subtitle timing is the part that usually automates best.";
        var provider = new EchoingProvider("", reply, "Which tool do you use for timing today?", "How long are your typical episodes?");
        await using var h = new Harness(provider);
        var words = ("Let me give you a bit of background. I translate videos from Japanese to English, mostly anime and documentaries, " +
                     "and I adapt the meaning, tone and cultural nuances so the subtitles feel natural. Right now I do everything by hand. " +
                     "I watch the video, write the subtitles in a text editor, and then fix the timing in a separate tool").Split(' ');

        // 30 seconds of speech: an interim transcript every second, never a final, never a pause.
        var liveBeforeEnd = false;
        for (var s = 1; s <= 30; s++)
        {
            h.Time.Advance(TimeSpan.FromSeconds(1));
            await h.Engine.PostAsync(Updates.Interim(string.Join(' ', words.Take(Math.Min(words.Length, s * words.Length / 30))), 0, s));
            await h.Engine.FlushAsync();
            await Task.Delay(5);
            lock (h.Live) liveBeforeEnd |= h.Live.Any(d => d.Answer.Length > 0);
        }
        Assert.True(liveBeforeEnd, "no live response while the customer was speaking");
        Assert.Empty(h.Revealed); // nothing published without F8
        lock (h.Live) Assert.All(h.Live, d => Assert.False(EchoGuard.ValidateAnswer(d.Answer, d.BasisText, d.IsComplete).Rejected, d.Answer));
        // The transcript holds the customer's words only; the AI text is in the buffer only.
        Assert.DoesNotContain("Subtitle timing", h.Engine.CurrentTurnText());
        Assert.DoesNotContain(h.Store.GetFinals(), seg => seg.Text.Contains("Subtitle timing", StringComparison.Ordinal));
    }

    /// <summary>Like the local engine: reading the prompt cannot be interrupted, then words stream and can be cancelled.</summary>
    private sealed class SlowPrefillProvider(int prefillMs, int perWordMs) : IAiProvider
    {
        public int Calls;
        public string Name => "slow-prefill";
        public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(prefillMs, CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            foreach (var word in "That makes sense. Timing is usually the part that automates best. - Which tool do you use for timing today? - How long are your episodes?".Split(' '))
            {
                await Task.Delay(perWordMs, ct);
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, word + " ");
            }
            yield return new AiStreamEvent(AiStreamEventKind.Completed);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_the_customer_keeps_talking_a_live_answer_to_what_was_said_so_far_is_written_and_refreshed(bool rolling)
    {
        var provider = new SlowPrefillProvider(prefillMs: 500, perWordMs: 10); // prompt reading far longer than a 130 ms step
        await using var h = new Harness(provider, new PredictionSettings { RollingLiveDrafts = rolling });
        // Continuous speech that adds a new fact (a number) every 400 ms, so each step changes the meaning; never a
        // final or a pause. The engine's 100 ms tick is driven by hand.
        const string Start = "I translate anime from Japanese into English and last year I subtitled episodes in batches of";
        var said = Start;
        var liveWhileSpeaking = new List<string>();
        for (var n = 1; n <= 30; n++)
        {
            said += " " + (n * 7);
            h.Time.Advance(TimeSpan.FromMilliseconds(400));
            await h.Engine.PostAsync(Updates.Interim(said, 0, n));
            await h.Engine.FlushAsync();
            for (var t = 0; t < 4; t++) { await Task.Delay(30); h.Engine.Tick(); }
            await h.Engine.FlushAsync();
            lock (h.Live) liveWhileSpeaking.AddRange(h.Live.Where(d => d.Answer.Length > 0).Select(d => d.BasisText));
        }

        if (!rolling)
        {
            // Before 0.5.3: every change of meaning cancelled the draft while it read the prompt; nothing was written.
            Assert.Empty(liveWhileSpeaking);
            return;
        }
        Assert.NotEmpty(liveWhileSpeaking);
        // Refreshed as they talk: answers were written for more than one point of the monologue.
        Assert.True(liveWhileSpeaking.Distinct().Count() >= 2, string.Join(" | ", liveWhileSpeaking.Distinct()));
        Assert.Empty(h.Revealed); // the final panel still waits for F8

        // When they stop, the whole turn gets a draft, and F8 publishes the answer built on it.
        await h.Engine.PostAsync(Updates.Final(said, 0, 31));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() =>
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(100));
            h.Engine.Tick();
            return h.Buffer.Current is { State: BufferState.Ready } c && c.BasisText.EndsWith(" 210", StringComparison.Ordinal);
        }, 10_000), h.Buffer.Current?.State + " " + h.Buffer.Current?.BasisText);
        h.Engine.Send(EngineCommand.Reveal);
        await h.Engine.FlushAsync();
        Assert.EndsWith(" 210", h.Buffer.Revealed!.BasisText);
    }

    [Fact]
    public async Task Clear_during_generation_drops_the_answer_and_its_follow_ups_and_keeps_listening()
    {
        var provider = new EchoingProvider("", "That makes sense. Timing is usually the slow part.", "Which tool do you use today?", "How long are your episodes?", delayMs: 40);
        await using var h = new Harness(provider);
        await h.Engine.PostAsync(Updates.Final(Subtitles, 0, 6));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.State == BufferState.Generating));

        await h.Engine.ClearConversationAsync();
        lock (h.Live) h.Live.Clear();
        await Task.Delay(800); // the old request would have finished by now
        Assert.Null(h.Buffer.Current);
        Assert.Null(h.Buffer.Revealed);
        lock (h.Live) Assert.DoesNotContain(h.Live, d => d.FollowUps.Count > 0);

        // Still listening: new speech after Clear gets a new draft.
        await h.Engine.PostAsync(Updates.Final("We run a small bakery chain with four stores.", 20, 23));
        await h.Engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => h.Buffer.Current is { TurnId: > 0 } c && c.BasisText.Contains("bakery"), 10_000));
    }

    // ------------------------------------------------------------------ the window: bindings, scrolling, zoom (static)

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void The_response_panels_are_bound_to_AI_text_only_and_the_transcript_to_customer_speech_only()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "AIVoiceCopilot.App", "MainWindow.xaml"));
        var vm = File.ReadAllText(Path.Combine(Repo(), "src", "AIVoiceCopilot.App", "ViewModels", "MainViewModel.cs"));
        Assert.Matches(new Regex("x:Name=\"LiveTextBlock\" Text=\"\\{Binding LiveText\\}\""), xaml);
        Assert.Matches(new Regex("x:Name=\"ResponseTextBlock\" Text=\"\\{Binding ResponseText\\}\""), xaml);
        Assert.Matches(new Regex("x:Name=\"TranscriptList\"[^>]*ItemsSource=\"\\{Binding Transcript\\}\""), xaml);
        // Every assignment of the two response texts comes from an AI draft (or clears it), never from a transcript.
        foreach (Match m in Regex.Matches(vm, @"\b(LiveText|ResponseText) = ([^;]+);"))
            Assert.Matches(new Regex(@"^(d\.Answer|string\.Empty)$"), m.Groups[2].Value);
        Assert.Contains("s.Speaker != Speaker.Customer", vm); // the transcript shows customer speech only
        // The Clear button sits in its own column of the transcript header (never covered by the title).
        Assert.Matches(new Regex("<StackPanel Grid.Column=\"1\"[^>]*>\\s*<Button[^>]*TranscriptFontDownCommand[\\s\\S]*?x:Name=\"ClearConversationButton\""), xaml);
    }

    [Fact]
    public void The_panels_scroll_to_the_newest_text_and_text_zoom_is_kept_by_the_view_model()
    {
        var code = File.ReadAllText(Path.Combine(Repo(), "src", "AIVoiceCopilot.App", "MainWindow.xaml.cs"));
        Assert.Contains("Vm.TranscriptAppended += ScrollTranscriptToEnd", code);
        Assert.Contains("LiveTextBlock.SizeChanged += (_, _) => LiveScroll.ScrollToEnd()", code);
        Assert.Contains("ResponseTextBlock.SizeChanged += (_, _) => ResponseScroll.ScrollToEnd()", code);
        var vm = File.ReadAllText(Path.Combine(Repo(), "src", "AIVoiceCopilot.App", "ViewModels", "MainViewModel.cs"));
        // Clear resets conversation content only: the zoom and font sizes are not touched.
        var clear = vm[vm.IndexOf("private void ClearConversationView()", StringComparison.Ordinal)..];
        clear = clear[..clear.IndexOf('}')];
        Assert.DoesNotContain("TextScale", clear);
        Assert.DoesNotContain("FontSize", clear);
    }
}
