using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.AI;
using AIVoiceCopilot.Infrastructure.Transcription;

namespace AIVoiceCopilot.LiveBench;

/// <summary>
/// End-to-end, real time: customer audio → speech provider → predictive engine → real local model → F8.
/// Audio is played into the pipeline at real speed; F8 is pressed a fixed reaction time after the customer stops
/// talking, as a person would. Everything else (drafts, cancellations, publication) is the app's own code.
/// </summary>
internal static class E2eBench
{
    internal sealed record Config(string Name, string SttProvider, TranscriptionSettings Stt, PredictionSettings Prediction, bool Grammar);

    public static bool Timelines = true;

    public static Config Before() => new("before (0.2.0 logic)", "whisper",
        new TranscriptionSettings { Language = "en", EndpointingMinMs = 650, EndpointingMaxMs = 650, InterimIntervalMs = 700 },
        new PredictionSettings
        {
            LiveDrafting = true, SemanticRestart = false, FixedRefreshIntervalMs = 1800, LiveMinWordsMin = 7, LiveMinWordsMax = 7,
            MinWords = 4, DebounceMs = 250, MinRestartIntervalMs = 400,
        },
        Grammar: false);

    public static Config After(string sttProvider, Core.Settings.ResponseLength length = Core.Settings.ResponseLength.Adaptive) => new($"v0.4 ({length})", sttProvider,
        new TranscriptionSettings { Language = "en" },
        new PredictionSettings { LiveDrafting = true, ResponseLength = length },
        Grammar: true);

