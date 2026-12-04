using System.Diagnostics;
using AIVoiceCopilot.Core.AI;

namespace AIVoiceCopilot.Core.Responses;

public enum BufferState
{
    Listening,
    Analyzing,
    Generating,
    Ready,
    Invalidated,
    Published,
    Failed,
}

public enum RevealOutcome
{
    /// <summary>A complete, valid response was already prepared and has been shown instantly.</summary>
    Ready,
    /// <summary>A valid response is still streaming; it is now visible and continues to stream.</summary>
    Streaming,
    /// <summary>A response that was hidden with F11 has been shown again.</summary>
    Reshown,
    /// <summary>No valid response exists for the current turn.</summary>
    Nothing,
}

/// <summary>Immutable view of a draft, safe to hand to the UI thread.</summary>
public sealed record DraftSnapshot(
    long DraftId,
    long TurnId,
    BufferState State,
    ResponseKind Kind,
    string Answer,
    IReadOnlyList<string> FollowUps,
    bool IsComplete,
    string? Model,
    ModelTier Tier,
    string? Error,
    long BasisRevision,
    string BasisText);

public sealed class ResponseDraft
{
    internal ResponseDraft() { }

    public required long Id { get; init; }
    public required long TurnId { get; init; }
    public required ResponseKind Kind { get; init; }
    public required string BasisText { get; init; }
    public required long BasisRevision { get; init; }
    public required string Model { get; init; }
    public required ModelTier Tier { get; init; }
    public long CreatedTimestamp { get; } = Stopwatch.GetTimestamp();
    public long FirstTokenTimestamp { get; internal set; }
    public long CompletedTimestamp { get; internal set; }
    public BufferState State { get; internal set; } = BufferState.Generating;
    public ParsedResponse Parsed { get; internal set; } = new(string.Empty, null, null, false);
    public string? Error { get; internal set; }
    public bool RevealRequested { get; internal set; }

    /// <summary>Timestamp of the F8 press still waiting for this draft's first answer text (0 = none).</summary>
    internal long RevealPressedAt;
    internal CancellationTokenSource Cts { get; } = new();
    public CancellationToken Token => Cts.Token;

    internal DraftSnapshot Snapshot() => new(Id, TurnId, State, Kind, Parsed.Answer, Parsed.FollowUps,
        State is BufferState.Ready or BufferState.Published && Parsed.IsValid, Model, Tier, Error, BasisRevision, BasisText);
}

/// <summary>
/// RAM-only buffer of prepared responses.
/// <para>
/// Content never leaves the buffer until <see cref="TryReveal"/> succeeds: <see cref="StateChanged"/> carries
/// state only, and <see cref="RevealedChanged"/> (the only event with text) fires exclusively for revealed drafts.
/// Every draft is bound to the transcript turn and customer revision it was generated from; the caller supplies
/// a validity check at reveal time so an outdated draft can never be shown.
/// </para>
/// </summary>
public sealed class ResponseBuffer
{
    private readonly object _gate = new();
    private ResponseDraft? _current;
    private ResponseDraft? _revealed;
    private DraftSnapshot? _previous;
    private long _nextId = 1;
    private BufferState _state = BufferState.Listening;

    /// <summary>State of the buffer (state only, never content).</summary>
    public event Action<BufferState>? StateChanged;

    /// <summary>Visible content changed. <c>null</c> means nothing is visible.</summary>
    public event Action<DraftSnapshot?>? RevealedChanged;

    /// <summary>
    /// Live draft: the response being prepared right now for the current turn, streamed as it is written and shown
    /// as a preview while the customer speaks. It may become outdated; only <see cref="TryReveal"/> publishes a final
    /// response, and only while it still matches the conversation. <c>null</c> means there is no draft.
    /// </summary>
    public event Action<DraftSnapshot?>? LiveChanged;

    public BufferState State { get { lock (_gate) return _state; } }

    public DraftSnapshot? Current { get { lock (_gate) return _current?.Snapshot(); } }

    public DraftSnapshot? Revealed { get { lock (_gate) return _revealed?.Snapshot(); } }

    /// <summary>
    /// The previously revealed answer, kept readable (marked "Previous response") after a new inquiry made it outdated.
    /// It is never revealed again and never counts as the answer to the current inquiry.
    /// </summary>
    public DraftSnapshot? Previous { get { lock (_gate) return _previous; } }

    /// <summary>The previous response changed (<c>null</c>: none is shown).</summary>
    public event Action<DraftSnapshot?>? PreviousChanged;

