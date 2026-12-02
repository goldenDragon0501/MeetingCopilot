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

    public static ParsedResponse Parse(string raw)
    {
        raw = StripReasoning(raw);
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
