using AIVoiceCopilot.Core.Text;

namespace AIVoiceCopilot.Core.Prediction;

public enum InquiryIntent
{
    Unknown,
    Greeting,
    Question,
    Request,
    Concern,
    Information,
    Closing,
}

public enum InquiryComplexity
{
    Simple,
    Complex,
}

/// <summary>Snapshot of what the analyzer currently believes about the customer's turn.</summary>
public sealed record TurnAnalysis(
    string Text,
    int WordCount,
    InquiryIntent Intent,
    InquiryComplexity Complexity,
    double EndOfTurnScore,
    bool LooksLikeQuestion);

/// <summary>
/// Cheap, local, deterministic analysis that runs on every transcript change (microseconds, no I/O).
/// It decides <em>when</em> speculative generation is worthwhile; the LLM decides <em>what</em> to say.
/// Heuristics cover English, Spanish and Portuguese; other languages fall back to punctuation and silence.
/// </summary>
public static class TurnAnalyzer
{
    private static readonly string[] QuestionStarters =
    {
        "what", "how", "why", "when", "where", "who", "which", "can", "could", "would", "will", "do", "does",
        "did", "is", "are", "was", "were", "should", "have", "has", "shall", "may",
        "que", "como", "cual", "cuando", "donde", "quien", "por que", "puedes", "podrias", "tienes", "hay",
        "o que", "qual", "quando", "onde", "quem", "voce pode", "pode", "tem",
    };

    private static readonly string[] QuestionPhrases =
    {
        "tell me", "explain", "walk me through", "let me know", "any idea", "what about", "how about",
        "do you think", "is it possible", "can you", "could you", "would you", "are you able",
        "me puedes", "me podrias", "explica", "voce consegue", "me explica",
    };

    private static readonly string[] RequestMarkers =
    {
        "i need", "we need", "i want", "we want", "we would like", "i would like", "please", "send me",
        "necesito", "necesitamos", "queremos", "preciso", "precisamos", "gostaria",
    };

    private static readonly string[] ConcernMarkers =
    {
        "worried", "concern", "problem", "issue", "expensive", "too much", "not sure", "risk", "doubt",
        "preocupa", "problema", "caro", "duda", "riesgo",
    };

    private static readonly string[] GreetingMarkers =
    {
        "hello", "hi", "hey", "good morning", "good afternoon", "good evening", "nice to meet",
        "hola", "buenos dias", "buenas tardes", "ola", "bom dia", "boa tarde",
    };

    private static readonly string[] ClosingMarkers =
    {
        "thank you", "thanks", "bye", "talk soon", "that's all", "that is all", "see you",
        "gracias", "adios", "hasta luego", "obrigado", "obrigada", "tchau",
    };

    // Endings that strongly suggest the speaker is mid-sentence.
    private static readonly HashSet<string> ContinuationEndings = new(StringComparer.Ordinal)
    {
        "and", "but", "or", "so", "because", "if", "the", "a", "an", "to", "of", "with", "for", "that",
        "um", "uh", "like", "which", "then", "also", "y", "pero", "porque", "que", "e", "mas", "com", "de",
    };

    private static readonly string[] TechnicalTerms =
    {
        "architecture", "api", "database", "scalab", "integration", "security", "performance", "deploy",
        "kubernetes", "docker", "microservice", "algorithm", "migration", "latency", "infrastructure",
        "authentication", "oauth", "encryption", "compliance", "gdpr", "hipaa", "pipeline", "machine learning",
        "model", "cloud", "aws", "azure", "gcp", "react", "backend", "frontend", "sql", "nosql", "cache",
        "concurrency", "throughput", "websocket", "real time", "realtime", "load", "testing", "ci cd",
        "arquitectura", "base de datos", "seguridad", "rendimiento", "integracion", "banco de dados",
    };

    /// <param name="midUtterance">
    /// True while the provider still has an open interim hypothesis (the speaker has not paused long enough for a
    /// final result). Short gaps between interim updates are not real silence, so the score is reduced.
    /// </param>
    public static TurnAnalysis Analyze(string text, double silenceMs, bool providerSpeechFinal, bool midUtterance = false)
    {
        var trimmed = text.Trim();
        var normalized = TextNormalizer.Normalize(trimmed);
        var tokens = normalized.Length == 0 ? Array.Empty<string>() : normalized.Split(' ');
        var words = tokens.Length;

        var lastSentence = LastSentence(trimmed);
        var lastNorm = TextNormalizer.Normalize(lastSentence);
        var endsWithQuestionMark = trimmed.EndsWith('?') || trimmed.EndsWith('¿');
        var startsLikeQuestion = QuestionStarters.Any(s => StartsWithWord(lastNorm, s)) ||
                                 QuestionPhrases.Any(p => ContainsPhrase(lastNorm, p));
        var looksLikeQuestion = endsWithQuestionMark || trimmed.Contains('?') || startsLikeQuestion;

        var intent = ClassifyIntent(normalized, looksLikeQuestion, words);
        var complexity = ClassifyComplexity(normalized, words, trimmed);
        var score = ScoreEndOfTurn(tokens, words, endsWithQuestionMark, startsLikeQuestion, trimmed, silenceMs, providerSpeechFinal);
        if (midUtterance && !endsWithQuestionMark && silenceMs < 1200) score = Math.Max(0, score - 0.2);
        return new TurnAnalysis(trimmed, words, intent, complexity, score, looksLikeQuestion);
    }

