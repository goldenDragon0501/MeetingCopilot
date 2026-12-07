using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using AIVoiceCopilot.App.ViewModels;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.App.Services;

/// <summary>
/// Developer benchmark of the four call modes in the real app:
/// <c>AIVoiceCopilot.exe --bench-callmode &lt;VideoCall|VoiceCall|AudioOnly|Text&gt; --player &lt;LiveBench.exe&gt; --data &lt;dir&gt; --out &lt;file&gt; [--ids en01,en02] [--reaction 1000] [--screenshots &lt;dir&gt;]</c>.
/// <para>
/// The LiveBench player plays the spoken customer turns through the playback device; the app follows them exactly as
/// in a call (real capture, speech recognition, drafting and UI; in Video Call mode it also shows the player's animated
/// window as the customer's video). F8 is sent to the engine a fixed reaction time after each turn's speech ends
/// (no keyboard input is synthesised). In Text mode the turn's text is posted when its speech would have ended.
/// Settings are throwaway defaults (Balanced): the user's saved settings are never read or written.
/// </para>
/// </summary>
internal sealed class CallModeBenchRunner(MainWindow window, MainViewModel vm, SessionController session, string[] args)
{
    private const string PlayerProcessName = "AIVoiceCopilot.LiveBench";
    private readonly StringBuilder _report = new();

