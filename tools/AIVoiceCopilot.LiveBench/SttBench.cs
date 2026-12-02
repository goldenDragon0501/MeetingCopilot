using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.Security;
using AIVoiceCopilot.Infrastructure.Transcription;

namespace AIVoiceCopilot.LiveBench;

/// <summary>
/// Speech-recognition benchmark on identical clips for every provider.
/// <para>
/// Local providers run as fast as the CPU allows, under a <b>simulated real-time clock</b>: chunk i becomes available
/// at (i+1)·20 ms of audio, and processing of a chunk starts when it is available and the previous chunk is done.
/// The measured processing time of every chunk therefore yields exactly the timestamps a live run would produce
/// (single consumer, as in the app), including falling behind, without waiting in real time. Cloud providers run in
/// real time (audio paced at 20 ms per chunk).
/// </para>
/// </summary>
internal static class SttBench
{
    internal sealed record ClipResult(SttClip Clip, string Hypothesis, double FirstPartialMs, double FinalLatencyMs, int Partials,
        double AudioSec, double ProcessSec, double CpuSec, int Errors, int RefWords, int TermsHit);

    public static async Task<string> RunAsync(string provider, string dataDir, string? langFilter, TranscriptionSettings settings, string? label)
    {
        var clips = SttData.LoadIndex(dataDir).Where(c => langFilter is null || langFilter.Split(',').Contains(c.Lang)).ToList();
        var report = new StringBuilder();
        void Line(string s = "") { Console.WriteLine(s); report.AppendLine(s); }
        Line($"STT benchmark: provider={provider} {label} clips={clips.Count} endpoint={settings.EndpointingMinMs}-{settings.EndpointingMaxMs} ms interim={settings.InterimIntervalMs} ms keyterms={settings.Keyterms.Count} ({DateTime.Now:yyyy-MM-dd HH:mm})");

        var results = new List<ClipResult>();
        var proc = Process.GetCurrentProcess();
        var memBefore = proc.WorkingSet64;
        IDisposable? shared = null;
        try
        {
            foreach (var lang in clips.Select(c => c.Lang).Distinct())
            {
                var langSettings = Clone(settings);
                if (langSettings.Language is "multi" or "auto" || string.IsNullOrEmpty(langSettings.Language)) langSettings.Language = lang;
                var factory = CreateFactory(provider, langSettings, out shared);
                foreach (var clip in clips.Where(c => c.Lang == lang))
                {
                    var r = await RunClipAsync(factory, clip, provider.StartsWith("deepgram"));
                    results.Add(r);
                    Line($"[{clip.Id}] first partial {Fmt(r.FirstPartialMs)} · final after speech end {Fmt(r.FinalLatencyMs)} · RTF {r.ProcessSec / r.AudioSec:F2} · CPU {r.CpuSec / r.AudioSec:F2} cores · WER {100.0 * r.Errors / Math.Max(1, r.RefWords):F1}%" +
                         (clip.Terms.Length > 0 ? $" · terms {r.TermsHit}/{clip.Terms.Length}" : ""));
                    Line($"   ref: {clip.Reference}");
                    Line($"   hyp: {r.Hypothesis}");
                }
                shared?.Dispose(); shared = null;
            }
        }
        finally { shared?.Dispose(); }
        proc.Refresh();

        Line();
        Line("Summary");
        foreach (var group in results.GroupBy(r => r.Clip.Id.StartsWith("tts") ? "en-technical" : r.Clip.Lang).OrderBy(g => g.Key))
        {
            var errors = group.Sum(r => r.Errors); var words = group.Sum(r => r.RefWords);
            var terms = group.Sum(r => r.TermsHit); var termTotal = group.Sum(r => r.Clip.Terms.Length);
            Line($"  {group.Key,-13} WER {100.0 * errors / Math.Max(1, words):F1}% ({errors}/{words} words, {group.Count()} clips)" + (termTotal > 0 ? $" · technical terms recognised {terms}/{termTotal}" : ""));
        }
        var first = results.Where(r => r.FirstPartialMs >= 0).Select(r => r.FirstPartialMs).ToList();
        var fin = results.Where(r => r.FinalLatencyMs >= 0).Select(r => r.FinalLatencyMs).ToList();
        Line($"  audio start of speech → first partial   {Stats.Format(first)}");
        Line($"  speech end → final transcript           {Stats.Format(fin)}");
        Line($"  real-time factor (processing / audio)   {results.Sum(r => r.ProcessSec) / results.Sum(r => r.AudioSec):F2}");
        Line($"  CPU while listening                     {results.Sum(r => r.CpuSec) / results.Sum(r => r.AudioSec):F2} cores on average (of {Environment.ProcessorCount})");
        Line($"  working set of the benchmark process    {proc.WorkingSet64 / 1048576.0:F0} MB (peak {proc.PeakWorkingSet64 / 1048576.0:F0} MB; {memBefore / 1048576.0:F0} MB before models)");
        return report.ToString();
    }

