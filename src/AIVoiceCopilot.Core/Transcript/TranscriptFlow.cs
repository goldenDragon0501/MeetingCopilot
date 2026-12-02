namespace AIVoiceCopilot.Core.Transcript;

/// <summary>One recognised piece of speech inside a paragraph.</summary>
public sealed record FlowPart(long SegmentId, string Text, bool IsFinal, bool IsEdited);

/// <summary>
/// A paragraph of continuous speech by one speaker: consecutive segments are joined into flowing sentences
/// instead of one row per segment.
/// </summary>
public sealed class FlowBlock
{
    private readonly List<FlowPart> _parts = new();

    internal FlowBlock(long id, Speaker speaker, string? label, DateTimeOffset started)
    {
        Id = id;
        Speaker = speaker;
        SpeakerLabel = label;
        Started = started;
        LastActivity = started;
    }

    public long Id { get; }
    public Speaker Speaker { get; }
    public string? SpeakerLabel { get; }
    public DateTimeOffset Started { get; }
    public DateTimeOffset LastActivity { get; internal set; }
    public IReadOnlyList<FlowPart> Parts => _parts;

    /// <summary>Finalized text of the paragraph.</summary>
    public string FinalText => string.Join(' ', _parts.Where(p => p.IsFinal).Select(p => p.Text));

    /// <summary>The still-changing tail, if the speaker is talking right now.</summary>
    public string? InterimText => _parts.LastOrDefault(p => !p.IsFinal)?.Text;

    public string Text => string.Join(' ', _parts.Select(p => p.Text));
    public bool IsEmpty => _parts.Count == 0;

    internal List<FlowPart> MutableParts => _parts;
}

/// <summary>
/// Turns transcript segment changes into speaker paragraphs (customer and user interleaved in time order).
/// A new paragraph starts when the other person speaks, or after a long pause by the same person.
/// Not thread-safe: drive it from one thread (the UI thread).
/// </summary>
public sealed class TranscriptFlow
{
    private readonly List<FlowBlock> _blocks = new();
    private readonly Dictionary<long, FlowBlock> _bySegment = new();
    private long _nextBlockId = 1;

    /// <summary>A pause longer than this by the same speaker starts a new paragraph.</summary>
    public TimeSpan ParagraphGap { get; init; } = TimeSpan.FromSeconds(25);

    public IReadOnlyList<FlowBlock> Blocks => _blocks;

    /// <summary>Applies a change. Returns the affected paragraph and whether it is new (null if nothing visible changed).</summary>
    public (FlowBlock Block, bool IsNew)? Apply(TranscriptChange change)
    {
        var s = change.Segment;
        if (s is null) return null;

        if (_bySegment.TryGetValue(s.Id, out var block))
        {
            var parts = block.MutableParts;
            var i = parts.FindIndex(p => p.SegmentId == s.Id);
            if (change.Kind == TranscriptChangeKind.InterimRemoved || string.IsNullOrWhiteSpace(s.Text))
            {
                if (i >= 0) parts.RemoveAt(i);
                _bySegment.Remove(s.Id);
            }
            else if (i >= 0)
            {
                parts[i] = new FlowPart(s.Id, s.Text, s.IsFinal, s.IsEdited);
            }
            block.LastActivity = DateTimeOffset.UtcNow;
            return (block, false);
        }

        if (change.Kind == TranscriptChangeKind.InterimRemoved || string.IsNullOrWhiteSpace(s.Text)) return null;

        var last = _blocks.Count > 0 ? _blocks[^1] : null;
        var isNew = last is null || last.Speaker != s.Speaker || s.WallClock - last.LastActivity > ParagraphGap ||
                    (last.SpeakerLabel is not null && s.SpeakerLabel is not null && last.SpeakerLabel != s.SpeakerLabel);
        if (isNew)
        {
            // An empty paragraph left behind by a withdrawn guess is reused rather than leaving a gap.
            if (last is { IsEmpty: true } && last.Speaker == s.Speaker) isNew = false;
            else
            {
                last = new FlowBlock(_nextBlockId++, s.Speaker, s.SpeakerLabel, s.WallClock);
                _blocks.Add(last);
            }
        }

        last!.MutableParts.Add(new FlowPart(s.Id, s.Text, s.IsFinal, s.IsEdited));
        last.LastActivity = s.WallClock;
        _bySegment[s.Id] = last;
        return (last, isNew);
    }

    public FlowBlock? FindBySegment(long segmentId) => _bySegment.GetValueOrDefault(segmentId);

    public void Clear()
    {
        _blocks.Clear();
        _bySegment.Clear();
    }
}