    private static string? Arg(string[] a, string name)
    {
        var i = Array.FindIndex(a, x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    private string? _outFile;

    /// <summary>Adds a report line and appends it to the file at once, so an abrupt exit keeps every finished turn.</summary>
    private void Line(string s = "")
    {
        _report.AppendLine(s);
        if (_outFile is not null) try { File.AppendAllText(_outFile, s + Environment.NewLine); } catch (IOException) { }
    }

    public async Task RunAsync()
    {
        var outFile = Arg(args, "--out") ?? "callmode-bench.txt";
        try { File.Delete(outFile); } catch (IOException) { }
        _outFile = outFile;
        Process? player = null;
        try
        {
            var mode = Enum.Parse<CallMode>(Arg(args, "--bench-callmode")!, ignoreCase: true);
            var dataDir = Arg(args, "--data")!;
            var reactionMs = int.Parse(Arg(args, "--reaction") ?? "1000", CultureInfo.InvariantCulture);
            var shotDir = Arg(args, "--screenshots");
            if (shotDir is not null) Directory.CreateDirectory(shotDir);
            Task Shot(string name) => SnapshotRunner.SaveWindowAsync(window, Path.Combine(shotDir!, name + ".png"));
            var ids = Arg(args, "--ids")?.Split(',').Select(i => "tts-en-scn-" + i.Trim()).ToHashSet();

            var s = session.Settings;
            OperatingModes.Apply(s, OperatingMode.Balanced);
            s.CallMode = mode;
            s.Audio.CustomerCaptureMode = Core.Audio.CaptureMode.ApplicationLoopback;
            s.Audio.CustomerProcessName = PlayerProcessName;
            s.Audio.CustomerDeviceId = null; // Audio Only: the default playback device
            s.Audio.CaptureMicrophone = false;
            s.Privacy.PersistSessions = false;
            if (Arg(args, "--engine-priority") is { } prio) s.Ai.EnginePriority = Enum.Parse<EnginePriority>(prio, ignoreCase: true);
            // 0.5.1: measure the configuration the configuration utility recommended (model, threads, GPU layers).
            if (Arg(args, "--model") is { Length: > 0 } modelFile) s.Ai.LocalFastModelFile = modelFile;
            if (Arg(args, "--threads") is { } threads) s.Ai.EngineThreads = int.Parse(threads, CultureInfo.InvariantCulture);
            if (Arg(args, "--gpu-layers") is { } layers) s.Ai.EngineGpuLayers = int.Parse(layers, CultureInfo.InvariantCulture);
            if (args.Contains("--legacy-memory")) session.Memory.AppendOnly = false; // 0.4 conversation layout (before/after)
            window.RefreshCallMode();

            // References: the scenario texts of the spoken turns (index.json written by LiveBench fetch-stt).
            var references = JsonSerializer.Deserialize<List<ClipInfo>>(File.ReadAllText(Path.Combine(dataDir, "index.json")))!
                .ToDictionary(c => c.Id, c => c.Reference);

            player = Process.Start(new ProcessStartInfo(Arg(args, "--player")!,
                $"play --data \"{dataDir}\" --prefix tts-en-scn-{(mode == CallMode.VideoCall ? " --video" : "")}{(mode == CallMode.Text ? " --silent" : "")}")
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            })!;
            var lines = Channel.CreateUnbounded<string>();
            _ = Task.Run(async () =>
            {
                while (await player.StandardOutput.ReadLineAsync() is { } l) lines.Writer.TryWrite(l);
                lines.Writer.TryComplete();
            });
            async Task<string> Expect(string prefix, int timeoutMs = 120_000)
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                while (true)
                {
                    var l = await lines.Reader.ReadAsync(cts.Token);
                    if (l.StartsWith(prefix, StringComparison.Ordinal)) return l;
                    if (l.StartsWith("ERROR", StringComparison.Ordinal)) throw new InvalidOperationException("Player: " + l);
                }
            }

            if (mode == CallMode.VideoCall)
            {
                var hwnd = new IntPtr(long.Parse((await Expect("HWND ")).Split(' ')[1], CultureInfo.InvariantCulture));
                window.LinkWindowForBenchmark(hwnd);
            }
            var clips = (await Expect("READY ")).Split(' ', 2)[1].Split(',').Where(c => ids is null || ids.Contains(c)).OrderBy(c => c).ToList();

            // Start the live session (the consent prompt is for real participants; the bench customer is synthetic speech).
            vm.ConfirmConsent = null;
            var aiReady = new TaskCompletionSource();
            session.HealthChanged += (c, d, l) => { if (c == "AI" && d.EndsWith("ready", StringComparison.Ordinal)) aiReady.TrySetResult(); };
            // Background load of everything else on the machine before the session starts (the app is idle here).
            var bgSelf0 = Cpu(Process.GetCurrentProcess()); var bgMachine0 = MachineBusy(); var bgWall = Stopwatch.StartNew();
            await Task.Delay(10_000);
            var backgroundBefore = ((MachineBusy() - bgMachine0) - (Cpu(Process.GetCurrentProcess()) - bgSelf0)).TotalSeconds / bgWall.Elapsed.TotalSeconds;
            await Application.Current.Dispatcher.InvokeAsync(vm.StartLiveAsync).Task.Unwrap();
            if (session.Mode != SessionMode.Live)
                throw new InvalidOperationException("The live session did not start: " + (session.ValidateAiProvider()
                    ?? Infrastructure.Transcription.SpeechProviderPlan.Validate(s.Transcription) ?? vm.Notice ?? "unknown reason"));
            await Task.WhenAny(aiReady.Task, Task.Delay(180_000));
            var engine = session.Engine!;
            var self = Process.GetCurrentProcess();
            var llama = FindEngineProcess(self);

            Line($"Call-mode benchmark: {CallModes.Label(mode)} · speech {s.Transcription.StreamingModel} · model {s.Ai.LocalFastModelFile} · engine threads {(s.Ai.EngineThreads > 0 ? s.Ai.EngineThreads.ToString(CultureInfo.InvariantCulture) : "auto")} · GPU layers {s.Ai.EngineGpuLayers} · engine priority {s.Ai.EnginePriority} · conversation layout {(session.Memory.AppendOnly ? "append-only (0.5)" : "legacy (0.4)")} · F8 {reactionMs} ms after the customer stops · {clips.Count} turns ({DateTime.Now:yyyy-MM-dd HH:mm})");
            Line($"  capture: {(mode == CallMode.Text ? "none (text posted when the turn's speech ends)" : mode == CallMode.AudioOnly ? "playback device loopback" : "application loopback of the player")}; video: {(CallModes.ShowsVideo(mode) ? "player window linked (30 fps)" : "off")}");
            Line();

            // The compositor (dwm) cannot be opened by a normal process, so the whole machine's busy time is measured
            // too: it includes dwm's video-thumbnail work, the player and everything else running.
            var cpu0 = (Cpu(self), Cpu(llama), MachineBusy());
            var wall = Stopwatch.StartNew();
            var finalLat = new List<double>(); var f8Text = new List<double>(); var f8Complete = new List<double>();
            var firstTranscript = new List<double>(); var firstLive = new List<double>(); var firstSentence = new List<double>();
            var firstLiveFromEnd = new List<double>(); var firstSentenceFromEnd = new List<double>();
            var publish = new List<double>(); var answerDone = new List<double>();
            int sentenceBeforeEnd = 0;
            var bd = new Breakdown();

            // Per-turn milestones, set once by the events (any thread) after the turn's speech onset / F8.
            long onsetTs = 0, f8Ts = 0, txTs = 0, liveTs = 0, sentenceTs = 0, revealTs = 0, revealTextTs = 0, answerDoneTs = 0;
            long turnAtTx = 0; // the engine turn this question opened (drafts of the previous question do not count)
            static void Mark(ref long field) => Interlocked.CompareExchange(ref field, Stopwatch.GetTimestamp(), 0);
            session.Store.Changed += c =>
            {
                if (Interlocked.Read(ref onsetTs) != 0 && c.Segment is { Speaker: Speaker.Customer } seg && !string.IsNullOrWhiteSpace(seg.Text)) { Mark(ref txTs); Interlocked.CompareExchange(ref turnAtTx, session.Engine?.TurnId ?? 0, 0); }
            };
            session.Buffer.LiveChanged += d =>
            {
                if (d is null || Interlocked.Read(ref onsetTs) == 0 || d.State == BufferState.Invalidated || d.Answer.Length == 0) return;
                if (Interlocked.Read(ref turnAtTx) is var t && (t == 0 || d.TurnId < t)) return;
                Mark(ref liveTs);
                if (d.IsComplete || System.Text.RegularExpressions.Regex.IsMatch(d.Answer, @"\p{L}[^.!?]{10,}[.!?]\s")) Mark(ref sentenceTs);
            };
            session.Buffer.RevealedChanged += d =>
            {
                if (d is null || Interlocked.Read(ref f8Ts) == 0) return;
                Mark(ref revealTs);
                if (d.Answer.Length > 0) Mark(ref revealTextTs);
                if (d.IsComplete || d.FollowUps.Count > 0) Mark(ref answerDoneTs);
            };
            static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
            int prepared = 0, streaming = 0, generatedOnF8 = 0, complete = 0, valid = 0, outdated = 0, transcriptComplete = 0, drafts = 0;
            var states = new Dictionary<string, int>();
            // 0.5.2: every text the panels received, checked again: none may repeat or speak as the customer.
            int liveRejected = 0, revealedRejected = 0, liveUpdates = 0;
            session.Buffer.LiveChanged += d => { if (d is { Answer.Length: > 0 }) { Interlocked.Increment(ref liveUpdates); if (EchoGuard.ValidateAnswer(d.Answer, d.BasisText, final: false).Rejected) Interlocked.Increment(ref liveRejected); } };
            session.Buffer.RevealedChanged += d => { if (d is { Answer.Length: > 0 } && EchoGuard.ValidateAnswer(d.Answer, d.BasisText, final: d.IsComplete).Rejected) Interlocked.Increment(ref revealedRejected); };
            long lastFinalTs = 0;
            session.Store.Changed += c => { if (c.Kind == TranscriptChangeKind.Finalized && c.Segment?.Speaker == Speaker.Customer) Interlocked.Exchange(ref lastFinalTs, Stopwatch.GetTimestamp()); };
            engine.Notice += n => Line($"   engine notice: {n}");

            foreach (var id in clips)
            {
                var m = session.Metrics;
                var c0 = (Hit: m.Counter(MetricNames.RevealHit), Stream: m.Counter(MetricNames.RevealStreaming), Miss: m.Counter(MetricNames.RevealMiss), Gen: m.Counter(MetricNames.Generations));
                Interlocked.Exchange(ref f8Ts, 0); Interlocked.Exchange(ref txTs, 0); Interlocked.Exchange(ref liveTs, 0);
                Interlocked.Exchange(ref sentenceTs, 0); Interlocked.Exchange(ref revealTs, 0); Interlocked.Exchange(ref answerDoneTs, 0);
                Interlocked.Exchange(ref onsetTs, 0); Interlocked.Exchange(ref revealTextTs, 0); Interlocked.Exchange(ref turnAtTx, 0);
                player.StandardInput.WriteLine("PLAY " + id);
                await Expect("ONSET " + id);
                var onset = Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref onsetTs, onset);
                // 0.5.2: optional screenshots (the window renders itself; no screen capture): the live response while
                // the customer is still speaking, the hidden final response before F8 and the revealed one after it.
                var speechEndTask = Expect("SPEECHEND " + id);
                var shotWhileSpeaking = false;
                while (!speechEndTask.IsCompleted)
                {
                    if (shotDir is not null && !shotWhileSpeaking && vm.HasLive && Interlocked.Read(ref liveTs) != 0)
                    {
                        shotWhileSpeaking = true;
                        await Task.Delay(1500); // a little more of the streamed answer
                        if (!speechEndTask.IsCompleted) { Line($"   while speaking: final panel visible={vm.HasResponse} · {window.DescribeScroll()} · live text='{vm.LiveText}'"); await Shot(id + "-1-live-while-speaking"); }
                    }
                    await Task.WhenAny(speechEndTask, Task.Delay(100));
                }
                await speechEndTask;
                var speechEnd = Stopwatch.GetTimestamp();
                var reference = references.GetValueOrDefault(id, "");
                if (mode == CallMode.Text) session.PostCustomerText(reference);

                await Task.Delay(reactionMs);
                if (shotDir is not null) { Line($"   before F8: final panel visible={vm.HasResponse} · live text='{vm.LiveText}'"); await Shot(id + "-2-before-f8"); }
                var heardAtF8 = engine.CurrentTurnText();
                var turnId = engine.TurnId;
                var f8 = Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref f8Ts, f8);
                session.Send(EngineCommand.Reveal);
                var done = await WaitAsync(() => session.Buffer.Revealed is { } r && r.TurnId == turnId && (r.IsComplete || r.State == BufferState.Failed), 90_000);
                var f8ToDone = Stopwatch.GetElapsedTime(f8).TotalMilliseconds;
                await Expect("DONE " + id);
                if (shotDir is not null) { await Task.Delay(300); Line($"   after F8: {window.DescribeScroll()}"); await Shot(id + "-3-after-f8"); }

                var shown = session.Buffer.Revealed;
                // The published answer can look complete (answer and both questions parsed) a moment before the stream ends
                // and the engine reports its statistics: wait for the draft's own completion.
                if (shown is not null)
                    await WaitAsync(() => engine.Timeline.For(turnId).Any(e => e.DraftId == shown.DraftId && e.Event is TimelineEvent.DraftCompleted or TimelineEvent.DraftCancelled), 5000);
                var heard = engine.CurrentTurnText();
                var entries = engine.Timeline.For(turnId);
                var f8Entry = entries.LastOrDefault(e => e.Event == TimelineEvent.F8);
                var first = entries.FirstOrDefault(e => e.Event == TimelineEvent.FirstRenderedAnswer && e.Timestamp >= f8Entry.Timestamp);
                var why = TurnTimeline.ExplainF8(entries);
                var lastFinal = Interlocked.Read(ref lastFinalTs);
                var finalMs = lastFinal > speechEnd ? (lastFinal - speechEnd) * 1000.0 / Stopwatch.Frequency : 0;
                if (mode != CallMode.Text) finalLat.Add(finalMs);
                if (done) { f8Complete.Add(f8ToDone); complete++; }
                long Read(ref long x) => Interlocked.Read(ref x);
                if (Read(ref txTs) is var tx and > 0) firstTranscript.Add(Ms(onset, tx));
                if (Read(ref liveTs) is var lv and > 0) { firstLive.Add(Ms(onset, lv)); firstLiveFromEnd.Add(Ms(speechEnd, lv)); }
                if (Read(ref sentenceTs) is var st and > 0)
                {
                    firstSentence.Add(Ms(onset, st)); firstSentenceFromEnd.Add(Ms(speechEnd, st));
                    if (st < speechEnd) sentenceBeforeEnd++;
                }
                if (Read(ref revealTs) is var rv and > 0) publish.Add(Ms(f8, rv));
                if (Read(ref revealTextTs) is var rt and > 0) f8Text.Add(Ms(f8, rt));
                if (Read(ref answerDoneTs) is var ad and > 0) answerDone.Add(Ms(f8, ad));
                prepared += (int)(m.Counter(MetricNames.RevealHit) - c0.Hit);
                streaming += (int)(m.Counter(MetricNames.RevealStreaming) - c0.Stream);
                generatedOnF8 += (int)(m.Counter(MetricNames.RevealMiss) - c0.Miss);
                drafts += (int)(m.Counter(MetricNames.Generations) - c0.Gen);
                var state = why.StartsWith("complete", StringComparison.Ordinal) ? "ready" : why.StartsWith("no draft", StringComparison.Ordinal) ? "no draft" : "still generating";
                states[state] = states.GetValueOrDefault(state) + 1;
                if (EndsHeard(reference, heardAtF8)) transcriptComplete++;
                if (shown is { IsComplete: true } && shown.Answer.Length > 0 && shown.FollowUps.Count == 2) valid++;
                if (shown is not null && BasisComparer.ChangesMeaning(shown.BasisText, heard)) outdated++;

                Line($"[{id}] final transcript {finalMs:F0} ms after speech end · F8 → first text {(Interlocked.Read(ref revealTextTs) is var r0 and > 0 ? Ms(f8, r0) : -1):F0} ms, complete {(done ? f8ToDone : -1):F0} ms · transcript complete at F8: {EndsHeard(reference, heardAtF8)}");
                Line($"   heard:  {heard}");
                Line($"   answer: {shown?.Answer}");
                Line($"   questions: {string.Join(" | ", shown?.FollowUps ?? Array.Empty<string>())}");
                Line($"   at F8: {why}");
                if (shown is not null) Line("   stages: " + bd.Add(entries, shown.DraftId, onset, speechEnd, f8));

                // The engine starts a new customer turn after 8 s without new customer words. Late finals count as
                // customer activity, so wait 9 s after both the speech end and the last final transcript.
                while (true)
                {
                    var last = Math.Max(speechEnd, Interlocked.Read(ref lastFinalTs));
                    var gap = 9000 - Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                    if (gap <= 0) break;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(gap, 1000)));
                }
            }

