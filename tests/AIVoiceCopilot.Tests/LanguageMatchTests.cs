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
    // The 0.5 benchmark answer that motivated the guard.
    [InlineData("Temos certeza que sim, podemos criar uma versão inicial do MVP com app e painel administrativo. O orçamento de 25.000 reais também é suficiente para começar.",
        "Sendo sincero, nosso orçamento é apertado, uns vinte e cinco mil reais. Dá pra fazer um MVP com app e painel administrativo?", true)]
    [InlineData("Sure, $5,000 should be plenty for a landing page like that.", "We have about $5,000 for the landing page.", true)]
    [InlineData("That fits your budget nicely, we can start next week.", "Our budget is around 8k.", true)]
    [InlineData("Con ese presupuesto alcanza para la primera versión.", "Tenemos un presupuesto de 3 mil dólares.", true)]
    [InlineData("Dá pra fazer com esse valor, sim.", "Nosso orçamento é de dez mil reais.", true)]
    // Answers Qwen2.5 1.5B gave on the VPS with the budget instruction in the prompt (0.5.1 check).
    [InlineData("Sure, I can build an MVP with a mobile app and an admin panel for you within a budget of five thousand dollars.",
        "Honestly our budget is tight, about five thousand dollars. Is an MVP with a mobile app and an admin panel realistic?", true)]
    [InlineData("Sure, I can help with that. The cost will depend on the scope, but an MVP with a mobile app and an admin panel is realistic within your budget.",
        "Honestly our budget is tight, about five thousand dollars. Is an MVP with a mobile app and an admin panel realistic?", true)]
    [InlineData("Entendido, vamos discutir um orçamento ajustado para garantir que você tenha um MVP com app e painel administrativo, dentro do orçamento de vinte e cinco mil reais.",
        "Sendo sincero, nosso orçamento é apertado, uns vinte e cinco mil reais. Dá pra fazer um MVP com app e painel administrativo?", true)]
    [InlineData("Certamente, com o orçamento de vinte e cinco mil reais, podemos desenvolver um MVP que incluirá um aplicativo e um painel administrativo.",
        "Sendo sincero, nosso orçamento é apertado, uns vinte e cinco mil reais. Dá pra fazer um MVP com app e painel administrativo?", true)]
    [InlineData("Si, es realista. Dependemos de varios factores, como la complejidad del MVP.",
        "Siendo sinceros, el presupuesto es ajustado, unos cinco mil dólares. ¿Es realista un MVP con app y panel de administración?", true)]
    [InlineData("Sí, parece realista. Los cinco mil dólares son un buen margen para empezar con una aplicación.",
        "Siendo sinceros, el presupuesto es ajustado, unos cinco mil dólares. ¿Es realista un MVP con app y panel de administración?", true)]
    // Not claims: hedged, a question, or no budget mentioned by the customer.
    [InlineData("With your budget in mind, the first step is to list the must-have screens.", "Our budget is about $5,000.", false)]
    [InlineData("Whether that is enough depends on how many screens you need.", "Our budget is about $5,000.", false)]
    [InlineData("O custo depende do número de telas e das integrações.", "Nosso orçamento é de dez mil reais.", false)]
    [InlineData("Would that budget be enough for a second phase too?", "Our budget is about $5,000.", false)]
    [InlineData("One server is enough for that traffic.", "Will one server handle a thousand users?", false)]
    [InlineData("I'd want to understand the scope before saying it's enough.", "We have 20k for this.", false)]
    public void Flags_answers_that_promise_the_budget_is_enough(string answer, string customer, bool promise) =>
        Assert.Equal(promise, EchoGuard.PromisesBudgetIsEnough(answer, customer));

    [Theory]
    [InlineData("Si, es realista. Dependemos de varios factores, como la complejidad del MVP.",
        "El presupuesto es de unos cinco mil dólares, ¿es realista?", "Dependemos de varios factores, como la complejidad del MVP.")]
    [InlineData("O orçamento de 25.000 reais é suficiente.", "Nosso orçamento é de vinte e cinco mil reais.",
        "Se esse orçamento atende depende do escopo, então eu queria entender primeiro as funcionalidades essenciais.")]
    [InlineData("That should be plenty.", "We have about $5,000.",
        "Whether that budget works depends on the scope, so I'd like to go through the must-have features first.")]
    [InlineData("The cost depends on the number of screens.", "We have about $5,000.", "The cost depends on the number of screens.")]
    public void The_kept_retry_loses_only_the_sentences_that_judge_the_budget(string answer, string customer, string expected) =>
        Assert.Equal(expected, EchoGuard.RemoveBudgetPromises(answer, customer));

    [Fact]
    public void While_streaming_the_unfinished_sentence_is_not_judged() =>
        Assert.False(EchoGuard.PromisesBudgetIsEnough("Sure. That should be enough", "Our budget is 5k.", streaming: true));

    [Fact]
    public void A_budget_turn_tells_the_model_not_to_judge_the_budget()
    {
        static string Build(string text) => PromptBuilder.BuildUserPrompt(new PromptInput(text, TurnAnalyzer.Analyze(text, 1000, true),
            ResponseKind.Standard, null, null, "auto", "", Array.Empty<Core.Knowledge.KnowledgeHit>(), null));
        Assert.Contains("do not say whether it is enough", Build("Nosso orçamento é de dez mil reais, dá pra fazer um app?"));
        Assert.DoesNotContain("do not say whether it is enough", Build("How would you scale the API?"));
    }

    [Fact]
    public async Task A_promise_that_the_budget_is_enough_is_regenerated_with_a_note()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var prompts = new List<string>();
        var provider = new MockAiProvider(r =>
        {
            lock (prompts) prompts.Add(r.UserPrompt);
            return prompts.Count == 1
                ? "Sim, dá pra fazer um MVP. O orçamento de 25.000 reais é suficiente para começar. - Quais telas são essenciais? - Vocês já têm o design?"
                : "Dá pra começar por um MVP enxuto, e o custo depende das telas e integrações. - Quais telas são essenciais? - Vocês já têm o design?";
        })
        { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new Core.Memory.ConversationMemory(), () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings(), new LatencyMetrics(), time, TimeSpan.Zero);

        await engine.PostAsync(Updates.Final("Nosso orçamento é apertado, uns vinte e cinco mil reais. Dá pra fazer um MVP com app?", 0, 2));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));

        Assert.Equal(2, prompts.Count);
        Assert.EndsWith(EchoGuard.BudgetRetryNote, prompts[1]);
        Assert.DoesNotContain("suficiente", buffer.Current!.Answer);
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