    private static double ScoreEndOfTurn(string[] tokens, int words, bool endsWithQ, bool startsLikeQ, string raw,
        double silenceMs, bool speechFinal)
    {
        if (words == 0) return 0;
        double score = 0.15;
        if (endsWithQ) score += 0.45;
        else if (startsLikeQ) score += 0.2;
        if (raw.EndsWith('.') || raw.EndsWith('!')) score += 0.15;
        if (speechFinal) score += 0.3;

        score += silenceMs switch
        {
            >= 1500 => 0.35,
            >= 900 => 0.25,
            >= 500 => 0.12,
            _ => 0,
        };

        if (ContinuationEndings.Contains(tokens[^1])) score -= 0.4;
        if (words < 3) score -= 0.25;
        else if (words >= 8) score += 0.05;

        return Math.Clamp(score, 0, 1);
    }

    private static InquiryIntent ClassifyIntent(string normalized, bool question, int words)
    {
        if (words == 0) return InquiryIntent.Unknown;
        if (words <= 10 && GreetingMarkers.Any(m => ContainsPhrase(normalized, m)) && !question) return InquiryIntent.Greeting;
        if (words <= 8 && ClosingMarkers.Any(m => ContainsPhrase(normalized, m)) && !question &&
            !ContainsPhrase(normalized, "for joining") && !ContainsPhrase(normalized, "for having")) return InquiryIntent.Closing;
        if (question) return InquiryIntent.Question;
        if (ConcernMarkers.Any(m => ContainsPhrase(normalized, m))) return InquiryIntent.Concern;
        if (RequestMarkers.Any(m => ContainsPhrase(normalized, m))) return InquiryIntent.Request;
        return InquiryIntent.Information;
    }

    private static InquiryComplexity ClassifyComplexity(string normalized, int words, string raw)
    {
        var techHits = 0;
        foreach (var term in TechnicalTerms)
        {
            if (normalized.Contains(term, StringComparison.Ordinal) && ++techHits >= 2) break;
        }
        var questionCount = raw.Count(c => c == '?');
        if (techHits >= 2 || words > 45 || questionCount >= 2) return InquiryComplexity.Complex;
        return InquiryComplexity.Simple;
    }

    private static string LastSentence(string text)
    {
        var trimmed = text.TrimEnd('?', '.', '!', ' ');
        var idx = trimmed.LastIndexOfAny(new[] { '.', '?', '!' });
        return idx >= 0 ? text[(idx + 1)..].Trim() : text;
    }

    private static bool StartsWithWord(string normalized, string word) =>
        normalized.StartsWith(word, StringComparison.Ordinal) &&
        (normalized.Length == word.Length || normalized[word.Length] == ' ');

    private static bool ContainsPhrase(string normalized, string phrase)
    {
        var idx = normalized.IndexOf(phrase, StringComparison.Ordinal);
        while (idx >= 0)
        {
            var startOk = idx == 0 || normalized[idx - 1] == ' ';
            var end = idx + phrase.Length;
            var endOk = end == normalized.Length || normalized[end] == ' ' || phrase.EndsWith(' ');
            if (startOk && endOk) return true;
            idx = normalized.IndexOf(phrase, idx + 1, StringComparison.Ordinal);
        }
        return false;
    }
}

/// <summary>Decides whether a newer version of the customer's turn invalidates a draft built on an older one.</summary>
public static class BasisComparer
{
    /// <param name="draftBasis">Turn text the draft was generated from.</param>
    /// <param name="currentBasis">Current turn text.</param>
    /// <param name="minNewContentTokens">Content words that must be added before the draft is considered stale.</param>
    public static bool IsMaterialChange(string draftBasis, string currentBasis, int minNewContentTokens = 2)
    {
        var a = TextNormalizer.Normalize(draftBasis);
        var b = TextNormalizer.Normalize(currentBasis);
        if (a == b) return false;
        if (a.Length == 0) return b.Length > 0;

        var added = TextNormalizer.NewContentTokens(a, b);
        if (added.Count >= minNewContentTokens) return true;

        // A question appearing where there was none changes what the customer expects.
        if (currentBasis.Contains('?') && !draftBasis.Contains('?')) return true;

        // Interim revisions that rewrite earlier words (not just append) can change meaning.
        return TextNormalizer.Similarity(a, b, contentWordsOnly: true) < 0.7;
    }
}
