using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using AIVoiceCopilot.App.Services;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Infrastructure.Storage;

namespace AIVoiceCopilot.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly SessionController _session;
    private readonly Dispatcher _ui;
    private readonly Dictionary<long, TranscriptLineViewModel> _lines = new();
    private long _clearedThroughId; // segments up to this id belong to a cleared conversation
    private readonly DispatcherTimer _clock;
    private readonly Stopwatch _sessionTime = new();
    private TimeSpan _lastCpu;
    private DateTime _lastCpuSample = DateTime.UtcNow;

    public MainViewModel(SessionController session)
    {
        _session = session;
        _ui = Application.Current.Dispatcher;

        Transcript = new ObservableCollection<TranscriptLineViewModel>();

        _session.Store.Changed += c => _ui.InvokeAsync(() => OnTranscriptChanged(c), DispatcherPriority.Normal);
        _session.Buffer.StateChanged += s => _ui.InvokeAsync(() => BufferState = s, DispatcherPriority.Normal);
        _session.Buffer.RevealedChanged += d => _ui.InvokeAsync(() => ShowDraft(d), DispatcherPriority.Send);
        _session.Buffer.LiveChanged += d => _ui.InvokeAsync(() => ShowLive(d), DispatcherPriority.Normal);
        _session.Buffer.PreviousChanged += d => _ui.InvokeAsync(() => ShowPrevious(d), DispatcherPriority.Normal);
        _session.AnalysisUpdated += a => _ui.InvokeAsync(() => Analysis = a, DispatcherPriority.Background);
        _session.PausedChanged += p => _ui.InvokeAsync(() =>
        {
            IsPaused = p;
            ShowNotice(p ? "AI processing paused (Ctrl+F9 to resume)." : "AI processing resumed.");
        });
        _session.Notice += n => _ui.InvokeAsync(() => ShowNotice(n));
        _session.HealthChanged += (c, d, l) => _ui.InvokeAsync(() => OnHealth(c, d, l));
        _session.DemoFinished += () => _ui.InvokeAsync(() => ShowNotice("Simulation finished. Press F8 / Ctrl+F8, or start it again from More options."));

        RevealCommand = new RelayCommand(() => Send(EngineCommand.Reveal), () => IsSessionActive);
        HideCommand = new RelayCommand(() => Send(EngineCommand.Hide), () => HasResponse);
        RegenerateCommand = new RelayCommand(() => Send(EngineCommand.Alternative), () => IsSessionActive);
        DetailedCommand = new RelayCommand(() => Send(EngineCommand.Detailed), () => IsSessionActive);
        ForceCommand = new RelayCommand(() => Send(EngineCommand.Force), () => IsSessionActive);
        PauseCommand = new RelayCommand(() => Send(EngineCommand.TogglePause), () => IsSessionActive);
        CopyResponseCommand = new RelayCommand(() => Copy(ResponseText), () => HasResponse);
        CopyFollowUpCommand = new RelayCommand(p => Copy(p as string), p => !string.IsNullOrEmpty(p as string));
        ToggleExpandCommand = new RelayCommand(() => ResponseExpanded = !ResponseExpanded);
        FontUpCommand = new RelayCommand(() => ResponseFontSize = Math.Min(48, ResponseFontSize + 2));
        FontDownCommand = new RelayCommand(() => ResponseFontSize = Math.Max(12, ResponseFontSize - 2));
        TranscriptFontUpCommand = new RelayCommand(() => TranscriptFontSize = Math.Min(40, TranscriptFontSize + 1));
        TranscriptFontDownCommand = new RelayCommand(() => TranscriptFontSize = Math.Max(10, TranscriptFontSize - 1));
        StartLiveCommand = new RelayCommand(async () => await StartLiveAsync(), () => !IsSessionActive);
        StartSimulationCommand = new RelayCommand(async () => await StartSimulationAsync());
        EndSessionCommand = new RelayCommand(async () => await EndSessionAsync(), () => IsSessionActive);
        CommitEditCommand = new RelayCommand(p => CommitEdit(p as TranscriptLineViewModel));
        CancelEditCommand = new RelayCommand(p => { if (p is TranscriptLineViewModel t) t.IsEditing = false; });
        BeginEditCommand = new RelayCommand(p => (p as TranscriptLineViewModel)?.BeginEdit());
        ClearConversationCommand = new RelayCommand(async () => await ClearConversationAsync());
        ZoomInCommand = new RelayCommand(() => TextScale = Math.Min(2.0, Math.Round(TextScale + 0.05, 2)));
        ZoomOutCommand = new RelayCommand(() => TextScale = Math.Max(0.85, Math.Round(TextScale - 0.05, 2)));
        ZoomResetCommand = new RelayCommand(() => TextScale = 1.0);
        FollowUpFontUpCommand = new RelayCommand(() => FollowUpFontSize = Math.Min(36, FollowUpFontSize + 1));
        FollowUpFontDownCommand = new RelayCommand(() => FollowUpFontSize = Math.Max(11, FollowUpFontSize - 1));
        DeleteSessionCommand = new RelayCommand(async () => await DeleteSessionAsync());

        _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => OnClock(), _ui);
        _clock.Start();
        _lastCpu = Process.GetCurrentProcess().TotalProcessorTime;
    }

    public SessionController Session => _session;
    public Core.Settings.AppSettings Settings => _session.Settings;

    // ------------------------------------------------------------------ header

    private bool _isSessionActive;
    public bool IsSessionActive { get => _isSessionActive; private set { if (Set(ref _isSessionActive, value)) { OnPropertyChanged(nameof(SessionLabel)); OnPropertyChanged(nameof(CanChangeCallMode)); CommandManager.InvalidateRequerySuggested(); } } }

    private SessionMode _mode;
    public SessionMode Mode { get => _mode; private set { if (Set(ref _mode, value)) { OnPropertyChanged(nameof(SessionLabel)); OnPropertyChanged(nameof(IsLiveCapture)); } } }
    public bool IsLiveCapture => Mode == SessionMode.Live;
    public string SessionLabel => Mode switch
    {
        SessionMode.Live => "LIVE",
        SessionMode.Simulation => "SIMULATION",
        _ => "IDLE",
    };

    private string _duration = "00:00:00";
    public string Duration { get => _duration; private set => Set(ref _duration, value); }

    private string _connectionText = "Not connected";
    public string ConnectionText { get => _connectionText; private set => Set(ref _connectionText, value); }

    private HealthLevel _connectionLevel = HealthLevel.Inactive;
    public HealthLevel ConnectionLevel { get => _connectionLevel; private set => Set(ref _connectionLevel, value); }

    private readonly Dictionary<string, (string Detail, HealthLevel Level)> _health = new();
    public string HealthDetails => string.Join("\n", _health.Select(h => $"{h.Key}: {h.Value.Detail}"));

    /// <summary>Status bar: what the customer audio is connected to (moved out of the left column).</summary>
    public string AudioStatusText =>
        Settings.CallMode == CallMode.Text ? "Text mode: not listening"
        : _health.TryGetValue("Audio", out var a) ? $"Audio: {a.Detail}"
        : $"Audio: {CallModes.Label(Settings.CallMode)} · not capturing";

    public string ProfileInitials => Settings.Ui.ProfileInitials;

    public IReadOnlyList<string> Layouts { get; } = new[] { "Balanced", "Focus AI", "Video focus", "Transcript focus" };
    private string _layout = "Balanced";
    public string Layout { get => _layout; set { if (Set(ref _layout, value)) { Settings.Ui.Layout = value; LayoutChanged?.Invoke(value); } } }
    public event Action<string>? LayoutChanged;

    // ------------------------------------------------------------------ call mode (0.5)

    public IReadOnlyList<string> CallModeOptions { get; } = Enum.GetValues<CallMode>().Select(CallModes.Label).ToList();

    /// <summary>Video call, voice call, audio only or text. Changes apply to the next session (locked while one runs).</summary>
    public string CallModeLabel
    {
        get => CallModes.Label(Settings.CallMode);
        set
        {
            var mode = Enum.GetValues<CallMode>().FirstOrDefault(m => CallModes.Label(m) == value);
            if (mode == Settings.CallMode) return;
            Settings.CallMode = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsTextMode));
            OnPropertyChanged(nameof(ShowsVideo));
            OnPropertyChanged(nameof(CallModeHint));
            OnPropertyChanged(nameof(AudioStatusText));
            CallModeChanged?.Invoke(mode);
            SaveSettings();
        }
    }

    public string CallModeHint => CallModes.Description(Settings.CallMode);
    public bool IsTextMode => Settings.CallMode == CallMode.Text;
    public bool ShowsVideo => CallModes.ShowsVideo(Settings.CallMode);
    public bool CanChangeCallMode => !IsSessionActive;
    public event Action<CallMode>? CallModeChanged;

    private string _customerMessage = string.Empty;
    /// <summary>Text mode: the customer's message being pasted or typed. Enter sends it.</summary>
    public string CustomerMessage { get => _customerMessage; set => Set(ref _customerMessage, value ?? string.Empty); }

    public RelayCommand SendCustomerMessageCommand => _sendCustomerMessage ??= new RelayCommand(() =>
    {
        if (!IsSessionActive || Mode != SessionMode.Live) { ShowNotice("Start the AI session first (Text mode)."); return; }
        if (_session.PostCustomerText(CustomerMessage)) CustomerMessage = string.Empty;
    }, () => IsTextMode);
    private RelayCommand? _sendCustomerMessage;

    // ------------------------------------------------------------------ AI response (center)

    private BufferState _bufferState = BufferState.Listening;
    public BufferState BufferState
    {
        get => _bufferState;
        private set { if (Set(ref _bufferState, value)) { OnPropertyChanged(nameof(ReadinessText)); OnPropertyChanged(nameof(IsReadyHidden)); } }
    }

    /// <summary>A valid response is prepared but hidden (only the state is known to the UI, never the text).</summary>
    public bool IsReadyHidden => BufferState == BufferState.Ready;

    public string ReadinessText => IsPaused ? "Paused" : BufferState switch
    {
        BufferState.Listening => "Listening",
        BufferState.Analyzing => "Analyzing",
        BufferState.Generating => "Preparing",
        BufferState.Ready => "Ready · press F8",
        BufferState.Invalidated => "Updating",
        BufferState.Published => "Shown",
        BufferState.Failed => "Failed",
        _ => BufferState.ToString(),
    };

    private DraftSnapshot? _draft;
    private string _responseText = string.Empty;
    public string ResponseText { get => _responseText; private set => Set(ref _responseText, value); }
    private string _followUp1 = string.Empty;
    public string FollowUp1 { get => _followUp1; private set => Set(ref _followUp1, value); }
    private string _followUp2 = string.Empty;
    public string FollowUp2 { get => _followUp2; private set => Set(ref _followUp2, value); }
    private bool _hasResponse;
    public bool HasResponse { get => _hasResponse; private set { if (Set(ref _hasResponse, value)) { CommandManager.InvalidateRequerySuggested(); OnPropertyChanged(nameof(FinalLabel)); } } }
    private bool _isStreaming;
    public bool IsStreaming { get => _isStreaming; private set => Set(ref _isStreaming, value); }
    private string _responseMeta = string.Empty;
    public string ResponseMeta { get => _responseMeta; private set => Set(ref _responseMeta, value); }
    private string? _responseError;
    public string? ResponseError { get => _responseError; private set => Set(ref _responseError, value); }

    private double _responseFontSize;
    public double ResponseFontSize { get => _responseFontSize == 0 ? Settings.Ui.ResponseFontSize : _responseFontSize; set { if (Set(ref _responseFontSize, value)) Settings.Ui.ResponseFontSize = value; } }

    private bool _responseExpanded;
    public bool ResponseExpanded { get => _responseExpanded; set => Set(ref _responseExpanded, value); }

    private TurnAnalysis? _analysis;
    public TurnAnalysis? Analysis
    {
        get => _analysis;
        private set
        {
            if (!Set(ref _analysis, value)) return;
            Understanding = LiveUnderstanding.Build(value);
            OnPropertyChanged(nameof(AnalysisText));
        }
    }
    public string AnalysisText => Analysis is null ? string.Empty
        : $"{Analysis.Intent} · {(Analysis.Complexity == InquiryComplexity.Complex ? "complex" : "simple")} · end-of-turn {Analysis.EndOfTurnScore:0.00}";

    // ---- live understanding: what the assistant is hearing right now

    private LiveUnderstanding _understanding = LiveUnderstanding.Empty;
    public LiveUnderstanding Understanding
    {
        get => _understanding;
        private set
        {
            if (!Set(ref _understanding, value)) return;
            OnPropertyChanged(nameof(EndOfTurnPercent));
            OnPropertyChanged(nameof(HasUnderstanding));
        }
    }
    public bool HasUnderstanding => Understanding.Focus.Length > 0;
    public double EndOfTurnPercent => Math.Clamp(Understanding.EndOfTurn, 0, 1) * 100;

    // ---- live draft (top half): written while the customer is still speaking

    private DraftSnapshot? _live;
    private string _liveText = string.Empty;
    public string LiveText { get => _liveText; private set => Set(ref _liveText, value); }
    private bool _hasLive;
    public bool HasLive { get => _hasLive; private set => Set(ref _hasLive, value); }
    private bool _isLiveStale;
    /// <summary>The customer has said more since this draft was written; a fresh one is on its way.</summary>
    public bool IsLiveStale { get => _isLiveStale; private set => Set(ref _isLiveStale, value); }
    private bool _isLiveWriting;
    public bool IsLiveWriting { get => _isLiveWriting; private set => Set(ref _isLiveWriting, value); }
    private string _liveStatus = "Waiting for the customer to speak";
    public string LiveStatus { get => _liveStatus; private set => Set(ref _liveStatus, value); }

    private void ShowLive(DraftSnapshot? d)
    {
        _live = d;
        if (d is null)
        {
            HasLive = IsLiveStale = IsLiveWriting = false;
            LiveText = string.Empty;
            LiveStatus = IsSessionActive ? "Listening for the next question" : "Waiting for the customer to speak";
            RefreshFollowUps();
            return;
        }
        // Keep the previous words on screen until the refreshed draft starts streaming (no flicker).
        if (d.Answer.Length > 0 || d.State != BufferState.Generating) LiveText = d.Answer;
        HasLive = LiveText.Length > 0;
        IsLiveStale = d.State == BufferState.Invalidated;
        IsLiveWriting = d.State == BufferState.Generating;
        LiveStatus = d.State switch
        {
            BufferState.Generating when d.Answer.Length == 0 => "Thinking about what they said…",
            BufferState.Generating => "Writing as they speak…",
            BufferState.Ready => $"Draft ready · press {RevealShortcut} for the final answer",
            BufferState.Published => "Finalized below",
            BufferState.Invalidated => "They added something new · updating…",
            BufferState.Failed => d.Error ?? "The draft could not be completed",
            _ => "Listening",
        };
        RefreshFollowUps();
    }

    // ---- follow-up questions (left column): from the final answer, or previewed from the live draft

    private bool _followUpsArePreview;
    public bool FollowUpsArePreview { get => _followUpsArePreview; private set => Set(ref _followUpsArePreview, value); }
    public bool HasFollowUps => FollowUp1.Length > 0 || FollowUp2.Length > 0;

    private double _followUpFontSize;
    public double FollowUpFontSize { get => _followUpFontSize == 0 ? Settings.Ui.FollowUpFontSize : _followUpFontSize; set { if (Set(ref _followUpFontSize, value)) Settings.Ui.FollowUpFontSize = value; } }

    private void RefreshFollowUps()
    {
        var source = _draft is not null && _draft.FollowUps.Count > 0 ? _draft
            : _live is not null && _live.State != BufferState.Invalidated ? _live : null;
        FollowUp1 = source is { FollowUps.Count: > 0 } ? source.FollowUps[0] : string.Empty;
        FollowUp2 = source is { FollowUps.Count: > 1 } ? source.FollowUps[1] : string.Empty;
        FollowUpsArePreview = source is { FollowUps.Count: > 0 } && !ReferenceEquals(source, _draft);
        OnPropertyChanged(nameof(HasFollowUps));
    }

    // ---- text size for the whole window

    public double TextScale
    {
        get => Settings.Ui.TextScale <= 0 ? 1 : Settings.Ui.TextScale;
        set { Settings.Ui.TextScale = Math.Clamp(value, 0.85, 2.0); OnPropertyChanged(); OnPropertyChanged(nameof(TextScaleText)); }
    }
    public string TextScaleText => $"{TextScale * 100:0}%";

    private bool _isPaused;
    public bool IsPaused { get => _isPaused; private set { if (Set(ref _isPaused, value)) OnPropertyChanged(nameof(ReadinessText)); } }

    private void ShowDraft(DraftSnapshot? d)
    {
        _draft = d;
        if (d is null)
        {
            HasResponse = false;
            IsStreaming = false;
            ResponseText = string.Empty;
            ResponseMeta = string.Empty;
            ResponseError = null;
            RefreshFollowUps();
            return;
        }
        HasResponse = true;
        ResponseText = d.Answer;
        RefreshFollowUps();
        IsStreaming = d.State == BufferState.Generating;
        ResponseError = d.State == BufferState.Failed ? d.Error : null;
        var kind = d.Kind switch
        {
            Core.AI.ResponseKind.Detailed => "Detailed",
            Core.AI.ResponseKind.Alternative => "Alternative",
            Core.AI.ResponseKind.Forced => "On demand",
            _ => "Prepared",
        };
        ResponseMeta = $"{kind} · {d.Model}";
    }

    // ---- previous response: the last revealed answer, kept readable after the customer moved to a new inquiry

    private string _previousText = string.Empty;
    public string PreviousText { get => _previousText; private set => Set(ref _previousText, value); }
    private bool _hasPrevious;
    public bool HasPrevious { get => _hasPrevious; private set { if (Set(ref _hasPrevious, value)) OnPropertyChanged(nameof(FinalLabel)); } }

    /// <summary>Caption of the lower panel: the previous answer is clearly marked as not answering the current inquiry.</summary>
    public string FinalLabel => !HasResponse && HasPrevious ? $"PREVIOUS RESPONSE · press {RevealShortcut} for the answer to the new question" : "FINAL RESPONSE";

    private void ShowPrevious(DraftSnapshot? d)
    {
        PreviousText = d?.Answer ?? string.Empty;
        HasPrevious = PreviousText.Length > 0;
    }

    // ------------------------------------------------------------------ transcript (right): customer speech only

    /// <summary>One line per customer sentence; the partial transcription updates the last line in place.</summary>
    public ObservableCollection<TranscriptLineViewModel> Transcript { get; }

    public string CustomerName
    {
        get => Settings.Ui.CustomerName;
        set { Settings.Ui.CustomerName = string.IsNullOrWhiteSpace(value) ? "Customer" : value.Trim(); OnPropertyChanged(); }
    }

    public IReadOnlyList<string> Languages { get; } = new[] { "multi", "en", "es", "pt", "fr", "de", "it", "nl", "hi", "ja", "ru" };
    public string Language
    {
        get => Settings.Transcription.Language;
        set { Settings.Transcription.Language = value; OnPropertyChanged(); ShowNotice("Recognition language applies when the next live session starts."); }
    }

    private double _transcriptFontSize;
    public double TranscriptFontSize { get => _transcriptFontSize == 0 ? Settings.Ui.TranscriptFontSize : _transcriptFontSize; set { if (Set(ref _transcriptFontSize, value)) Settings.Ui.TranscriptFontSize = value; } }

    private int _duplicatesBlocked;
    public int DuplicatesBlocked { get => _duplicatesBlocked; private set => Set(ref _duplicatesBlocked, value); }

    /// <summary>Raised for every visible transcript change, partial text included (the view scrolls to the end).</summary>
    public event Action? TranscriptAppended;

    private void OnTranscriptChanged(TranscriptChange c)
    {
        var s = c.Segment;
        // Customer speech only; segments of a cleared conversation never come back (late notifications included).
        if (s is null || s.Speaker != Speaker.Customer || s.Id <= _clearedThroughId) return;
        var withdrawn = c.Kind == TranscriptChangeKind.InterimRemoved || string.IsNullOrWhiteSpace(s.Text);
        if (_lines.TryGetValue(s.Id, out var line))
        {
            if (withdrawn)
            {
                _lines.Remove(s.Id);
                Transcript.Remove(line);
            }
            else line.Update(s);
        }
        else
        {
            if (withdrawn) return;
            line = new TranscriptLineViewModel(s);
            _lines[s.Id] = line;
            Transcript.Add(line);
        }
        TranscriptAppended?.Invoke();
    }

    private void CommitEdit(TranscriptLineViewModel? t)
    {
        if (t is null) return;
        t.IsEditing = false;
        if (!_session.Store.Edit(t.SegmentId, t.EditText)) return;
        ShowNotice("Transcript corrected. Drafts prepared from the old wording are no longer considered current.");
    }

    private void ClearTranscript()
    {
        _lines.Clear();
        Transcript.Clear();
    }

    // ------------------------------------------------------------------ clear entire conversation

    /// <summary>
    /// Clears the transcript, partial text, live and final responses and follow-ups at once, then lets the session
    /// clear its AI context, pending generations and stored records. Capture, recognition and the model keep running.
    /// </summary>
    public async Task ClearConversationAsync()
    {
        _clearedThroughId = Math.Max(_clearedThroughId, _session.Store.LastIssuedId);
        ClearConversationView();
        try
        {
            var through = await _session.ClearConversationAsync();
            // Speech decoded while the engine was clearing belongs to the cleared conversation too.
            _clearedThroughId = Math.Max(_clearedThroughId, through);
            foreach (var stale in Transcript.Where(l => l.SegmentId <= _clearedThroughId).ToList())
            {
                _lines.Remove(stale.SegmentId);
                Transcript.Remove(stale);
            }
            ShowNotice(IsSessionActive ? "Conversation cleared. Still listening." : "Conversation cleared.");
        }
        catch (Exception ex)
        {
            ShowNotice("Could not clear the conversation: " + ex.Message);
        }
    }

    private void ClearConversationView()
    {
        ClearTranscript();
        ShowDraft(null);
        ShowLive(null);
        Analysis = null;
        DuplicatesBlocked = 0;
        ShowPrevious(null);
    }

    // ------------------------------------------------------------------ bottom bar

    public string MeetingTopic
    {
        get => Settings.Prediction.MeetingTopic ?? string.Empty;
        set { Settings.Prediction.MeetingTopic = value; OnPropertyChanged(); }
    }

    public bool AudioProcessingEnabled
    {
        get => _session.CustomerAudioEnabled;
        set { _session.CustomerAudioEnabled = value; OnPropertyChanged(); ShowNotice(value ? "Customer audio processing resumed." : "Customer audio processing paused: nothing is sent for transcription."); }
    }

    public bool MicrophoneEnabled
    {
        get => Settings.Audio.CaptureMicrophone;
        set { _ = _session.SetMicrophoneAsync(value); OnPropertyChanged(); }
    }

    private string _perfText = "—";
    public string PerfText { get => _perfText; private set => Set(ref _perfText, value); }

    public ObservableCollection<PerfRow> PerfRows { get; } = new();
    private string _perfSummary = string.Empty;
    public string PerfSummary { get => _perfSummary; private set => Set(ref _perfSummary, value); }

    public string RevealShortcut => Settings.Hotkeys.Reveal;

    private string? _notice;
    public string? Notice { get => _notice; private set => Set(ref _notice, value); }
    private DispatcherTimer? _noticeTimer;

    public void ShowNotice(string text)
    {
        Notice = text;
        _noticeTimer?.Stop();
        _noticeTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) => { Notice = null; _noticeTimer?.Stop(); }, _ui);
        _noticeTimer.Start();
    }

    private string? _hotkeyWarning;
    public string? HotkeyWarning { get => _hotkeyWarning; set => Set(ref _hotkeyWarning, value); }

    // ------------------------------------------------------------------ commands

    public ICommand RevealCommand { get; }
    public ICommand HideCommand { get; }
    public ICommand RegenerateCommand { get; }
    public ICommand DetailedCommand { get; }
    public ICommand ForceCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand CopyResponseCommand { get; }
    public ICommand CopyFollowUpCommand { get; }
    public ICommand ToggleExpandCommand { get; }
    public ICommand FontUpCommand { get; }
    public ICommand FontDownCommand { get; }
    public ICommand TranscriptFontUpCommand { get; }
    public ICommand TranscriptFontDownCommand { get; }
    public ICommand StartLiveCommand { get; }
    public ICommand StartSimulationCommand { get; }
    public ICommand EndSessionCommand { get; }
    public ICommand CommitEditCommand { get; }
    public ICommand CancelEditCommand { get; }
    public ICommand BeginEditCommand { get; }
    public ICommand ClearConversationCommand { get; }
    public ICommand DeleteSessionCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ZoomResetCommand { get; }
    public ICommand FollowUpFontUpCommand { get; }
    public ICommand FollowUpFontDownCommand { get; }

    public void Send(EngineCommand command)
    {
        if (!_session.Send(command)) ShowNotice("Start a session first (Start live session or Simulation).");
    }

    private static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); } catch { /* clipboard busy */ }
    }

    /// <summary>Raised before a live session starts; the window shows the consent dialog and returns its answer.</summary>
    public Func<bool>? ConfirmConsent { get; set; }

    public async Task StartLiveAsync()
    {
        if (ConfirmConsent is not null && !ConfirmConsent()) return;
        var error = await _session.StartLiveAsync();
        if (error is not null)
        {
            ShowNotice(error);
            return;
        }
        OnSessionStarted();
    }

    public async Task StartSimulationAsync()
    {
        await _session.StartSimulationAsync();
        OnSessionStarted();
        ShowNotice("Simulation running: a scripted customer call with an offline AI. Press F8 when a response is Ready.");
    }

    private void OnSessionStarted()
    {
        ClearTranscript();
        ShowDraft(null);
        ShowLive(null);
        Analysis = null;
        Mode = _session.Mode;
        IsSessionActive = true;
        IsPaused = false;
        _sessionTime.Restart();
        Duration = "00:00:00";
        OnPropertyChanged(nameof(MicrophoneEnabled));
    }

    public async Task EndSessionAsync()
    {
        await _session.StopAsync();
        IsSessionActive = false;
        Mode = SessionMode.Idle;
        _sessionTime.Stop();
        BufferState = BufferState.Listening;
        ShowNotice("AI session ended. Your call is not affected.");
    }

    private async Task DeleteSessionAsync()
    {
        if (MessageBox.Show("Delete the current transcript and all locally stored sessions?", "Delete session data",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (IsSessionActive) await EndSessionAsync();
        _session.Store.Clear();
        _session.Memory.Clear();
        _session.Buffer.Clear();
        ClearTranscript();
        await _session.DeleteAllStoredSessionsAsync();
        ShowNotice("Session data deleted.");
    }

    public void SaveSettings()
    {
        SettingsStore.Save(Settings);
        OnPropertyChanged(nameof(RevealShortcut));
        OnPropertyChanged(nameof(ProfileInitials));
    }

    public void ReloadSettings(Core.Settings.AppSettings settings)
    {
        _session.ApplySettings(settings);
        foreach (var p in new[] { nameof(Settings), nameof(RevealShortcut), nameof(ProfileInitials), nameof(CustomerName), nameof(Language),
                     nameof(MicrophoneEnabled), nameof(MeetingTopic), nameof(TextScale), nameof(TextScaleText),
                     nameof(FollowUpFontSize), nameof(CallModeLabel), nameof(AudioStatusText) })
            OnPropertyChanged(p);
    }

    // ------------------------------------------------------------------ health + perf

    private void OnHealth(string component, string detail, HealthLevel level)
    {
        if (level == HealthLevel.Inactive) _health.Remove(component);
        else _health[component] = (detail, level);
        OnPropertyChanged(nameof(HealthDetails));
        OnPropertyChanged(nameof(AudioStatusText));

        if (_health.Count == 0)
        {
            ConnectionLevel = HealthLevel.Inactive;
            ConnectionText = "Not connected";
            return;
        }
        var worst = _health.Values.Max(v => v.Level);
        ConnectionLevel = worst;
        ConnectionText = worst switch
        {
            HealthLevel.Ok => Mode == SessionMode.Simulation ? "Simulated" : "Connected",
            HealthLevel.Warning => "Reconnecting",
            _ => "Connection error",
        };
    }

    private void OnClock()
    {
        if (IsSessionActive) Duration = _sessionTime.Elapsed.ToString(@"hh\:mm\:ss");
        DuplicatesBlocked = _session.Store.DuplicatesIgnored;

        using var proc = Process.GetCurrentProcess();
        var now = DateTime.UtcNow;
        var cpu = proc.TotalProcessorTime;
        var cpuPct = (cpu - _lastCpu).TotalMilliseconds / Math.Max(1, (now - _lastCpuSample).TotalMilliseconds) / Environment.ProcessorCount * 100;
        _lastCpu = cpu;
        _lastCpuSample = now;
        var ramMb = proc.WorkingSet64 / (1024.0 * 1024.0);

        var m = _session.Metrics;
        var reveal = m.Summarize(MetricNames.RevealLatency);
        var ttft = m.Summarize(MetricNames.AiFirstToken);
        PerfText = $"F8 {(reveal is null ? "—" : $"{reveal.P50:0.0} ms")} · TTFT {(ttft is null ? "—" : $"{ttft.P50:0} ms")} · CPU {cpuPct:0}% · {ramMb:0} MB";

        var rows = m.SummarizeAll().Select(s => new PerfRow(s.Name, s.Count.ToString(), $"{s.P50:0.0}", $"{s.P95:0.0}", $"{s.P99:0.0}")).ToList();
        PerfRows.Clear();
        foreach (var r in rows) PerfRows.Add(r);
        var c = m.Counters;
        var avail = m.BufferAvailabilityRate;
        PerfSummary =
            $"Buffer availability on F8: {(double.IsNaN(avail) ? "—" : avail.ToString("P0"))}\n" +
            $"Requests: {c.GetValueOrDefault(MetricNames.Generations)} · failures: {c.GetValueOrDefault(MetricNames.GenerationFailures)} · invalidated drafts: {c.GetValueOrDefault(MetricNames.Invalidations)}\n" +
            $"Tokens in/out: {c.GetValueOrDefault(MetricNames.InputTokens)}/{c.GetValueOrDefault(MetricNames.OutputTokens)} · cached in: {c.GetValueOrDefault(MetricNames.CachedInputTokens)}\n" +
            $"Duplicate finals blocked: {_session.Store.DuplicatesIgnored} · CPU {cpuPct:0.0}% · RAM {ramMb:0} MB";
    }
}
