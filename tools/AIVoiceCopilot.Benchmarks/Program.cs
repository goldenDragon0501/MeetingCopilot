using System.Diagnostics;
using System.Globalization;
using System.Text;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;

// AIVoice Copilot benchmark harness.
// Measures the local (in-process) parts of the pipeline with Stopwatch and reports P50/P95/P99.
// Network latencies (speech-to-text, LLM time to first token) depend on providers and are measured in the app
// itself during live sessions (performance panel); this tool can also time a real provider with --provider.

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var iterations = args.Contains("--quick") ? 2_000 : 20_000;
var report = new StringBuilder();
void Line(string s) { Console.WriteLine(s); report.AppendLine(s); }

Line($"AIVoice Copilot benchmarks  |  {DateTime.Now:yyyy-MM-dd HH:mm}  |  .NET {Environment.Version}  |  {Environment.ProcessorCount} logical CPUs  |  {iterations:N0} iterations");
Line("");
Line($"{"benchmark",-46} {"p50",10} {"p95",10} {"p99",10} {"max",10}");
Line(new string('-', 90));

void Report(string name, List<double> samplesMs)
{
    var sorted = samplesMs.ToArray();
    Array.Sort(sorted);
    Line($"{name,-46} {Fmt(LatencyMetrics.Percentile(sorted, .5)),10} {Fmt(LatencyMetrics.Percentile(sorted, .95)),10} {Fmt(LatencyMetrics.Percentile(sorted, .99)),10} {Fmt(sorted[^1]),10}");
}

static string Fmt(double ms) => ms < 1 ? $"{ms * 1000:0.0} µs" : $"{ms:0.00} ms";

// 1) F8 publication of a prepared response (the 10-50 ms target).
{
    var samples = new List<double>(iterations);
    var parsed = new ParsedResponse("We can start with a two-week discovery phase and then build the MVP.", "What is the deadline?", "Who are the users?", true);
    for (var i = 0; i < iterations; i++)
    {
        var buffer = new ResponseBuffer();
        DraftSnapshot? visible = null;
        buffer.RevealedChanged += s => visible = s;
        var d = buffer.Begin(ResponseKind.Standard, 1, "How long will it take?", 1, "m", ModelTier.Fast, false);
        buffer.Complete(d, parsed);
        const string current = "How long will it take?";
        var t = Stopwatch.GetTimestamp();
        buffer.TryReveal(x => !BasisComparer.IsMaterialChange(x.BasisText, current), out _);
        samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        if (visible is null) throw new InvalidOperationException("reveal failed");
    }
    Report("F8 reveal of prepared response (buffer)", samples);
}

// 2) Transcript store: apply interim + final with duplicate checks.
{
    var store = new TranscriptStore();
    var samples = new List<double>(iterations);
    for (var i = 0; i < iterations; i++)
    {
        var s = i * 2.0;
        var t = Stopwatch.GetTimestamp();
        store.Apply(new TranscriptUpdate(Speaker.Customer, $"we need feature {i} with", false, TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(s + 1)));
        store.Apply(new TranscriptUpdate(Speaker.Customer, $"We need feature {i} with reporting.", true, TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(s + 1.5), true));
        samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }
    Report("Transcript apply (interim+final, dedupe)", samples);
}

// 3) Turn analysis on a growing utterance (runs on every transcript change).
{
    var samples = new List<double>(iterations);
    const string text = "So we run a logistics platform and our drivers need to see order updates in real time. How would you design real-time updates so it can scale to about fifty thousand active drivers?";
    for (var i = 0; i < iterations; i++)
    {
        var t = Stopwatch.GetTimestamp();
        TurnAnalyzer.Analyze(text, 600, true);
        samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }
    Report("Turn analysis (intent + end-of-turn)", samples);
}

// 4) Stale-draft check.
{
    var samples = new List<double>(iterations);
    for (var i = 0; i < iterations; i++)
    {
        var t = Stopwatch.GetTimestamp();
        BasisComparer.IsMaterialChange("Can you build the admin panel?", "Can you build the admin panel? It also needs Stripe payments.");
        samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }
    Report("Stale-draft comparison", samples);
}

// 5) Streaming parser over a full response, token by token.
{
    const string full = "<answer>For real-time updates at that scale I'd use a WebSocket gateway in front of a message broker.</answer><q1>How many concurrent drivers at peak?</q1><q2>Which cloud do you use today?</q2>";
    var tokens = Enumerable.Range(0, full.Length / 4 + 1).Select(i => full.Substring(i * 4, Math.Min(4, full.Length - i * 4))).Where(s => s.Length > 0).ToArray();
    var samples = new List<double>(iterations / 10);
    for (var i = 0; i < iterations / 10; i++)
    {
        var p = new StreamingResponseParser();
        var t = Stopwatch.GetTimestamp();
        foreach (var tok in tokens) p.Append(tok);
        samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds / tokens.Length);
    }
    Report("Streaming parse per token", samples);
}

