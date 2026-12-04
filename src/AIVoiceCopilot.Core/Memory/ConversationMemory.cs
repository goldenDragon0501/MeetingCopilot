using System.Text;
using System.Text.RegularExpressions;

namespace AIVoiceCopilot.Core.Memory;

public enum FactCategory
{
    Requirement,
    Budget,
    Timeline,
    Technology,
    Decision,
    OpenQuestion,
}

public sealed record ConversationFact(FactCategory Category, string Text, DateTimeOffset At);

public sealed record CompletedTurn(string CustomerText, string? SuggestedAnswer, string? UserSaid, DateTimeOffset At);

/// <summary>
/// Incremental conversation memory. Instead of resending the whole transcript, prompts get:
/// (1) extracted key facts (requirements, budget, timeline, technology, decisions, unresolved questions),
/// (2) the last few turns verbatim, and (3) one-line digests of older turns.
/// Extraction is rule-based and local, so it adds no latency or API cost.
/// </summary>
public sealed partial class ConversationMemory
{
    private readonly object _gate = new();
    private readonly List<CompletedTurn> _turns = new();
    private readonly List<ConversationFact> _facts = new();
    private readonly HashSet<string> _factKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _factTurn = new(StringComparer.OrdinalIgnoreCase); // fact key -> index of its turn

    public int RecentTurnsVerbatim { get; init; } = 4;
    public int MaxFacts { get; init; } = 40;
    public int MaxContextChars { get; init; } = 6000;

    public IReadOnlyList<ConversationFact> Facts { get { lock (_gate) return _facts.ToArray(); } }
    public IReadOnlyList<CompletedTurn> Turns { get { lock (_gate) return _turns.ToArray(); } }

