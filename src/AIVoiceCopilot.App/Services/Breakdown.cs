using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using AIVoiceCopilot.Core.Prediction;

namespace AIVoiceCopilot.App.Services;

/// <summary>
/// Splits the latency of each published answer into its stages, from the turn's timeline (0.5 benchmark):
/// when drafting started relative to the customer's speech, dispatch, regenerations, prompt processing, waiting for the
/// engine (CPU scheduling, the single engine slot, HTTP), generation speed, the first spoken sentence and the follow-ups.
/// </summary>
internal sealed partial class Breakdown
{
    private readonly Dictionary<string, List<double>> _ms = new();
    private readonly Dictionary<string, int> _counts = new();
    private int _turns;

    private static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    private void Add(string key, double v) { if (!_ms.TryGetValue(key, out var l)) _ms[key] = l = new(); l.Add(v); }
    private void Count(string key, int n = 1) => _counts[key] = _counts.GetValueOrDefault(key) + n;

    [GeneratedRegex(@"(\w+)=(-?\d+)")]
    private static partial Regex Pairs();

    /// <summary>Records one turn and returns a one-line description of it.</summary>
    public string Add(IReadOnlyList<TimelineEntry> entries, long draftId, long onset, long speechEnd, long f8)
    {
        _turns++;
        var parts = new List<string>();
        string Fmt(double v) => v.ToString("F0", CultureInfo.InvariantCulture);

        // Drafting for the whole turn, relative to the customer's speech.
        var starts = entries.Where(e => e.Event == TimelineEvent.DraftStarted).ToList();
        if (starts.Count > 0)
        {
            var firstStart = starts[0].Timestamp;
            Add("first draft started after speech onset", Ms(onset, firstStart));
            Add("first draft started after speech end (negative: before)", Ms(speechEnd, firstStart));
            parts.Add($"first draft {Fmt(Ms(speechEnd, firstStart))} ms from speech end");
        }
        Count("drafts", starts.Count);
        var superseded = entries.Where(e => e.Event == TimelineEvent.DraftCancelled && e.Detail == "superseded or outdated").Select(e => e.DraftId).Distinct().ToList();
        var withSentence = entries.Where(e => e.Event == TimelineEvent.FirstSentence).Select(e => e.DraftId).ToHashSet();
        var lostBeforeSentence = superseded.Count(d => !withSentence.Contains(d));
        Count("drafts superseded", superseded.Count);
        Count("drafts superseded before their first sentence", lostBeforeSentence);
        Count("drafts started before speech end", starts.Count(s => s.Timestamp < speechEnd));
        if (entries.Any(e => e.Event == TimelineEvent.FirstSentence && e.Timestamp < speechEnd)) Count("turns with a live sentence before speech end");
        parts.Add($"{starts.Count} drafts, {superseded.Count} superseded ({lostBeforeSentence} before a sentence)");

        // The published draft.
        var d = entries.Where(e => e.DraftId == draftId).ToList();
        long At(TimelineEvent ev, bool last = true)
        {
            var m = d.Where(e => e.Event == ev).ToList();
            return m.Count == 0 ? 0 : last ? m[^1].Timestamp : m[0].Timestamp;
        }
        var started = At(TimelineEvent.DraftStarted, last: false);
        var sentFirst = At(TimelineEvent.RequestSent, last: false);
        var sentLast = At(TimelineEvent.RequestSent);
        var firstToken = At(TimelineEvent.FirstToken);
        var sentence = At(TimelineEvent.FirstSentence);
        var answerDone = At(TimelineEvent.AnswerComplete);
        var completed = At(TimelineEvent.DraftCompleted);
        if (started > 0) { Add("published draft started relative to F8 (negative: before)", Ms(f8, started)); parts.Add($"published draft started {Fmt(Ms(f8, started))} ms from F8"); }
        if (started > 0 && sentFirst > 0) Add("dispatch: draft created → request sent", Ms(started, sentFirst));

        foreach (var c in d.Where(e => e.Event == TimelineEvent.DraftCancelled && e.Detail is not null && e.Detail != "superseded or outdated"))
        {
            var reason = c.Detail!.Contains("language") ? "language correction" : c.Detail.Contains("echo") ? "echo regeneration"
                : c.Detail.Contains("example") ? "example-copy regeneration" : c.Detail.Contains("price") ? "price regeneration" : "other regeneration";
            Count(reason);
            parts.Add(reason);
        }
        if (sentLast > sentFirst && sentFirst > 0)
        {
            Add("time lost to regeneration (first request → retry)", Ms(sentFirst, sentLast));
            parts.Add($"regeneration cost {Fmt(Ms(sentFirst, sentLast))} ms");
        }

        var stats = d.LastOrDefault(e => e.Event == TimelineEvent.EngineStats).Detail;
        double promptMs = 0, genMs = 0, output = 0;
        if (stats is not null)
        {
            var kv = Pairs().Matches(stats).ToDictionary(m => m.Groups[1].Value, m => double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            promptMs = kv.GetValueOrDefault("prompt_ms"); genMs = kv.GetValueOrDefault("gen_ms"); output = kv.GetValueOrDefault("output");
            var uncached = kv.GetValueOrDefault("prompt") - kv.GetValueOrDefault("cached");
            Add("prompt tokens not in the engine cache", uncached);
            Add("prompt processing (engine)", promptMs);
            if (genMs > 0 && output > 0) Add("generation speed (tokens/s)", output / genMs * 1000);
            parts.Add($"prompt {Fmt(uncached)} new tokens in {Fmt(promptMs)} ms, {output:F0} tokens at {(genMs > 0 ? output / genMs * 1000 : 0):F1} tok/s");
        }
        if (sentLast > 0 && firstToken > sentLast)
        {
            var ttft = Ms(sentLast, firstToken);
            Add("first token after the request", ttft);
            // What remains after the engine's own prompt time and one token: CPU scheduling, waiting for the single
            // engine slot (a cancelled request still finishing), HTTP and parsing.
            var perToken = genMs > 0 && output > 0 ? genMs / output : 0;
            if (promptMs > 0) Add("waiting beyond prompt processing (scheduling, slot, HTTP)", Math.Max(0, ttft - promptMs - perToken));
        }
        if (firstToken > 0 && sentence > firstToken) Add("first token → first spoken sentence", Ms(firstToken, sentence));
        if (sentLast > 0 && answerDone > sentLast) Add("request → spoken answer complete", Ms(sentLast, answerDone));
        if (answerDone > 0 && completed > answerDone) Add("follow-up questions (after the answer, same request)", Ms(answerDone, completed));
        return string.Join(" · ", parts);
    }

    public IEnumerable<string> Summary()
    {
        foreach (var (key, v) in _ms)
        {
            var s = v.OrderBy(x => x).ToList();
            double P(double q) => s[(int)Math.Min(s.Count - 1, Math.Round(q * (s.Count - 1)))];
            yield return string.Create(CultureInfo.InvariantCulture, $"{key,-62} P50 {P(0.5):F0} · P90 {P(0.9):F0} · min {s[0]:F0} · max {s[^1]:F0} (n={s.Count})");
        }
        foreach (var (key, n) in _counts)
            yield return string.Create(CultureInfo.InvariantCulture, $"{key,-62} {n} ({(double)n / Math.Max(1, _turns):F1} per turn)");
    }
}
