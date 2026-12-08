using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Knowledge;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Prediction;

public sealed class PredictionSettings
{
    /// <summary>Generate automatically ahead of F8. When false, generation starts only on F8/Ctrl+F8.</summary>
    public bool SpeculativeGeneration { get; set; } = true;

    /// <summary>End-of-turn score at which a speculative draft starts after the debounce period.</summary>
    public double SpeculativeThreshold { get; set; } = 0.45;

    /// <summary>End-of-turn score at which a draft starts immediately, without waiting for the debounce.</summary>
    public double CommitThreshold { get; set; } = 0.75;

    public int MinWords { get; set; } = 3;

    /// <summary>Quiet time on the transcript before a speculative draft starts below <see cref="CommitThreshold"/>.</summary>
    public int DebounceMs { get; set; } = 100;

    /// <summary>Minimum spacing between restarts caused by new customer content (caps API churn).</summary>
    public int MinRestartIntervalMs { get; set; } = 150;

    /// <summary>
    /// Live drafting: start writing a response while the customer is still talking (not only at the end of their
    /// turn) and refresh it as they add information. The draft is shown as a live preview; F8 publishes the final one.
    /// </summary>
    public bool LiveDrafting { get; set; } = true;

    /// <summary>
    /// Adaptive start of live drafting: once the customer has asked something or given a concrete signal (question,
    /// request, concern, budget, timeline, technology), a draft starts after <see cref="LiveMinWordsMin"/> words;
    /// otherwise it waits for <see cref="LiveMinWordsMax"/> words, so small talk does not trigger requests.
    /// </summary>
    public int LiveMinWordsMin { get; set; } = 4;

    /// <inheritdoc cref="LiveMinWordsMin"/>
    public int LiveMinWordsMax { get; set; } = 7;

    /// <summary>
    /// Restart a draft only when new customer speech changes the meaning of the inquiry
    /// (<see cref="BasisComparer.ChangesMeaning"/>). When false, any two new content words restart it (0.2 behaviour).
    /// </summary>
    public bool SemanticRestart { get; set; } = true;

    /// <summary>
    /// While the customer is still talking, let a running live draft finish its spoken answer before a newer draft
    /// replaces it (instead of cancelling it on every change of meaning). Gives live text during speech on slow CPUs.
    /// </summary>
    public bool RollingLiveDrafts { get; set; } = true;

    /// <summary>Customer silence (without an end-of-speech marker) still counted as speaking for rolling drafts.</summary>
    public int SpeakingGraceMs { get; set; } = 1200;

    /// <summary>Audio pause after which the customer counts as no longer speaking (when the audio signal is available).</summary>
    public int VoicePauseMs { get; set; } = 600;

    /// <summary>Spoken answer length (operating mode). Adaptive: short for simple questions, longer for complex ones.</summary>
    public Settings.ResponseLength ResponseLength { get; set; } = Settings.ResponseLength.Adaptive;

    /// <summary>
    /// Legacy 0.2 behaviour, used only when <see cref="SemanticRestart"/> is false: while the customer is mid-sentence,
    /// drafts restart at most this often (0.2.0 used 1800 ms). Kept for before/after benchmarks.
    /// </summary>
    public int FixedRefreshIntervalMs { get; set; }

    /// <summary>Customer silence after which new customer speech starts a new turn.</summary>
    public int TurnGapMs { get; set; } = 8000;

    /// <summary>New content words needed before a prepared draft is considered stale.</summary>
    public int MinNewContentTokens { get; set; } = 2;

    /// <summary>Use the user's own (consented) speech to understand the conversation. It is never shown by default.</summary>
    public bool UseUserSpeechForContext { get; set; } = true;

    public string? MeetingTopic { get; set; }
    public string? UserProfile { get; set; }
    public string ResponseLanguage { get; set; } = "auto";
}

public enum EngineCommand
{
    Reveal,
    Detailed,
    Alternative,
    Hide,
    Force,
    TogglePause,
}

/// <summary>
/// The predictive intelligence engine.
/// <para>
/// All transcript updates and commands flow through one bounded channel and are handled by a single consumer, so
/// turn state needs no locks and events are processed in order. AI requests run concurrently on the thread pool and
/// write into the <see cref="ResponseBuffer"/>, which is the only shared structure.
/// </para>
/// <para>Principle: begin reasoning early, reveal only on request (F8), never reveal stale content.</para>
/// </summary>
public sealed partial class PredictiveEngine : IAsyncDisposable
{
    private abstract record Input;
    private sealed record UpdateInput(TranscriptUpdate Update) : Input;
    private sealed record CommandInput(EngineCommand Command, long Timestamp) : Input;
    private sealed record TickInput : Input;

    private readonly TranscriptStore _store;
    private readonly ResponseBuffer _buffer;
    private readonly ConversationMemory _memory;
    private readonly Func<IAiProvider> _providerFactory;
    private readonly AiSettings _ai;
    private readonly PredictionSettings _settings;
    private readonly LatencyMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly Channel<Input> _inputs;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly Task _ticker;

    private KnowledgeBase? _knowledge;
    private string _knowledgeQuery = string.Empty;
    private IReadOnlyList<KnowledgeHit> _knowledgeHits = Array.Empty<KnowledgeHit>();

    // Turn state (touched only by the consumer loop).
    private long _turnId = 1;
    private long _turnStartFinalId;
    private long _lastCustomerActivity;
    private long _lastTranscriptChange;
    private long _lastGenerationStart; // 0 = no generation yet

