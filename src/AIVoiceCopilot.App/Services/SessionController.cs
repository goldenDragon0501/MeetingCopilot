using System.Threading.Channels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Knowledge;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Simulation;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.AI;
using AIVoiceCopilot.Infrastructure.Audio;
using AIVoiceCopilot.Infrastructure.Models;
using AIVoiceCopilot.Infrastructure.Security;
using AIVoiceCopilot.Infrastructure.Storage;
using AIVoiceCopilot.Infrastructure.Transcription;

namespace AIVoiceCopilot.App.Services;

public enum SessionMode
{
    Idle,
    Simulation,
    Live,
}

public enum HealthLevel
{
    Ok,
    Warning,
    Error,
    Inactive,
}

/// <summary>
/// Owns one AI session: audio capture → gate → streaming STT → predictive engine → response buffer.
/// Customer and user audio travel through fully separate channels. Ending the session stops capture and AI only;
/// it never touches the meeting application or the call itself.
/// </summary>
public sealed class SessionController : IAsyncDisposable
{
    private readonly AudioGate _gate = new();
    private CancellationTokenSource? _cts;
    private readonly List<Task> _tasks = new();
    private readonly List<IAudioSource> _sources = new();
    private readonly List<ITranscriptionSession> _stt = new();
    private readonly List<IAsyncDisposable> _recognizers = new();
    private SherpaOnnxRecognizer? _streamingRecognizer; // shared by both channels (thread-safe per stream)
    private IAiProvider? _provider;
    private SessionRepository? _repository;
    private long _storedSessionId;
    private readonly HashSet<long> _savedDrafts = new();

    // Simulated audio levels for the offline demo (no capture happens in simulation).
    private Speaker? _simSpeaker;
    private readonly Random _random = new(7);

    public SessionController(AppSettings settings)
    {
        Settings = settings;
        Store.Changed += OnTranscriptChanged;
        Buffer.RevealedChanged += OnRevealedChanged;
    }

    public AppSettings Settings { get; private set; }
    public LatencyMetrics Metrics { get; } = LatencyMetrics.Shared;
    public TranscriptStore Store { get; } = new();
    public ResponseBuffer Buffer { get; } = new();
    public ConversationMemory Memory { get; } = new();
    public PredictiveEngine? Engine { get; private set; }
    public SessionMode Mode { get; private set; } = SessionMode.Idle;
    public string? ProviderName => _provider?.Name;

    public bool CustomerAudioEnabled { get; set; } = true;
    public bool MicrophoneActive => _sources.Any(s => s.Speaker == Speaker.User);

    public event Action<string, string, HealthLevel>? HealthChanged; // component, detail, level
    public event Action<TurnAnalysis>? AnalysisUpdated;
    public event Action<bool>? PausedChanged;
    public event Action<string>? Notice;
    public event Action? DemoFinished;

    public double CustomerLevel => Mode == SessionMode.Simulation
        ? (_simSpeaker == Speaker.Customer ? 0.05 + _random.NextDouble() * 0.25 : 0.002)
        : _sources.FirstOrDefault(s => s.Speaker == Speaker.Customer)?.Level ?? 0;

    public double MicLevel => Mode == SessionMode.Simulation
        ? (_simSpeaker == Speaker.User ? 0.05 + _random.NextDouble() * 0.2 : 0.002)
        : _sources.FirstOrDefault(s => s.Speaker == Speaker.User)?.Level ?? 0;

    public void ApplySettings(AppSettings settings)
    {
        Settings = settings;
        if (Mode == SessionMode.Idle) _ = DisposeProviderAsync(); // recreated with the new models on next use
    }

    // ------------------------------------------------------------------ lifecycle

