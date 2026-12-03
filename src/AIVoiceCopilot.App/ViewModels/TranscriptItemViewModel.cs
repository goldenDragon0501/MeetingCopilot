using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.App.ViewModels;

/// <summary>
/// One sentence (one recognised utterance) of the customer transcript. The partial transcription updates the same
/// line in place; when it is final, a thin separator closes it and the next utterance starts a new line.
/// </summary>
public sealed class TranscriptLineViewModel : ObservableObject
{
    private string _text;
    private bool _isFinal;
    private bool _isEditing;
    private string _editText = string.Empty;

    public TranscriptLineViewModel(TranscriptSegment segment)
    {
        SegmentId = segment.Id;
        _text = segment.Text;
        _isFinal = segment.IsFinal;
    }

    public long SegmentId { get; }

    public string Text { get => _text; private set => Set(ref _text, value); }

    /// <summary>False while the customer is still saying this sentence (shown softer, no separator yet).</summary>
    public bool IsFinal { get => _isFinal; private set => Set(ref _isFinal, value); }

    public void Update(TranscriptSegment segment)
    {
        Text = segment.Text;
        IsFinal = segment.IsFinal;
    }

    // ---- inline correction (double-click a finished sentence)

    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }
    public string EditText { get => _editText; set => Set(ref _editText, value); }

    public bool BeginEdit()
    {
        if (!IsFinal) return false;
        EditText = Text;
        IsEditing = true;
        return true;
    }
}

public sealed record PerfRow(string Name, string Count, string P50, string P95, string P99);
