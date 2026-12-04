using System.Text.RegularExpressions;

namespace AIVoiceCopilot.Core.AI;

/// <summary>
/// Detects an "answer" that only repeats the customer's own words. Small local models sometimes restate the
/// question instead of answering it (measured: 27 of 102 turns with one prompt variant). Such a response is treated
/// like a malformed one: regenerated once, never shown as a prepared answer.
/// </summary>
public static partial class EchoGuard
{
    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Words();

    /// <summary>True when at least 75% of the answer's words (4 or more words) also appear in the customer's turn.</summary>
    public static bool IsEcho(string answer, string customerTurn)
    {
        var a = Words().Matches(answer.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (a.Count < 4) return false;
        var c = Words().Matches(customerTurn.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        return a.Count(c.Contains) >= 0.75 * a.Count;
    }

    /// <summary>
    /// True when the answer is the system prompt's format example (about hosting) rather than an answer to this
    /// customer: at least 70% of its words come from the example, and the customer said nothing about hosting.
    /// Seen in the 0.5 call-mode benchmark: a draft started on "How much would a simple…" published the example.
    /// </summary>
    public static bool IsExampleCopy(string answer, string customerTurn)
    {
        // Content words only (4+ letters): short replies such as "Sure, I can hear you." share "sure", "I", "can" and "you"
        // with the example and were wrongly rejected twice, leaving a greeting with no answer (0.5 benchmark).
        var a = Words().Matches(answer.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length >= 4).ToList();
        if (a.Count < 3) return false;
        var example = Words().Matches(PromptBuilder.CompactExampleAnswer.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        if (a.Count(example.Contains) < 0.7 * a.Count) return false;
        var turn = customerTurn.ToLowerInvariant();
        return !(turn.Contains("host") || turn.Contains("aws") || turn.Contains("azure") || turn.Contains("servidor") || turn.Contains("hosped"));
    }

    [GeneratedRegex(@"(?:US\$|R\$|\$|€|£)\s?(\d[\d.,]*)|(\d[\d.,]*)\s?(?:dollars?|d[oó]lares|reais|euros?|usd|brl|eur)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MoneyAmount();

    /// <summary>
    /// True when the answer quotes a money amount (a price or rate) that appears nowhere in the prompt: not in the
    /// profile, the reference material, the conversation or the customer's words. Seen in the 0.5 quality benchmark:
    /// "tarifa por hora a partir de $30.00". Prices must come from the professional, never from the model.
    /// </summary>
    /// <param name="streaming">While the answer is still streaming, judge only amounts that already have text after
    /// them: "$1" may still become "$150".</param>
    public static bool HasInventedAmount(string answer, string prompt, bool streaming = false)
    {
        var known = Regex.Replace(prompt, @"(?<=\d)[.,](?=\d)", "");
        foreach (Match m in MoneyAmount().Matches(answer))
        {
            if (streaming && m.Index + m.Length >= answer.Length) continue;
            var number = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            number = Regex.Replace(number.TrimEnd('.', ','), @"[.,]00$", ""); // 30.00 -> 30
            number = Regex.Replace(number, @"[.,]", "");
            if (number.Length == 0) continue;
            if (!Regex.IsMatch(known, $@"(?<!\d){number}(?!\d)")) return true;
        }
        return false;
    }

    [GeneratedRegex(@"\b(?:budget|budgets|or[çc]amento|verba|presupuesto)\b|\b\d[\d.,]*\s?(?:k|mil)\b|\b(?:thousand|mil)\s+(?:dollars?|reais|d[oó]lares|euros?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BudgetWords();

    /// <summary>True when the customer talks about their budget: the word itself, or an amount of money.</summary>
    public static bool MentionsBudget(string customerTurn) =>
        BudgetWords().IsMatch(customerTurn) || MoneyAmount().IsMatch(customerTurn);

    private const string BuildVerbsEn = @"(?:build|do|deliver|make|create|cover|get|fit)";
    private const string BuildVerbsPt = @"(?:fazer|desenvolver|criar|entregar|construir|montar)";
    private const string BuildVerbsEs = @"(?:hacer|desarrollar|crear|entregar|construir|montar)";

    [GeneratedRegex(
        // English: "that's enough", "is realistic", "fits your budget", "within a budget of", "we can build it for that budget"
        @"(?:\b(?:is|are|'s|should be|will be|would be|sounds?|seems?|looks?)\s+(?:more than |definitely |certainly |probably |plenty |quite |totally |perfectly |very |absolutely )?(?:enough|sufficient|plenty|workable|realistic|doable)\b" +
        @"|\bfits?\s+(?:well\s+)?(?:within\s+|in\s+)?(?:your|the|that|this|a)\s+budget\b|\bwithin\s+(?:your|that|this|the|a)\s+budget\b" +
        @"|\b(?:is|'s|are|sounds like)\s+an?\s+(?:good|solid|reasonable|great|healthy)\s+(?:budget|estimate|starting point|range|margin)\b" +
        @"|\b(?:with|for)\s+(?:that|this|your|the|a)\s+budget\b[^.!?]*?\b(?:we|I)\s+(?:can|could|will|'ll)\s+" + BuildVerbsEn + @"\b" +
        @"|\b(?:we|I)\s+(?:can|could|will|'ll)\s+" + BuildVerbsEn + @"\b[^.!?]*?\b(?:for|with|within)\s+(?:that|this|your|the|a)\s+(?:budget|amount|price)\b" +
        // Portuguese: "é suficiente", "é realista", "dá pra fazer com", "dentro do orçamento", "com esse orçamento podemos desenvolver"
        @"|\b(?:é|são|seria|será|deve ser|parece|está|me parece)\s+(?:mais do que |totalmente |bem |perfeitamente |sim )?(?:suficiente|o bastante|viável|realista|possível)" +
        @"|\b(?:é|parece|pode ser)\s+(?:uma?\s+)?(?:boa|ótima|bom|ótimo)\s+(?:estimativa|base|margem|ponto de partida|valor)" +
        @"|\bd[áa]\s+(?:sim\s+)?(?:pra|para)\s+fazer\s+com\b|\bcabe\s+no\s+(?:seu\s+|teu\s+|nosso\s+)?or[çc]amento\b|\bdentro\s+(?:do|desse|deste)\s+(?:seu\s+|teu\s+)?or[çc]amento\b" +
        @"|\bcom\s+(?:o|esse|este|seu|um)\s+or[çc]amento\b[^.!?]*?\b(?:podemos|consigo|conseguimos|vamos|dá pra|é possível)\s+" + BuildVerbsPt + @"\b" +
        @"|\b(?:podemos|consigo|conseguimos|vamos)\s+" + BuildVerbsPt + @"\b[^.!?]*?\bcom\s+(?:o|esse|este|seu)\s+or[çc]amento\b" +
        // Spanish: "es suficiente", "es realista", "alcanza", "un buen margen", "con ese presupuesto podemos hacer"
        @"|\b(?:es|son|sería|será|debería ser|parece|está|me parece)\s+(?:más que |totalmente |perfectamente |muy )?(?:suficiente|viable|factible|realista|posible)" +
        @"|\b(?:es|son|parece|puede ser)\s+(?:una?\s+)?(?:buen[ao]?|excelente)\s+(?:estimación|margen|base|punto de partida|presupuesto)" +
        @"|\balcanza\b|\b(?:cabe|entra)\s+en\s+(?:su|tu|el|este|ese)\s+presupuesto\b|\bdentro\s+de(?:l)?\s+(?:su\s+|tu\s+|ese\s+|este\s+)?presupuesto\b|\bse\s+puede\s+hacer\s+con\s+(?:ese|este|eso)\b" +
        @"|\bcon\s+(?:el|ese|este|su|tu)\s+presupuesto\b[^.!?]*?\b(?:podemos|puedo|se puede|es posible|vamos a)\s+" + BuildVerbsEs + @"\b" +
        @"|\b(?:podemos|puedo|vamos a)\s+" + BuildVerbsEs + @"\b[^.!?]*?\bcon\s+(?:el|ese|este|su|tu)\s+presupuesto\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SufficiencyClaim();

    [GeneratedRegex(@"\b(?:depends?|depending|dependendo|depende|dependiendo|whether|if it|if that|hard to say|before saying|before I say|antes de dizer|antes de decir|não sei|no sé|se é|se for|si es)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Hedge();

    [GeneratedRegex(@",?\s+(?:but|however|although|mas|porém|embora|pero|aunque|sin embargo)\s+|;\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ClauseBreak();

    private static string[] Sentences(string text) => Regex.Split(text.Trim(), @"(?<=[.!?])\s+");

    /// <summary>A finished statement in which some clause says the budget is enough and is not itself hedged. "The cost
    /// depends on the scope, but it is realistic within your budget" is a claim: the hedge is in the other clause.</summary>
    private static bool Claims(string sentence)
    {
        var s = sentence.Trim();
        if (s.Length == 0 || s.EndsWith('?') || s.StartsWith('¿')) return false;
        foreach (var clause in ClauseBreak().Split(s))
            if (SufficiencyClaim().IsMatch(clause) && !Hedge().IsMatch(clause)) return true;
        return false;
    }

    /// <summary>
    /// True when the customer mentioned a budget and the answer states that it is enough ("O orçamento de 25.000 reais
    /// também é suficiente", 0.5 quality benchmark) before anyone knows the scope. That is a commitment the
    /// professional never made. Questions and hedged clauses ("it depends on whether…") are not claims.
    /// </summary>
    /// <param name="streaming">While streaming, ignore the last, unfinished sentence: it may still become a question or
    /// a hedge.</param>
    public static bool PromisesBudgetIsEnough(string answer, string customerTurn, bool streaming = false)
    {
        if (!MentionsBudget(customerTurn)) return false;
        var sentences = Sentences(answer);
        for (var i = 0; i < sentences.Length; i++)
        {
            if (streaming && i == sentences.Length - 1 && !Regex.IsMatch(sentences[i], @"[.!?]\s*$")) continue;
            if (Claims(sentences[i])) return true;
        }
        return false;
    }

    /// <summary>
    /// Last line of defence, for the kept retry: removes the sentences that say the budget is enough. If nothing is
    /// left, a neutral sentence in the customer's language says that it depends on the scope. Measured with the 1.5B
    /// model: even with an instruction against it, 5 of 6 budget answers still judged the budget.
    /// </summary>
    public static string RemoveBudgetPromises(string answer, string customerTurn)
    {
        if (!PromisesBudgetIsEnough(answer, customerTurn)) return answer;
        var kept = string.Join(" ", Sentences(answer).Where(s => !Claims(s))).Trim();
        if (kept.Length > 0) return kept;
        return LanguageGuess.Detect(customerTurn) switch
        {
            "pt" => "Se esse orçamento atende depende do escopo, então eu queria entender primeiro as funcionalidades essenciais.",
            "es" => "Si ese presupuesto encaja depende del alcance, así que primero me gustaría revisar las funciones imprescindibles.",
            _ => "Whether that budget works depends on the scope, so I'd like to go through the must-have features first.",
        };
    }

    /// <summary>Added to the prompt of the one retry after <see cref="PromisesBudgetIsEnough"/>.</summary>
    public const string BudgetRetryNote =
        "\nDo not say whether their budget is enough: you do not know the scope yet. Say what the cost depends on.";

    [GeneratedRegex(@"^\s*(?:(?:that'?s an? )?(?:great|good|excellent) question|thanks? (?:you )?for (?:asking|the question|your question)|(?:muchas )?gracias por (?:la|tu|su) pregunta|(?:muito )?obrigad[oa] pela pergunta|(?:excelente|buena|[óo]tima|boa) pregunta|(?:excelente|[óo]tima|boa) pergunta)\s*[!.,;:]*\s*", RegexOptions.IgnoreCase)]
    private static partial Regex GenericOpener();

    /// <summary>
    /// Removes a generic opener such as "Great question!" or "Gracias por la pregunta," from the start of an answer
    /// (seen in 1-2 of 102 answers per benchmark run). It says nothing, and costs the professional a second on the
    /// call. Cheap enough to run on every streamed update; the rest of the answer is kept as written.
    /// </summary>
    public static string StripGenericIntro(string answer)
    {
        var m = GenericOpener().Match(answer);
        if (!m.Success) return answer;
        if (m.Length == answer.Length) return string.Empty; // only the opener so far
        var rest = answer[m.Length..];
        return char.ToUpper(rest[0], System.Globalization.CultureInfo.InvariantCulture) + rest[1..];
    }
}
