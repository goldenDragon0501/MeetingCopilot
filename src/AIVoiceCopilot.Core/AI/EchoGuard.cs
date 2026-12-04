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