    public void AddTurn(string customerText, string? suggestedAnswer, string? userSaid, bool answered)
    {
        if (string.IsNullOrWhiteSpace(customerText)) return;
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            _turns.Add(new CompletedTurn(customerText.Trim(), suggestedAnswer?.Trim(), userSaid?.Trim(), now));
            foreach (var fact in ExtractFacts(customerText, now))
                AddFactLocked(fact);
            if (!answered && customerText.Contains('?'))
                AddFactLocked(new ConversationFact(FactCategory.OpenQuestion, LastQuestion(customerText), now));
            if (answered) ResolveQuestionsLocked(customerText);
        }
    }

    private void AddFactLocked(ConversationFact fact)
    {
        if (!_factKeys.Add($"{fact.Category}:{fact.Text}")) return;
        _factTurn[$"{fact.Category}:{fact.Text}"] = _turns.Count - 1;
        _facts.Add(fact);
        if (_facts.Count > MaxFacts)
        {
            // Drop the oldest non-budget/timeline fact first; those two are the most valuable to keep.
            var idx = _facts.FindIndex(f => f.Category is not (FactCategory.Budget or FactCategory.Timeline));
            var removed = _facts[idx < 0 ? 0 : idx];
            _facts.Remove(removed);
            _factKeys.Remove($"{removed.Category}:{removed.Text}");
            _factTurn.Remove($"{removed.Category}:{removed.Text}");
        }
    }

    private void ResolveQuestionsLocked(string customerText)
    {
        var q = LastQuestion(customerText);
        var idx = _facts.FindIndex(f => f.Category == FactCategory.OpenQuestion && f.Text == q);
        if (idx >= 0)
        {
            _factKeys.Remove($"{_facts[idx].Category}:{_facts[idx].Text}");
            _factTurn.Remove($"{_facts[idx].Category}:{_facts[idx].Text}");
            _facts.RemoveAt(idx);
        }
    }

    /// <summary>
    /// 0.5: the conversation is written as an append-only log (see <see cref="BuildContext"/>). False restores the 0.4
    /// layout (facts first, sliding digest, sliding verbatim window), kept for before/after benchmarks.
    /// </summary>
    public bool AppendOnly { get; set; } = true;

    /// <summary>Exchanges kept in the append-only log; when exceeded, the oldest half is dropped at once.</summary>
    public int MaxLogEntries { get; init; } = 12;

    private int _logStart; // first turn still written in the log

    /// <summary>
    /// The conversation for the prompt. 0.5 layout, built for the engine's prompt cache: every exchange is written once,
    /// in its final form, and never rewritten, so a new turn only appends to what the engine has already read. The
    /// engine re-reads only the new exchange, not the whole history. Older exchanges are dropped in blocks of half the
    /// log (one full re-read every few turns instead of every turn). Key facts are listed only for the dropped
    /// exchanges; the exchanges still in the log carry their own words.
    /// </summary>
    public string BuildContext()
    {
        if (!AppendOnly) return BuildLegacyContext();
        lock (_gate)
        {
            if (_turns.Count == 0) return string.Empty;
            while (true)
            {
                while (_turns.Count - _logStart > MaxLogEntries) _logStart += Math.Max(1, MaxLogEntries / 2);
                var text = RenderLogLocked();
                if (text.Length <= MaxContextChars || _logStart >= _turns.Count - 1) return text.Length <= MaxContextChars ? text : text[^MaxContextChars..];
                _logStart += Math.Max(1, (_turns.Count - _logStart) / 2); // too long: drop another block, never trim the front
            }
        }
    }

    private string RenderLogLocked()
    {
        var sb = new StringBuilder(1024);
        if (_logStart > 0)
        {
            var older = _facts.Where(f => _factTurn.TryGetValue($"{f.Category}:{f.Text}", out var turn) && turn < _logStart).ToList();
            sb.Append("Earlier in the call (").Append(_logStart).Append(" exchanges omitted)");
            if (older.Count > 0)
            {
                sb.Append(", key facts:\n");
                foreach (var group in older.GroupBy(f => f.Category))
                {
                    sb.Append("- ").Append(Label(group.Key)).Append(": ");
                    sb.AppendJoin("; ", group.Select(f => f.Text));
                    sb.Append('\n');
                }
            }
            else sb.Append('\n');
        }
        sb.Append("Conversation so far (oldest first):\n");
        for (var i = _logStart; i < _turns.Count; i++)
        {
            var t = _turns[i];
            sb.Append("Customer: ").Append(Clip(t.CustomerText, 320)).Append('\n');
            var reply = t.UserSaid ?? t.SuggestedAnswer;
            if (!string.IsNullOrWhiteSpace(reply))
                sb.Append(t.UserSaid is null ? "You (suggested): " : "You: ").Append(Clip(reply, 220)).Append('\n');
        }
        return sb.ToString();
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + "…";

    private string BuildLegacyContext()
    {
        lock (_gate)
        {
            var sb = new StringBuilder(1024);
            if (_facts.Count > 0)
            {
                sb.Append("Key facts so far:\n");
                foreach (var group in _facts.GroupBy(f => f.Category))
                {
                    sb.Append("- ").Append(Label(group.Key)).Append(": ");
                    sb.AppendJoin("; ", group.Select(f => f.Text));
                    sb.Append('\n');
                }
            }

            var older = Math.Max(0, _turns.Count - RecentTurnsVerbatim);
            if (older > 0)
            {
                sb.Append("Earlier in the call (digest):\n");
                for (var i = Math.Max(0, older - 12); i < older; i++)
                    sb.Append("- Customer: ").Append(FirstSentence(_turns[i].CustomerText)).Append('\n');
            }

            if (_turns.Count > 0)
            {
                sb.Append("Recent exchanges:\n");
                for (var i = older; i < _turns.Count; i++)
                {
                    var t = _turns[i];
                    sb.Append("Customer: ").Append(t.CustomerText).Append('\n');
                    var reply = t.UserSaid ?? t.SuggestedAnswer;
                    if (!string.IsNullOrWhiteSpace(reply))
                        sb.Append(t.UserSaid is null ? "You (suggested): " : "You: ").Append(reply).Append('\n');
                }
            }

            if (sb.Length > MaxContextChars)
                return "…" + sb.ToString(sb.Length - MaxContextChars, MaxContextChars);
            return sb.ToString();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _turns.Clear();
            _facts.Clear();
            _factKeys.Clear();
            _logStart = 0;
            _factTurn.Clear();
        }
    }

    /// <summary>
    /// The concrete signals in <paramref name="text"/> (each regex match, lower-cased, with its category). Used to
    /// detect when new customer speech adds a fact; unlike <see cref="ExtractFacts"/>, a sentence that merely grows
    /// does not produce a new signal.
    /// </summary>
    internal static HashSet<string> ExtractSignals(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        void Add(string cat, Regex r) { foreach (Match m in r.Matches(text)) set.Add(cat + ":" + m.Value.ToLowerInvariant()); }
        Add("budget", BudgetRegex());
        Add("timeline", TimelineRegex());
        Add("requirement", RequirementRegex());
        Add("decision", DecisionRegex());
        Add("tech", TechRegex());
        return set;
    }

    internal static IEnumerable<ConversationFact> ExtractFacts(string text, DateTimeOffset at)
    {
        foreach (var sentence in SplitSentences(text))
        {
            var s = sentence.Trim();
            if (s.Length < 6) continue;
            if (BudgetRegex().IsMatch(s)) yield return new(FactCategory.Budget, s, at);
            else if (TimelineRegex().IsMatch(s)) yield return new(FactCategory.Timeline, s, at);
            else if (RequirementRegex().IsMatch(s)) yield return new(FactCategory.Requirement, s, at);
            else if (DecisionRegex().IsMatch(s)) yield return new(FactCategory.Decision, s, at);
            else if (TechRegex().IsMatch(s)) yield return new(FactCategory.Technology, s, at);
        }
    }

    private static IEnumerable<string> SplitSentences(string text) => SentenceSplitRegex().Split(text);

    private static string LastQuestion(string text) =>
        SplitSentences(text).LastOrDefault(s => s.Contains('?'))?.Trim() ?? text.Trim();

    private static string FirstSentence(string text)
    {
        var first = SplitSentences(text).FirstOrDefault()?.Trim() ?? text;
        return first.Length > 160 ? first[..160] + "…" : first;
    }

    private static string Label(FactCategory c) => c switch
    {
        FactCategory.Requirement => "Requirements",
        FactCategory.Budget => "Budget",
        FactCategory.Timeline => "Timeline",
        FactCategory.Technology => "Technology",
        FactCategory.Decision => "Decisions",
        FactCategory.OpenQuestion => "Unanswered questions",
        _ => c.ToString(),
    };

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplitRegex();

    [GeneratedRegex(@"(\$|€|£|usd|eur|budget|presupuesto|orçamento|per hour|/h\b|\b\d+\s?k\b|\bprice|\bcost)", RegexOptions.IgnoreCase)]
    private static partial Regex BudgetRegex();

    [GeneratedRegex(@"\b(deadline|by (monday|tuesday|wednesday|thursday|friday|saturday|sunday|next|the end|end of)|within \d+|in \d+ (days?|weeks?|months?)|\d+ (days?|weeks?|months?)|launch|go live|plazo|prazo|semanas|meses)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimelineRegex();

    [GeneratedRegex(@"\b(we need|i need|we want|i want|must|has to|have to|should support|requirement|necesitamos|necesito|precisamos|preciso|queremos)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RequirementRegex();

    [GeneratedRegex(@"\b(we decided|let's go with|we'll use|we will use|agreed|we chose|vamos a usar|decidimos)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DecisionRegex();

    [GeneratedRegex(@"\b(react|angular|vue|node|python|django|flask|\.net|c#|java|kotlin|swift|flutter|aws|azure|gcp|postgres\w*|mysql|mongo\w*|redis|kafka|docker|kubernetes|stripe|shopify|wordpress|api|websocket)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TechRegex();
}
