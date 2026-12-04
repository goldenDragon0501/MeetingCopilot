using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Tests;

/// <summary>0.5: answers match the customer's language (8 of 68 Portuguese/Spanish turns were answered in English).</summary>
public class LanguageMatchTests
{
    [Theory]
    // Sentences that are not in the benchmark set the word lists were tuned on.
    [InlineData("Vocês trabalham com aplicativos para restaurantes?", "pt")]
    [InlineData("O sistema tem que emitir nota fiscal", "pt")]
    [InlineData("Dá pra integrar com o Mercado Pago?", "pt")]
    [InlineData("Quanto custa um site institucional?", "pt")]
    [InlineData("La tienda tiene que aceptar pagos con tarjeta", "es")]
    [InlineData("Necesitamos una aplicación para reservas", "es")]
    [InlineData("¿Puedes empezar el lunes?", "es")]
    [InlineData("El servidor se cae cuando hay mucho tráfico", "es")]
    [InlineData("Can you build the app in React Native?", "en")]
    [InlineData("We use ES modules and an e-commerce plugin for the store.", "en")]
    [InlineData("How long would the migration to Postgres take?", "en")]
    public void Detects_the_customer_language(string text, string expected) =>
        Assert.Equal(expected, LanguageGuess.Detect(text));

    [Theory]
    [InlineData("Kubernetes")]
    [InlineData("GraphQL REST API")]
    public void Says_nothing_when_there_is_no_signal(string text) => Assert.Null(LanguageGuess.Detect(text));

    [Fact]
    public void The_reminder_after_the_customer_words_names_the_language()
    {
        var prompt = PromptBuilder.BuildUserPrompt(new PromptInput("Você assina contrato de confidencialidade?",
            TurnAnalyzer.Analyze("Você assina contrato de confidencialidade?", 1000, true), ResponseKind.Standard, null, null, "auto", "",
            Array.Empty<Core.Knowledge.KnowledgeHit>(), null));
        Assert.EndsWith("Reply in Portuguese as the professional, without repeating their words.", prompt);

        var english = PromptBuilder.BuildUserPrompt(new PromptInput("Can you sign an NDA?", TurnAnalyzer.Analyze("Can you sign an NDA?", 1000, true),
            ResponseKind.Standard, null, null, "auto", "", Array.Empty<Core.Knowledge.KnowledgeHit>(), null));
        Assert.EndsWith("Reply as the professional, without repeating their words.", english);
    }

    [Fact]
    public void Questions_are_told_to_answer_first_but_greetings_are_not()
    {
        static string Build(string text) => PromptBuilder.BuildUserPrompt(new PromptInput(text, TurnAnalyzer.Analyze(text, 1000, true),
            ResponseKind.Standard, null, null, "auto", "", Array.Empty<Core.Knowledge.KnowledgeHit>(), null));
        const string rule = "Answer it directly first";

        Assert.Contains(rule, Build("¿Cómo escalarías una API con mucho tráfico?"));
        Assert.DoesNotContain(rule, Build("Hi, thanks for joining the call today."));
        var off = new PromptInput("Can you sign an NDA?", TurnAnalyzer.Analyze("Can you sign an NDA?", 1000, true), ResponseKind.Standard,
            null, null, "auto", "", Array.Empty<Core.Knowledge.KnowledgeHit>(), null) { DirectAnswer = false };
        Assert.DoesNotContain(rule, PromptBuilder.BuildUserPrompt(off));
    }

    /// <summary>Answers in English first, then in Portuguese on the retry.</summary>
    private sealed class EnglishThenPortugueseProvider : IAiProvider
    {
        public int Calls;
        public string Name => "english-then-portuguese";
        public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            var first = Interlocked.Increment(ref Calls) == 1;
            var text = first
                ? "Sure, I can work within the scope of the contract, but we'll need to confirm the specifics. - Is this a standard contract? - Who would sign it?"
                : "Assino sim, sem problema nenhum, é algo bem comum nos meus projetos. - Vocês já têm um modelo de contrato? - Quem do seu time vai assinar?";
            foreach (var word in text.Split(' '))
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, word + " ");
            }
            yield return new AiStreamEvent(AiStreamEventKind.Completed);
        }
    }

    [Fact]
    public async Task An_English_answer_to_a_Portuguese_question_is_abandoned_while_streaming_and_regenerated()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var provider = new EnglishThenPortugueseProvider();
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new Core.Memory.ConversationMemory(), () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings(), new LatencyMetrics(), time, TimeSpan.Zero);

        await engine.PostAsync(Updates.Final("Você assina contrato de confidencialidade?", 0, 2));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));

        Assert.Equal(2, provider.Calls);
        Assert.StartsWith("Assino sim", buffer.Current!.Answer);
        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        Assert.DoesNotContain("contract", buffer.Revealed!.Answer);
    }

    [Theory]
    [InlineData("I can offer an hourly rate starting at $30.00.", "What is your hourly rate?", true)]
    [InlineData("Puedo ofrecer una tarifa a partir de 30 dólares por hora.", "¿Cuál es tu tarifa por hora?", true)]
    [InlineData("With a budget of $10,000 we can cover the first version.", "Our budget is about $10.000 for this.", false)]
    [InlineData("My rate is R$ 150 per hour.", "<professional_profile>Rate: R$150/hour</professional_profile> What is your rate?", false)]
    [InlineData("I'd like to confirm the rate after we scope it.", "What is your hourly rate?", false)]
    [InlineData("We could deliver it in 2 weeks with 3 screens.", "How fast can you deliver?", false)]
    public void Flags_prices_that_are_not_in_the_prompt(string answer, string prompt, bool invented) =>
        Assert.Equal(invented, EchoGuard.HasInventedAmount(answer, prompt));

    [Fact]
    public async Task An_invented_rate_is_regenerated_once()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var calls = 0;
        var provider = new MockAiProvider(_ => Interlocked.Increment(ref calls) == 1
            ? "I can offer an hourly rate starting at $30.00. - Does that work for you? - When would you like to start?"
            : "I'd like to confirm the rate once we know the scope. - What is the main feature? - When would you like to start?")
        { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new Core.Memory.ConversationMemory(), () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings(), new LatencyMetrics(), time, TimeSpan.Zero);

        await engine.PostAsync(Updates.Final("What is your hourly rate?", 0, 2));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));

        Assert.Equal(2, calls);
        Assert.DoesNotContain("$30", buffer.Current!.Answer);
    }

    [Theory]
    [InlineData("Great question! GraphQL fits when clients need flexible queries.", "GraphQL fits when clients need flexible queries.")]
    [InlineData("Gracias por la pregunta, REST es más simple de cachear.", "REST es más simple de cachear.")]
    [InlineData("Ótima pergunta. Dá pra reduzir com multi-stage build.", "Dá pra reduzir com multi-stage build.")]
    [InlineData("Great question!", "")]
    [InlineData("Sure, I can start next week.", "Sure, I can start next week.")]
    [InlineData("The great question is whether you need real time.", "The great question is whether you need real time.")]
    public void Strips_generic_openers_only(string answer, string expected) =>
        Assert.Equal(expected, EchoGuard.StripGenericIntro(answer));

    [Fact]
    public void While_streaming_only_finished_amounts_are_judged()
    {
        const string prompt = "What would a landing page cost?";
        Assert.False(EchoGuard.HasInventedAmount("I could build it for $1", prompt, streaming: true));   // may become $150
        Assert.True(EchoGuard.HasInventedAmount("I could build it for $150 and", prompt, streaming: true));
        Assert.True(EchoGuard.HasInventedAmount("I could build it for $150", prompt));                    // complete answer
    }
}
