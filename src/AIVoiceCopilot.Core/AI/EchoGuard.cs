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
        var turn = customerTurn.ToLowerInvariant();
        var example = Words().Matches(PromptBuilder.CompactExampleAnswer.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        if (a.Count(example.Contains) >= 0.7 * a.Count &&
            !(turn.Contains("host") || turn.Contains("aws") || turn.Contains("azure") || turn.Contains("servidor") || turn.Contains("hosped")))
            return true;
        var statement = Words().Matches(PromptBuilder.CompactStatementAnswer.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        return a.Count(statement.Contains) >= 0.7 * a.Count &&
               !(turn.Contains("clinic") || turn.Contains("clínic") || turn.Contains("dent") || turn.Contains("front desk"));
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

    // ------------------------------------------------------------------ speaker perspective (0.5.2)

    /// <summary>Function words of en/pt/es (4+ letters) that say nothing about who is speaking or what they do.</summary>
    private static readonly HashSet<string> FunctionWords = new(StringComparer.Ordinal)
    {
        "that", "this", "with", "from", "have", "been", "your", "about", "would", "could", "should", "what", "when",
        "where", "which", "there", "their", "they", "them", "then", "than", "into", "also", "just", "really", "very",
        "some", "most", "mostly", "much", "more", "like", "well", "basically", "actually", "right", "okay", "yeah",
        "para", "pelo", "pela", "como", "isso", "esse", "essa", "este", "esta", "mais", "muito", "muita", "também",
        "então", "quando", "onde", "porque", "nossa", "nosso", "nossos", "nossas", "minha", "meus", "minhas", "gente",
        "você", "vocês", "seus", "suas", "sobre", "pelos", "pelas", "desde", "unos", "unas", "hace", "sobre", "todo",
        "toda", "todos", "todas", "pero", "nuestro", "nuestra", "nuestros", "nuestras", "también", "entonces", "donde",
        "cuando", "usted", "ustedes", "bueno", "pues", "principalmente", "sobretudo",
    };

    private static string Stem(string w) => w.Length > 5 ? w[..5] : w;

    private static List<string> ContentStems(string text) =>
        Words().Matches(text.ToLowerInvariant()).Select(m => m.Value)
            .Where(w => w.Length >= 4 && !FunctionWords.Contains(w)).Select(Stem).ToList();

    /// <summary>First-person singular subject at the start of a clause: "I", "I'm", "I've been", "eu", "yo".</summary>
    [GeneratedRegex(@"(?:^|[,;]\s*|\b(?:and|so|but|e|y|pero|mas)\s+)(?:i|eu|yo)(?:'m|'ve|’m|’ve|\s+am|\s+have|\s+also|\s+mostly|\s+usually|\s+mainly|\s+been|\s+também|\s+también|\s+trabajo como|\s+trabalho como)*\s+(\p{L}+)", RegexOptions.IgnoreCase)]
    private static partial Regex FirstPersonVerb();

    /// <summary>Words after "I" that are the professional reacting or proposing, not describing who they are.</summary>
    private static readonly HashSet<string> NeutralAfterI = new(StringComparer.OrdinalIgnoreCase)
    {
        "d", "ll", "can", "could", "would", "will", "should", "might", "think", "understand", "see", "agree", "love",
        "like", "know", "need", "want", "hope", "guess", "mean", "feel", "hear", "get", "got", "appreciate", "recommend",
        "suggest", "imagine", "totally", "definitely", "really", "just", "also", "usually", "always", "often", "do",
        "am", "have", "was", "had", "to", "a", "the", "sure", "happy", "glad", "curious", "wonder", "help",
        "entendo", "acho", "imagino", "posso", "poderia", "sugiro", "recomendo", "concordo", "adoraria", "gostaria",
        "entiendo", "creo", "imagino", "puedo", "podría", "sugiero", "recomiendo", "estoy", "estou", "sou", "soy",
    };

    /// <summary>The verb after the customer's own "I" or "we" ("I translate", "we mostly work", "a gente vende").</summary>
    [GeneratedRegex(@"\b(?:i|we|eu|nós|a gente|yo|nosotros)(?:'m|'ve|'re|’m|’ve|’re|\s+am|\s+are|\s+have|\s+also|\s+mostly|\s+usually|\s+mainly|\s+been|\s+basically|\s+just|\s+também|\s+también)*\s+(\p{L}+)", RegexOptions.IgnoreCase)]
    private static partial Regex CustomerSelfVerbs();

    /// <summary>The customer talks about themselves or their business (first person), not only asks about the professional.</summary>
    public static bool DescribesSelf(string customerTurn) =>
        Regex.IsMatch(customerTurn, @"\b(?:i|i'm|i've|we|we're|we've|our|my|eu|a gente|nós|nosso|nossa|meu|minha|trabalho|sou|temos|yo|nosotros|nuestro|nuestra|mi|trabajo|soy|tenemos)\b", RegexOptions.IgnoreCase) ||
        Regex.IsMatch(customerTurn.TrimStart(), @"^\p{L}+(?:o|amos|emos|imos)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// True when a sentence of the answer speaks as the customer: it is in the first person and either uses the
    /// customer's own verb for what they do ("I translate videos…" after "I translate videos from Japanese…"), or
    /// most of its content words are the customer's ("Trabalho como editor de vídeo há oito anos").
    /// </summary>
    public static bool ClaimsCustomerIdentity(string sentence, string customerTurn)
    {
        var s = sentence.Trim();
        if (s.Length == 0 || s.EndsWith('?') || s.StartsWith('¿')) return false;
        var turnStems = ContentStems(customerTurn).ToHashSet();
        if (turnStems.Count == 0) return false;
        // Only what the customer said about themselves counts: "Yes, I work with React" answers "Do you work with React?".
        if (!DescribesSelf(customerTurn)) return false;
        var selfVerbs = CustomerSelfVerbs().Matches(customerTurn).Select(m => Stem(m.Groups[1].Value.ToLowerInvariant())).ToHashSet();

        var firstPerson = false;
        foreach (Match m in FirstPersonVerb().Matches(s))
        {
            firstPerson = true;
            var verb = m.Groups[1].Value.ToLowerInvariant();
            if (verb.Length >= 4 && !NeutralAfterI.Contains(verb) && selfVerbs.Contains(Stem(verb))) return true;
        }
        // Portuguese and Spanish drop the pronoun: the sentence starts with the customer's own first-person verb.
        var firstWord = Words().Match(s.ToLowerInvariant());
        if (firstWord.Success && firstWord.Value.Length >= 5 && !NeutralAfterI.Contains(firstWord.Value) && !FunctionWords.Contains(firstWord.Value) &&
            Words().Match(customerTurn.ToLowerInvariant()) is { Success: true } turnFirst && turnFirst.Value == firstWord.Value &&
            Regex.IsMatch(firstWord.Value, @"(?:o|ei)$"))
            return true;

        if (!firstPerson && !Regex.IsMatch(s, @"\b(?:my|meu|minha|mi|mis)\b", RegexOptions.IgnoreCase)) return false;
        // "Sure, I can build something working within six weeks" answers "Could we have something working by then?".
        if (AsksSomething(customerTurn)) return false;
        var stems = ContentStems(s);
        var shared = stems.Count(turnStems.Contains);
        return shared >= 3 && shared >= 0.5 * stems.Count;
    }

    private static bool AsksSomething(string customerTurn) =>
        customerTurn.Contains('?') || customerTurn.Contains('¿') ||
        Regex.IsMatch(customerTurn, @"\b(?:can|could|would|will|do|does|should|is|are) you\b|\b(?:você|vc) (?:pode|consegue|faz|trabalha)\b|\b(?:puedes|podrías|podría usted)\b", RegexOptions.IgnoreCase);

    /// <summary>A sentence of 6 or more words, 80% or more of which the customer just said: a copy, not a reply.</summary>
    public static bool IsEchoSentence(string sentence, string customerTurn)
    {
        var a = Words().Matches(sentence.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (a.Count < 6) return false;
        var c = Words().Matches(customerTurn.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        if (a.Count(c.Contains) >= 0.8 * a.Count) return true;
        // A question that reuses their terms ("How have you found working with YouTube channels versus corporate
        // clients?") is a real reply; only an exact copy of a question is an echo.
        if (sentence.TrimEnd().EndsWith('?') || sentence.TrimStart().StartsWith('¿')) return false;
        // When the customer asked something, a confirmation in their terms is an answer ("Sure, I can integrate your ERP
        // with Salesforce so orders flow automatically"): 102-inquiry benchmark, 7 such answers were flagged otherwise.
        if (AsksSomething(customerTurn)) return false;
        // A restatement in other function words ("Entendo, então, você vende móveis artesanais e os clientes chegam por
        // Instagram"): 4 or more of the customer's content words making up at least 60% of the sentence's content words.
        // A real reply adds its own content ("…cultural context is especially important for Japanese subtitles": 40%).
        var stems = ContentStems(sentence);
        var turn = ContentStems(customerTurn).ToHashSet();
        var shared = stems.Count(turn.Contains);
        return shared >= 4 && shared >= 0.6 * stems.Count;
    }

    /// <summary>The start of a sentence that may still turn into a copy or a first-person claim: shown only once it
    /// can be judged (6 words, or the end of the sentence).</summary>
    private static bool Undecided(string partial, string customerTurn)
    {
        var words = Words().Matches(partial.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (words.Count == 0) return true;
        if (words.Count >= 6) return false;
        if (FirstPersonVerb().Match(partial) is { Success: true } m && !NeutralAfterI.Contains(m.Groups[1].Value)) return true;
        if (words.Count == 1 && Regex.IsMatch(partial.TrimEnd(), @"^(?:i|eu|yo)$", RegexOptions.IgnoreCase)) return true;
        var c = Words().Matches(customerTurn.ToLowerInvariant()).Select(x => x.Value).ToHashSet();
        return words.Count(c.Contains) >= 0.8 * words.Count;
    }

    /// <summary>Result of <see cref="ValidateAnswer"/>: the text that may be shown, and whether anything was rejected.</summary>
    public readonly record struct Validation(string Visible, bool Rejected, string? Reason);

    /// <summary>
    /// Lightweight check of an answer while it streams, run before any text reaches the screen. Finished sentences
    /// that copy the customer or speak as the customer are rejected; the unfinished last sentence is held back while it
    /// could still become one (it starts with "I translate…" or uses only the customer's words), and shown as soon as it
    /// can be judged. Shared technical terms alone never reject a sentence. Cost: a few regex passes per token.
    /// </summary>
    /// <param name="final">The answer is complete: the last sentence is judged as finished.</param>
    public static Validation ValidateAnswer(string answer, string customerTurn, bool final, IReadOnlyList<string>? earlierAnswers = null)
    {
        if (answer.Length == 0 || customerTurn.Length == 0) return new(answer, false, null);
        // Split only at an end mark followed by a space: "Next.js" and "3.5" stay whole.
        var parts = Sentences(answer).Where(p => p.Trim().Length > 0).ToList();
        var sb = new System.Text.StringBuilder(answer.Length);
        var rejected = false;
        string? reason = null;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var finished = final || i < parts.Count - 1 || Regex.IsMatch(part, @"[.!?]\s*$");
            var text = part.Trim();
            // Unfinished: judged once it is long enough; until then held back only if it looks like a copy.
            var why = finished || Words().Matches(text).Count >= 6 ? Problem(text, customerTurn, earlierAnswers) : null;
            if (why is not null)
            {
                rejected = true;
                reason ??= why;
                continue;
            }
            if (!finished && Undecided(text, customerTurn)) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(text);
        }
        return new(sb.ToString(), rejected, reason);
    }

    /// <summary>Why a sentence must not be shown, or null. Checks are ordered from cheapest to most expensive.</summary>
    private static string? Problem(string sentence, string customerTurn, IReadOnlyList<string>? earlierAnswers)
    {
        if (InstructionWords().IsMatch(sentence)) return "copied the instructions";
        if (IsEchoSentence(sentence, customerTurn)) return "repeated the customer";
        if (ClaimsCustomerIdentity(sentence, customerTurn)) return "spoke as the customer";
        if (earlierAnswers is { Count: > 0 } && RepeatsEarlierAnswer(sentence, customerTurn, earlierAnswers)) return "repeated an earlier answer";
        return null;
    }

    /// <summary>Wording of the prompt's own reminders. Seen in the 0.5.2 app run: "Let's start with your own short
    /// reaction: …" on a 30-second turn.</summary>
    [GeneratedRegex(@"\b(?:your own short reaction|they did not ask anything|they told you this|as the professional|reply as the professional|follow-up questions?\b.{0,20}\b(?:first|second)|the customer just said|customer_just_said)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InstructionWords();

    /// <summary>
    /// A sentence of 6 or more words, 80% of them from one earlier suggested answer, whose new words the customer did not
    /// bring up now. Seen in the 0.5.2 app run: after a turn about subtitles, a bakery and a furniture shop both got
    /// "I'd recommend using a reliable translation software like Google Translate or DeepL…" (the conversation log
    /// shows the model its earlier suggestions).
    /// </summary>
    public static bool RepeatsEarlierAnswer(string sentence, string customerTurn, IReadOnlyList<string> earlierAnswers)
    {
        var a = Words().Matches(sentence.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (a.Count < 5) return false;
        // Word for word the same as a sentence already suggested in this call, whatever the subject. Seen in the 0.5.2 app
        // run: the 30-second turn got exactly the first turn's "When do you usually start translating?".
        var norm = string.Join(' ', a);
        if (earlierAnswers.Any(e => Sentences(e).Any(s => string.Join(' ', Words().Matches(s.ToLowerInvariant()).Select(m => m.Value)) == norm)))
            return true;
        if (a.Count < 6) return false;

        foreach (var earlier in earlierAnswers)
        {
            var e = Words().Matches(earlier.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
            if (a.Count(e.Contains) < 0.8 * a.Count) continue;
            // The customer is still on the same subject (their words are in it): continuing it is fine.
            var content = ContentStems(sentence);
            var now = ContentStems(customerTurn).ToHashSet();
            if (content.Count == 0 || content.Count(now.Contains) < 0.3 * content.Count) return true;
        }

        return false;
    }

    /// <summary>Said when the kept retry still only repeated the customer, so the follow-up questions are not shown
    /// without an answer. Neutral: it claims nothing about the professional or the customer.</summary>
    public static string NeutralAcknowledgement(string customerTurn) => LanguageGuess.Detect(customerTurn) switch
    {
        "pt" => "Entendi, obrigado por explicar.",
        "es" => "Entendido, gracias por explicarlo.",
        _ => "Got it, thanks for explaining that.",
    };

    /// <summary>Added to the prompt of the one retry after an answer repeated the customer or spoke as them.</summary>
    public const string PerspectiveRetryNote =
        "\nYou are the professional, not the customer: do not repeat what they said or your earlier answers, and do not claim their work as yours. React to what they just said with one specific point of your own.";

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
