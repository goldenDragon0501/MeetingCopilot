using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.App.ViewModels;

public sealed class TranscriptItemViewModel : ObservableObject
{
    private string _text;
    private bool _isInterim;
    private bool _isEdited;
    private bool _isEditing;
    private string _editText = string.Empty;

    public TranscriptItemViewModel(TranscriptSegment s, string speakerName)
    {
        Id = s.Id;
        Speaker = s.Speaker;
        SpeakerName = speakerName;
        Timestamp = s.WallClock.ToLocalTime().ToString("HH:mm:ss");
        _text = s.Text;
        _isInterim = !s.IsFinal;
        _isEdited = s.IsEdited;
    }

    public long Id { get; }
    public Speaker Speaker { get; }
    public string SpeakerName { get; }
    public string Timestamp { get; }
    public bool IsCustomer => Speaker == Speaker.Customer;
    public string Initials => string.Concat(SpeakerName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    public string Text { get => _text; set => Set(ref _text, value); }
    public bool IsInterim { get => _isInterim; set => Set(ref _isInterim, value); }
    public bool IsEdited { get => _isEdited; set => Set(ref _isEdited, value); }
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }
    public string EditText { get => _editText; set => Set(ref _editText, value); }
}

public sealed record PerfRow(string Name, string Count, string P50, string P95, string P99);