    private double MsSinceLastGeneration() =>
        _lastGenerationStart == 0 ? double.MaxValue : _time.GetElapsedTime(_lastGenerationStart).TotalMilliseconds;
    private bool _lastSpeechFinal;
    private bool _turnRevealed;
    private bool _userRespondedInTurn;
    private readonly StringBuilder _userSpeechInTurn = new();
    private string _lastTurnText = string.Empty;
    private string _failedBasis = string.Empty;
    private int _failuresForBasis;
    private bool _paused;

    public PredictiveEngine(
        TranscriptStore store,
        ResponseBuffer buffer,
        ConversationMemory memory,
        Func<IAiProvider> providerFactory,
        AiSettings ai,
        PredictionSettings settings,
        LatencyMetrics? metrics = null,
        TimeProvider? time = null,
        TimeSpan? tickInterval = null)
    {
        _store = store;
        _buffer = buffer;
        _memory = memory;
        _providerFactory = providerFactory;
        _ai = ai;
        _settings = settings;
        _metrics = metrics ?? LatencyMetrics.Shared;
        _time = time ?? TimeProvider.System;
        _inputs = Channel.CreateBounded<Input>(new BoundedChannelOptions(2048)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _lastCustomerActivity = _lastTranscriptChange = _time.GetTimestamp();
        _loop = Task.Run(RunAsync);
        _ticker = tickInterval == TimeSpan.Zero ? Task.CompletedTask : Task.Run(() => TickAsync(tickInterval ?? TimeSpan.FromMilliseconds(100)));
    }

    public event Action<TurnAnalysis>? AnalysisUpdated;
    public event Action<bool>? PausedChanged;
    public event Action<string>? Notice;

    public bool IsPaused => _paused;
    public long TurnId => Interlocked.Read(ref _turnId);

    /// <summary>Exact timestamps of every pipeline step per customer turn (diagnostics and benchmarks).</summary>
    public TurnTimeline Timeline { get; } = new();

    private long _speechOnset;

    /// <summary>
    /// Called from the audio path when customer speech starts after a pause (any thread, cheap). The timestamp is
    /// attached to the turn that the following transcript opens.
    /// </summary>
    public void MarkCustomerSpeechStart(long? timestamp = null) => Interlocked.Exchange(ref _speechOnset, timestamp ?? Stopwatch.GetTimestamp());

    private long _lastCustomerVoice;

    /// <summary>
    /// Called from the audio path for every customer chunk above the speech threshold (any thread, cheap). Tells the
    /// engine in real time that the customer is still talking: the transcript lags the audio by 1–3 s, so without it
    /// rolling live drafts kept waiting after the customer had stopped and F8 found an outdated draft.
    /// </summary>
    public void MarkCustomerVoice(long? timestamp = null) => Interlocked.Exchange(ref _lastCustomerVoice, timestamp ?? Stopwatch.GetTimestamp());
    public ResponseBuffer Buffer => _buffer;
    public TranscriptStore Store => _store;
    public ConversationMemory Memory => _memory;

    public void SetKnowledgeBase(KnowledgeBase? kb)
    {
        _knowledge = kb;
        _knowledgeQuery = string.Empty;
        _knowledgeHits = Array.Empty<KnowledgeHit>();
    }

    /// <summary>Called by transcription providers. Applies backpressure instead of dropping final text.</summary>
    public ValueTask PostAsync(TranscriptUpdate update, CancellationToken ct = default) =>
        _inputs.Writer.WriteAsync(new UpdateInput(update), ct);

    /// <summary>Hotkey/UI commands. The press timestamp is used to measure reveal latency.</summary>
    public bool Send(EngineCommand command) =>
        _inputs.Writer.TryWrite(new CommandInput(command, Stopwatch.GetTimestamp()));

    /// <summary>Forces an evaluation (used by tests with a manual clock).</summary>
    public bool Tick() => _inputs.Writer.TryWrite(new TickInput());

    /// <summary>Waits until all inputs posted so far have been processed.</summary>
    public async Task FlushAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _inputs.Writer.WriteAsync(new FlushInput(tcs));
        await tcs.Task;
    }

    private sealed record FlushInput(TaskCompletionSource Done) : Input;

