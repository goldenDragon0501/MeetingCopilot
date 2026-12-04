using System.Diagnostics;
using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Transcription;

/// <summary>A true streaming recognizer (e.g. a Sherpa-ONNX Zipformer transducer).</summary>
public interface IStreamingRecognizer : IDisposable
{
    /// <summary>Starts a decoding stream for one utterance at a time.</summary>
    IStreamingDecoder CreateDecoder();
}

/// <summary>
/// One decoding stream. Audio is accepted once and decoded incrementally: the recognizer keeps its own state, so
/// earlier audio is never processed again.
/// </summary>
public interface IStreamingDecoder : IDisposable
{
    /// <summary>Adds 16 kHz mono samples in [-1, 1] and decodes everything that is ready. Returns the text so far.</summary>
    string Accept(float[] samples);

    /// <summary>Flushes the decoder (tail padding) and returns the final text of the utterance.</summary>
    string Finish();

    /// <summary>Clears state for the next utterance.</summary>
    void Reset();
}

/// <summary>
/// Streaming transcription over a true streaming recognizer. Every 20 ms chunk is fed to the decoder exactly once
/// (no re-transcription of the accumulated utterance). The energy detector and <see cref="AdaptiveEndpointing"/>
/// decide when an utterance ends, exactly as for the Whisper fallback, so turn-taking behaves the same with every
/// provider. Partial text is published as soon as it changes.
/// </summary>
public sealed class IncrementalSpeechSession : ITranscriptionSession
{
    private const int PreRollMs = 240;
    private const int MinUtteranceMs = 250;

    private readonly IStreamingRecognizer _recognizer;
    private readonly TranscriptionSettings _settings;
    private readonly LatencyMetrics _metrics;

    public IncrementalSpeechSession(Speaker speaker, IStreamingRecognizer recognizer, TranscriptionSettings settings, LatencyMetrics? metrics = null)
    {
        Speaker = speaker;
        _recognizer = recognizer;
        _settings = settings;
        _metrics = metrics ?? LatencyMetrics.Shared;
    }

    public Speaker Speaker { get; }
    public TranscriptionStatus Status { get; private set; } = TranscriptionStatus.Disconnected;
    public event Action<TranscriptionStatus, string?>? StatusChanged;

    private readonly GenerationBoundary _boundary = new();

    /// <inheritdoc/>
    public void BeginGeneration(long generation, TimeSpan streamPosition) => _boundary.Request(generation, streamPosition);

    public async Task RunAsync(ChannelReader<AudioChunk> audio, Func<TranscriptUpdate, ValueTask> sink, CancellationToken ct)
    {
        var emit = sink;
        sink = u => emit(u with { Generation = _boundary.Current });
        SetStatus(TranscriptionStatus.Connected, "Listening (streaming, on this computer)");
        using var decoder = _recognizer.CreateDecoder();
        var preRoll = new Queue<float[]>();
        var preRollMs = 0.0;
        var inSpeech = false;
        var streamMs = 0.0;
        var utteranceStartMs = 0.0;
        var utteranceMs = 0.0;
        var silenceMs = 0.0;
        var partial = string.Empty;

        try
        {
            await foreach (var chunk in audio.ReadAllAsync(ct))
            {
                var samples = StreamingSpeechSession.ToFloat(chunk);
                var durMs = samples.Length * 1000.0 / AudioFormat.SampleRate;
                if (_boundary.Reached(streamMs))
                {
                    // Clear conversation: the utterance in progress belongs to the cleared conversation.
                    decoder.Reset();
                    preRoll.Clear();
                    preRollMs = 0;
                    inSpeech = false;
                    silenceMs = 0;
                    partial = string.Empty;
                }
                streamMs += durMs;
                var isSpeech = StreamingSpeechSession.LevelDb(samples) >= _settings.SpeechThresholdDb;

                if (!inSpeech)
                {
                    if (!isSpeech)
                    {
                        preRoll.Enqueue(samples);
                        preRollMs += durMs;
                        while (preRollMs > PreRollMs && preRoll.Count > 0) preRollMs -= preRoll.Dequeue().Length * 1000.0 / AudioFormat.SampleRate;
                        continue;
                    }
                    inSpeech = true;
                    utteranceStartMs = streamMs - durMs - preRollMs;
                    utteranceMs = preRollMs;
                    silenceMs = 0;
                    partial = string.Empty;
                    foreach (var p in preRoll) Decode(decoder, p, ref partial);
                    preRoll.Clear();
                    preRollMs = 0;
                }

                utteranceMs += durMs;
                silenceMs = isSpeech ? 0 : silenceMs + durMs;
                var previous = partial;
                var started = Stopwatch.GetTimestamp();
                Decode(decoder, samples, ref partial);
                _metrics.RecordSince(MetricNames.StreamingDecode, started);

                var endedBySilence = silenceMs >= AdaptiveEndpointing.SilenceMs(partial, _settings.EndpointingMinMs, _settings.EndpointingMaxMs);
                var tooLong = utteranceMs >= _settings.MaxUtteranceMs;
                if (endedBySilence || tooLong)
                {
                    var finishedAt = Stopwatch.GetTimestamp();
                    var text = StreamingSpeechSession.Clean(decoder.Finish());
                    decoder.Reset();
                    _metrics.RecordSince(MetricNames.Transcription, finishedAt);
                    if (utteranceMs - silenceMs >= MinUtteranceMs && StreamingSpeechSession.IsMeaningful(text))
                    {
                        await sink(new TranscriptUpdate(Speaker, text, IsFinal: true,
                            TimeSpan.FromMilliseconds(utteranceStartMs), TimeSpan.FromMilliseconds(streamMs - silenceMs),
                            SpeechFinal: endedBySilence, Language: _settings.Language is "multi" or "auto" ? null : _settings.Language));
                    }
                    else if (partial.Length > 0)
                    {
                        // The partial text turned out to be noise: withdraw it with an empty final.
                        await sink(new TranscriptUpdate(Speaker, string.Empty, IsFinal: true,
                            TimeSpan.FromMilliseconds(utteranceStartMs), TimeSpan.FromMilliseconds(streamMs), SpeechFinal: endedBySilence));
                    }
                    partial = string.Empty;
                    if (tooLong && !endedBySilence)
                    {
                        utteranceStartMs = streamMs; // the speaker has not paused: keep listening
                        utteranceMs = 0;
                        silenceMs = 0;
                    }
                    else
                    {
                        inSpeech = false;
                    }
                    continue;
                }

                if (partial != previous && StreamingSpeechSession.IsMeaningful(partial))
                {
                    await sink(new TranscriptUpdate(Speaker, partial, IsFinal: false,
                        TimeSpan.FromMilliseconds(utteranceStartMs), TimeSpan.FromMilliseconds(streamMs)));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SetStatus(TranscriptionStatus.Failed, "Recognition error: " + ex.Message);
            throw;
        }
        finally
        {
            if (Status != TranscriptionStatus.Failed) SetStatus(TranscriptionStatus.Disconnected, null);
        }
    }

    private static void Decode(IStreamingDecoder decoder, float[] samples, ref string partial)
    {
        var text = StreamingSpeechSession.Clean(decoder.Accept(samples));
        if (text.Length > 0 || partial.Length == 0) partial = text;
    }

    private void SetStatus(TranscriptionStatus status, string? detail)
    {
        Status = status;
        StatusChanged?.Invoke(status, detail);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
