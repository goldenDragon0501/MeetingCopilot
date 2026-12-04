using System.Diagnostics;
using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Transcription;

public sealed record RecognitionResult(string Text, string? Language = null);

/// <summary>Turns a buffer of 16 kHz mono float samples into text (e.g. Whisper). Called from one thread at a time per session.</summary>
public interface ISpeechRecognizer
{
    Task<RecognitionResult> RecognizeAsync(float[] samples, CancellationToken cancellationToken);
}

/// <summary>
/// Streaming transcription on top of a batch recognizer such as Whisper.
/// <para>
/// A light energy detector finds speech. While someone speaks, the growing utterance is re-recognised every
/// <see cref="TranscriptionSettings.InterimIntervalMs"/> and published as interim text, so the transcript and the
/// live draft follow the speaker word by word. After an adaptive silence (<see cref="AdaptiveEndpointing"/>)
/// (or at <see cref="TranscriptionSettings.MaxUtteranceMs"/>) the utterance is recognised one last time and
/// published as a final result. Interim passes are skipped when recognition falls behind real time.
/// </para>
/// </summary>
public sealed class StreamingSpeechSession : ITranscriptionSession
{
    private const int PreRollMs = 240;
    private const int MinUtteranceMs = 300;

    private readonly ISpeechRecognizer _recognizer;
    private readonly TranscriptionSettings _settings;
    private readonly LatencyMetrics _metrics;

    public StreamingSpeechSession(Speaker speaker, ISpeechRecognizer recognizer, TranscriptionSettings settings, LatencyMetrics? metrics = null)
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

    /// <summary>Recognition passes skipped because the recognizer was behind real time (diagnostics).</summary>
    public int SkippedInterims { get; private set; }

