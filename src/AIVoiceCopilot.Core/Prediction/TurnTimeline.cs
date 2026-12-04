using System.Diagnostics;

namespace AIVoiceCopilot.Core.Prediction;

public enum TimelineEvent
{
    FirstCustomerAudio,
    FirstPartialTranscript,
    IntentDetected,
    TranscriptRevision,
    DraftStarted,
    FirstToken,
    DraftCancelled,
    DraftCompleted,
    F8,
    FirstRenderedAnswer,
    /// <summary>0.5: the request was handed to the provider (one per attempt; a retry records it again).</summary>
    RequestSent,
    /// <summary>0.5: the first complete spoken sentence of the answer was streamed.</summary>
    FirstSentence,
    /// <summary>0.5: the spoken answer is complete; the two follow-up questions are being written.</summary>
    AnswerComplete,
    /// <summary>0.5: the engine's own accounting for one request: prompt and generated tokens and their times.</summary>
    EngineStats,
}

/// <summary>One instrumented moment of a customer turn. <see cref="Timestamp"/> is a <see cref="Stopwatch"/> timestamp.</summary>
public readonly record struct TimelineEntry(long TurnId, TimelineEvent Event, long Timestamp, long DraftId = 0, string? Detail = null);

/// <summary>
/// Exact timestamps of every step of a customer turn, from the first audio to the first rendered answer. Used to
/// explain why a complete answer was or was not ready at F8. Thread-safe; keeps the most recent turns only.
/// </summary>
public sealed class TurnTimeline
{
    private const int MaxTurns = 64;
    private readonly object _gate = new();
    private readonly LinkedList<(long TurnId, List<TimelineEntry> Entries)> _turns = new();

    public event Action<TimelineEntry>? Recorded;

    public void Record(long turnId, TimelineEvent ev, long draftId = 0, string? detail = null, long? timestamp = null)
    {
        var entry = new TimelineEntry(turnId, ev, timestamp ?? Stopwatch.GetTimestamp(), draftId, detail);
        lock (_gate)
        {
            // Usually the newest turn; a late event of an earlier turn (a draft finishing after the next turn began) goes
            // to that turn, not to a duplicate that For() would never return.
            List<TimelineEntry>? turn = null;
            for (var node = _turns.Last; node is not null; node = node.Previous)
                if (node.Value.TurnId == turnId) { turn = node.Value.Entries; break; }
            if (turn is null)
            {
                turn = new List<TimelineEntry>();
                _turns.AddLast((turnId, turn));
                if (_turns.Count > MaxTurns) _turns.RemoveFirst();
            }
            // "First" events are recorded once per turn.
            if (ev is TimelineEvent.FirstCustomerAudio or TimelineEvent.FirstPartialTranscript or TimelineEvent.IntentDetected &&
                turn.Any(e => e.Event == ev)) return;
            turn.Add(entry);
        }
        Recorded?.Invoke(entry);
    }

    public bool Has(long turnId, TimelineEvent ev)
    {
        lock (_gate) return _turns.Any(t => t.TurnId == turnId && t.Entries.Any(e => e.Event == ev));
    }

    public IReadOnlyList<TimelineEntry> For(long turnId)
    {
        lock (_gate) return _turns.FirstOrDefault(t => t.TurnId == turnId).Entries?.ToList() ?? new List<TimelineEntry>();
    }

    public IReadOnlyList<long> TurnIds()
    {
        lock (_gate) return _turns.Select(t => t.TurnId).ToList();
    }

    /// <summary>Human-readable timeline, in milliseconds since the turn's first event.</summary>
    public static string Format(IReadOnlyList<TimelineEntry> entries)
    {
        if (entries.Count == 0) return "(no events)";
        var t0 = entries.Min(e => e.Timestamp);
        return string.Join(Environment.NewLine, entries.OrderBy(e => e.Timestamp).Select(e =>
            $"{Stopwatch.GetElapsedTime(t0, e.Timestamp).TotalMilliseconds,8:F0} ms  {e.Event}{(e.DraftId > 0 ? $" #{e.DraftId}" : "")}{(e.Detail is null ? "" : "  " + e.Detail)}"));
    }

    /// <summary>
    /// Explains the state at F8: whether a complete, current answer existed, and if not, which step was missing.
    /// </summary>
    public static string ExplainF8(IReadOnlyList<TimelineEntry> entries)
    {
        var f8 = entries.FirstOrDefault(e => e.Event == TimelineEvent.F8);
        if (f8.Timestamp == 0) return "F8 not pressed";
        var before = entries.Where(e => e.Timestamp <= f8.Timestamp).ToList();
        var lastStart = before.LastOrDefault(e => e.Event == TimelineEvent.DraftStarted);
        if (lastStart.Timestamp == 0) return "no draft had started before F8";
        var completed = before.Any(e => e.Event == TimelineEvent.DraftCompleted && e.DraftId == lastStart.DraftId);
        if (completed) return "complete answer was ready at F8";
        var ms = Stopwatch.GetElapsedTime(lastStart.Timestamp, f8.Timestamp).TotalMilliseconds;
        var lastRevision = before.LastOrDefault(e => e.Event == TimelineEvent.TranscriptRevision);
        var revAgo = lastRevision.Timestamp == 0 ? double.NaN : Stopwatch.GetElapsedTime(lastRevision.Timestamp, f8.Timestamp).TotalMilliseconds;
        return $"last draft (#{lastStart.DraftId}) started {ms:F0} ms before F8 and was still generating; last transcript revision {revAgo:F0} ms before F8";
    }
}