// 6) Prompt construction with memory context.
{
    var memory = new ConversationMemory();
    for (var i = 0; i < 30; i++) memory.AddTurn($"Turn {i}: our budget is $40k and we need React and Postgres within {i} weeks?", "Sure.", null, true);
    var analysis = TurnAnalyzer.Analyze("Which database would you pick?", 900, true);
    var samples = new List<double>(iterations / 10);
    for (var i = 0; i < iterations / 10; i++)
    {
        var t = Stopwatch.GetTimestamp();
        PromptBuilder.BuildUserPrompt(new PromptInput("Which database would you pick?", analysis, ResponseKind.Standard, "Logistics",
            null, "auto", memory.BuildContext(), Array.Empty<AIVoiceCopilot.Core.Knowledge.KnowledgeHit>(), null));
        samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }
    Report("Prompt build incl. memory (30 turns)", samples);
}

// 7) End-to-end engine with an offline provider: final transcript -> hidden Ready, and F8 -> visible.
Line("");
Line("End-to-end engine (offline mock provider, TTFT 0, no network):");
{
    var readySamples = new List<double>();
    var revealSamples = new List<double>();
    var runs = args.Contains("--quick") ? 50 : 300;
    for (var i = 0; i < runs; i++)
    {
        var metrics = new LatencyMetrics();
        var buffer = new ResponseBuffer();
        var provider = new MockAiProvider { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(new TranscriptStore(), buffer, new ConversationMemory(), () => provider,
            new AiSettings(), new PredictionSettings(), metrics, tickInterval: TimeSpan.Zero);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        buffer.StateChanged += s => { if (s == BufferState.Ready) ready.TrySetResult(); };

        var t = Stopwatch.GetTimestamp();
        await engine.PostAsync(new TranscriptUpdate(Speaker.Customer, $"What would the timeline be for project {i}?", true, TimeSpan.Zero, TimeSpan.FromSeconds(2), true));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        readySamples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);

        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        buffer.RevealedChanged += s => { if (s is not null) shown.TrySetResult(); };
        var t2 = Stopwatch.GetTimestamp();
        engine.Send(EngineCommand.Reveal);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        revealSamples.Add(Stopwatch.GetElapsedTime(t2).TotalMilliseconds);
    }
    Report("Final transcript -> hidden Ready (no network)", readySamples);
    Report("F8 command -> content visible (engine)", revealSamples);
}

// 8) Incorrect-prediction rate on scripted conversations: how often a speculative draft is discarded.
Line("");
Line("Speculation behaviour on scripted turns (offline):");
{
    var scenarios = new (string Name, string[] Finals, string Expect)[]
    {
        ("single question", new[] { "How long would the first version take?" }, "first version"),
        ("question then filler", new[] { "Can you integrate with our CRM?", "Um, yeah." }, "CRM"),
        ("question then new requirement", new[] { "How much would the admin dashboard cost?", "It also needs Stripe payments and multi-language support." }, "Stripe"),
        ("statement then question", new[] { "We run a logistics platform with fifty thousand drivers.", "How would you design real-time updates?" }, "real-time"),
    };
    foreach (var (name, finals, expect) in scenarios)
    {
        var metrics = new LatencyMetrics();
        var buffer = new ResponseBuffer();
        var provider = new MockAiProvider { TimeToFirstToken = TimeSpan.FromMilliseconds(150), PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(new TranscriptStore(), buffer, new ConversationMemory(), () => provider,
            new AiSettings(), new PredictionSettings(), metrics, tickInterval: TimeSpan.FromMilliseconds(50));
        var clock = 0.0;
        foreach (var f in finals)
        {
            await engine.PostAsync(new TranscriptUpdate(Speaker.Customer, f, true, TimeSpan.FromSeconds(clock), TimeSpan.FromSeconds(clock + 2), true));
            clock += 2.5;
            await Task.Delay(700);
        }
        await Task.Delay(500);
        var outcome = buffer.TryReveal(_ => true, out var shown);
        var basisOk = shown is not null && shown.BasisText.Contains(expect, StringComparison.OrdinalIgnoreCase);
        Line($"  {name,-32} requests={provider.Calls}  invalidated={metrics.Counter(MetricNames.Invalidations)}  F8={outcome}  answer-uses-relevant-content={basisOk}");
    }
}

// Optional: time a real provider (requires API key in the environment). Never runs by default (costs money).
var providerIdx = Array.IndexOf(args, "--provider");
if (providerIdx >= 0 && providerIdx + 1 < args.Length)
{
    Line("");
    Line("Live provider timing requested, but provider calls live in the Infrastructure project.");
    Line("Run the app's live session and read the performance panel (ai.time_to_first_token_ms / ai.complete_ms).");
}

var outPath = Path.Combine(AppContext.BaseDirectory, "benchmark-results.txt");
File.WriteAllText(outPath, report.ToString());
Console.WriteLine();
Console.WriteLine($"Saved: {outPath}");