    /// <summary>Starts a new draft, cancelling any unrevealed draft in progress.</summary>
    public ResponseDraft Begin(ResponseKind kind, long turnId, string basisText, long basisRevision, string model,
        ModelTier tier, bool revealWhenAvailable)
    {
        ResponseDraft draft;
        DraftSnapshot? visible = null;
        var droppedPrevious = false;
        lock (_gate)
        {
            // A published answer that is still streaming keeps streaming when a new hidden draft starts: F8 already
            // put it on screen, and only another F8 replaces it.
            if (!(_current is { RevealRequested: true } && !revealWhenAvailable)) CancelCurrentLocked(BufferState.Invalidated);
            draft = new ResponseDraft
            {
                Id = _nextId++, TurnId = turnId, Kind = kind, BasisText = basisText, BasisRevision = basisRevision,
                Model = model, Tier = tier, RevealRequested = revealWhenAvailable,
            };
            _current = draft;
            if (revealWhenAvailable)
            {
                _revealed = draft;
                visible = draft.Snapshot();
                droppedPrevious = TakePreviousLocked();
            }
        }
        SetState(BufferState.Generating);
        LiveChanged?.Invoke(draft.Snapshot());
        if (droppedPrevious) PreviousChanged?.Invoke(null);
        if (visible is not null) RevealedChanged?.Invoke(visible);
        return draft;
    }

    /// <summary>Applies streamed content. Ignored if the draft has been superseded or cancelled.</summary>
    public void Update(ResponseDraft draft, ParsedResponse parsed)
    {
        DraftSnapshot? visible = null, live = null;
        lock (_gate)
        {
            if (!IsLiveLocked(draft)) return;
            if (draft.FirstTokenTimestamp == 0 && parsed.Answer.Length > 0) draft.FirstTokenTimestamp = Stopwatch.GetTimestamp();
            draft.Parsed = parsed;
            if (ReferenceEquals(draft, _revealed)) visible = draft.Snapshot();
            if (ReferenceEquals(draft, _current)) live = visible ?? draft.Snapshot();
        }
        if (live is not null) LiveChanged?.Invoke(live);
        if (visible is not null) RevealedChanged?.Invoke(visible);
    }

    public void Complete(ResponseDraft draft, ParsedResponse parsed)
    {
        DraftSnapshot? visible = null;
        BufferState newState;
        bool isCurrent;
        lock (_gate)
        {
            if (!IsLiveLocked(draft)) return;
            draft.Parsed = parsed;
            draft.CompletedTimestamp = Stopwatch.GetTimestamp();
            if (!parsed.IsValid)
            {
                draft.State = BufferState.Failed;
                draft.Error = "The model response did not contain an answer and exactly two follow-up questions.";
            }
            else
            {
                draft.State = draft.RevealRequested ? BufferState.Published : BufferState.Ready;
            }
            newState = draft.State;
            isCurrent = ReferenceEquals(draft, _current);
            if (ReferenceEquals(draft, _revealed)) visible = draft.Snapshot();
        }
        if (isCurrent) SetState(newState);
        if (isCurrent) LiveChanged?.Invoke(draft.Snapshot());
        if (visible is not null) RevealedChanged?.Invoke(visible);
    }

    public void Fail(ResponseDraft draft, string error)
    {
        DraftSnapshot? visible = null;
        bool isCurrent;
        lock (_gate)
        {
            if (!IsLiveLocked(draft)) return;
            draft.State = BufferState.Failed;
            draft.Error = error;
            draft.CompletedTimestamp = Stopwatch.GetTimestamp();
            isCurrent = ReferenceEquals(draft, _current);
            if (ReferenceEquals(draft, _revealed)) visible = draft.Snapshot();
        }
        if (isCurrent) SetState(BufferState.Failed);
        if (isCurrent) LiveChanged?.Invoke(draft.Snapshot());
        if (visible is not null) RevealedChanged?.Invoke(visible);
    }

    /// <summary>Marks the current unrevealed draft stale and cancels its request. Returns true if something was invalidated.</summary>
    public bool Invalidate()
    {
        bool invalidated;
        DraftSnapshot? stale = null;
        lock (_gate)
        {
            invalidated = _current is not null && !_current.RevealRequested &&
                          _current.State is BufferState.Generating or BufferState.Ready;
            if (invalidated)
            {
                CancelCurrentLocked(BufferState.Invalidated);
                stale = _current!.Snapshot();
            }
        }
        if (invalidated) SetState(BufferState.Invalidated);
        if (stale is not null) LiveChanged?.Invoke(stale);
        return invalidated;
    }