    private static string Fmt(double ms) => ms < 0 ? "n/a" : $"{ms:F0} ms";

    private static TranscriptionSettings Clone(TranscriptionSettings s) => new()
    {
        Provider = s.Provider, Language = s.Language, WhisperModelFile = s.WhisperModelFile, SpeechThresholdDb = s.SpeechThresholdDb,
        EndpointingMinMs = s.EndpointingMinMs, EndpointingMaxMs = s.EndpointingMaxMs, InterimIntervalMs = s.InterimIntervalMs,
        MaxUtteranceMs = s.MaxUtteranceMs, Threads = s.Threads, Keyterms = new List<string>(s.Keyterms),
    };

    private static Func<ITranscriptionSession> CreateFactory(string provider, TranscriptionSettings s, out IDisposable? shared)
    {
        var models = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIVoiceCopilot", "models");
        shared = null;
        if (provider.StartsWith("whisper"))
        {
            var file = provider.Contains(':') ? provider[(provider.IndexOf(':') + 1)..] : "ggml-base-q5_1.bin";
            var rec = new WhisperRecognizer(Path.Combine(models, file), s);
            shared = (object)rec as IDisposable;
            return () => new StreamingSpeechSession(Speaker.Customer, rec, s, new LatencyMetrics());
        }
        if (provider.StartsWith("sherpa:"))
        {
            var dir = Path.Combine(models, "sherpa", provider["sherpa:".Length..]);
            var rec = new SherpaOnnxRecognizer(dir, s.Threads, s.Language, s.Keyterms);
            shared = rec;
            return () => new IncrementalSpeechSession(Speaker.Customer, rec, s, new LatencyMetrics());
        }
        if (provider.StartsWith("deepgram"))
        {
            var key = CredentialStore.Get(CredentialNames.Deepgram) ?? throw new InvalidOperationException("No Deepgram key (Credential Manager AIVoiceCopilot:Deepgram or DEEPGRAM_API_KEY).");
            return () => new DeepgramFluxSession(Speaker.Customer, key, s, new LatencyMetrics());
        }
        throw new ArgumentException("provider: whisper[:file] | sherpa:<model folder> | deepgram");
    }

