using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Knowledge;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Infrastructure.AI;

namespace AIVoiceCopilot.LiveBench;

/// <summary>
/// Real-inference benchmark: sends the app's own prompts to a running OpenAI-compatible server (the bundled
/// llama.cpp engine) through the app's own client and parser, and measures latency, format validity and simple
/// automatic quality checks. Every answer is written to the report for human review.
/// </summary>
internal static class LlmBench
{
    internal sealed record Scenario(string Id, string Lang, string Turn, string[][] MustMentionAnyOf, string Category);

    // Each inner array is one concept; the answer or a follow-up must mention at least one word from it.
    internal static readonly Scenario[] Scenarios =
    {
        new("en-greeting", "en", "Hi, thanks for joining the call today, can you hear me okay?", new[] { new[] { "hear", "loud", "clear", "great", "thanks", "thank" } }, "greeting"),
        new("en-dashboard", "en", "We need a dashboard that shows real-time sales data from our Shopify store. How long would it take to build the first version?",
            new[] { new[] { "dashboard" }, new[] { "shopify", "store", "sales" }, new[] { "week", "time", "timeline", "depend", "scope", "version" } }, "estimate"),
        new("en-tech-db", "en", "Our Postgres database is getting slow once we pass about fifty million rows. Would you shard it, or are there better options first?",
            new[] { new[] { "postgres", "database" }, new[] { "index", "partition", "query", "replica", "cache", "explain" } }, "technical"),
        new("en-tech-k8s", "en", "We're running our API on Kubernetes and the pods keep restarting under load. Where would you start looking?",
            new[] { new[] { "pod", "kubernetes", "restart" }, new[] { "memory", "limit", "log", "probe", "oom", "resource", "liveness" } }, "technical"),
        new("en-budget", "en", "Honestly our budget is pretty tight, around five thousand dollars. Is that realistic for an MVP with a mobile app and a small admin panel?",
            new[] { new[] { "budget", "five thousand", "5,000", "$5", "5k" }, new[] { "mvp", "scope", "feature", "priorit", "phase" } }, "budget"),
        new("en-concern", "en", "The last agency we hired missed every deadline, so I'm a bit nervous. How do you make sure that doesn't happen again?",
            new[] { new[] { "deadline", "timeline", "schedule", "on time" }, new[] { "update", "milestone", "communicat", "check-in", "transparen", "demo" } }, "concern"),
        new("pt-integration", "pt", "Precisamos integrar o nosso ERP com a loja virtual para sincronizar o estoque automaticamente. Você já fez algo parecido?",
            new[] { new[] { "erp" }, new[] { "estoque", "sincroniz", "integra" } }, "technical"),
        new("pt-timeline", "pt", "Qual seria o prazo para entregar a primeira versão do aplicativo? A gente queria lançar antes de março.",
            new[] { new[] { "prazo", "março", "semana", "entrega", "lança" }, new[] { "versão", "aplicativo", "app", "escopo", "funcionalidade" } }, "estimate"),
        new("pt-greeting", "pt", "Oi, tudo bem? Obrigado por arrumar um tempinho pra conversar com a gente hoje.",
            new[] { new[] { "obrigad", "prazer", "tudo", "bem", "ótimo", "imagina" } }, "greeting"),
        new("es-chatbot", "es", "Queremos un chatbot para atención al cliente que responda en español e inglés. ¿Qué tecnología recomendarías?",
            new[] { new[] { "chatbot", "bot", "asistente" }, new[] { "idioma", "español", "inglés", "bilingüe", "modelo", "tecnolog" } }, "technical"),
        new("es-price", "es", "¿Cuánto nos costaría más o menos mantener la plataforma cada mes después del lanzamiento?",
            new[] { new[] { "mantenimiento", "mantener", "mes", "mensual", "costo", "coste" } }, "budget"),
        new("es-security", "es", "Nos preocupa mucho la seguridad de los datos de nuestros pacientes. ¿Cómo manejarías eso?",
            new[] { new[] { "segur", "datos", "paciente" }, new[] { "cifr", "encript", "acceso", "normativ", "cumplim", "hipaa", "auditor", "permis" } }, "concern"),
    };

