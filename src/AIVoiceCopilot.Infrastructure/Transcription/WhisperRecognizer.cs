using AIVoiceCopilot.Core.Transcription;
using Whisper.net;

namespace AIVoiceCopilot.Infrastructure.Transcription;

/// <summary>
/// Speech recognition with OpenAI Whisper weights running locally through whisper.cpp (Whisper.net bindings, MIT).
/// Audio never leaves the computer.
/// <para>
/// Whisper always works on a 30 s window; for short utterances the encoder context is shrunk to the audio length
/// (rounded up to a bucket) which makes live passes several times faster. Recognition is serialised across speaker
/// channels because it is CPU-bound: running two at once only makes both slower.
/// </para>
/// </summary>
public sealed class WhisperRecognizer : ISpeechRecognizer, IAsyncDisposable
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, WhisperFactory> Factories = new(StringComparer.OrdinalIgnoreCase);

    private readonly WhisperFactory _factory;
    private readonly TranscriptionSettings _settings;
    private readonly Dictionary<int, WhisperProcessor> _processors = new();

    public WhisperRecognizer(string modelPath, TranscriptionSettings settings)
    {
        if (!File.Exists(modelPath)) throw new FileNotFoundException("Whisper model not found.", modelPath);
        _settings = settings;
        lock (Factories)
        {
            if (!Factories.TryGetValue(modelPath, out var factory))
                Factories[modelPath] = factory = WhisperFactory.FromPath(modelPath);
            _factory = factory;
        }
    }

    public static int DefaultThreads => Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    /// <summary>Encoder context for <paramref name="sampleCount"/> samples: 50 frames per second plus margin, in 128-frame buckets.</summary>
    public static int AudioContextFor(int sampleCount)
    {
        var frames = (int)Math.Ceiling(sampleCount / 16000.0 * 50) + 64;
        var bucket = (frames + 127) / 128 * 128;
        return bucket >= 1500 ? 0 : Math.Max(256, bucket); // 0 = full 30 s window
    }

    public async Task<RecognitionResult> RecognizeAsync(float[] samples, CancellationToken ct)
    {
        // whisper.cpp ignores inputs shorter than one second; pad with silence.
        if (samples.Length < 16000 + 1600) Array.Resize(ref samples, 16000 + 1600);
        if (samples.Length > 16000 * 30) samples = samples[^(16000 * 30)..];

        await Gate.WaitAsync(ct);
        try
        {
            var processor = GetProcessor(AudioContextFor(samples.Length));
            var text = new System.Text.StringBuilder();
            string? language = null;
            await foreach (var segment in processor.ProcessAsync(samples, ct))
            {
                text.Append(segment.Text);
                language ??= segment.Language;
            }
            return new RecognitionResult(CollapseRepeats(text.ToString().Trim()), language);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Removes consecutive repeated sentences (a Whisper failure mode on short audio contexts).</summary>
    public static string CollapseRepeats(string text)
    {
        static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), "[^\\p{L}\\p{N}]+", " ").Trim();
        var parts = System.Text.RegularExpressions.Regex.Split(text, "(?<=[.!?…][\"”']?)\\s+");
        var kept = new List<string>(parts.Length);
        foreach (var p in parts)
        {
            var norm = Norm(p);
            if (norm.Length == 0) continue;
            if (kept.Count > 0 && Norm(kept[^1]) == norm) continue;
            kept.Add(p);
        }
        return string.Join(' ', kept);
    }

    private WhisperProcessor GetProcessor(int audioContext)
    {
        if (_processors.TryGetValue(audioContext, out var p)) return p;
        var language = _settings.Language is null or "" or "multi" or "auto" ? "auto" : _settings.Language;
        var builder = _factory.CreateBuilder()
            .WithLanguage(language)
            .WithThreads(_settings.Threads > 0 ? _settings.Threads : DefaultThreads)
            .WithNoContext()
            .WithSingleSegment()
            .WithTemperature(0);
        if (audioContext > 0) builder = builder.WithAudioContextSize(audioContext);
        // A shortened encoder context occasionally sends Whisper into a repetition loop, which also stalls decoding
        // for seconds (measured: 15–20 s on one clip). Speech is at most ~4 tokens/s: cap tokens by the audio length.
        var seconds = audioContext > 0 ? audioContext / 50.0 : 30;
        builder = builder.WithMaxTokensPerSegment((int)Math.Ceiling(16 + seconds * 8));
        var vocabulary = string.Join(", ", _settings.Keyterms.Where(k => !string.IsNullOrWhiteSpace(k)).Take(40));
        if (vocabulary.Length > 0) builder = builder.WithPrompt(vocabulary + ".");
        p = builder.Build();
        _processors[audioContext] = p;
        return p;
    }

    public async ValueTask DisposeAsync()
    {
        await Gate.WaitAsync();
        try
        {
            foreach (var p in _processors.Values) await p.DisposeAsync();
            _processors.Clear();
        }
        finally
        {
            Gate.Release();
        }
    }
}
