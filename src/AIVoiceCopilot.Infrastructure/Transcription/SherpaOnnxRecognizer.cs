using AIVoiceCopilot.Core.Transcription;
using SherpaOnnx;

namespace AIVoiceCopilot.Infrastructure.Transcription;

/// <summary>
/// True streaming recognition with Sherpa-ONNX (Apache 2.0) and a streaming transducer model (Zipformer or
/// NeMo/Nemotron cache-aware conformer). Audio is decoded incrementally as it arrives; nothing is re-transcribed.
/// </summary>
public sealed class SherpaOnnxRecognizer : IStreamingRecognizer
{
    private readonly OnlineRecognizer _recognizer;
    private readonly string? _language;

    /// <param name="modelDir">Extracted model folder (encoder/decoder/joiner .onnx + tokens.txt).</param>
    /// <param name="language">ISO code for multilingual models ("en", "es", "pt"); null or "multi" = auto-detect.</param>
    /// <param name="keyterms">Technical terms to boost (contextual biasing with modified beam search).</param>
    public SherpaOnnxRecognizer(string modelDir, int threads, string? language, IReadOnlyCollection<string>? keyterms = null)
    {
        var files = SherpaModelFiles.Find(modelDir) ?? throw new FileNotFoundException(
            $"No streaming transducer model (encoder/decoder/joiner .onnx + tokens.txt) found in {modelDir}.");

        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = files.Encoder;
        config.ModelConfig.Transducer.Decoder = files.Decoder;
        config.ModelConfig.Transducer.Joiner = files.Joiner;
        config.ModelConfig.Tokens = files.Tokens;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.NumThreads = threads > 0 ? threads : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";
        config.MaxActivePaths = 4;
        // Endpointing is done by the session (energy detector + adaptive silence), the same for every provider.
        config.EnableEndpoint = 0;
        config.Rule1MinTrailingSilence = 2.4f;
        config.Rule2MinTrailingSilence = 1.2f;
        config.Rule3MinUtteranceLength = 20f;

        _language = language is null or "multi" or "auto" ? null : language;
        UpperCaseModel = files.UpperCase;

        if (keyterms is { Count: > 0 })
        {
            var hotwords = HotwordTokenizer.Build(files.Tokens, keyterms, files.UpperCase);
            if (hotwords.Length > 0)
            {
                // Passed as a UTF-8 file: the in-memory buffer is marshalled as ANSI, which corrupts the "▁" token.
                var path = Path.Combine(Path.GetTempPath(), $"aivc-hotwords-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
                File.WriteAllText(path, hotwords + "\n", new System.Text.UTF8Encoding(false));
                var boosted = config;
                boosted.DecodingMethod = "modified_beam_search";
                boosted.HotwordsFile = path;
                boosted.HotwordsScore = 2.0f;
                var candidate = new OnlineRecognizer(boosted);
                if (Works(candidate))
                {
                    _recognizer = candidate;
                    HotwordsActive = true;
                    return;
                }
                // The native side rejected the list: keep recognising without biasing rather than failing.
            }
        }

        _recognizer = new OnlineRecognizer(config);
        if (!Works(_recognizer)) throw new InvalidOperationException($"Sherpa-ONNX could not load the model in {modelDir}.");
    }

    /// <summary>Technical terms are boosted (contextual biasing active).</summary>
    public bool HotwordsActive { get; }

    private static bool Works(OnlineRecognizer r)
    {
        try
        {
            using var s = r.CreateStream();
            s.AcceptWaveform(16000, new float[1600]);
            while (r.IsReady(s)) r.Decode(s);
            _ = r.GetResult(s).Text;
            return true;
        }
        catch (Exception)
        {
            return false; // a recognizer the native side failed to create has no handle
        }
    }

    /// <summary>The LibriSpeech Zipformer outputs upper-case text without punctuation; it is re-cased for display.</summary>
    public bool UpperCaseModel { get; }

    public IStreamingDecoder CreateDecoder() => new Decoder(this);

    public void Dispose() => _recognizer.Dispose();

    private sealed class Decoder : IStreamingDecoder
    {
        private static readonly float[] TailPadding = new float[16000 * 6 / 10]; // 0.6 s, as in the official examples
        private readonly SherpaOnnxRecognizer _owner;
        private OnlineStream _stream;

        public Decoder(SherpaOnnxRecognizer owner)
        {
            _owner = owner;
            _stream = NewStream();
        }

        private OnlineStream NewStream()
        {
            var s = _owner._recognizer.CreateStream();
            if (_owner._language is not null) s.SetOption("language", _owner._language);
            return s;
        }

        public string Accept(float[] samples)
        {
            lock (_owner._recognizer) // customer and microphone channels share one model: decode one at a time
            {
                _stream.AcceptWaveform(16000, samples);
                while (_owner._recognizer.IsReady(_stream)) _owner._recognizer.Decode(_stream);
                return Text();
            }
        }

        public string Finish()
        {
            lock (_owner._recognizer)
            {
                _stream.AcceptWaveform(16000, TailPadding);
                _stream.InputFinished();
                while (_owner._recognizer.IsReady(_stream)) _owner._recognizer.Decode(_stream);
                return Text();
            }
        }

        public void Reset()
        {
            // InputFinished cannot be undone on a stream, so a fresh stream starts the next utterance.
            _stream.Dispose();
            _stream = NewStream();
        }

        private string Text()
        {
            var t = _owner._recognizer.GetResult(_stream).Text.Trim();
            return _owner.UpperCaseModel ? SentenceCase(t) : t;
        }

        public void Dispose() => _stream.Dispose();
    }

    internal static string SentenceCase(string upper)
    {
        if (upper.Length == 0) return upper;
        var lower = upper.ToLowerInvariant();
        var words = lower.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
            if (words[i] == "i" || words[i].StartsWith("i'", StringComparison.Ordinal)) words[i] = "I" + words[i][1..];
        var s = string.Join(' ', words);
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}

/// <summary>Locates the model files inside an extracted Sherpa-ONNX model archive.</summary>
public sealed record SherpaModelFiles(string Encoder, string Decoder, string Joiner, string Tokens, bool UpperCase)
{
    public static SherpaModelFiles? Find(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var onnx = Directory.GetFiles(dir, "*.onnx");
        string? Pick(string part) =>
            onnx.Where(f => Path.GetFileName(f).StartsWith(part, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Contains(".int8", StringComparison.OrdinalIgnoreCase)) // smaller, faster on CPU
                .ThenByDescending(f => f.Contains("left-128", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
        var enc = Pick("encoder");
        // Zipformer int8 decoders are less accurate; the official examples pair an int8 encoder/joiner with fp32 decoder.
        var dec = onnx.Where(f => Path.GetFileName(f).StartsWith("decoder", StringComparison.OrdinalIgnoreCase))
                      .OrderBy(f => f.Contains(".int8", StringComparison.OrdinalIgnoreCase) && onnx.Count(x => Path.GetFileName(x).StartsWith("decoder")) > 1 ? 1 : 0)
                      .ThenByDescending(f => f.Contains("left-128", StringComparison.OrdinalIgnoreCase))
                      .FirstOrDefault();
        var join = Pick("joiner");
        var tokens = Path.Combine(dir, "tokens.txt");
        if (enc is null || dec is null || join is null || !File.Exists(tokens)) return null;
        // LibriSpeech-trained English models use upper-case BPE tokens.
        var upper = File.ReadLines(tokens).Take(300).Count(l => l.Any(char.IsUpper)) > File.ReadLines(tokens).Take(300).Count(l => l.Any(char.IsLower));
        return new SherpaModelFiles(enc, dec, join, tokens, upper);
    }
}

/// <summary>
/// Builds a Sherpa-ONNX hotwords list from plain terms by greedy longest-match tokenisation against the model's
/// tokens.txt ("▁KUBER NE TES"), so no external BPE vocabulary file is needed.
/// </summary>
public static class HotwordTokenizer
{
    public static string Build(string tokensFile, IEnumerable<string> terms, bool upperCase)
    {
        var vocab = new HashSet<string>(File.ReadLines(tokensFile).Select(l => l.Split(' ')[0]), StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var term in terms.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pieces = new List<string>();
            var ok = true;
            foreach (var w in term.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var word = "▁" + (upperCase ? w.ToUpperInvariant() : w.ToLowerInvariant());
                var pos = 0;
                while (pos < word.Length)
                {
                    var len = word.Length - pos;
                    while (len > 0 && !vocab.Contains(word.Substring(pos, len))) len--;
                    if (len == 0) { ok = false; break; }
                    pieces.Add(word.Substring(pos, len));
                    pos += len;
                }
                if (!ok) break;
            }
            if (ok && pieces.Count > 0) lines.Add(string.Join(' ', pieces));
        }
        return string.Join('\n', lines);
    }
}
