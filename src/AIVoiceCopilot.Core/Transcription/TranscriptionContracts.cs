using System.Threading.Channels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Transcription;

public enum TranscriptionProviderKind
{
    /// <summary>Scripted transcript for the offline demo.</summary>
    Simulation,
    /// <summary>Open-source Whisper (whisper.cpp) running on this computer. Fallback: re-recognises the utterance.</summary>
    Whisper,
    /// <summary>True streaming recognition with Sherpa-ONNX (Apache 2.0) on this computer. No audio leaves the machine.</summary>
    SherpaOnnx,
    /// <summary>Optional cloud provider (Deepgram Flux, proprietary). Audio is sent to Deepgram. Off by default.</summary>
    DeepgramFlux,
}

public sealed class TranscriptionSettings
{
    public TranscriptionProviderKind Provider { get; set; } = TranscriptionProviderKind.SherpaOnnx;

    /// <summary>"multi" (or "auto") detects the language automatically; or an ISO code such as "en", "es".</summary>
    public string Language { get; set; } = "multi";

    /// <summary>
    /// Streaming model folder (under models/sherpa) for <see cref="TranscriptionProviderKind.SherpaOnnx"/>, or "auto": the
    /// English Zipformer when the language is English, otherwise the multilingual Nemotron model.
    /// </summary>
    public string StreamingModel { get; set; } = "auto";

    /// <summary>Whisper model file in the models folder.</summary>
    public string WhisperModelFile { get; set; } = ModelCatalog.WhisperBase.FileName;

    /// <summary>Level (dBFS) above which a 20 ms chunk counts as speech.</summary>
    public double SpeechThresholdDb { get; set; } = -45;

    /// <summary>
    /// Adaptive end of utterance: silence (ms) that ends an utterance and produces a final result. A finished
    /// question ends after <see cref="EndpointingMinMs"/>; a sentence trailing off on "and", "because", "um"... waits
    /// up to <see cref="EndpointingMaxMs"/> (see <see cref="AdaptiveEndpointing"/>).
    /// </summary>
    public int EndpointingMinMs { get; set; } = 300;

    /// <inheritdoc cref="EndpointingMinMs"/>
    public int EndpointingMaxMs { get; set; } = 650;

    /// <summary>How often (ms of new speech) the live, still-changing text is refreshed while someone talks.</summary>
    public int InterimIntervalMs { get; set; } = 450;

    /// <summary>Longest utterance before a final result is forced (keeps latency and CPU bounded).</summary>
    public int MaxUtteranceMs { get; set; } = 12000;

    /// <summary>CPU threads for recognition (0 = automatic).</summary>
    public int Threads { get; set; }

    /// <summary>Domain vocabulary to recognise more reliably (product names, technologies, people).</summary>
    public List<string> Keyterms { get; set; } = new();
}

public enum TranscriptionStatus
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Failed,
}

/// <summary>Provider-independent streaming speech-to-text session for one speaker channel.</summary>
public interface ITranscriptionSession : IAsyncDisposable
{
    Speaker Speaker { get; }
    TranscriptionStatus Status { get; }
    event Action<TranscriptionStatus, string?>? StatusChanged;

    /// <summary>
    /// Streams audio from <paramref name="audio"/> and writes updates to <paramref name="sink"/> until cancelled.
    /// Implementations must not re-emit finals already delivered.
    /// </summary>
    Task RunAsync(ChannelReader<AudioChunk> audio, Func<TranscriptUpdate, ValueTask> sink, CancellationToken cancellationToken);

    /// <summary>
    /// Clear conversation: audio up to <paramref name="streamPosition"/> (this session's audio clock) belongs to the
    /// cleared conversation. Sessions that support it restart recognition exactly there and stamp later updates with
    /// <paramref name="generation"/>; others keep running and the engine filters by audio position.
    /// </summary>
    void BeginGeneration(long generation, TimeSpan streamPosition) { }
}

/// <summary>
/// A pending conversation boundary ("Clear conversation") for one speech session. Audio before
/// <see cref="Request"/>'s stream position belongs to the cleared conversation: when the session reaches that
/// position it drops the utterance in progress, so speech after it starts a new utterance at once, stamped with the
/// new conversation generation, instead of waiting for the old sentence to end.
/// </summary>
public sealed class GenerationBoundary
{
    private readonly object _gate = new();
    private long _pending = -1;
    private double _atMs;
    private long _current;

    /// <summary>Conversation generation of the audio being recognised now.</summary>
    public long Current { get { lock (_gate) return _current; } }

    public void Request(long generation, TimeSpan streamPosition)
    {
        lock (_gate)
        {
            _pending = generation;
            _atMs = streamPosition.TotalMilliseconds;
        }
    }

    /// <summary>
    /// Called before each chunk with the stream position the chunk starts at. True once, when the boundary is
    /// reached: the caller discards the utterance in progress.
    /// </summary>
    public bool Reached(double chunkStartMs)
    {
        lock (_gate)
        {
            if (_pending < 0 || chunkStartMs + 0.5 < _atMs) return false;
            _current = _pending;
            _pending = -1;
            return true;
        }
    }
}