    private static async Task<ClipResult> RunClipAsync(Func<ITranscriptionSession> factory, SttClip clip, bool realTime)
    {
        var pcm = SttData.ReadWav(clip.Wav);
        var chunks = new List<AudioChunk>();
        const int samplesPerChunk = 320; // 20 ms
        for (var i = 0; i + samplesPerChunk <= pcm.Length; i += samplesPerChunk)
        {
            var bytes = new byte[samplesPerChunk * 2];
            Buffer.BlockCopy(pcm, i * 2, bytes, 0, bytes.Length);
            chunks.Add(new AudioChunk(Speaker.Customer, bytes, bytes.Length, 0, 0));
        }
        var (onsetMs, offsetMs) = SpeechBounds(pcm);

        var finals = new List<(double At, string Text)>();
        double firstPartial = -1;
        var partials = 0;
        await using var session = factory();
        var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
        var wall = Stopwatch.StartNew();

        if (!realTime)
        {
            var reader = new SimulatedRealTimeReader(chunks);
            await session.RunAsync(reader, u =>
            {
                var at = reader.VirtualNowMs;
                Record(u, at);
                return ValueTask.CompletedTask;
            }, CancellationToken.None);
            wall.Stop();
        }
        else
        {
            var channel = Channel.CreateUnbounded<AudioChunk>();
            using var cts = new CancellationTokenSource();
            var run = session.RunAsync(channel.Reader, u => { Record(u, wall.Elapsed.TotalMilliseconds); return ValueTask.CompletedTask; }, cts.Token);
            for (var i = 0; i < chunks.Count; i++)
            {
                var due = (i + 1) * 20.0;
                var wait = due - wall.Elapsed.TotalMilliseconds;
                if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
                channel.Writer.TryWrite(chunks[i]);
            }
            await Task.Delay(3000); // allow the end-of-turn result to arrive
            channel.Writer.TryComplete();
            await run;
            wall.Stop();
        }
        var cpu = (Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalSeconds;

        void Record(TranscriptUpdate u, double at)
        {
            if (u.Text.Length == 0) return;
            if (firstPartial < 0) firstPartial = at - onsetMs;
            if (u.IsFinal) finals.Add((at, u.Text)); else partials++;
        }

        var hyp = string.Join(' ', finals.Select(f => f.Text));
        var (errors, words) = WordErrors(clip.Reference, hyp);
        var termsHit = clip.Terms.Count(t => Collapse(hyp).Contains(Collapse(t)));
        var finalLatency = finals.Count == 0 ? -1 : finals[^1].At - offsetMs;
        var audioSec = chunks.Count * 0.02;
        var processSec = realTime ? audioSec : wall.Elapsed.TotalSeconds;
        return new ClipResult(clip, hyp, firstPartial, finalLatency, partials, audioSec, processSec, cpu, errors, words, termsHit);
    }

    /// <summary>First and last 20 ms chunk at or above −45 dBFS (the app's default speech threshold).</summary>
    private static (double OnsetMs, double OffsetMs) SpeechBounds(short[] pcm)
    {
        double onset = -1, offset = 0;
        for (int i = 0, c = 0; i + 320 <= pcm.Length; i += 320, c++)
        {
            double sum = 0;
            for (var k = 0; k < 320; k++) { var v = pcm[i + k] / 32768.0; sum += v * v; }
            var db = 10 * Math.Log10(sum / 320 + 1e-12);
            if (db >= -45) { if (onset < 0) onset = c * 20; offset = (c + 1) * 20; }
        }
        return (Math.Max(0, onset), offset);
    }

    internal static string Normalize(string s)
    {
        s = s.ToLowerInvariant().Replace('’', '\'');
        s = Regex.Replace(s, @"[^\p{L}\p{N}' ]", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string Collapse(string s) => Regex.Replace(Normalize(s), @"[\s'-]", "");

    /// <summary>Word-level Levenshtein distance (substitutions + deletions + insertions) and reference length.</summary>
    internal static (int Errors, int Words) WordErrors(string reference, string hypothesis)
    {
        var r = Normalize(reference).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var h = Normalize(hypothesis).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var d = new int[r.Length + 1, h.Length + 1];
        for (var i = 0; i <= r.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= h.Length; j++) d[0, j] = j;
        for (var i = 1; i <= r.Length; i++)
        for (var j = 1; j <= h.Length; j++)
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
        return (d[r.Length, h.Length], r.Length);
    }
}

/// <summary>
/// Channel reader that replays audio chunks under a simulated real-time clock (see <see cref="SttBench"/>).
/// <see cref="Count"/> reports how many chunks would be queued at the current virtual time, so providers that skip
/// work when behind (the Whisper fallback) behave exactly as live.
/// </summary>
internal sealed class SimulatedRealTimeReader : ChannelReader<AudioChunk>
{
    private readonly List<AudioChunk> _chunks;
    private readonly Stopwatch _wall = Stopwatch.StartNew();
    private int _next;
    private double _startVirtual;   // virtual start time of the chunk being processed
    private double _startWall;      // wall time when it was handed out

    public SimulatedRealTimeReader(List<AudioChunk> chunks) => _chunks = chunks;

    /// <summary>Virtual (live-equivalent) time now, in ms since the clip started.</summary>
    public double VirtualNowMs => _startVirtual + (_wall.Elapsed.TotalMilliseconds - _startWall);

    public override bool CanCount => true;
    public override int Count => Math.Max(0, Math.Min(_chunks.Count, (int)(VirtualNowMs / 20.0)) - _next);

    public override bool TryRead([MaybeNullWhen(false)] out AudioChunk item)
    {
        if (_next >= _chunks.Count) { item = default; return false; }
        var now = _wall.Elapsed.TotalMilliseconds;
        var previousDone = _next == 0 ? 0 : _startVirtual + (now - _startWall);
        var available = (_next + 1) * 20.0;
        _startVirtual = Math.Max(available, previousDone);
        _startWall = now;
        item = _chunks[_next++];
        return true;
    }

    public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(_next < _chunks.Count);
}