            self.Refresh(); llama?.Refresh();
            var sec = wall.Elapsed.TotalSeconds;
            var n = clips.Count;
            Line();
            Line("Summary");
            Line($"  speech onset → first customer transcription {Format(firstTranscript)}{(mode == CallMode.Text ? " (Text: the message is posted when the speech would end)" : "")}");
            if (mode != CallMode.Text) Line($"  customer speech end → final transcript   {Format(finalLat)}");
            Line($"  speech onset → first live AI text        {Format(firstLive)}");
            Line($"  speech end → first live AI text          {Format(firstLiveFromEnd)} (negative: while the customer was still speaking)");
            Line($"  speech onset → first useful live sentence {Format(firstSentence)}");
            Line($"  speech end → first useful live sentence  {Format(firstSentenceFromEnd)} · ready before the customer stopped: {sentenceBeforeEnd}/{n}");
            Line($"  F8 → publication (final panel shows it)  {Format(publish)}");
            Line($"  F8 → first visible answer text          {Format(f8Text)}");
            Line($"  F8 → complete spoken answer             {Format(answerDone)}");
            Line($"  F8 → complete with both follow-ups      {Format(f8Complete)} ({complete}/{n} completed)");
            Line($"  state at F8                             {string.Join(", ", states.Select(kv => $"{kv.Key} {kv.Value}"))}");
            Line($"  prepared (Ready) {prepared} · streaming {streaming} · generated on F8 {generatedOnF8} · drafts {drafts} ({(double)drafts / Math.Max(1, n):F1} per turn)");
            Line($"  live updates that repeated or spoke as the customer: {liveRejected} of {liveUpdates} · revealed: {revealedRejected}");
            Line($"  customer's last words in the transcript at F8   {transcriptComplete}/{n}");
            Line($"  valid published answers (answer + 2 questions)  {valid}/{n} · published answers built on an incomplete transcript (meaning changed later) {outdated}");
            Line($"  CPU (average cores over {sec:F0} s): app {(Cpu(self) - cpu0.Item1).TotalSeconds / sec:F2} · model engine {(Cpu(llama) - cpu0.Item2).TotalSeconds / sec:F2} · whole machine {(MachineBusy() - cpu0.Item3).TotalSeconds / sec:F2} of {Environment.ProcessorCount}");
            Line($"  RAM: app {self.PeakWorkingSet64 / 1048576.0:F0} MB peak · model engine {(llama?.WorkingSet64 ?? 0) / 1048576.0:F0} MB");
            var other = ((MachineBusy() - cpu0.Item3) - (Cpu(self) - cpu0.Item1) - (Cpu(llama) - cpu0.Item2)).TotalSeconds / sec;
            Line($"  background CPU (other software): {backgroundBefore:F2} cores before the session · {other:F2} cores during the run (of {Environment.ProcessorCount})");
            Line();
            Line("Stages of the published answer (the draft F8 published)");
            foreach (var l in bd.Summary()) Line("  " + l);
        }
        catch (Exception ex)
        {
            Line("FAILED: " + ex);
        }
        finally
        {
            try { player?.StandardInput.WriteLine("QUIT"); if (player is not null && !player.WaitForExit(3000)) player.Kill(); } catch { }
            File.WriteAllText(outFile, _report.ToString());
            await session.StopAsync();
            Application.Current.Shutdown();
        }
    }

    private sealed record ClipInfo(string Id, string Reference);

    /// <summary>Whether the transcript at F8 already contains the end of what the customer said (last 3 words).</summary>
    internal static bool EndsHeard(string reference, string heard)
    {
        static string[] Words(string t) => System.Text.RegularExpressions.Regex.Matches(t.ToLowerInvariant(), @"\p{L}[\p{L}']*").Select(x => x.Value).ToArray();
        var r = Words(reference);
        if (r.Length == 0) return true;
        var h = string.Join(' ', Words(heard));
        var tail = r.TakeLast(3).ToArray();
        return tail.Count(w => h.Contains(w, StringComparison.Ordinal)) >= Math.Min(2, tail.Length);
    }

    private static TimeSpan Cpu(Process? p)
    {
        try { return p?.TotalProcessorTime ?? TimeSpan.Zero; } catch { return TimeSpan.Zero; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    /// <summary>CPU time used by everything on the machine (kernel time includes idle, so idle is subtracted).</summary>
    private static TimeSpan MachineBusy() =>
        GetSystemTimes(out var idle, out var kernel, out var user) ? TimeSpan.FromTicks(kernel + user - idle) : TimeSpan.Zero;

    private static Process? FindEngineProcess(Process self)
    {
        // The engine this app started: the newest llama-server started after the app.
        return Process.GetProcessesByName("llama-server")
            .Where(p => { try { return p.StartTime >= self.StartTime; } catch { return false; } })
            .OrderByDescending(p => p.StartTime).FirstOrDefault();
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }
        return condition();
    }

    private static string Format(List<double> v)
    {
        if (v.Count == 0) return "n/a";
        var s = v.OrderBy(x => x).ToList();
        double P(double q) => s[(int)Math.Min(s.Count - 1, Math.Round(q * (s.Count - 1)))];
        return $"P50 {P(0.5):F0} ms · P90 {P(0.9):F0} ms · min {s[0]:F0} · max {s[^1]:F0} (n={s.Count})";
    }
}