    public async Task StartSimulationAsync()
    {
        await StopAsync();
        ResetConversation();
        Mode = SessionMode.Simulation;
        _cts = new CancellationTokenSource();
        await DisposeProviderAsync();
        _provider = new MockAiProvider { TimeToFirstToken = TimeSpan.FromMilliseconds(380), PerTokenDelay = TimeSpan.FromMilliseconds(14) };
        // The simulation always answers with the offline mock, so label drafts with the mock model names.
        Engine = CreateEngine(() => _provider!, new AiSettings { Provider = AiProviderKind.Mock });
        HealthChanged?.Invoke("Speech", "Simulated transcription", HealthLevel.Ok);
        HealthChanged?.Invoke("AI", "Offline mock provider", HealthLevel.Ok);
        HealthChanged?.Invoke("Audio", "Simulated audio (no capture)", HealthLevel.Ok);

        var engine = Engine;
        var demo = new DemoConversation(async u => await engine.PostAsync(u));
        demo.LineStarted += i => _simSpeaker = DemoConversation.Script[i].Speaker;
        var ct = _cts.Token;
        _tasks.Add(Task.Run(async () =>
        {
            try
            {
                await demo.RunAsync(ct);
                _simSpeaker = null;
                DemoFinished?.Invoke();
            }
            catch (OperationCanceledException) { }
        }));
        await StartPersistenceAsync();
    }

    /// <summary>Starts live capture and transcription. Returns an error message, or null on success.</summary>
    public async Task<string?> StartLiveAsync()
    {
        var callMode = Settings.CallMode;
        var listens = CallModes.UsesSpeech(callMode);
        var speechError = listens ? SpeechProviderPlan.Validate(Settings.Transcription) : null;
        if (speechError is not null) return speechError;

        var providerError = ValidateAiProvider();
        if (providerError is not null) return providerError;

        await StopAsync();
        ResetConversation();
        Mode = SessionMode.Live;
        _cts = new CancellationTokenSource();
        Engine = CreateEngine(GetProvider);
        HealthChanged?.Invoke("AI", GetProvider().Name, HealthLevel.Ok);
        WarmUpProvider();

        _gate.NoiseSuppression = Settings.Audio.NoiseSuppression;
        _gate.NoiseGateDb = Settings.Audio.NoiseGateDb;
        _gate.EchoGuard = Settings.Audio.EchoGuard;
        _sessionClock.Restart();

        if (!listens)
        {
            // Text mode: nothing is captured and no speech model is loaded; the customer's messages are typed or pasted.
            HealthChanged?.Invoke("Speech", "Text mode: paste or type the customer's messages", HealthLevel.Inactive);
            HealthChanged?.Invoke("Audio", "Text mode: not listening", HealthLevel.Inactive);
            await StartPersistenceAsync();
            return null;
        }

        try
        {
            // Streaming models take a few seconds to load (Nemotron: about 8 s measured): load off the UI thread.
            var t = Settings.Transcription;
            if (SpeechProviderPlan.Resolve(t) == TranscriptionProviderKind.SherpaOnnx && _streamingRecognizer is null)
            {
                HealthChanged?.Invoke("Speech", "Loading the streaming speech model…", HealthLevel.Warning);
                var dir = ModelStore.StreamingModelPath(SpeechProviderPlan.StreamingModelFor(t)!);
                _streamingRecognizer = await Task.Run(() => new SherpaOnnxRecognizer(dir, t.Threads, t.Language, t.Keyterms));
            }
            StartChannel(Speaker.Customer, ResolveCustomerSource);
            if (Settings.Audio.CaptureMicrophone) StartChannel(Speaker.User, ResolveMicrophone);
        }
        catch (Exception ex)
        {
            await StopAsync();
            return "Could not load the speech model: " + ex.Message;
        }
        await StartPersistenceAsync();
        return null;
    }

    private readonly System.Diagnostics.Stopwatch _sessionClock = new();

