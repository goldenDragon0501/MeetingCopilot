using System.Text;

namespace AIVoiceCopilot.Core.AI;

/// <summary>Parsed state of a (possibly still streaming) model response.</summary>
public sealed record ParsedResponse(string Answer, string? FollowUp1, string? FollowUp2, bool AnswerComplete)
{
    public bool HasExactlyTwoFollowUps =>
        !string.IsNullOrWhiteSpace(FollowUp1) && !string.IsNullOrWhiteSpace(FollowUp2);

    public bool IsValid => !string.IsNullOrWhiteSpace(Answer) && HasExactlyTwoFollowUps;

    public IReadOnlyList<string> FollowUps =>
        new[] { FollowUp1, FollowUp2 }.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!).ToArray();
}

/// <summary>
/// Incremental parser for the response format requested by <see cref="PromptBuilder"/>:
/// <code>&lt;answer&gt;...&lt;/answer&gt;&lt;q1&gt;...&lt;/q1&gt;&lt;q2&gt;...&lt;/q2&gt;</code>
/// The answer is usable while still streaming; partial closing tags at the tail are hidden.
/// Any additional question tags are ignored, so the UI always receives at most two follow-ups.
/// </summary>
public sealed class StreamingResponseParser
{
    private readonly StringBuilder _raw = new(1024);

    public string Raw => _raw.ToString();

    public ParsedResponse Append(string delta)
    {
        _raw.Append(delta);
        return Current;
    }

    public ParsedResponse Current => Parse(_raw.ToString());

    /// <summary>The stream has ended: a compact-format second question without a closing marker is complete.</summary>
    public ParsedResponse Finish() => Parse(_raw.ToString(), final: true);

    /// <summary>Separator of the compact one-line format ("answer - question? - question?").</summary>
    private const string CompactMarker = " - ";

    public static ParsedResponse Parse(string raw, bool final = false)
    {
        raw = StripReasoning(raw);
        if (IsCompact(raw)) return ParseCompact(raw, final);
        var (answer, answerClosed) = Extract(raw, "answer");
        if (answer is null)
        {
            // Tolerate models that skip the wrapper: treat leading text (before any <q1>) as the answer.
            var q1Idx = raw.IndexOf("<q1>", StringComparison.OrdinalIgnoreCase);
            var head = q1Idx >= 0 ? raw[..q1Idx] : raw;
            if (!head.TrimStart().StartsWith('<')) answer = TrimPartialTag(head).Trim();
            answerClosed = q1Idx >= 0;
        }

        var (q1, q1Closed) = Extract(raw, "q1");
        var (q2, q2Closed) = Extract(raw, "q2");
        return new ParsedResponse(
            Clean(answer ?? string.Empty),
            q1Closed ? Clean(q1!) : null,
            q2Closed ? Clean(q2!) : null,
            answerClosed);
    }

    /// <summary>Compact format: no tags at all (the answer line, then "- question" lines).</summary>
    private static bool IsCompact(string raw)
    {
        var t = raw.TrimStart();
        return t.Length > 0 && t[0] != '<' && raw.IndexOf("<q1>", StringComparison.OrdinalIgnoreCase) < 0 &&
               raw.IndexOf("<answer>", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static ParsedResponse ParseCompact(string raw, bool final)
    {
        // Older multi-line output ("answer\n- q1\n- q2") is accepted as well.
        var text = raw.TrimStart().Replace("\r", "").Replace("\n- ", CompactMarker).Replace('\n', ' ');
        var first = text.IndexOf(CompactMarker, StringComparison.Ordinal);
        if (first < 0)
        {
            // Still streaming the answer. A trailing " -" may be the start of the separator: hide it.
            var head = text.EndsWith(" -", StringComparison.Ordinal) ? text[..^2] : text;
            return new ParsedResponse(Clean(head), null, null, final);
        }
        var answer = text[..first];
        var rest = text[(first + CompactMarker.Length)..];
        var second = rest.IndexOf(CompactMarker, StringComparison.Ordinal);
        if (second < 0)
        {
            // The first question is complete only when the next separator arrives (or the stream ends).
            return new ParsedResponse(Clean(answer), final ? CleanQuestion(rest) : null, null, true);
        }
        var q1 = rest[..second];
        var tail = rest[(second + CompactMarker.Length)..];
        // The grammar ends the second question with "?" and allows no "?" inside it: "?" at the end means complete.
        var q2Done = final || tail.TrimEnd().EndsWith('?');
        return new ParsedResponse(Clean(answer), CleanQuestion(q1), q2Done ? CleanQuestion(tail) : null, true);
    }

    private static string? CleanQuestion(string q)
    {
        var c = Clean(q);
        return c.Length == 0 ? null : c;
    }

    /// <summary>
    /// Open reasoning models (e.g. Qwen3) may emit a &lt;think&gt;…&lt;/think&gt; block first. It is never part of
    /// the answer; while it is still open, nothing is shown.
    /// </summary>
    public static string StripReasoning(string raw)
    {
        var start = raw.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return raw;
        var end = raw.IndexOf("</think>", start, StringComparison.OrdinalIgnoreCase);
        return end < 0 ? raw[..start] : raw[..start] + raw[(end + "</think>".Length)..];
    }

    private static (string? Content, bool Closed) Extract(string raw, string tag)
    {
        var open = $"<{tag}>";
        var close = $"</{tag}>";
        var start = raw.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return (null, false);
        start += open.Length;
        var end = raw.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return (TrimPartialTag(raw[start..]), false);
        return (raw[start..end], true);
    }

    /// <summary>Removes a dangling, partially streamed tag such as "&lt;/ans" from the end.</summary>
    private static string TrimPartialTag(string s)
    {
        var lt = s.LastIndexOf('<');
        if (lt >= 0 && s.IndexOf('>', lt) < 0 && s.Length - lt <= 10) return s[..lt];
        return s;
    }

    private static string Clean(string s)
    {
        var t = s.Trim();
        // Strip list numbering a model may add to follow-up questions.
        if (t.Length > 2 && char.IsDigit(t[0]) && (t[1] == '.' || t[1] == ')')) t = t[2..].TrimStart();
        return t;
    }
}
