using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Transcription;

public enum TranscriptionProviderKind
{
    Simulation,
    Deepgram,
}

public sealed class TranscriptionSettings
{
    public TranscriptionProviderKind Provider { get; set; } = TranscriptionProviderKind.Simulation;

    /// <summary>"multi" enables code-switching multilingual recognition on Deepgram Nova-3; or an ISO code such as "en", "es".</summary>
    public string Language { get; set; } = "multi";

    public string DeepgramModel { get; set; } = "nova-3";

    /// <summary>Silence (ms) after which the provider marks speech as final.</summary>
    public int EndpointingMs { get; set; } = 300;

    public int UtteranceEndMs { get; set; } = 1000;

    /// <summary>Domain vocabulary to boost (product names, technologies, customer names).</summary>
    public List<string> Keyterms { get; set; } = new();

    public bool Diarize { get; set; }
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
    /// Implementations reconnect automatically and must not re-emit finals already delivered.
    /// </summary>
    Task RunAsync(ChannelReader<AudioChunk> audio, Func<TranscriptUpdate, ValueTask> sink, CancellationToken cancellationToken);
}