    public static async Task<string> RunAsync(Config cfg, string dataDir, string url, string model, int? serverPid, int reactionMs, string idPrefix)
    {
        var clips = SttData.LoadIndex(dataDir).Where(c => c.Id.StartsWith(idPrefix)).ToList();
        var report = new StringBuilder();
        void Line(string s = "") { Console.WriteLine(s); report.AppendLine(s); }
        Line($"End-to-end benchmark: {cfg.Name} · speech={cfg.SttProvider} · model={model} · F8 {reactionMs} ms after the customer stops · {clips.Count} turns ({DateTime.Now:yyyy-MM-dd HH:mm})");

        using var provider = new OpenAiCompatibleProvider(null, url, options: new OpenAiCompatibleOptions { Name = "local", LlamaCppExtensions = true, ConstrainOutput = cfg.Grammar });
        var engineProc = serverPid is int pid ? Process.GetProcessById(pid) : null;
        var self = Process.GetCurrentProcess();
        var cpuSelf0 = self.TotalProcessorTime; var cpuEng0 = engineProc?.TotalProcessorTime ?? TimeSpan.Zero;
        var wallAll = Stopwatch.StartNew();
        double peakEngineMb = 0;

        IStreamingRecognizer? sherpa = null;
        WhisperRecognizer? whisper = null;
        var models = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIVoiceCopilot", "models");
        if (cfg.SttProvider.StartsWith("sherpa:")) sherpa = new SherpaOnnxRecognizer(Path.Combine(models, "sherpa", cfg.SttProvider[7..]), 0, "en");
        else whisper = new WhisperRecognizer(Path.Combine(models, "ggml-base-q5_1.bin"), cfg.Stt);

        var firstPartial = new List<double>(); var finalLat = new List<double>(); var f8Text = new List<double>(); var f8Complete = new List<double>();
        var ttft = new List<double>(); var complete = new List<double>();
        var f8States = new List<string>();
        var readyAfterSpeechEnd = new List<double>(); var notReadyTurns = 0;
        int prepared = 0, streaming = 0, missed = 0, drafts = 0, cancelled = 0, unnecessary = 0, staleRejected = 0, outdatedPublished = 0, valid = 0;

        foreach (var clip in clips)
        {
            var metrics = new LatencyMetrics();
            var store = new TranscriptStore();
            var buffer = new ResponseBuffer();
            var ai = new AiSettings { Provider = AiProviderKind.LocalEngine, LocalFastModelFile = model, UseStrongModelForComplex = false };
            await using var engine = new PredictiveEngine(store, buffer, new ConversationMemory(), () => provider, ai, cfg.Prediction, metrics);
            var cancelledBases = new List<string>();
            buffer.LiveChanged += d => { if (d is { State: BufferState.Invalidated }) lock (cancelledBases) cancelledBases.Add(d.BasisText); };

            await using ITranscriptionSession session = sherpa is not null
                ? new IncrementalSpeechSession(Speaker.Customer, sherpa, cfg.Stt, metrics)
                : new StreamingSpeechSession(Speaker.Customer, whisper!, cfg.Stt, metrics);

            var pcm = SttData.ReadWav(clip.Wav);
            var (onsetMs, offsetMs) = Bounds(pcm);
            var wall = Stopwatch.StartNew();
            var wallStartTs = Stopwatch.GetTimestamp();
            double fp = -1, lastFinal = -1;
            var channel = Channel.CreateUnbounded<AudioChunk>();
            using var cts = new CancellationTokenSource();
            var stt = session.RunAsync(channel.Reader, async u =>
            {
                if (u.Text.Length > 0 && fp < 0) fp = wall.Elapsed.TotalMilliseconds - onsetMs;
                if (u.IsFinal && u.Text.Length > 0) lastFinal = wall.Elapsed.TotalMilliseconds;
                await engine.PostAsync(u, cts.Token);
            }, cts.Token);

            // Play the audio in real time; press F8 a human reaction time after the customer stops talking.
            var chunks = pcm.Length / 320;
            var f8At = offsetMs + reactionMs;
            var f8Sent = false;
            long f8Stamp = 0;
            for (var i = 0; i < chunks || !f8Sent; i++)
            {
                var due = (i + 1) * 20.0;
                var wait = due - wall.Elapsed.TotalMilliseconds;
                if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
                if (i < chunks)
                {
                    if (i == (int)(onsetMs / 20)) engine.MarkCustomerSpeechStart();
                    var bytes = new byte[640];
                    Buffer.BlockCopy(pcm, i * 640, bytes, 0, 640);
                    channel.Writer.TryWrite(new AudioChunk(Speaker.Customer, bytes, 640, 0, Stopwatch.GetTimestamp()));
                }
                else
                {
                    channel.Writer.TryWrite(new AudioChunk(Speaker.Customer, new byte[640], 640, 0, Stopwatch.GetTimestamp())); // room tone
                }
                if (!f8Sent && wall.Elapsed.TotalMilliseconds >= f8At)
                {
                    f8Stamp = Stopwatch.GetTimestamp();
                    engine.Send(EngineCommand.Reveal);
                    f8Sent = true;
                }
            }
            var done = await WaitAsync(() => buffer.Revealed is { IsComplete: true } || buffer.Revealed?.State == BufferState.Failed, 60_000);
            var f8ToComplete = Stopwatch.GetElapsedTime(f8Stamp).TotalMilliseconds;
            channel.Writer.TryComplete();
            cts.Cancel();
            try { await stt; } catch (OperationCanceledException) { }

            var finalText = engine.CurrentTurnText();
            var shown = buffer.Revealed;
            if (fp >= 0) firstPartial.Add(fp);
            if (lastFinal >= 0) finalLat.Add(Math.Max(0, lastFinal - offsetMs));
            if (metrics.Summarize(MetricNames.RevealFirstText) is { } ft) f8Text.Add(ft.P50);
            if (done) f8Complete.Add(f8ToComplete);
            if (metrics.Summarize(MetricNames.AiFirstToken) is { } t1) ttft.AddRange(Enumerable.Repeat(t1.P50, 1));
            if (metrics.Summarize(MetricNames.AiComplete) is { } c1) complete.Add(c1.P50);
            prepared += (int)metrics.Counter(MetricNames.RevealHit);
            streaming += (int)metrics.Counter(MetricNames.RevealStreaming);
            missed += (int)metrics.Counter(MetricNames.RevealMiss);
            drafts += (int)metrics.Counter(MetricNames.Generations);
            staleRejected += (int)metrics.Counter(MetricNames.StaleRejected);
            lock (cancelledBases)
            {
                cancelled += cancelledBases.Count;
                unnecessary += cancelledBases.Count(b => !BasisComparer.ChangesMeaning(b, finalText));
            }
            if (shown is not null && BasisComparer.ChangesMeaning(shown.BasisText, finalText)) outdatedPublished++;
            if (shown is { IsComplete: true } && shown.FollowUps.Count == 2 && shown.Answer.Length > 0) valid++;

            var outcome = metrics.Counter(MetricNames.RevealHit) > 0 ? "prepared (Ready)" : metrics.Counter(MetricNames.RevealStreaming) > 0 ? "streaming" : "generated on F8";
            Line($"[{clip.Id}] first partial {fp:F0} ms · final {Math.Max(0, lastFinal - offsetMs):F0} ms after speech end · F8 → {outcome}, first text {(metrics.Summarize(MetricNames.RevealFirstText)?.P50 ?? -1):F0} ms, complete {(done ? f8ToComplete : -1):F0} ms · drafts {metrics.Counter(MetricNames.Generations)}, cancelled {cancelledBases.Count}");
            Line($"   heard:  {finalText}");
            Line($"   answer: {shown?.Answer}");
            foreach (var tid in engine.Timeline.TurnIds())
            {
                var entries = engine.Timeline.For(tid);
                var why = TurnTimeline.ExplainF8(entries);
                var speechEndTs = wallStartTs + (long)(offsetMs * Stopwatch.Frequency / 1000.0);
                var lastDone = entries.LastOrDefault(e => e.Event == TimelineEvent.DraftCompleted);
                var lastStart = entries.LastOrDefault(e => e.Event == TimelineEvent.DraftStarted);
                if (lastDone.Timestamp != 0 && lastDone.DraftId == lastStart.DraftId)
                {
                    var lag = (lastDone.Timestamp - speechEndTs) * 1000.0 / Stopwatch.Frequency;
                    readyAfterSpeechEnd.Add(Math.Max(0, lag));
                    Line($"   complete answer {(lag <= 0 ? $"ready {-lag:F0} ms before" : $"ready {lag:F0} ms after")} the customer stopped");
                }
                else notReadyTurns++;
                if (why != "F8 not pressed") { f8States.Add(why.StartsWith("complete") ? "ready" : why.StartsWith("no draft") ? "no draft" : "still generating"); Line($"   at F8: {why}"); }
                if (Timelines) Line("   timeline:\n" + string.Join("\n", TurnTimeline.Format(entries).Split(Environment.NewLine).Select(l => "     " + l)));
            }
            if (engineProc is not null) { engineProc.Refresh(); peakEngineMb = Math.Max(peakEngineMb, engineProc.WorkingSet64 / 1048576.0); }
        }

        self.Refresh();
        var wallSec = wallAll.Elapsed.TotalSeconds;
        var cpuSelf = (self.TotalProcessorTime - cpuSelf0).TotalSeconds;
        var cpuEng = engineProc is null ? 0 : (engineProc.TotalProcessorTime - cpuEng0).TotalSeconds;
        var n = clips.Count;
        Line();
        Line("Summary");
        Line($"  audio start of speech → first partial transcript  {Stats.Format(firstPartial)}");
        Line($"  customer speech end → final transcript            {Stats.Format(finalLat)}");
        Line($"  AI time to first token (per turn, median draft)   {Stats.Format(ttft)}");
        Line($"  AI complete response (per turn, median draft)     {Stats.Format(complete)}");
        Line($"  F8 → first visible answer text                    {Stats.Format(f8Text)}");
        Line($"  F8 → complete answer                              {Stats.Format(f8Complete)}");
        Line($"  prepared response available at F8 (Ready)         {prepared}/{n} ({100.0 * prepared / n:F0}%); still streaming {streaming}; generated on F8 {missed}");
        Line($"  drafts started                                    {drafts} ({(double)drafts / n:F1} per turn)");
        Line($"  drafts cancelled                                  {cancelled}; unnecessary (cancelled draft still matched the final meaning) {unnecessary} ({(cancelled == 0 ? 0 : 100.0 * unnecessary / cancelled):F0}%)");
        Line($"  stale drafts rejected by F8                       {staleRejected}; outdated answers published {outdatedPublished}");
        Line($"  customer stops → complete current answer          {Stats.Format(readyAfterSpeechEnd)} (0 = ready before they stopped; {notReadyTurns} turns never completed)");
        Line($"  state at F8                                       " + string.Join(", ", f8States.GroupBy(s => s).Select(g => $"{g.Key} {g.Count()}")));
        Line($"  valid published answers (answer + 2 questions)    {valid}/{n}");
        Line($"  CPU: app pipeline {cpuSelf / wallSec:F2} cores, local model {cpuEng / wallSec:F2} cores (average over {wallSec:F0} s) · RAM: app {self.PeakWorkingSet64 / 1048576.0:F0} MB peak, model engine {peakEngineMb:F0} MB");

        sherpa?.Dispose();
        if (whisper is not null) await whisper.DisposeAsync();
        return report.ToString();
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    internal static (double OnsetMs, double OffsetMs) Bounds(short[] pcm)
    {
        double onset = -1, offset = 0;
        for (int i = 0, c = 0; i + 320 <= pcm.Length; i += 320, c++)
        {
            double sum = 0;
            for (var k = 0; k < 320; k++) { var v = pcm[i + k] / 32768.0; sum += v * v; }
            if (10 * Math.Log10(sum / 320 + 1e-12) >= -45) { if (onset < 0) onset = c * 20; offset = (c + 1) * 20; }
        }
        return (Math.Max(0, onset), offset);
    }
}