    private async Task TickAsync(TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
                _inputs.Writer.TryWrite(new TickInput());
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunAsync()
    {
        try
        {
            await foreach (var input in _inputs.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    switch (input)
                    {
                        case UpdateInput u: HandleUpdate(u.Update); break;
                        case CommandInput c: HandleCommand(c.Command, c.Timestamp); break;
                        case TickInput: Evaluate(fromTick: true); break;
                        case FlushInput f: f.Done.TrySetResult(); break;
                        case ResetInput r: ResetSession(); r.Done.TrySetResult(); break;
                        case ClearInput c: c.Done.TrySetResult(ClearConversation(c.AudioBoundary, c.Generation)); break;
                    }
                }
                // Only the engine's own shutdown may end the loop. Before 0.5, an OperationCanceledException thrown inside a
                // handler (not a shutdown) escaped to the outer catch and silently ended the loop: every later customer
                // message queued forever (seen once in a Text-mode benchmark under heavy CPU load).
                catch (Exception ex) when (!(ex is OperationCanceledException && _cts.IsCancellationRequested))
                {
                    Notice?.Invoke($"Engine error ({ex.GetType().Name}): {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---------------------------------------------------------------- transcript handling

    private void HandleUpdate(TranscriptUpdate u)
    {
        // After "Clear conversation": recognition of audio captured before the clear (an utterance that started
        // earlier, or buffered audio decoded late) must not bring deleted words back.
        // Updates stamped with the current conversation generation come from a recogniser that restarted exactly at
        // the boundary: always new speech.
        if (u.Generation < _generation && _audioBoundary.TryGetValue(u.Speaker, out var boundary) && u.Start + ClearTolerance < boundary) return;

        if (u.Speaker == Speaker.Customer && !string.IsNullOrWhiteSpace(u.Text))
        {
            if (ShouldStartNewTurn()) StartNewTurn();
        }

        var change = _store.Apply(u);
        if (u.Speaker == Speaker.Customer && !string.IsNullOrWhiteSpace(u.Text) && change.Kind != TranscriptChangeKind.DuplicateIgnored)
        {
            var onset = Interlocked.Read(ref _speechOnset);
            if (onset != 0 && !Timeline.Has(_turnId, TimelineEvent.FirstCustomerAudio))
                Timeline.Record(_turnId, TimelineEvent.FirstCustomerAudio, timestamp: onset);
            Timeline.Record(_turnId, TimelineEvent.FirstPartialTranscript);
            Timeline.Record(_turnId, TimelineEvent.TranscriptRevision, detail: (u.IsFinal ? "final: " : "interim: ") + Tail(u.Text));
        }
        if (change.Kind == TranscriptChangeKind.DuplicateIgnored)
        {
            if (u.IsFinal) _metrics.Increment(MetricNames.DuplicatesIgnored);
            return;
        }
        if (change.Kind == TranscriptChangeKind.EmptyIgnored)
        {
            // Text-less end-of-speech marker (an empty final after a pause): raises the end-of-turn score.
            if (u.Speaker == Speaker.Customer && u.SpeechFinal)
            {
                _lastSpeechFinal = true;
                Evaluate(fromTick: false);
            }
            return;
        }

        var now = _time.GetTimestamp();
        if (u.Speaker == Speaker.Customer)
        {
            _lastCustomerActivity = now;
            _lastTranscriptChange = now;
            if (u.SpeechFinal) _lastSpeechFinal = true;
            else if (!u.IsFinal) _lastSpeechFinal = false;
            Evaluate(fromTick: false);
        }
        else if (u.IsFinal && _settings.UseUserSpeechForContext)
        {
            // The user speaking after the customer means the user is answering: the next customer speech is a new turn.
            if (CurrentTurnText().Length > 0) _userRespondedInTurn = true;
            if (_userSpeechInTurn.Length > 0) _userSpeechInTurn.Append(' ');
            _userSpeechInTurn.Append(u.Text.Trim());
        }
    }

    private bool ShouldStartNewTurn()
    {
        if (CurrentTurnTextFinalsOnly().Length == 0) return false;
        // F8 is a publication event, not a conversation boundary: only the user speaking (when their consented
        // microphone is used for context) or a pause ends the customer's turn.
        if (_userRespondedInTurn) return true;
        return _time.GetElapsedTime(_lastCustomerActivity).TotalMilliseconds >= _settings.TurnGapMs;
    }

    private void StartNewTurn()
    {
        var text = CurrentTurnText();
        var revealed = _buffer.Revealed;
        var answer = revealed is not null && revealed.TurnId == _turnId ? revealed.Answer : null;
        _memory.AddTurn(text, answer, _userSpeechInTurn.Length > 0 ? _userSpeechInTurn.ToString() : null,
            answered: _turnRevealed || _userRespondedInTurn);
        _lastTurnText = text;

        Interlocked.Increment(ref _turnId);
        _turnStartFinalId = _store.LastFinalId;
        _turnRevealed = false;
        _userRespondedInTurn = false;
        _userSpeechInTurn.Clear();
        _failuresForBasis = 0;
        _failedBasis = string.Empty;
        _buffer.BeginNewTurn();
    }

    private string CurrentTurnTextFinalsOnly()
    {
        var finals = _store.GetFinalsAfter(_turnStartFinalId, Speaker.Customer);
        return finals.Count == 0 ? string.Empty : string.Join(' ', finals.Select(f => f.Text));
    }

    /// <summary>Customer text of the current turn: finals since the turn began plus the live interim.</summary>
    public string CurrentTurnText()
    {
        var finals = CurrentTurnTextFinalsOnly();
        var interim = _store.GetInterim(Speaker.Customer)?.Text;
        if (string.IsNullOrEmpty(interim)) return finals;
        return finals.Length == 0 ? interim : finals + " " + interim;
    }

    // ---------------------------------------------------------------- prediction

    /// <summary>Whether a draft built on <paramref name="basis"/> no longer fits the current turn text.</summary>
    private bool IsOutdated(string basis, string text) =>
        _settings.SemanticRestart
            ? BasisComparer.ChangesMeaning(basis, text)
            : BasisComparer.IsMaterialChange(basis, text, _settings.MinNewContentTokens);

    /// <summary>Adaptive live-draft start: fewer words once the customer is clearly asking or giving specifics.</summary>
    private int LiveStartWords(TurnAnalysis analysis)
    {
        var lo = Math.Max(1, _settings.LiveMinWordsMin);
        var hi = Math.Max(lo, _settings.LiveMinWordsMax);
        var purposeful = analysis.LooksLikeQuestion ||
                         analysis.Intent is InquiryIntent.Question or InquiryIntent.Request or InquiryIntent.Concern ||
                         AIVoiceCopilot.Core.Memory.ConversationMemory.ExtractSignals(analysis.Text).Count > 0;
        return purposeful ? lo : hi;
    }

    /// <summary>
    /// The customer is still talking. With the audio signal (<see cref="MarkCustomerVoice"/>): voice heard within
    /// <see cref="PredictionSettings.VoicePauseMs"/>. Without it (text input, tests): mid-utterance in the transcript or
    /// a transcript change within <see cref="PredictionSettings.SpeakingGraceMs"/>.
    /// </summary>
    private bool CustomerStillSpeaking(bool midUtterance, double silenceMs)
    {
        var voice = Interlocked.Read(ref _lastCustomerVoice);
        if (voice != 0) return Stopwatch.GetElapsedTime(voice).TotalMilliseconds < _settings.VoicePauseMs;
        return midUtterance || (!_lastSpeechFinal && silenceMs < _settings.SpeakingGraceMs);
    }

    private void Evaluate(bool fromTick)
    {
        if (_paused) return;
        var text = CurrentTurnText();
        if (text.Length == 0)
        {
            if (!fromTick) _buffer.SetListening();
            return;
        }

        var silenceMs = _time.GetElapsedTime(_lastCustomerActivity).TotalMilliseconds;
        var midUtterance = _store.GetInterim(Speaker.Customer) is not null && !_lastSpeechFinal;
        var analysis = TurnAnalyzer.Analyze(text, silenceMs, _lastSpeechFinal, midUtterance);
        if (!fromTick || silenceMs < 3000) AnalysisUpdated?.Invoke(analysis);
        if (analysis.Intent != InquiryIntent.Unknown) Timeline.Record(_turnId, TimelineEvent.IntentDetected, detail: analysis.Intent.ToString());

        PrefetchKnowledge(text);

        var current = _buffer.Current;
        var draftForTurn = current is not null && current.TurnId == _turnId &&
                           current.State is BufferState.Generating or BufferState.Ready or BufferState.Published;

        var restartInterval = !_settings.SemanticRestart && _settings.LiveDrafting && midUtterance
            ? Math.Max(_settings.MinRestartIntervalMs, _settings.FixedRefreshIntervalMs)
            : _settings.MinRestartIntervalMs;

        if (draftForTurn)
        {
            // Restart only when the new speech changes what a good answer would say. Elaborations keep the current
            // draft running, so a slow local model gets to finish it (no fixed-interval restarts).
            if (!IsOutdated(current!.BasisText, text)) return;

            if (current.State == BufferState.Published)
            {
                // F8 is a publication event, not a turn boundary: the customer kept talking and changed the meaning,
                // so prepare an updated answer in the background. The published one stays on screen until F8.
                if (MsSinceLastGeneration() < restartInterval) return;
            }
            else
            {
                // 0.5.3 rolling live drafts: while the customer is still talking, a running draft is not replaced
                // until it has written its spoken answer. Before, every change of meaning cancelled it; the engine
                // cannot stop a request while it reads the prompt, so each restart cost ~4 s and 17 of 23 drafts in
                // the 0.5.2 Voice Call run were cancelled before their first sentence (no live text during speech).
                // Now the live panel shows an answer to what was said so far, and the next draft starts on the
                // latest words as soon as it is written. Once the customer stops, outdated drafts restart at once.
                if (_settings.RollingLiveDrafts && current.State == BufferState.Generating &&
                    CustomerStillSpeaking(midUtterance, silenceMs) && current.FollowUps.Count == 0)
                    return;
                if (MsSinceLastGeneration() < restartInterval)
                {
                    // The outdated preview stays visible (dimmed) until the restart a tick later; F8 never publishes
                    // it, because reveal re-checks the draft against the current conversation.
                    return;
                }
                if (_buffer.Invalidate()) _metrics.Increment(MetricNames.Invalidations);
            }
        }

        if (!_settings.SpeculativeGeneration) { _buffer.SetAnalyzing(); return; }
        if (analysis.WordCount < _settings.MinWords && analysis.Intent != InquiryIntent.Greeting) { _buffer.SetAnalyzing(); return; }
        if (text == _failedBasis && _failuresForBasis >= 2) return;
        if (MsSinceLastGeneration() < restartInterval) return;

        var quietMs = _time.GetElapsedTime(_lastTranscriptChange).TotalMilliseconds;
        var start = analysis.EndOfTurnScore >= _settings.CommitThreshold ||
                    (analysis.EndOfTurnScore >= _settings.SpeculativeThreshold && quietMs >= _settings.DebounceMs) ||
                    (_settings.LiveDrafting && analysis.WordCount >= LiveStartWords(analysis));
        if (start)
        {
            _metrics.Record(MetricNames.EndOfTurn, silenceMs);
            StartGeneration(ResponseKind.Standard, text, analysis, reveal: false);
        }
        else
        {
            _buffer.SetAnalyzing();
        }
    }

    private void PrefetchKnowledge(string text)
    {
        if (_knowledge is null || _knowledge.ChunkCount == 0) return;
        if (TextNormalizer_Similar(text, _knowledgeQuery)) return;
        _knowledgeQuery = text;
        _knowledgeHits = _knowledge.Search(text, top: 3);
    }

    private static string Tail(string text) => text.Length <= 60 ? text : "…" + text[^59..];

    private static bool TextNormalizer_Similar(string a, string b) =>
        b.Length > 0 && Text.TextNormalizer.NewContentTokens(b, a).Count < 2;

    private ResponseDraft StartGeneration(ResponseKind kind, string basis, TurnAnalysis analysis, bool reveal)
    {
        var tier = ModelRouter.ChooseTier(_ai, kind, analysis);
        var model = ModelRouter.ModelFor(_ai, tier);
        string? previousAnswer = kind == ResponseKind.Alternative ? _buffer.Revealed?.Answer ?? _buffer.Current?.Answer : null;
        if (_knowledge is not null) PrefetchKnowledge(basis);

        var prompt = PromptBuilder.BuildUserPrompt(new PromptInput(
            basis, analysis, kind, _settings.MeetingTopic, _settings.UserProfile, _settings.ResponseLanguage,
            _memory.BuildContext(), _knowledgeHits, previousAnswer, _settings.ResponseLength));
        var compact = _ai.Provider == AiProviderKind.LocalEngine && !(tier == ModelTier.Strong && _ai.CloudConfigured);
        var request = new AiRequest(PromptBuilder.SystemPromptFor(compact), prompt, model, tier, PromptBuilder.MaxTokensFor(kind, analysis.Complexity, _settings.ResponseLength));

        // The first draft of a new inquiry (new turn) makes the published answer the previous response: it stays
        // readable, marked as previous, and the new answer appears only on a new F8 (never automatically). Late words
        // of the same inquiry (a transcript catching up after F8) keep the published answer on screen; the updated
        // answer is prepared in the background for the next F8.
        if (!reveal && _buffer.Revealed is { } shownNow && shownNow.TurnId != _turnId && _buffer.RetireRevealed())
            Timeline.Record(_turnId, TimelineEvent.DraftCancelled, detail: "published answer moved to previous: new inquiry");

        var draft = _buffer.Begin(kind, _turnId, basis, _store.CustomerRevision, model, tier, reveal);
        _lastGenerationStart = _time.GetTimestamp();
        if (reveal) _turnRevealed = true;
        _metrics.Increment(MetricNames.Generations);

        Timeline.Record(draft.TurnId, TimelineEvent.DraftStarted, draft.Id, $"{analysis.WordCount} words, {request.MaxOutputTokens} max tokens{(reveal ? ", on F8" : "")}");
        // 0.5.2: the answers already suggested in this call (the conversation log shows them to the model, which reused
        // them for unrelated turns); the guard removes sentences copied from them.
        var earlier = _memory.Turns.Select(t => t.SuggestedAnswer).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a!).TakeLast(6).ToArray();
        _ = Task.Run(() => RunGenerationAsync(draft, request, basis, earlier));
        return draft;
    }

    /// <summary>A complete spoken sentence: at least 10 characters ending in . ! or ? followed by more text.</summary>
    [GeneratedRegex(@"\p{L}[^.!?]{9,}[.!?](\s|$)")]
    private static partial Regex FirstSentenceEnd();

    /// <summary>
    /// True when the customer clearly speaks Portuguese or Spanish (and no fixed response language is set) but the
    /// answer is in English. Measured in the 0.5 quality benchmark: 8 of 68 such turns. The second attempt is kept
    /// whatever its language, so the customer is never left without an answer.
    /// </summary>
    private const string BudgetNotice = "Response said the customer's budget is enough before the scope is known; regenerating.";

    private bool IsWrongLanguage(string answer, string basis)
    {
        if (!string.IsNullOrWhiteSpace(_settings.ResponseLanguage) && !_settings.ResponseLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase)) return false;
        return LanguageGuess.Detect(basis) is "pt" or "es" && LanguageGuess.Detect(answer) == "en";
    }

    private async Task RunGenerationAsync(ResponseDraft draft, AiRequest request, string basis, IReadOnlyList<string>? earlier = null)
    {
        var started = Stopwatch.GetTimestamp();
        var perspectiveRetry = false;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            // The one retry is the answer that gets kept. When the customer mentioned a budget, tell it explicitly not
            // to judge the budget, whichever guard caused the retry: a budget the customer spelled out in words
            // ("vinte e cinco mil reais") is usually caught first by the price guard, as "25.000 reais".
            if (attempt == 1 && EchoGuard.MentionsBudget(basis))
                request = request with { UserPrompt = request.UserPrompt + EchoGuard.BudgetRetryNote };
            if (attempt == 1 && perspectiveRetry)
                request = request with { UserPrompt = request.UserPrompt + EchoGuard.PerspectiveRetryNote };
            var perspectiveRecorded = false;
            var parser = new StreamingResponseParser();
            var firstToken = true;
            var copyChecked = false;
            var sentenceRecorded = false;
            var answerDoneRecorded = false;
            string? abandonReason = null;
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(draft.Token);
            try
            {
                var provider = _providerFactory();
                Timeline.Record(draft.TurnId, TimelineEvent.RequestSent, draft.Id, attempt == 0 ? null : "retry");
                await foreach (var ev in provider.StreamAsync(request, attemptCts.Token).WithCancellation(attemptCts.Token))
                {
                    if (ev.Kind == AiStreamEventKind.TextDelta && ev.Text is { Length: > 0 })
                    {
                        if (firstToken)
                        {
                            firstToken = false;
                            _metrics.RecordSince(MetricNames.AiFirstToken, started);
                            Timeline.Record(draft.TurnId, TimelineEvent.FirstToken, draft.Id);
                        }
                        var parsedNow = parser.Append(ev.Text);
                        parsedNow = parsedNow with { Answer = EchoGuard.StripGenericIntro(parsedNow.Answer) };
                        // 0.5.2: nothing reaches the live panel or the F8 buffer before this check. Sentences that repeat
                        // the customer or speak as the customer are dropped; an unfinished sentence that may still become
                        // one is held back until it can be judged.
                        var view = EchoGuard.ValidateAnswer(parsedNow.Answer, basis, final: parsedNow.AnswerComplete, earlier);
                        if (view.Rejected && !perspectiveRecorded)
                        {
                            perspectiveRecorded = true;
                            Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, $"removed a sentence that {view.Reason} (while streaming)");
                        }
                        parsedNow = parsedNow with { Answer = view.Visible, FollowUp1 = KeepFollowUp(parsedNow.FollowUp1, basis), FollowUp2 = KeepFollowUp(parsedNow.FollowUp2, basis) };
                        if (!copyChecked && parsedNow.Answer.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 8)
                        {
                            // Catch a copied format example, or an English answer to a Portuguese or Spanish turn, while it
                            // streams, before F8 can show it: abandon the attempt (the retry below regenerates once).
                            copyChecked = true;
                            var copied = EchoGuard.IsExampleCopy(parsedNow.Answer, basis);
                            if (!copied && attempt == 0 && IsWrongLanguage(parsedNow.Answer, basis))
                            {
                                _buffer.Update(draft, parsedNow with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                                Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "answered in another language (while streaming)");
                                abandonReason = "Response was in the wrong language; regenerating.";
                                break;
                            }
                            if (copied)
                            {
                                _buffer.Update(draft, parsedNow with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                                Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "copied the format example (while streaming)");
                                if (attempt == 0) { abandonReason = "Response copied the format example; regenerating."; break; }
                                _buffer.Complete(draft, parsedNow with { Answer = string.Empty });
                                RecordFailure(basis);
                                return;
                            }
                        }
                        if (attempt == 0 && parsedNow.Answer.AsSpan().IndexOfAnyInRange('0', '9') >= 0 &&
                            EchoGuard.HasInventedAmount(parsedNow.Answer, request.UserPrompt, streaming: true))
                        {
                            // A price the professional never gave: stop as soon as it is written instead of finishing the
                            // whole answer first (measured: 41 s lost on a starved CPU when checked only at the end).
                            _buffer.Update(draft, parsedNow with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                            Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "quoted a price that is not in the profile (while streaming)");
                            abandonReason = "Response quoted a price you never gave; regenerating.";
                            break;
                        }
                        if (attempt == 0 && EchoGuard.PromisesBudgetIsEnough(parsedNow.Answer, basis, streaming: true))
                        {
                            _buffer.Update(draft, parsedNow with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                            Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "said the customer's budget is enough (while streaming)");
                            abandonReason = BudgetNotice;
                            break;
                        }
                        if (attempt > 0 && EchoGuard.PromisesBudgetIsEnough(parsedNow.Answer, basis, streaming: true))
                            parsedNow = parsedNow with { Answer = EchoGuard.RemoveBudgetPromises(parsedNow.Answer, basis) };
                        _buffer.Update(draft, parsedNow);
                        RecordRevealText(draft, parsedNow.Answer.Length > 0);
                        if (!sentenceRecorded && (parsedNow.AnswerComplete || FirstSentenceEnd().IsMatch(parsedNow.Answer)))
                        {
                            sentenceRecorded = true;
                            Timeline.Record(draft.TurnId, TimelineEvent.FirstSentence, draft.Id);
                        }
                        if (!answerDoneRecorded && parsedNow.AnswerComplete)
                        {
                            answerDoneRecorded = true;
                            Timeline.Record(draft.TurnId, TimelineEvent.AnswerComplete, draft.Id);
                        }
                    }
                    else if (ev.Kind == AiStreamEventKind.Completed)
                    {
                        if (ev.InputTokens > 0) _metrics.Increment(MetricNames.InputTokens, ev.InputTokens);
                        if (ev.OutputTokens > 0) _metrics.Increment(MetricNames.OutputTokens, ev.OutputTokens);
                        if (ev.CachedInputTokens > 0) _metrics.Increment(MetricNames.CachedInputTokens, ev.CachedInputTokens);
                        Timeline.Record(draft.TurnId, TimelineEvent.EngineStats, draft.Id, FormattableString.Invariant(
                            $"prompt={ev.InputTokens} cached={ev.CachedInputTokens} prompt_ms={ev.PromptMs:F0} output={ev.OutputTokens} gen_ms={ev.GenerationMs:F0}"));
                        if (ev.StopReason == "refusal")
                            throw new AiProviderException("The model declined to answer this request.");
                    }
                }

                if (abandonReason is not null)
                {
                    // Leaving the loop closed the stream (the engine stops generating); regenerate once.
                    Notice?.Invoke(abandonReason);
                    continue;
                }

                var parsed = parser.Finish();
                parsed = parsed with { Answer = EchoGuard.StripGenericIntro(parsed.Answer) };
                // The retry is kept whatever it says; if it still judges the customer's budget, that sentence goes.
                if (attempt > 0) parsed = parsed with { Answer = EchoGuard.RemoveBudgetPromises(parsed.Answer, basis) };
                if (parsed.IsValid && attempt == 0 && !draft.Token.IsCancellationRequested &&
                    EchoGuard.HasInventedAmount(parsed.Answer + " " + parsed.FollowUp1 + " " + parsed.FollowUp2, request.UserPrompt))
                {
                    // A price or rate the professional never gave: regenerate once (the second answer is kept, so a
                    // figure the customer spelled out in words never leaves them without an answer).
                    _buffer.Update(draft, parsed with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                    Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "quoted a price that is not in the profile");
                    Notice?.Invoke("Response quoted a price you never gave; regenerating.");
                    continue;
                }
                if (parsed.IsValid && attempt == 0 && !draft.Token.IsCancellationRequested &&
                    EchoGuard.PromisesBudgetIsEnough(parsed.Answer, basis))
                {
                    // Telling the customer their budget is enough commits the professional before the scope is known.
                    // Regenerate once with an explicit note; the second answer is kept.
                    _buffer.Update(draft, parsed with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                    Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "said the customer's budget is enough");
                    Notice?.Invoke(BudgetNotice);
                    continue;
                }
                if (parsed.IsValid && (EchoGuard.IsEcho(parsed.Answer, basis) || EchoGuard.IsExampleCopy(parsed.Answer, basis)))
                {
                    // The model repeated the customer's words, or copied the prompt's format example, instead of
                    // answering: not a usable answer.
                    var why = EchoGuard.IsEcho(parsed.Answer, basis) ? "echoed the customer" : "copied the format example";
                    perspectiveRetry |= why == "echoed the customer";
                    parsed = parsed with { Answer = string.Empty };
                    Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, why);
                }
                // 0.5.2: the same sentence check as while streaming, on the finished answer. Removing a restated sentence
                // keeps the rest; only an answer with almost nothing of its own left is regenerated (once), so a
                // single repeated clause never costs a second request.
                var finalView = EchoGuard.ValidateAnswer(parsed.Answer, basis, final: true, earlier);
                if (finalView.Rejected)
                {
                    parsed = parsed with { Answer = finalView.Visible };
                    if (attempt == 0 && WordCount(finalView.Visible) < 5) { perspectiveRetry = true; parsed = parsed with { Answer = string.Empty }; }
                }
                parsed = parsed with { FollowUp1 = KeepFollowUp(parsed.FollowUp1, basis), FollowUp2 = KeepFollowUp(parsed.FollowUp2, basis) };
                if (!parsed.IsValid && attempt == 0 && !draft.Token.IsCancellationRequested)
                {
                    _buffer.Update(draft, parsed with { Answer = string.Empty, FollowUp1 = string.Empty, FollowUp2 = string.Empty });
                    Notice?.Invoke(perspectiveRetry
                        ? "Response repeated the customer instead of replying; regenerating once."
                        : "Response was not usable (format or echo); retrying once.");
                    continue;
                }
                // The kept retry still only repeated the customer but its two questions are fine: a neutral
                // acknowledgement, so the follow-ups are never shown without an answer.
                if (attempt > 0 && string.IsNullOrWhiteSpace(parsed.Answer) && parsed.HasExactlyTwoFollowUps)
                    parsed = parsed with { Answer = EchoGuard.NeutralAcknowledgement(basis) };
                _metrics.RecordSince(MetricNames.AiComplete, started);
                _buffer.Complete(draft, parsed);
                Timeline.Record(draft.TurnId, parsed.IsValid ? TimelineEvent.DraftCompleted : TimelineEvent.DraftCancelled, draft.Id, parsed.IsValid ? null : "invalid response");
                if (!parsed.IsValid) RecordFailure(basis);
                return;
            }
            catch (OperationCanceledException) when (draft.Token.IsCancellationRequested)
            {
                Timeline.Record(draft.TurnId, TimelineEvent.DraftCancelled, draft.Id, "superseded or outdated");
                return; // superseded or invalidated: expected
            }
            catch (Exception ex)
            {
                var retryable = ex is AiProviderException { Retryable: true } || ex is HttpRequestException;
                if (retryable && attempt == 0 && firstToken)
                {
                    await Task.Delay(300, CancellationToken.None);
                    continue;
                }
                _metrics.Increment(MetricNames.GenerationFailures);
                _buffer.Fail(draft, ex.Message);
                Notice?.Invoke($"AI request failed: {ex.Message}");
                RecordFailure(basis);
                return;
            }
        }
    }