    public async Task RunAsync(ChannelReader<AudioChunk> audio, Func<TranscriptUpdate, ValueTask> sink, CancellationToken ct)
    {
        var emit = sink;
        sink = u => emit(u with { Generation = _boundary.Current });
        SetStatus(TranscriptionStatus.Connected, "Listening (on this computer)");
        var utterance = new List<float>(16000 * 15);
        var preRoll = new Queue<float[]>();
        var preRollMs = 0.0;
        var inSpeech = false;
        var streamMs = 0.0;
        var utteranceStartMs = 0.0;
        var silenceMs = 0.0;
        var lastInterimLenMs = 0.0;
        var lastInterimText = string.Empty;

        try
        {
            await foreach (var chunk in audio.ReadAllAsync(ct))
            {
                var samples = ToFloat(chunk);
                var durMs = samples.Length * 1000.0 / AudioFormat.SampleRate;
                if (_boundary.Reached(streamMs))
                {
                    // Clear conversation: the utterance in progress belongs to the cleared conversation.
                    utterance.Clear();
                    preRoll.Clear();
                    preRollMs = 0;
                    inSpeech = false;
                    silenceMs = 0;
                    lastInterimText = string.Empty;
                    lastInterimLenMs = 0;
                }
                streamMs += durMs;
                var isSpeech = LevelDb(samples) >= _settings.SpeechThresholdDb;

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
                    utterance.Clear();
                    foreach (var p in preRoll) utterance.AddRange(p);
                    utteranceStartMs = streamMs - durMs - preRollMs;
                    preRoll.Clear();
                    preRollMs = 0;
                    silenceMs = 0;
                    lastInterimLenMs = 0;
                    lastInterimText = string.Empty;
                }

                utterance.AddRange(samples);
                silenceMs = isSpeech ? 0 : silenceMs + durMs;
                var lengthMs = utterance.Count * 1000.0 / AudioFormat.SampleRate;

                var endedBySilence = silenceMs >= AdaptiveEndpointing.SilenceMs(lastInterimText, _settings.EndpointingMinMs, _settings.EndpointingMaxMs);
                var tooLong = lengthMs >= _settings.MaxUtteranceMs;
                if (endedBySilence || tooLong)
                {
                    var speechMs = lengthMs - silenceMs;
                    if (speechMs >= MinUtteranceMs)
                    {
                        var final = await RecognizeAsync(utterance, ct);
                        if (final is not null && IsMeaningful(final.Text))
                        {
                            await sink(new TranscriptUpdate(Speaker, final.Text, IsFinal: true,
                                TimeSpan.FromMilliseconds(utteranceStartMs), TimeSpan.FromMilliseconds(streamMs - silenceMs),
                                SpeechFinal: endedBySilence, Language: final.Language));
                        }
                        else if (lastInterimText.Length > 0)
                        {
                            // The interim text turned out to be noise: clear it with an empty final.
                            await sink(new TranscriptUpdate(Speaker, string.Empty, IsFinal: true,
                                TimeSpan.FromMilliseconds(utteranceStartMs), TimeSpan.FromMilliseconds(streamMs), SpeechFinal: endedBySilence));
                        }
                    }
                    utterance.Clear();
                    lastInterimText = string.Empty;
                    lastInterimLenMs = 0;
                    if (tooLong && !endedBySilence)
                    {
                        utteranceStartMs = streamMs; // keep listening: the speaker has not paused
                        silenceMs = 0;
                    }
                    else
                    {
                        inSpeech = false;
                    }
                    continue;
                }

                // Live text while the person is still talking.
                if (isSpeech && lengthMs - lastInterimLenMs >= _settings.InterimIntervalMs && lengthMs >= MinUtteranceMs)
                {
                    if (audio.CanCount && audio.Count * 20 > _settings.InterimIntervalMs)
                    {
                        SkippedInterims++; // behind real time: catch up first, keep finals on time
                        lastInterimLenMs = lengthMs;
                        continue;
                    }
                    lastInterimLenMs = lengthMs;
                    var interim = await RecognizeAsync(utterance, ct);
                    if (interim is not null && IsMeaningful(interim.Text) && interim.Text != lastInterimText)
                    {
                        lastInterimText = interim.Text;
                        await sink(new TranscriptUpdate(Speaker, interim.Text, IsFinal: false,
                            TimeSpan.FromMilliseconds(utteranceStartMs), TimeSpan.FromMilliseconds(streamMs), Language: interim.Language));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            SetStatus(TranscriptionStatus.Disconnected, null);
        }
    }

    private async Task<RecognitionResult?> RecognizeAsync(List<float> utterance, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await _recognizer.RecognizeAsync(utterance.ToArray(), ct);
            _metrics.RecordSince(MetricNames.Transcription, started);
            if (Status != TranscriptionStatus.Connected) SetStatus(TranscriptionStatus.Connected, "Listening (on this computer)");
            return result with { Text = Clean(result.Text) };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetStatus(TranscriptionStatus.Reconnecting, "Recognition error: " + ex.Message);
            return null;
        }
    }

    /// <summary>Removes Whisper's non-speech annotations such as "[BLANK_AUDIO]" or "(music)".</summary>
    public static string Clean(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        var depth = 0;
        foreach (var c in text)
        {
            if (c is '[' or '(') { depth++; continue; }
            if (c is ']' or ')') { if (depth > 0) depth--; continue; }
            if (depth == 0) sb.Append(c);
        }
        return string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static readonly HashSet<string> NoiseOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "you", "thank you.", "thanks for watching!", "thank you for watching.", ".", "...", "bye.",
    };

    public static bool IsMeaningful(string text) =>
        text.Any(char.IsLetterOrDigit) && !NoiseOnly.Contains(text.Trim());

    public static float[] ToFloat(AudioChunk chunk)
    {
        var n = chunk.Length / 2;
        var f = new float[n];
        for (var i = 0; i < n; i++) f[i] = (short)(chunk.Pcm[2 * i] | (chunk.Pcm[2 * i + 1] << 8)) / 32768f;
        return f;
    }

    public static double LevelDb(float[] samples)
    {
        if (samples.Length == 0) return -120;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        var rms = Math.Sqrt(sum / samples.Length);
        return rms <= 1e-6 ? -120 : 20 * Math.Log10(rms);
    }

    private void SetStatus(TranscriptionStatus status, string? detail)
    {
        Status = status;
        StatusChanged?.Invoke(status, detail);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
