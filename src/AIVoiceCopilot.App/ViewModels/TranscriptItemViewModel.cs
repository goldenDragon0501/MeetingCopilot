using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.App.ViewModels;

/// <summary>
/// One paragraph of continuous speech in the live transcript: the customer's words on the left, yours on the right.
/// Sentences flow together instead of being split per recognised segment.
/// </summary>
public sealed class TranscriptBlockViewModel : ObservableObject
{
    private readonly FlowBlock _block;
    private IReadOnlyList<FlowPart> _parts = Array.Empty<FlowPart>();
    private int _revision;
    private bool _isEditing;
    private string _editText = string.Empty;

    public TranscriptBlockViewModel(FlowBlock block, string speakerName)
    {
        _block = block;
        SpeakerName = speakerName;
        TimeText = block.Started.ToLocalTime().ToString("HH:mm");
        Refresh();
    }

    public long Id => _block.Id;
    public Speaker Speaker => _block.Speaker;
    public bool IsCustomer => Speaker == Speaker.Customer;
    public bool IsHost => Speaker == Speaker.User;
    public string SpeakerName { get; }
    public string TimeText { get; }
    public string Initials => string.Concat(SpeakerName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    /// <summary>Recognised pieces in order; the last one may still be changing (interim).</summary>
    public IReadOnlyList<FlowPart> Parts { get => _parts; private set => Set(ref _parts, value); }

    /// <summary>Changes whenever the paragraph text changes (drives re-rendering of the flowing text).</summary>
    public int Revision { get => _revision; private set => Set(ref _revision, value); }

    public bool IsLive => _parts.Count > 0 && !_parts[^1].IsFinal;
    public bool IsEmpty => _parts.Count == 0;
    public string Text => _block.Text;
    public bool IsEdited => _parts.Any(p => p.IsEdited);

    public void Refresh()
    {
        Parts = _block.Parts.ToArray();
        Revision++;
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(IsEdited));
    }

    // ---- inline correction of one sentence (double-click it)

    public System.Windows.Input.ICommand BeginEditCommand => _beginEdit ??= new RelayCommand(p => { if (p is long id) BeginEdit(id); });
    private System.Windows.Input.ICommand? _beginEdit;

    public long EditingSegmentId { get; private set; }
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }
    public string EditText { get => _editText; set => Set(ref _editText, value); }

    public bool BeginEdit(long segmentId)
    {
        var part = _parts.FirstOrDefault(p => p.SegmentId == segmentId);
        if (part is null || !part.IsFinal) return false;
        EditingSegmentId = segmentId;
        EditText = part.Text;
        IsEditing = true;
        return true;
    }
}

public sealed record PerfRow(string Name, string Count, string P50, string P95, string P99);