    private static int WordCount(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>A follow-up question that only copies the customer's words is no question of the professional's.</summary>
    private static string? KeepFollowUp(string? question, string basis) =>
        question is not null && EchoGuard.IsEchoSentence(question.TrimEnd('?') + ".", basis) &&
        EchoGuard.IsEcho(question, basis) ? null : question;

    private void RecordFailure(string basis)
    {
        // Read/written from the generation task; races are benign (worst case one extra retry).
        if (_failedBasis == basis) _failuresForBasis++;
        else { _failedBasis = basis; _failuresForBasis = 1; }
    }

    // ---------------------------------------------------------------- commands

    private void HandleCommand(EngineCommand command, long pressedAt)
    {
        switch (command)
        {
            case EngineCommand.Reveal: Reveal(pressedAt); break;
            case EngineCommand.Hide: _buffer.Hide(); break;
            case EngineCommand.TogglePause: TogglePause(); break;
            case EngineCommand.Detailed: GenerateOnDemand(ResponseKind.Detailed); break;
            case EngineCommand.Alternative: GenerateOnDemand(ResponseKind.Alternative); break;
            case EngineCommand.Force: GenerateOnDemand(ResponseKind.Forced); break;
        }
    }

    private void Reveal(long pressedAt)
    {
        Timeline.Record(_turnId, TimelineEvent.F8, timestamp: pressedAt);
        var text = CurrentTurnText();
        var turnId = _turnId;
        var staleRejected = false;
        var outcome = _buffer.TryReveal(
            d =>
            {
                // Revision check: the draft must belong to this turn and still match what the customer means now.
                var ok = d.TurnId == turnId && !IsOutdated(d.BasisText, text);
                if (!ok && d.State is BufferState.Ready or BufferState.Generating) staleRejected = true;
                return ok;
            },
            out var shown);
        if (staleRejected) _metrics.Increment(MetricNames.StaleRejected);

        switch (outcome)
        {
            case RevealOutcome.Ready:
            case RevealOutcome.Reshown:
                _metrics.Increment(MetricNames.RevealHit);
                _metrics.RecordSince(MetricNames.RevealLatency, pressedAt);
                _metrics.RecordSince(MetricNames.RevealFirstText, pressedAt);
                Timeline.Record(turnId, TimelineEvent.FirstRenderedAnswer, shown?.DraftId ?? 0, "prepared");
                _turnRevealed = true;
                break;
            case RevealOutcome.Streaming:
                _metrics.Increment(MetricNames.RevealStreaming);
                _metrics.RecordSince(MetricNames.RevealLatency, pressedAt);
                if (_buffer.MarkRevealPressed(pressedAt))
                {
                    _metrics.RecordSince(MetricNames.RevealFirstText, pressedAt);
                    Timeline.Record(turnId, TimelineEvent.FirstRenderedAnswer, shown?.DraftId ?? 0, "streaming, text already present");
                }
                _turnRevealed = true;
                break;
            case RevealOutcome.Nothing:
                var basis = text.Length > 0 ? text : _lastTurnText;
                if (basis.Length == 0)
                {
                    Notice?.Invoke("Nothing to answer yet: no customer speech in this turn.");
                    return;
                }
                _metrics.Increment(MetricNames.RevealMiss);
                // No valid prepared draft: generate now and stream it visibly.
                var analysis = TurnAnalyzer.Analyze(basis, _time.GetElapsedTime(_lastCustomerActivity).TotalMilliseconds, _lastSpeechFinal);
                var fresh = StartGeneration(ResponseKind.Standard, basis, analysis, reveal: true);
                Interlocked.Exchange(ref fresh.RevealPressedAt, pressedAt);
                _metrics.RecordSince(MetricNames.RevealLatency, pressedAt);
                break;
        }
    }

    /// <summary>Records F8 → first visible answer text once, when a revealed draft gets its first answer words.</summary>
    private void RecordRevealText(ResponseDraft draft, bool hasAnswerText)
    {
        if (!hasAnswerText || Volatile.Read(ref draft.RevealPressedAt) == 0) return;
        var pressedAt = Interlocked.Exchange(ref draft.RevealPressedAt, 0);
        if (pressedAt == 0) return;
        _metrics.RecordSince(MetricNames.RevealFirstText, pressedAt);
        Timeline.Record(draft.TurnId, TimelineEvent.FirstRenderedAnswer, draft.Id);
    }

    private void GenerateOnDemand(ResponseKind kind)
    {
        if (_paused) { Notice?.Invoke("AI processing is paused (Ctrl+F9 to resume)."); return; }
        var text = CurrentTurnText();
        var basis = text.Length > 0 ? text : _lastTurnText;
        if (basis.Length == 0)
        {
            Notice?.Invoke("Nothing to answer yet: no customer speech captured.");
            return;
        }
        var analysis = TurnAnalyzer.Analyze(basis, _time.GetElapsedTime(_lastCustomerActivity).TotalMilliseconds, _lastSpeechFinal);
        StartGeneration(kind, basis, analysis, reveal: true);
    }

    private void TogglePause()
    {
        _paused = !_paused;
        if (_paused)
        {
            if (_buffer.Invalidate()) _metrics.Increment(MetricNames.Invalidations);
            _buffer.SetListening();
        }
        PausedChanged?.Invoke(_paused);
    }

    /// <summary>Resets conversation state for a new session (transcript, memory, buffer). Runs on the engine loop.</summary>
    public Task ResetSessionAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_inputs.Writer.TryWrite(new ResetInput(tcs))) tcs.TrySetResult();
        return tcs.Task;
    }

    private sealed record ResetInput(TaskCompletionSource Done) : Input;

    private void ResetSession()
    {
        _store.Clear();
        _memory.Clear();
        _buffer.Clear();
        _turnStartFinalId = _store.LastFinalId;
        _turnRevealed = false;
        _userRespondedInTurn = false;
        _userSpeechInTurn.Clear();
        _lastTurnText = string.Empty;
    }

    // ---------------------------------------------------------------- clear conversation

    /// <summary>
    /// Speech recognisers start an utterance's time up to ~0.3 s before the first word (pre-roll of silence): an
    /// utterance starting within this margin before the clear is treated as new speech.
    /// </summary>
    public static readonly TimeSpan ClearTolerance = TimeSpan.FromMilliseconds(350);

    private readonly Dictionary<Speaker, TimeSpan> _audioBoundary = new();
    private long _generation;

    /// <summary>Conversation generation: 0 at session start, incremented by every Clear conversation.</summary>
    public long ConversationGeneration => Interlocked.Read(ref _generation);

    /// <summary>
    /// "Clear conversation": deletes the transcript, the partial transcription, live and final responses, follow-up
    /// questions, conversation memory and the duplicate-detection state, cancels every running generation and opens
    /// a new turn. The engine, model, capture and speech recognition keep running.
    /// <para><paramref name="audioBoundary"/> is, per speaker, the audio-stream position reached when the user
    /// cleared: later recognition results for audio before it are discarded, so buffered or late transcripts cannot
    /// restore deleted content. Runs in order with transcript updates on the engine loop.</para>
    /// <para>Returns the highest transcript segment id that existed when the conversation was cleared: views drop
    /// every segment up to it, including change notifications still on their way.</para>
    /// </summary>
    public Task<long> ClearConversationAsync(IReadOnlyDictionary<Speaker, TimeSpan>? audioBoundary = null, long? generation = null)
    {
        var tcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_inputs.Writer.TryWrite(new ClearInput(audioBoundary, generation, tcs))) tcs.TrySetResult(ClearConversation(audioBoundary, generation));
        return tcs.Task;
    }

    private sealed record ClearInput(IReadOnlyDictionary<Speaker, TimeSpan>? AudioBoundary, long? Generation, TaskCompletionSource<long> Done) : Input;

    private long ClearConversation(IReadOnlyDictionary<Speaker, TimeSpan>? audioBoundary, long? generation)
    {
        Interlocked.Exchange(ref _generation, generation ?? _generation + 1);
        if (audioBoundary is not null)
            foreach (var (speaker, position) in audioBoundary)
                _audioBoundary[speaker] = position;
        Interlocked.Increment(ref _turnId); // drafts of the old turn can never be revealed
        ResetSession();
        _failedBasis = string.Empty;
        _failuresForBasis = 0;
        _lastSpeechFinal = false;
        _lastCustomerActivity = _lastTranscriptChange = _time.GetTimestamp();
        _lastGenerationStart = 0;
        _knowledgeQuery = string.Empty;
        Interlocked.Exchange(ref _speechOnset, 0);
        Interlocked.Exchange(ref _lastCustomerVoice, 0);
        return _store.LastIssuedId;
    }

    public async ValueTask DisposeAsync()
    {
        _inputs.Writer.TryComplete();
        _cts.Cancel();
        _buffer.Invalidate();
        try { await Task.WhenAll(_loop, _ticker).ConfigureAwait(false); } catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