    /// <summary>
    /// Publication event (F8). Never starts a request: it reveals what is already prepared, if
    /// <paramref name="isStillValid"/> confirms the draft matches the current conversation.
    /// </summary>
    public RevealOutcome TryReveal(Func<ResponseDraft, bool> isStillValid, out DraftSnapshot? shown)
    {
        RevealOutcome outcome;
        shown = null;
        var droppedPrevious = false;
        lock (_gate)
        {
            var d = _current;
            if (d is null || !isStillValid(d))
            {
                return RevealOutcome.Nothing;
            }

            switch (d.State)
            {
                case BufferState.Ready:
                    d.State = BufferState.Published;
                    d.RevealRequested = true;
                    outcome = RevealOutcome.Ready;
                    break;
                case BufferState.Generating:
                    d.RevealRequested = true;
                    outcome = RevealOutcome.Streaming;
                    break;
                case BufferState.Published when !ReferenceEquals(_revealed, d):
                    outcome = RevealOutcome.Reshown;
                    break;
                case BufferState.Published:
                    outcome = RevealOutcome.Reshown;
                    break;
                default:
                    return RevealOutcome.Nothing;
            }

            _revealed = d;
            shown = d.Snapshot();
            droppedPrevious = TakePreviousLocked();
        }

        if (outcome == RevealOutcome.Ready) SetState(BufferState.Published);
        if (droppedPrevious) PreviousChanged?.Invoke(null);
        RevealedChanged?.Invoke(shown);
        return outcome;
    }

    /// <summary>F11: hides visible content. The draft stays in RAM so F8 can show it again.</summary>
    public void Hide()
    {
        bool changed;
        bool hidPrevious;
        lock (_gate)
        {
            changed = _revealed is not null;
            _revealed = null;
            hidPrevious = TakePreviousLocked();
        }
        if (changed) RevealedChanged?.Invoke(null);
        if (hidPrevious) PreviousChanged?.Invoke(null);
    }

    /// <summary>
    /// F8 found the current draft still generating. Returns true when answer text is already visible; otherwise the
    /// press time is kept so the first answer words record F8 → first visible text.
    /// </summary>
    internal bool MarkRevealPressed(long pressedAt)
    {
        lock (_gate)
        {
            var d = _current;
            if (d is null) return false;
            if (d.Parsed.Answer.Length > 0) return true;
            d.RevealPressedAt = pressedAt;
            return false;
        }
    }

    /// <summary>
    /// A new customer turn started: drop unrevealed work and go back to listening. Revealed content stays visible
    /// until the new turn's first draft starts (<see cref="RetireRevealed"/>), so a short "mm-hmm" does not hide it.
    /// </summary>
    public void BeginNewTurn()
    {
        lock (_gate)
        {
            if (_current is not null && !_current.RevealRequested) CancelCurrentLocked(BufferState.Invalidated);
            _current = null;
        }
        SetState(BufferState.Listening);
        LiveChanged?.Invoke(null);
    }

    public void SetAnalyzing()
    {
        lock (_gate)
        {
            if (_current is not null && _current.State is BufferState.Generating or BufferState.Ready) return;
        }
        SetState(BufferState.Analyzing);
    }

    public void SetListening()
    {
        lock (_gate)
        {
            if (_current is not null && _current.State is BufferState.Generating or BufferState.Ready) return;
        }
        SetState(BufferState.Listening);
    }

    /// <summary>
    /// A new customer inquiry made the published answer outdated: it leaves the final response (and stops if it is
    /// still streaming, so the new answer gets the CPU) but stays readable as <see cref="Previous"/>. Only a new F8
    /// shows the answer to the new inquiry. Returns true if a revealed answer was retired.
    /// </summary>
    public bool RetireRevealed()
    {
        DraftSnapshot? previous;
        lock (_gate)
        {
            var d = _revealed;
            if (d is null) return false;
            if (d.State == BufferState.Generating)
            {
                d.State = BufferState.Invalidated;
                try { d.Cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            previous = _previous = d.Snapshot() is { Answer.Length: > 0 } s ? s : _previous;
            _revealed = null;
        }
        RevealedChanged?.Invoke(null);
        PreviousChanged?.Invoke(previous);
        return true;
    }

    /// <summary>Clears everything (Clear conversation, new session): every draft is stopped, nothing stays visible.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            CancelCurrentLocked(BufferState.Invalidated);
            if (_revealed is { State: BufferState.Generating } r && !ReferenceEquals(r, _current))
            {
                r.State = BufferState.Invalidated;
                try { r.Cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            _current = null;
            _revealed = null;
            _previous = null;
        }
        SetState(BufferState.Listening);
        LiveChanged?.Invoke(null);
        RevealedChanged?.Invoke(null);
        PreviousChanged?.Invoke(null);
    }

    private bool TakePreviousLocked()
    {
        if (_previous is null) return false;
        _previous = null;
        return true;
    }

    /// <summary>A draft accepts content while generating and either current or visible.</summary>
    private bool IsLiveLocked(ResponseDraft draft) =>
        draft.State == BufferState.Generating && (ReferenceEquals(draft, _current) || ReferenceEquals(draft, _revealed));

    private void CancelCurrentLocked(BufferState terminalState)
    {
        var d = _current;
        if (d is null) return;
        if (d.State is BufferState.Generating or BufferState.Ready)
        {
            d.State = terminalState;
            try { d.Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void SetState(BufferState state)
    {
        lock (_gate)
        {
            if (_state == state) return;
            _state = state;
        }
        StateChanged?.Invoke(state);
    }
}
