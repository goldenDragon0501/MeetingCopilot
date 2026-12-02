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
        _provider = null; // recreated with new keys/models on next request
    }

    // ------------------------------------------------------------------ lifecycle

    public async Task StartSimulationAsync()
    {
        await StopAsync();
        ResetConversation();
        Mode = SessionMode.Simulation;
        _cts = new CancellationTokenSource();
        _provider = new MockAiProvider { TimeToFirstToken = TimeSpan.FromMilliseconds(380), PerTokenDelay = TimeSpan.FromMilliseconds(14) };
        Engine = CreateEngine(() => _provider!);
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
        var sttKey = CredentialStore.Get(CredentialNames.Deepgram);
        if (Settings.Transcription.Provider != TranscriptionProviderKind.Deepgram || string.IsNullOrEmpty(sttKey))
            return "Live transcription needs a Deepgram API key. Open Settings → Speech, choose Deepgram and enter your key.";

        var providerError = ValidateAiProvider();
        if (providerError is not null) return providerError;

        await StopAsync();
        ResetConversation();
        Mode = SessionMode.Live;
        _cts = new CancellationTokenSource();
        Engine = CreateEngine(GetProvider);
        HealthChanged?.Invoke("AI", GetProvider().Name, HealthLevel.Ok);

        _gate.NoiseSuppression = Settings.Audio.NoiseSuppression;
        _gate.NoiseGateDb = Settings.Audio.NoiseGateDb;
        _gate.EchoGuard = Settings.Audio.EchoGuard;

        StartChannel(Speaker.Customer, sttKey, ResolveCustomerSource);
        if (Settings.Audio.CaptureMicrophone) StartChannel(Speaker.User, sttKey, ResolveMicrophone);
        await StartPersistenceAsync();
        return null;
    }

    public async Task SetMicrophoneAsync(bool enabled)
    {
        Settings.Audio.CaptureMicrophone = enabled;
        if (Mode != SessionMode.Live) return;
        var existing = _sources.FirstOrDefault(s => s.Speaker == Speaker.User);
        if (enabled && existing is null)
        {
            var key = CredentialStore.Get(CredentialNames.Deepgram);
            if (key is not null) StartChannel(Speaker.User, key, ResolveMicrophone);
        }
        else if (!enabled && existing is not null)
        {
            await existing.StopAsync();
            _sources.Remove(existing);
            HealthChanged?.Invoke("Microphone", "Off", HealthLevel.Inactive);
        }
    }

    private void StartChannel(Speaker speaker, string sttKey, Func<AudioSourceInfo?> resolve)
    {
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
                await foreach (var chunk in raw.Reader.ReadAllAsync(ct))
                {
                    if (speaker == Speaker.Customer) _gate.ObserveCustomer(chunk);
                    var mute = speaker == Speaker.Customer && !CustomerAudioEnabled;
                    if (mute || _gate.ShouldSilence(chunk)) Array.Clear(chunk.Pcm, 0, chunk.Length);
                    gated.Writer.TryWrite(chunk);
                }
            }
            catch (OperationCanceledException) { }
            finally { gated.Writer.TryComplete(); }
        }));

        var session = new DeepgramStreamingSession(speaker, sttKey, Settings.Transcription, Metrics);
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

    private AudioSourceInfo? ResolveCustomerSource()
    {
        var a = Settings.Audio;
        return a.CustomerCaptureMode switch
        {
            CaptureMode.ApplicationLoopback when !string.IsNullOrWhiteSpace(a.CustomerProcessName) =>
                AudioDeviceCatalog.ResolveApplication(a.CustomerProcessName!),
            CaptureMode.ApplicationLoopback => null,
            _ => new AudioSourceInfo(a.CustomerDeviceId ?? "", "Playback device", CaptureMode.DeviceLoopback),
        };
    }

    private AudioSourceInfo? ResolveMicrophone() =>
        new(Settings.Audio.MicrophoneDeviceId ?? "", "Microphone", CaptureMode.Microphone);

    private PredictiveEngine CreateEngine(Func<IAiProvider> factory)
    {
        var engine = new PredictiveEngine(Store, Buffer, Memory, factory, Settings.Ai, Settings.Prediction, Metrics);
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

    public string? ValidateAiProvider() => Settings.Ai.Provider switch
    {
        AiProviderKind.Anthropic when CredentialStore.Get(CredentialNames.Anthropic) is null =>
            "Claude is selected but no Anthropic API key is configured (Settings → AI).",
        AiProviderKind.OpenAI when CredentialStore.Get(CredentialNames.OpenAI) is null =>
            "OpenAI is selected but no OpenAI API key is configured (Settings → AI).",
        _ => null,
    };

    private IAiProvider GetProvider()
    {
        if (_provider is not null) return _provider;
        _provider = Settings.Ai.Provider switch
        {
            AiProviderKind.Anthropic => new AnthropicProvider(CredentialStore.Get(CredentialNames.Anthropic)!, Settings.Ai),
            AiProviderKind.OpenAI => new OpenAiCompatibleProvider(CredentialStore.Get(CredentialNames.OpenAI)!, Settings.Ai.OpenAiBaseUrl),
            _ => new MockAiProvider(),
        };
        return _provider;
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
        _repository?.Dispose();
    }
}
