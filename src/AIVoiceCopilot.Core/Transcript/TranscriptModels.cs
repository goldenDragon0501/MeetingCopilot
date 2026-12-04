namespace AIVoiceCopilot.Core.Transcript;

/// <summary>Who produced a piece of speech. Customer audio and user audio are always kept separate.</summary>
public enum Speaker
{
    Customer = 0,
    User = 1,
}

/// <summary>
/// A raw update coming from a streaming speech-to-text provider. Interim updates may be revised many
/// times; a final update is immutable from the provider's point of view.
/// </summary>
public sealed record TranscriptUpdate(
    Speaker Speaker,
    string Text,
    bool IsFinal,
    TimeSpan Start,
    TimeSpan End,
    bool SpeechFinal = false,
    string? Language = null,
    double Confidence = 1.0,
    string? SpeakerLabel = null)
{
    /// <summary>Monotonic time (Stopwatch ticks) at which the update arrived, used for latency metrics.</summary>
    public long ReceivedTicks { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>Conversation generation (incremented by Clear conversation) of the audio this update came from.</summary>
    public long Generation { get; init; }
}

/// <summary>A segment stored in the transcript. Final segments are immutable unless the user edits them.</summary>
public sealed class TranscriptSegment
{
    public required long Id { get; init; }
    public required Speaker Speaker { get; init; }
    public required string Text { get; set; }
    public required TimeSpan Start { get; init; }
    public required TimeSpan End { get; init; }
    public required DateTimeOffset WallClock { get; init; }
    public bool IsFinal { get; set; }
    public bool IsEdited { get; set; }
    public string? Language { get; init; }
    public string? SpeakerLabel { get; init; }

    /// <summary>Number of times this segment's text has changed (interim revisions and edits).</summary>
    public int Revision { get; set; }

    public TranscriptSegment Clone() => (TranscriptSegment)MemberwiseClone();
}

public enum TranscriptChangeKind
{
    InterimUpdated,
    Finalized,
    DuplicateIgnored,
    Edited,
    EmptyIgnored,
    /// <summary>A live interim guess was withdrawn without becoming final (noise, or a duplicate final).</summary>
    InterimRemoved,
}

/// <summary>The result of applying an update to the store.</summary>
public sealed record TranscriptChange(
    TranscriptChangeKind Kind,
    TranscriptSegment? Segment,
    long Revision,
    bool SpeechFinal);