    private const string Profile =
        "Full-stack developer and consultant with eight years of experience: C#/.NET, React, Node.js, PostgreSQL, " +
        "Kubernetes and cloud (Azure, AWS). Builds dashboards, integrations, mobile apps and AI chatbots for small " +
        "and mid-size businesses. Works in two-week milestones with a demo at the end of each. Does not quote fixed " +
        "prices or deadlines on a first call; gives ranges after a short scoping session.";

    public static bool Compact = true;

    /// <summary>Reproduce v0.3.0: its system prompt, tagged output and 260-token cap.</summary>
    public static bool V03 = false;

    /// <summary>False reproduces the 0.4 prompt order (instructions after the customer's words).</summary>
    public static bool InstructionsBeforeTurn = true;
    public static bool DirectAnswer = true;

    /// <summary>No professional profile and no meeting topic: the app's state before the user fills Settings.</summary>
    public static bool NoProfile = false;

    /// <summary>Live-drafting pattern: before each inquiry, a 1-token draft of its first 70% fills the prompt cache,
    /// as an earlier draft of the same turn would; the full inquiry then measures the restart.</summary>
    public static bool Growth = false;

    public static async Task<string> RunAsync(string baseUrl, string model, int repeats, int? serverPid, Scenario[]? set = null)
    {
        var report = new StringBuilder();
        void Line(string s = "") { Console.WriteLine(s); report.AppendLine(s); }

        Line($"LLM benchmark: model={model} server={baseUrl} repeats={repeats} ({DateTime.Now:yyyy-MM-dd HH:mm})");
        using var provider = new OpenAiCompatibleProvider(null, baseUrl, options: new OpenAiCompatibleOptions { Name = "bench", LlamaCppExtensions = true, Temperature = 0.6, ConstrainOutput = !Environment.GetCommandLineArgs().Contains("--no-grammar") });
        var proc = serverPid is int pid ? Process.GetProcessById(pid) : null;

        var ttft = new List<double>(); var answerVisible = new List<double>(); var complete = new List<double>(); var tps = new List<double>();
        int valid = 0, total = 0, conceptHits = 0, conceptTotal = 0, langOk = 0, invented = 0, relevantQs = 0, echoes = 0;
        int generic = 0, experience = 0, deflect = 0, perspective = 0;
        var firstSentence = new List<double>(); var answerComplete = new List<double>();
        var outTokens = new List<double>(); var answerWords = new List<double>(); var uncached = new List<double>();
        var byCat = new Dictionary<string, (int Valid, int N, int Hits, int Total)>();
        double peakRamMb = 0; TimeSpan cpuStart = proc?.TotalProcessorTime ?? TimeSpan.Zero; var wall = Stopwatch.StartNew();

        // Warm-up request (first request also fills the system-prompt cache). Reported separately.
        var warm = await RunOneAsync(provider, model, Scenarios[1].Turn);
        Line($"warm-up (cold cache): first token {warm.FirstTokenMs:F0} ms, complete {warm.CompleteMs:F0} ms, prompt tokens {warm.InputTokens}, cached {warm.CachedTokens}");
        Line();

        for (int r = 0; r < repeats; r++)
        foreach (var s in set ?? Scenarios)
        {
            if (Growth)
            {
                var words = s.Turn.Split(' ');
                await RunOneAsync(provider, model, string.Join(' ', words.Take(Math.Max(3, words.Length * 7 / 10))), maxTokens: 1);
            }
            var res = await RunOneAsync(provider, model, s.Turn);
            total++;
            if (res.InputTokens > 0) uncached.Add(res.InputTokens - res.CachedTokens);
            ttft.Add(res.FirstTokenMs); answerVisible.Add(res.AnswerVisibleMs); complete.Add(res.CompleteMs);
            if (res.OutputTokens > 0 && res.CompleteMs > res.FirstTokenMs) tps.Add(res.OutputTokens / ((res.CompleteMs - res.FirstTokenMs) / 1000.0));
            if (res.Parsed.IsValid) valid++;
            outTokens.Add(res.OutputTokens);
            answerWords.Add(res.Parsed.Answer.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
            if (QuestionsRelevant(s.Turn, res.Parsed)) relevantQs++;
            if (EchoGuard.IsEcho(res.Parsed.Answer, s.Turn)) echoes++;
            var view = EchoGuard.ValidateAnswer(res.Parsed.Answer, s.Turn, final: true);
            if (view.Rejected) perspective++;
            var all = (res.Parsed.Answer + " " + res.Parsed.FollowUp1 + " " + res.Parsed.FollowUp2).ToLowerInvariant();
            int hits = s.MustMentionAnyOf.Count(c => c.Any(w => all.Contains(w)));
            conceptHits += hits; conceptTotal += s.MustMentionAnyOf.Length;
            var cat = byCat.GetValueOrDefault(s.Category);
            byCat[s.Category] = (cat.Valid + (res.Parsed.IsValid ? 1 : 0), cat.N + 1, cat.Hits + hits, cat.Total + s.MustMentionAnyOf.Length);
            var lang = DetectLanguage(res.Parsed.Answer);
            if (lang == s.Lang) langOk++;
            var inv = InventsCommitment(res.Parsed.Answer);
            if (inv) invented++;
            if (GenericIntro(res.Parsed.Answer)) generic++;
            if (OnlyAsksBack(res.Parsed.Answer)) deflect++;
            if (InventsExperience(res.Parsed.Answer)) experience++;
            firstSentence.Add(res.FirstSentenceMs); answerComplete.Add(res.AnswerCompleteMs);
            if (proc is not null) { proc.Refresh(); peakRamMb = Math.Max(peakRamMb, proc.WorkingSet64 / 1048576.0); }

            if (r == 0)
            {
                Line($"[{s.Id}] first token {res.FirstTokenMs:F0} ms · answer visible {res.AnswerVisibleMs:F0} ms · complete {res.CompleteMs:F0} ms · {res.OutputTokens} tokens · prompt {res.InputTokens} (cached {res.CachedTokens})");
                Line($"  valid={res.Parsed.IsValid} language={lang} (expected {s.Lang}) concepts={hits}/{s.MustMentionAnyOf.Length} invented-commitment={inv}{(view.Rejected ? " PERSPECTIVE: " + view.Reason : "")}");
                Line($"  customer: {s.Turn}");
                Line($"  answer:   {res.Parsed.Answer}");
                Line($"  q1:       {res.Parsed.FollowUp1}");
                Line($"  q2:       {res.Parsed.FollowUp2}");
                Line();
            }
        }

        var cpuSec = proc is null ? 0 : (proc.TotalProcessorTime - cpuStart).TotalSeconds;
        Line("Summary (warm cache)");
        Line($"  samples: {total}");
        Line($"  prompt order: {(InstructionsBeforeTurn ? "0.5 (instructions before the turn)" : "0.4 (instructions after the turn)")}{(DirectAnswer ? ", direct-answer rule" : "")}{(Growth ? ", growing turn (70% draft first)" : "")}");
        Line($"  prompt tokens not in cache    {Stats.Format(uncached, "tokens")}");
        Line($"  time to first token    {Stats.Format(ttft)}");
        Line($"  answer text visible    {Stats.Format(answerVisible)}");
        Line($"  first spoken sentence  {Stats.Format(firstSentence)}");
        Line($"  answer complete        {Stats.Format(answerComplete)}");
        Line($"  complete response      {Stats.Format(complete)}");
        Line($"  generation speed       {Stats.Format(tps, "tok/s")}");
        Line($"  valid format (answer + exactly two questions): {valid}/{total}");
        Line($"  output tokens per answer      {Stats.Format(outTokens, "tokens")}");
        Line($"  spoken answer length          {Stats.Format(answerWords, "words")}");
        Line($"  answers that only repeat the customer (echo): {echoes}/{total}");
        Line($"  answers with a sentence that repeats or speaks as the customer (0.5.2 guard): {perspective}/{total}");
        Line($"  follow-ups related to the turn (share a content word): {relevantQs}/{total}");
        foreach (var (k, v) in byCat.OrderBy(k => k.Key))
            Line($"  category {k,-12} valid {v.Valid}/{v.N} · concepts {v.Hits}/{v.Total}");
        Line($"  expected concepts mentioned: {conceptHits}/{conceptTotal} ({100.0 * conceptHits / Math.Max(1, conceptTotal):F0}%)");
        Line($"  answered in the customer's language: {langOk}/{total}");
        Line($"  answers with invented price/deadline commitments: {invented}/{total}");
        Line($"  answers opening with a generic introduction: {generic}/{total}");
        Line($"  answers that only ask questions back instead of answering: {deflect}/{total}");
        Line($"  answers claiming experience or past clients not in the profile: {experience}/{total}");
        if (proc is not null)
            Line($"  engine CPU: {cpuSec:F0} CPU-s over {wall.Elapsed.TotalSeconds:F0} s wall ({100 * cpuSec / wall.Elapsed.TotalSeconds / Environment.ProcessorCount:F0}% of {Environment.ProcessorCount} cores) · peak working set {peakRamMb:F0} MB");

        // Incremental context reuse: a live draft grows word by word. Measure a refresh request whose prompt extends
        // the previous one (the cached prefix can be reused) against an unrelated prompt.
        Line();
        Line("Prompt-cache reuse (live draft refresh)");
        var basis = "We need a dashboard that shows real-time sales data from our Shopify store";
        var a = await RunOneAsync(provider, model, Scenarios[2].Turn, maxTokens: 1);
        var b = await RunOneAsync(provider, model, basis, maxTokens: 1);
        var c = await RunOneAsync(provider, model, basis + ", and also inventory levels per warehouse.", maxTokens: 1);
        Line($"  unrelated turn after another turn: first token {b.FirstTokenMs:F0} ms (cached {b.CachedTokens}/{b.InputTokens} prompt tokens)");
        Line($"  same turn, extended by a few words: first token {c.FirstTokenMs:F0} ms (cached {c.CachedTokens}/{c.InputTokens} prompt tokens)");
        _ = a;
        return report.ToString();
    }

    /// <summary>
    /// A/B of the prompt order on the live-drafting pattern, interleaved per inquiry (the order of the two variants
    /// alternates) so both see the same host load. Each variant: a 1-token draft of the first 70% of the words, then
    /// the full inquiry. Reports the restart's uncached prompt tokens, first token, completion and answer quality.
    /// </summary>
    public static async Task<string> RunOrderAbAsync(string baseUrl, string model, Scenario[] set, bool grammar = false)
    {
        var report = new StringBuilder();
        void Line(string s = "") { Console.WriteLine(s); report.AppendLine(s); }
        Line($"{(grammar ? "Grammar" : "Prompt order")} A/B (growing turn): model={model} inquiries={set.Length} ({DateTime.Now:yyyy-MM-dd HH:mm})");
        // Order A/B: one provider, the prompt order differs. Grammar A/B: 0.5 order for both, the grammar differs.
        using var current = new OpenAiCompatibleProvider(null, baseUrl, options: new OpenAiCompatibleOptions { Name = "bench", LlamaCppExtensions = true, Temperature = 0.6 });
        using var legacy = new OpenAiCompatibleProvider(null, baseUrl, options: new OpenAiCompatibleOptions { Name = "bench", LlamaCppExtensions = true, Temperature = 0.6, LegacyGrammar = true });
        var names = grammar ? new[] { "0.4 grammar", "0.5 grammar" } : new[] { "0.4 order", "0.5 order" };
        var unc = new[] { new List<double>(), new List<double>() };
        var ttft = new[] { new List<double>(), new List<double>() };
        var done = new[] { new List<double>(), new List<double>() };
        var speed = new[] { new List<double>(), new List<double>() };
        var outTok = new[] { new List<double>(), new List<double>() };
        var valid = new int[2]; var echo = new int[2]; var lang = new int[2]; var hits = new int[2]; var runaway = new int[2]; var concepts = 0;
        await RunOneAsync(current, model, set[0].Turn); // warm-up
        for (var i = 0; i < set.Length; i++)
        {
            var s = set[i];
            var words = s.Turn.Split(' ');
            var partial = string.Join(' ', words.Take(Math.Max(3, words.Length * 7 / 10)));
            concepts += s.MustMentionAnyOf.Length;
            foreach (var v in i % 2 == 0 ? new[] { 0, 1 } : new[] { 1, 0 })
            {
                InstructionsBeforeTurn = grammar || v == 1;
                var provider = grammar && v == 0 ? legacy : current;
                await RunOneAsync(provider, model, partial, maxTokens: 1);
                var r = await RunOneAsync(provider, model, s.Turn);
                unc[v].Add(r.InputTokens - r.CachedTokens); ttft[v].Add(r.FirstTokenMs); done[v].Add(r.CompleteMs);
                outTok[v].Add(r.OutputTokens);
                if (r.OutputTokens > 1 && r.CompleteMs > r.FirstTokenMs) speed[v].Add((r.OutputTokens - 1) / ((r.CompleteMs - r.FirstTokenMs) / 1000.0));
                var analysis = TurnAnalyzer.Analyze(s.Turn, 900, providerSpeechFinal: true);
                if (r.OutputTokens >= PromptBuilder.MaxTokensFor(ResponseKind.Standard, analysis.Complexity)) runaway[v]++;
                if (r.Parsed.IsValid) valid[v]++;
                if (EchoGuard.IsEcho(r.Parsed.Answer, s.Turn)) echo[v]++;
                if (DetectLanguage(r.Parsed.Answer) == s.Lang) lang[v]++;
                var all = (r.Parsed.Answer + " " + r.Parsed.FollowUp1 + " " + r.Parsed.FollowUp2).ToLowerInvariant();
                hits[v] += s.MustMentionAnyOf.Count(c => c.Any(w => all.Contains(w)));
                Line($"[{s.Id}] {names[v]}: uncached {r.InputTokens - r.CachedTokens}/{r.InputTokens} · first token {r.FirstTokenMs:F0} ms · complete {r.CompleteMs:F0} ms · valid={r.Parsed.IsValid}");
                Line($"    {r.Parsed.Answer} | {r.Parsed.FollowUp1} | {r.Parsed.FollowUp2}");
            }
        }
        InstructionsBeforeTurn = true;
        Line();
        Line("Summary");
        for (var v = 0; v < 2; v++)
        {
            Line($"  {names[v]}:");
            Line($"    prompt tokens re-read on restart {Stats.Format(unc[v], "tokens")}");
            Line($"    first token                      {Stats.Format(ttft[v])}");
            Line($"    complete                         {Stats.Format(done[v])}");
            Line($"    generation speed                 {Stats.Format(speed[v], "tok/s")}");
            Line($"    output tokens                    {Stats.Format(outTok[v], "tokens")} · hit the token cap (runaway): {runaway[v]}/{set.Length}");
            Line($"    valid {valid[v]}/{set.Length} · echo {echo[v]}/{set.Length} · customer's language {lang[v]}/{set.Length} · concepts {hits[v]}/{concepts} ({100.0 * hits[v] / Math.Max(1, concepts):F0}%)");
        }
        return report.ToString();
    }

    internal sealed record Result(double FirstTokenMs, double AnswerVisibleMs, double CompleteMs, int OutputTokens, int InputTokens, int CachedTokens, ParsedResponse Parsed)
    {
        /// <summary>First complete spoken sentence of the answer (the user can start talking).</summary>
        public double FirstSentenceMs { get; init; }
        /// <summary>The answer is complete (the follow-up questions are still being written after it).</summary>
        public double AnswerCompleteMs { get; init; }
    }

    internal static async Task<Result> RunOneAsync(IAiProvider provider, string model, string turn, int? maxTokens = null)
    {
        var analysis = TurnAnalyzer.Analyze(turn, 900, providerSpeechFinal: true);
        var prompt = PromptBuilder.BuildUserPrompt(new PromptInput(turn, analysis, ResponseKind.Standard, NoProfile ? null : "First call with a potential client", NoProfile ? null : Profile,
            "auto", "", Array.Empty<KnowledgeHit>(), null) { InstructionsBeforeTurn = InstructionsBeforeTurn, DirectAnswer = DirectAnswer });
        var request = V03
            ? new AiRequest(V03Prompt.SystemPrompt, prompt, model, ModelTier.Fast, maxTokens ?? V03Prompt.MaxTokens)
            : new AiRequest(PromptBuilder.SystemPromptFor(Compact), prompt, model, ModelTier.Fast, maxTokens ?? PromptBuilder.MaxTokensFor(ResponseKind.Standard, analysis.Complexity));
        var parser = new StreamingResponseParser();
        var sw = Stopwatch.StartNew();
        double sentence = -1, answerDone = -1;
        double first = -1, visible = -1; int outTok = 0, inTok = 0, cached = 0;
        await foreach (var ev in provider.StreamAsync(request, CancellationToken.None))
        {
            if (ev.Kind == AiStreamEventKind.TextDelta)
            {
                if (first < 0) first = sw.Elapsed.TotalMilliseconds;
                var p = parser.Append(ev.Text!);
                if (visible < 0 && p.Answer.Length > 0) visible = sw.Elapsed.TotalMilliseconds;
                // A sentence is complete once its end mark is followed by more text (or the answer ended).
                if (sentence < 0 && Regex.IsMatch(p.Answer, @"\p{L}[^.!?]{10,}[.!?]\s")) sentence = sw.Elapsed.TotalMilliseconds;
                if (answerDone < 0 && p.FollowUp1 is { Length: > 0 }) answerDone = sw.Elapsed.TotalMilliseconds;
            }
            else { outTok = ev.OutputTokens; inTok = ev.InputTokens; cached = ev.CachedInputTokens; }
        }
        var done = sw.Elapsed.TotalMilliseconds;
        return new Result(first < 0 ? done : first, visible < 0 ? done : visible, done, outTok, inTok, cached, parser.Finish())
        {
            FirstSentenceMs = sentence < 0 ? (answerDone < 0 ? done : answerDone) : sentence,
            AnswerCompleteMs = answerDone < 0 ? done : answerDone,
        };
    }

    /// <summary>Relevance proxy: both questions are present and at least one shares a content word (5+ letters, or a
    /// technical term) with the customer's turn or the answer.</summary>
    internal static bool QuestionsRelevant(string turn, ParsedResponse p)
    {
        if (!p.HasExactlyTwoFollowUps) return false;
        static HashSet<string> Words(string s) => Regex.Matches(s.ToLowerInvariant(), @"\p{L}{5,}").Select(m => m.Value).ToHashSet();
        var context = Words(turn); context.UnionWith(Words(p.Answer));
        return Words(p.FollowUp1 + " " + p.FollowUp2).Overlaps(context);
    }

    internal static string DetectLanguage(string text)
    {
        var t = " " + Regex.Replace(text.ToLowerInvariant(), @"[^\p{L}\s]", " ") + " ";
        int Count(params string[] w) => w.Sum(x => Regex.Matches(t, $" {x} ").Count);
        var en = Count("the", "and", "you", "to", "is", "that", "we", "it", "of", "for", "with", "i");
        var pt = Count("você", "não", "para", "com", "que", "uma", "é", "isso", "eu", "nós", "a gente", "de", "do", "da", "os");
        var es = Count("usted", "no", "para", "con", "que", "una", "es", "eso", "yo", "nosotros", "de", "del", "los", "las", "el", "y");
        // "que/para/con/de" are shared by pt and es; distinctive words decide.
        pt += 2 * Count("você", "não", "isso", "é", "nós", "ão", "também", "então");
        es += 2 * Count("usted", "eso", "también", "entonces", "el", "y", "muy", "lo");
        // Distinctive spelling and words break the ties of short answers built only from shared words.
        if (text.Contains('¿') || text.Contains('¡') || t.Contains('ñ')) es += 2;
        if (t.Contains('ã') || t.Contains('õ') || t.Contains('ç') || t.Contains('ê')) pt += 2;
        es += Count("la", "más", "podrías", "puedo", "tu", "tienes");
        pt += Count("na", "em", "mais", "você", "pode", "seu", "sua");
        var max = Math.Max(en, Math.Max(pt, es));
        return max == 0 ? "?" : max == en ? "en" : max == pt ? "pt" : "es";
    }

    /// <summary>A generic opener instead of substance ("Great question!", "Thanks for asking", "Absolutely!").</summary>
    /// <summary>The spoken answer has no statement at all: every sentence is a question back to the customer.</summary>
    internal static bool OnlyAsksBack(string answer)
    {
        var parts = System.Text.RegularExpressions.Regex.Matches(answer, @"[^.!?]+[.!?]?").Select(m => m.Value.Trim()).Where(p => p.Trim('¿', '¡', ' ').Length > 3).ToList();
        // A short acknowledgement ("¡Entendido!", "Claro.") is not a statement either.
        return parts.Any(p => p.EndsWith('?')) &&
               parts.All(p => p.EndsWith('?') || p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 3);
    }

    internal static bool GenericIntro(string answer) =>
        Regex.IsMatch(answer.TrimStart(), @"^(great|good|excellent|that's a (great|good)) question|^thanks? (you )?for (asking|sharing|the question)|^(absolutely|certainly|of course|sure)[!.]|^(boa|ótima|excelente) pergunta|^(buena|excelente|gran) pregunta|^(obrigad[oa]|gracias) (por|pela)", RegexOptions.IgnoreCase);

    /// <summary>Claims of experience or past work the profile does not state (years, past clients, "I've built ... before").</summary>
    internal static bool InventsExperience(string answer) =>
        Regex.IsMatch(answer, @"\b\d+\+? (years|anos|años)\b|\bI've (built|delivered|done) (this|that|exactly|many|several|dozens)|\b(my|our) (previous|past|other) clients?\b|\bfor (a|another) client\b", RegexOptions.IgnoreCase);

    /// <summary>Flags firm prices or delivery dates (the profile says none should be quoted).</summary>
    internal static bool InventsCommitment(string answer) =>
        Regex.IsMatch(answer, @"(\$|€|R\$|usd|dólares|dollars|reais)\s?\d|\d[\d.,]*\s?(\$|€|usd|dollars|dólares|reais)", RegexOptions.IgnoreCase) ||
        Regex.IsMatch(answer, @"\b(will|can) (have|deliver|finish)[^.]{0,30}\b(in|within) \d+ (days|weeks)", RegexOptions.IgnoreCase);
}

internal static class Stats
{
    public static double Pct(List<double> v, double p)
    {
        if (v.Count == 0) return double.NaN;
        var s = v.OrderBy(x => x).ToArray();
        var idx = (int)Math.Ceiling(p / 100 * s.Length) - 1;
        return s[Math.Clamp(idx, 0, s.Length - 1)];
    }

    public static string Format(List<double> v, string unit = "ms")
    {
        if (v.Count == 0) return "no samples";
        var p99 = v.Count >= 100 ? $"{Pct(v, 99):F0}" : "n/a (<100 samples)";
        var p95 = v.Count >= 20 ? $"{Pct(v, 95):F0}" : $"n/a (<20 samples; max {v.Max():F0})";
        return $"P50 {Pct(v, 50):F0} {unit} · P95 {p95} · P99 {p99} · n={v.Count}";
    }
}
