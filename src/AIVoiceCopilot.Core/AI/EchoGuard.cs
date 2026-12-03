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
        var a = Words().Matches(answer.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (a.Count < 4) return false;
        var example = Words().Matches(PromptBuilder.CompactExampleAnswer.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        if (a.Count(example.Contains) < 0.7 * a.Count) return false;
        var turn = customerTurn.ToLowerInvariant();
        return !(turn.Contains("host") || turn.Contains("aws") || turn.Contains("azure") || turn.Contains("servidor") || turn.Contains("hosped"));
    }
}
