using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Text;

namespace AIVoiceCopilot.Core.Prediction;

/// <summary>
/// A compact, human-readable picture of what the customer is saying right now, rebuilt on every transcript
/// change (microseconds, local, no model call). It lets the interface show that the assistant is following along:
/// what kind of turn this is, the topics mentioned, and signals such as budget or timeline.
/// </summary>
public sealed record LiveUnderstanding(string Headline, string Focus, IReadOnlyList<string> Signals, IReadOnlyList<string> KeyTerms, double EndOfTurn)
{
    public static LiveUnderstanding Empty { get; } = new("Listening", string.Empty, Array.Empty<string>(), Array.Empty<string>(), 0);

    private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
    {
        "about", "above", "after", "again", "also", "always", "another", "anything", "around", "because", "been", "before",
        "being", "both", "could", "doing", "does", "done", "each", "even", "every", "from", "going", "gonna", "good",
        "great", "have", "having", "here", "into", "kind", "know", "like", "little", "look", "looking", "lot", "make",
        "many", "maybe", "more", "most", "much", "need", "needs", "never", "only", "other", "over", "pretty", "really",
        "right", "said", "same", "some", "something", "sort", "still", "such", "sure", "take", "than", "thank",
        "thanks", "that", "their", "them", "then", "there", "these", "they", "thing", "things", "think", "this",
        "those", "through", "today", "very", "want", "wanted", "well", "were", "what", "when", "where", "which",
        "while", "will", "with", "within", "would", "yeah", "your", "yours", "just", "okay", "call", "joining",
        "able", "currently", "actually", "basically", "should", "might", "must", "around", "whole", "people",
        "para", "como", "esto", "esta", "pero", "porque", "tenemos", "queremos", "necesitamos", "estamos",
    };

    public static LiveUnderstanding Build(TurnAnalysis? analysis)
    {
        if (analysis is null || string.IsNullOrWhiteSpace(analysis.Text)) return Empty;
        var text = analysis.Text.Trim();

        var headline = analysis.Intent switch
        {
            InquiryIntent.Greeting => "Greeting you",
            InquiryIntent.Question => analysis.Complexity == InquiryComplexity.Complex ? "Asking a detailed question" : "Asking a question",
            InquiryIntent.Request => "Describing what they need",
            InquiryIntent.Concern => "Raising a concern",
            InquiryIntent.Closing => "Wrapping up",
            InquiryIntent.Information => "Sharing context",
            _ => "Listening",
        };

        var signals = new List<string>();
        foreach (var fact in ConversationMemory.ExtractFacts(text, DateTimeOffset.UtcNow))
        {
            var label = fact.Category switch
            {
                FactCategory.Budget => "Budget",
                FactCategory.Timeline => "Timeline",
                FactCategory.Requirement => "Requirement",
                FactCategory.Technology => "Technology",
                FactCategory.Decision => "Decision",
                _ => null,
            };
            if (label is not null && !signals.Contains(label)) signals.Add(label);
        }
        if (analysis.LooksLikeQuestion && !signals.Contains("Question")) signals.Insert(0, "Question");

        return new LiveUnderstanding(headline, FocusSentence(text), signals, ExtractKeyTerms(text), analysis.EndOfTurnScore);
    }

    /// <summary>The sentence that matters most right now: the latest question if there is one, else the latest sentence.</summary>
    private static string FocusSentence(string text)
    {
        var sentences = System.Text.RegularExpressions.Regex.Matches(text, "[^.?!]+[.?!]*")
            .Select(m => m.Value.Trim()).Where(s => s.Any(char.IsLetter)).ToList();
        if (sentences.Count == 0) return string.Empty;
        var pick = sentences.LastOrDefault(s => s.EndsWith('?')) ?? sentences[^1];
        pick = pick.TrimEnd('.', '!');
        return pick.Length > 140 ? "…" + pick[^139..].TrimStart() : pick;
    }

    /// <summary>Up to six distinctive words, most recent first (numbers, names, technologies, nouns).</summary>
    private static IReadOnlyList<string> ExtractKeyTerms(string text)
    {
        var raw = text.Split(new[] { ' ', ',', '.', '?', '!', ';', ':', '"', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
        var picked = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = raw.Length - 1; i >= 0 && picked.Count < 6; i--)
        {
            var word = raw[i].Trim('\'', '-');
            var norm = TextNormalizer.Normalize(word);
            if (norm.Length < 4 || TextNormalizer.IsFiller(norm) || CommonWords.Contains(norm)) continue;
            if (norm.EndsWith("ing", StringComparison.Ordinal) && norm.Length < 7) continue;
            if (!seen.Add(norm)) continue;
            picked.Add(word);
        }
        return picked;
    }
}