    /// <summary>
    /// Text mode: a customer message typed or pasted by the user enters the conversation exactly like a final
    /// transcript (same drafting, F8 publication, duplicate and staleness checks). Returns false when nothing was sent.
    /// </summary>
    public bool PostCustomerText(string? text)
    {
        if (Mode != SessionMode.Live || Engine is null) return false;
        var update = CallModes.TextMessage(text, _sessionClock.Elapsed);
        if (update is null) return false;
        _ = Engine.PostAsync(update).AsTask();
        return true;
    }

    /// <summary>Loads the local model in the background so the first answer does not wait for it.</summary>
    private void WarmUpProvider()
    {
        var provider = GetProvider();
        if (provider is TieredAiProvider tiered) provider = tiered.Local;
        if (provider is not LocalEngineProvider local) return;
        if (RuntimeCheck.IsVcRuntimeOutdated(out var vc)) Notice?.Invoke(RuntimeCheck.VcRuntimeAdvice(vc));
        HealthChanged?.Invoke("AI", "Loading the local model…", HealthLevel.Warning);
        var ct = _cts!.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await local.WarmUpAsync(ct);
                HealthChanged?.Invoke("AI", local.Name + " · ready", HealthLevel.Ok);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                HealthChanged?.Invoke("AI", ex.Message, HealthLevel.Error);
                Notice?.Invoke(ex.Message);
            }
        });
    }

    public async Task SetMicrophoneAsync(bool enabled)
    {
        Settings.Audio.CaptureMicrophone = enabled;
        if (Mode != SessionMode.Live || !CallModes.UsesSpeech(Settings.CallMode)) return;
        var existing = _sources.FirstOrDefault(s => s.Speaker == Speaker.User);
        if (enabled && existing is null)
        {
            try { StartChannel(Speaker.User, ResolveMicrophone); }
            catch (Exception ex) { Notice?.Invoke("Could not start microphone transcription: " + ex.Message); }
        }
        else if (!enabled && existing is not null)
        {
            await existing.StopAsync();
            _sources.Remove(existing);
            HealthChanged?.Invoke("Microphone", "Off", HealthLevel.Inactive);
        }
    }

    private void StartChannel(Speaker speaker, Func<AudioSourceInfo?> resolve)
    {
        var session = CreateSpeechSession(speaker);
        var ct = _cts!.Token;
        var raw = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true,
        });
        var gated = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true,
        });

        var source = new WasapiAudioSource(speaker, resolve, Settings.Audio.ChunkMs);
        var component = speaker == Speaker.Customer ? "Audio" : "Microphone";
        source.StatusChanged += (status, detail) => HealthChanged?.Invoke(component, detail ?? status.ToString(), status switch
        {
            AudioSourceStatus.Capturing => HealthLevel.Ok,
            AudioSourceStatus.Failed => HealthLevel.Error,
            AudioSourceStatus.Stopped => HealthLevel.Inactive,
            _ => HealthLevel.Warning,
        });
        _sources.Add(source);
        _ = source.StartAsync(raw.Writer, ct);

        // Gate pump: noise gate + echo guard. Silenced chunks are zeroed (not dropped) to keep STT timing continuous.
        _tasks.Add(Task.Run(async () =>
        {
            try
            {
                var lastSpeech = 0L;
                await foreach (var chunk in raw.Reader.ReadAllAsync(ct))
                {
                    AddFedAudio(speaker, chunk.DurationMs);
                    if (speaker == Speaker.Customer) _gate.ObserveCustomer(chunk);
                    var mute = speaker == Speaker.Customer && !CustomerAudioEnabled;
                    if (mute || _gate.ShouldSilence(chunk)) Array.Clear(chunk.Pcm, 0, chunk.Length);
                    else if (speaker == Speaker.Customer &&
                             StreamingSpeechSession.LevelDb(StreamingSpeechSession.ToFloat(chunk)) >= Settings.Transcription.SpeechThresholdDb)
                    {
                        // Timeline: customer speech starting after at least 0.7 s of silence.
                        var now = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (lastSpeech == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(lastSpeech, now).TotalMilliseconds > 700)
                            Engine?.MarkCustomerSpeechStart(chunk.CapturedTimestamp != 0 ? chunk.CapturedTimestamp : now);
                        lastSpeech = now;
                        Engine?.MarkCustomerVoice(now);
                    }
                    gated.Writer.TryWrite(chunk);
                }
            }
            catch (OperationCanceledException) { }
            finally { gated.Writer.TryComplete(); }
        }));

        session.StatusChanged += (status, detail) => HealthChanged?.Invoke(
            speaker == Speaker.Customer ? "Speech" : "Speech (you)",
            detail ?? status.ToString(),
            status switch
            {
                TranscriptionStatus.Connected => HealthLevel.Ok,
                TranscriptionStatus.Failed => HealthLevel.Error,
                TranscriptionStatus.Disconnected => HealthLevel.Inactive,
                _ => HealthLevel.Warning,
            });
        _stt.Add(session);
        var engine = Engine!;
        _tasks.Add(Task.Run(() => session.RunAsync(gated.Reader, u => engine.PostAsync(u, ct), ct)));
    }

    /// <summary>Creates the speech session for one channel from the configured provider.</summary>
    private ITranscriptionSession CreateSpeechSession(Speaker speaker)
    {
        var t = Settings.Transcription;
        switch (SpeechProviderPlan.Resolve(t))
        {
            case TranscriptionProviderKind.DeepgramFlux:
                return new DeepgramFluxSession(speaker, CredentialStore.Get(CredentialNames.Deepgram)!, t, Metrics);
            case TranscriptionProviderKind.SherpaOnnx:
                _streamingRecognizer ??= new SherpaOnnxRecognizer(ModelStore.StreamingModelPath(SpeechProviderPlan.StreamingModelFor(t)!),
                    t.Threads, t.Language, t.Keyterms);
                return new IncrementalSpeechSession(speaker, _streamingRecognizer, t, Metrics);
            default:
                var whisper = new WhisperRecognizer(ModelStore.PathFor(t.WhisperModelFile), t);
                _recognizers.Add(whisper);
                return new StreamingSpeechSession(speaker, whisper, t, Metrics);
        }
    }

    private AudioSourceInfo? ResolveCustomerSource()
    {
        var a = Settings.Audio;
        return CallModes.CustomerCapture(Settings.CallMode, a) switch
        {
            CaptureMode.ApplicationLoopback when !string.IsNullOrWhiteSpace(a.CustomerProcessName) =>
                AudioDeviceCatalog.ResolveApplication(a.CustomerProcessName!),
            CaptureMode.ApplicationLoopback => null,
            _ => new AudioSourceInfo(a.CustomerDeviceId ?? "", "Playback device", CaptureMode.DeviceLoopback),
        };
    }

    private AudioSourceInfo? ResolveMicrophone() =>
        new(Settings.Audio.MicrophoneDeviceId ?? "", "Microphone", CaptureMode.Microphone);

    private PredictiveEngine CreateEngine(Func<IAiProvider> factory, AiSettings? ai = null)
    {
        var engine = new PredictiveEngine(Store, Buffer, Memory, factory, ai ?? Settings.Ai, Settings.Prediction, Metrics);
        engine.AnalysisUpdated += a => AnalysisUpdated?.Invoke(a);
        engine.PausedChanged += p => PausedChanged?.Invoke(p);
        engine.Notice += n => Notice?.Invoke(n);
        if (!string.IsNullOrWhiteSpace(Settings.KnowledgeFolder))
        {
            var kb = KnowledgeBase.LoadFolder(Settings.KnowledgeFolder!);
            engine.SetKnowledgeBase(kb);
            if (kb.ChunkCount > 0) Notice?.Invoke($"Knowledge base loaded: {kb.ChunkCount} passages.");
        }
        return engine;
    }

    public string? ValidateAiProvider()
    {
        var ai = Settings.Ai;
        switch (ai.Provider)
        {
            case AiProviderKind.LocalEngine:
                if (ModelStore.FindEngine(ai.EngineGpuLayers > 0) is null)
                    return "The local AI engine (open-source llama.cpp) is not installed yet. Open Settings → AI and click Download next to the engine.";
                if (!ModelStore.Exists(ai.LocalFastModelFile))
                    return $"The language model {ai.LocalFastModelFile} is not downloaded yet. Open Settings → AI and download it.";
                if (!string.IsNullOrWhiteSpace(ai.LocalStrongModelFile) && !ModelStore.Exists(ai.LocalStrongModelFile))
                    return $"The strong model {ai.LocalStrongModelFile} is selected but not downloaded. Download it or clear the selection in Settings → AI.";
                return null;
            case AiProviderKind.OpenAICompatible:
                return Uri.TryCreate(ai.ServerBaseUrl, UriKind.Absolute, out _) ? null
                    : "Enter the address of your AI server in Settings → AI (for Ollama: http://127.0.0.1:11434/v1/).";
            default:
                return null;
        }
    }

    private IAiProvider GetProvider()
    {
        if (_provider is not null) return _provider;
        _provider = Settings.Ai.Provider switch
        {
            AiProviderKind.LocalEngine => new LocalEngineProvider(new LocalLlmEngine(Settings.Ai), Settings.Ai),
            AiProviderKind.OpenAICompatible => new OpenAiCompatibleProvider(CredentialStore.Get(CredentialNames.AiServer), Settings.Ai.ServerBaseUrl,
                options: new OpenAiCompatibleOptions { Name = "Self-hosted open model", Temperature = Settings.Ai.Temperature }),
            _ => new MockAiProvider(),
        };
        if (Settings.Ai.CloudConfigured && Settings.Ai.Provider != AiProviderKind.Mock)
        {
            // Optional, off by default: complex questions and F9 go to the configured cloud API.
            var cloud = new OpenAiCompatibleProvider(CredentialStore.Get(CredentialNames.CloudAi), Settings.Ai.CloudBaseUrl,
                options: new OpenAiCompatibleOptions { Name = "Cloud " + Settings.Ai.CloudModel, Temperature = Settings.Ai.Temperature });
            _provider = new TieredAiProvider(_provider, cloud);
        }
        return _provider;
    }

    private async Task DisposeProviderAsync()
    {
        var old = _provider;
        _provider = null;
        if (old is IAsyncDisposable ad) await ad.DisposeAsync();
        else if (old is IDisposable d) d.Dispose();
    }

    public bool Send(EngineCommand command) => Engine?.Send(command) ?? false;

    public async Task StopAsync()
    {
        _cts?.Cancel();
        foreach (var s in _sources) await s.StopAsync();
        _sources.Clear();
        try { await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        _tasks.Clear();
        foreach (var s in _stt) await s.DisposeAsync();
        _stt.Clear();
        foreach (var r in _recognizers) await r.DisposeAsync();
        _recognizers.Clear();
        _streamingRecognizer?.Dispose();
        _streamingRecognizer = null;
        if (Engine is not null) await Engine.DisposeAsync();
        Engine = null;
        _cts?.Dispose();
        _cts = null;
        _simSpeaker = null;
        Mode = SessionMode.Idle;
        foreach (var c in new[] { "Audio", "Microphone", "Speech", "Speech (you)", "AI" })
            HealthChanged?.Invoke(c, "Stopped", HealthLevel.Inactive);
    }

    private void ResetConversation()
    {
        Store.Clear();
        Memory.Clear();
        Buffer.Clear();
        _savedDrafts.Clear();
        lock (_fedAudioMs) _fedAudioMs.Clear();
    }

    // ------------------------------------------------------------------ clear conversation

    /// <summary>Per channel: milliseconds of audio handed to speech recognition in this session (its stream clock).</summary>
    private readonly Dictionary<Speaker, double> _fedAudioMs = new();
    private long _conversationGeneration;

    private void AddFedAudio(Speaker speaker, double ms)
    {
        lock (_fedAudioMs) _fedAudioMs[speaker] = _fedAudioMs.GetValueOrDefault(speaker) + ms;
    }

    /// <summary>
    /// "Clear entire conversation": works at any moment (customer speaking, recognition or generation running, an
    /// answer waiting for F8). Deletes the transcript, partial text, live and final responses, follow-ups, the
    /// conversation memory, pending generations and duplicate-detection state, and the stored records of this
    /// session. Capture, speech recognition, the loaded model, settings, knowledge and devices keep running, so
    /// listening continues immediately. Audio captured before the clear can never reappear as transcript.
    /// </summary>
    public async Task<long> ClearConversationAsync()
    {
        Dictionary<Speaker, TimeSpan> boundary;
        lock (_fedAudioMs) boundary = _fedAudioMs.ToDictionary(kv => kv.Key, kv => TimeSpan.FromMilliseconds(kv.Value));
        // Nothing more is written to the stored session being deleted.
        var stored = _storedSessionId;
        _storedSessionId = 0;
        long clearedThrough;
        if (Engine is { } engine)
        {
            // The engine's clear is queued first; then each recogniser restarts at its boundary and stamps what follows
            // with the new generation, so the customer's next words are processed at once (not only the next sentence).
            var generation = Interlocked.Increment(ref _conversationGeneration);
            var cleared = engine.ClearConversationAsync(boundary, generation);
            foreach (var s in _stt)
                if (boundary.TryGetValue(s.Speaker, out var at)) s.BeginGeneration(generation, at);
            clearedThrough = await cleared;
        }
        else
        {
            Store.Clear();
            Memory.Clear();
            Buffer.Clear();
            clearedThrough = Store.LastIssuedId;
        }
        lock (_savedDrafts) _savedDrafts.Clear();

        // Stored records of the cleared conversation are deleted; what follows is stored as a new session.
        if (_repository is not null && stored != 0)
        {
            try
            {
                await Task.Delay(50); // an insert issued just before the clear lands first, so it is deleted too
                await _repository.DeleteSessionAsync(stored);
                if (Mode != SessionMode.Idle) await StartPersistenceAsync();
            }
            catch (Exception ex) { Notice?.Invoke("Could not delete the stored conversation: " + ex.Message); }
        }
        return clearedThrough;
    }

    // ------------------------------------------------------------------ optional persistence

    private async Task StartPersistenceAsync()
    {
        if (!Settings.Privacy.PersistSessions) return;
        _repository ??= new SessionRepository();
        _storedSessionId = await _repository.StartSessionAsync(Settings.Prediction.MeetingTopic);
    }

    private void OnTranscriptChanged(TranscriptChange change)
    {
        if (_repository is null || _storedSessionId == 0 || change.Segment is null) return;
        if (change.Kind is TranscriptChangeKind.Finalized or TranscriptChangeKind.Edited)
            _ = _repository.SaveSegmentAsync(_storedSessionId, change.Segment);
    }

    private void OnRevealedChanged(DraftSnapshot? snapshot)
    {
        if (_repository is null || _storedSessionId == 0 || snapshot is not { IsComplete: true }) return;
        lock (_savedDrafts)
        {
            if (!_savedDrafts.Add(snapshot.DraftId)) return;
        }
        _ = _repository.SaveResponseAsync(_storedSessionId, snapshot.BasisText, snapshot.Answer, snapshot.FollowUps, snapshot.Model);
    }

    public async Task DeleteAllStoredSessionsAsync()
    {
        _repository ??= new SessionRepository();
        await _repository.DeleteAllAsync();
        _storedSessionId = 0;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await DisposeProviderAsync();
        _repository?.Dispose();
    }
}
