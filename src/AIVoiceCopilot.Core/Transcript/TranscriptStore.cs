using AIVoiceCopilot.Core.Text;

namespace AIVoiceCopilot.Core.Transcript;

/// <summary>
/// Thread-safe transcript store with revision tracking and duplicate prevention.
/// <para>
/// Rules:
/// <list type="bullet">
/// <item>Each speaker has at most one live interim segment; it is replaced in place until finalized.</item>
/// <item>A final update that matches an already finalized segment (same normalized text with overlapping
/// or near-identical timing, or an exact repeat within <see cref="RepeatWindow"/>) is ignored.</item>
/// <item>A final update whose time range is fully covered by an existing final segment with the same text
/// prefix (provider resent after reconnect) is ignored.</item>
/// </list>
/// </para>
/// </summary>
public sealed class TranscriptStore
{
    private readonly object _gate = new();
    private readonly List<TranscriptSegment> _finals = new();
    private readonly Dictionary<Speaker, TranscriptSegment> _interims = new();
    private readonly TimeProvider _time;
    private long _nextId = 1;
    private long _revision;
    private long _customerRevision;
    private TranscriptSegment? _removedInterim;

    public TranscriptStore(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Exact repeats of the same final text within this window are treated as duplicates.</summary>
    public TimeSpan RepeatWindow { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Incremented on every accepted change (any speaker).</summary>
    public long Revision { get { lock (_gate) return _revision; } }

    /// <summary>Incremented only when customer content changes. Responses are bound to this revision.</summary>
    public long CustomerRevision { get { lock (_gate) return _customerRevision; } }

    public int DuplicatesIgnored { get; private set; }

    public event Action<TranscriptChange>? Changed;

    public TranscriptChange Apply(TranscriptUpdate update)
    {
        TranscriptChange change;
        TranscriptSegment? removed;
        long revision;
        lock (_gate)
        {
            _removedInterim = null;
            change = ApplyLocked(update);
            removed = _removedInterim;
            revision = _revision;
        }
        if (change.Kind is not (TranscriptChangeKind.DuplicateIgnored or TranscriptChangeKind.EmptyIgnored))
            Changed?.Invoke(change);
        // An interim guess was withdrawn (empty or duplicate final): views must drop it too.
        if (removed is not null)
            Changed?.Invoke(new TranscriptChange(TranscriptChangeKind.InterimRemoved, removed.Clone(), revision, update.SpeechFinal));
        return change;
    }

    private TranscriptChange ApplyLocked(TranscriptUpdate u)
    {
        var text = u.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            // An empty final means the provider dropped its interim guess; clear it.
            if (u.IsFinal && _interims.Remove(u.Speaker, out var dropped)) { BumpRevision(u.Speaker); _removedInterim = dropped; }
            return new TranscriptChange(TranscriptChangeKind.EmptyIgnored, null, _revision, u.SpeechFinal);
        }

        if (!u.IsFinal)
        {
            if (_interims.TryGetValue(u.Speaker, out var interim))
            {
                if (string.Equals(interim.Text, text, StringComparison.Ordinal))
                    return new TranscriptChange(TranscriptChangeKind.DuplicateIgnored, interim, _revision, u.SpeechFinal);

                // Interim segments are replaced, never appended, so repeated interim results cannot duplicate text.
                var replaced = new TranscriptSegment
                {
                    Id = interim.Id, Speaker = u.Speaker, Text = text, Start = interim.Start, End = u.End,
                    WallClock = interim.WallClock, IsFinal = false, Language = u.Language ?? interim.Language,
                    SpeakerLabel = u.SpeakerLabel ?? interim.SpeakerLabel, Revision = interim.Revision + 1,
                };
                _interims[u.Speaker] = replaced;
                BumpRevision(u.Speaker);
                return new TranscriptChange(TranscriptChangeKind.InterimUpdated, replaced.Clone(), _revision, u.SpeechFinal);
            }

            var created = NewSegment(u, text, isFinal: false);
            _interims[u.Speaker] = created;
            BumpRevision(u.Speaker);
            return new TranscriptChange(TranscriptChangeKind.InterimUpdated, created.Clone(), _revision, u.SpeechFinal);
        }

        if (IsDuplicateFinal(u, text))
        {
            DuplicatesIgnored++;
            if (_interims.Remove(u.Speaker, out var dropped)) { BumpRevision(u.Speaker); _removedInterim = dropped; }
            return new TranscriptChange(TranscriptChangeKind.DuplicateIgnored, null, _revision, u.SpeechFinal);
        }

        // Promote the interim (keeping its id so the UI updates in place) or create a new final segment.
        TranscriptSegment final;
        if (_interims.Remove(u.Speaker, out var pending))
        {
            final = new TranscriptSegment
            {
                Id = pending.Id, Speaker = u.Speaker, Text = text, Start = pending.Start < u.Start ? pending.Start : u.Start,
                End = u.End, WallClock = pending.WallClock, IsFinal = true, Language = u.Language ?? pending.Language,
                SpeakerLabel = u.SpeakerLabel ?? pending.SpeakerLabel, Revision = pending.Revision + 1,
            };
        }
        else
        {
            final = NewSegment(u, text, isFinal: true);
        }

        _finals.Add(final);
        BumpRevision(u.Speaker);
        return new TranscriptChange(TranscriptChangeKind.Finalized, final.Clone(), _revision, u.SpeechFinal);
    }

    private bool IsDuplicateFinal(TranscriptUpdate u, string text)
    {
        var normalized = TextNormalizer.Normalize(text);
        if (normalized.Length == 0) return true;
        var now = _time.GetUtcNow();

        // Only recent segments of the same speaker can be duplicates; scan backwards and stop early.
        for (int i = _finals.Count - 1, scanned = 0; i >= 0 && scanned < 32; i--, scanned++)
        {
            var s = _finals[i];
            if (s.Speaker != u.Speaker) continue;

            var existing = TextNormalizer.Normalize(s.Text);
            var sameText = existing == normalized;
            var overlapping = u.Start < s.End && u.End > s.Start;
            var sameTiming = Math.Abs((u.Start - s.Start).TotalMilliseconds) < 150 &&
                             Math.Abs((u.End - s.End).TotalMilliseconds) < 150;

            if (sameText && (overlapping || sameTiming)) return true;
            if (sameText && now - s.WallClock <= RepeatWindow) return true;

            // Provider replay after reconnect: the new range lies within an existing segment and its text is contained.
            if (u.Start >= s.Start && u.End <= s.End && u.End > u.Start && existing.Contains(normalized, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private TranscriptSegment NewSegment(TranscriptUpdate u, string text, bool isFinal) => new()
    {
        Id = _nextId++, Speaker = u.Speaker, Text = text, Start = u.Start, End = u.End,
        WallClock = _time.GetUtcNow(), IsFinal = isFinal, Language = u.Language, SpeakerLabel = u.SpeakerLabel,
    };

    private void BumpRevision(Speaker speaker)
    {
        _revision++;
        if (speaker == Speaker.Customer) _customerRevision++;
    }

    /// <summary>User-initiated correction of a final segment. Counts as a customer content change.</summary>
    public bool Edit(long segmentId, string newText)
    {
        TranscriptChange? change = null;
        lock (_gate)
        {
            var seg = _finals.FirstOrDefault(s => s.Id == segmentId);
            if (seg is null || string.IsNullOrWhiteSpace(newText) || seg.Text == newText.Trim()) return false;
            seg.Text = newText.Trim();
            seg.IsEdited = true;
            seg.Revision++;
            BumpRevision(seg.Speaker);
            change = new TranscriptChange(TranscriptChangeKind.Edited, seg.Clone(), _revision, false);
        }
        Changed?.Invoke(change);
        return true;
    }

    public IReadOnlyList<TranscriptSegment> GetFinals(Speaker? speaker = null)
    {
        lock (_gate)
            return _finals.Where(s => speaker is null || s.Speaker == speaker).Select(s => s.Clone()).ToList();
    }

    public TranscriptSegment? GetInterim(Speaker speaker)
    {
        lock (_gate) return _interims.TryGetValue(speaker, out var s) ? s.Clone() : null;
    }

    /// <summary>Final segments of <paramref name="speaker"/> with an id greater than <paramref name="afterId"/>.</summary>
    public IReadOnlyList<TranscriptSegment> GetFinalsAfter(long afterId, Speaker speaker)
    {
        lock (_gate)
        {
            var result = new List<TranscriptSegment>();
            for (var i = _finals.Count - 1; i >= 0; i--)
            {
                var s = _finals[i];
                if (s.Id <= afterId) break;
                if (s.Speaker == speaker) result.Add(s.Clone());
            }
            result.Reverse();
            return result;
        }
    }

    public long LastFinalId { get { lock (_gate) return _finals.Count == 0 ? 0 : _finals[^1].Id; } }

    /// <summary>The highest segment id handed out so far (ids are never reused, not even after <see cref="Clear"/>).</summary>
    public long LastIssuedId { get { lock (_gate) return _nextId - 1; } }

    public IReadOnlyList<TranscriptSegment> Search(string query, Speaker? speaker = Speaker.Customer)
    {
        if (string.IsNullOrWhiteSpace(query)) return GetFinals(speaker);
        var q = TextNormalizer.Normalize(query);
        lock (_gate)
        {
            return _finals
                .Where(s => (speaker is null || s.Speaker == speaker) &&
                            (s.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             TextNormalizer.Normalize(s.Text).Contains(q, StringComparison.Ordinal)))
                .Select(s => s.Clone()).ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _finals.Clear();
            _interims.Clear();
            _revision++;
            _customerRevision++;
            DuplicatesIgnored = 0;
        }
    }
}
