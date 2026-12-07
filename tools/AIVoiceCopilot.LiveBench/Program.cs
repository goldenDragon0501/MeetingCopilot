using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.LiveBench;

// Usage:
//   LiveBench llm       --url http://127.0.0.1:18731/v1/ --model <name> [--repeats 2] [--pid <engine pid>] [--out file] [--no-grammar]
//   LiveBench fetch-stt --data <dir> [--per-lang 8] [--tts <dir with TTS wav/txt/terms>] [--skip-mls]
//   LiveBench stt       --provider whisper[:file]|sherpa:<model folder>|deepgram --data <dir> [--lang en,es,pt]
//                       [--endpoint-min 300 --endpoint-max 650] [--interim 450] [--keyterms a|b|c] [--threads n] [--label x] [--out file]
//   LiveBench e2e       --config before|after [--provider sherpa:<model>] --data <dir> --url <engine> --model <name>
//                       [--pid n] [--reaction 1000] [--prefix tts-en-turn] [--out file]
static string? Arg(string[] a, string name) { var i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

var mode = args.FirstOrDefault() ?? "";
string report;
switch (mode)
{
    case "llm":
        LlmBench.V03 = Arg(args, "--format") == "v03";
        LlmBench.Compact = Arg(args, "--format") is not ("tags" or "v03");
        LlmBench.InstructionsBeforeTurn = Arg(args, "--order") != "v04";
        LlmBench.Growth = args.Contains("--growth");
        LlmBench.DirectAnswer = !args.Contains("--no-direct-rule"); // on by default since 0.5 (102-inquiry benchmark)
        LlmBench.NoProfile = args.Contains("--no-profile");
        report = await LlmBench.RunAsync(Arg(args, "--url") ?? "http://127.0.0.1:18731/v1/", Arg(args, "--model") ?? "local",
            int.Parse(Arg(args, "--repeats") ?? "2"), Arg(args, "--pid") is { } pid ? int.Parse(pid) : null,
            Arg(args, "--ids") is { } ids ? LlmScenarios.All.Where(x => ids.Split(',').Contains(x.Id)).ToArray()
                : Arg(args, "--set") == "full" ? LlmScenarios.All
                : Arg(args, "--set") == "statements" ? LlmScenarios.Statements : null);
        break;
    case "play":
        return await PlayerMode.RunAsync(Arg(args, "--data")!, Arg(args, "--prefix") ?? "tts-en-scn-", args.Contains("--video"), args.Contains("--silent"));
    case "order-ab":
    case "grammar-ab":
        report = await LlmBench.RunOrderAbAsync(Arg(args, "--url") ?? "http://127.0.0.1:18731/v1/", Arg(args, "--model") ?? "local",
            Arg(args, "--ids") is { } abIds ? LlmScenarios.All.Where(x => abIds.Split(',').Contains(x.Id)).ToArray() : LlmScenarios.All,
            grammar: mode == "grammar-ab");
        break;
    case "prefix-reuse":
    {
        // Replays the 34 English inquiries as one conversation through the app's memory and prompt builder, with the
        // 0.4 layout and the 0.5 append-only layout, and counts how much of each turn's first prompt differs from the
        // previous request: what the engine must re-read before its first token (its cache keeps the common prefix).
        var sbp = new System.Text.StringBuilder();
        var turns = LlmScenarios.All.Where(x => x.Lang == (Arg(args, "--lang") ?? "en")).ToArray();
        const string reply = "That makes sense, and I would start with the part that matters most to your team, then build out from there once it works.";
        foreach (var appendOnly in new[] { false, true })
        {
            var memory = new AIVoiceCopilot.Core.Memory.ConversationMemory { AppendOnly = appendOnly };
            string previous = "";
            var reread = new List<int>();
            var line = new System.Text.StringBuilder();
            foreach (var sc in turns)
            {
                var input = new AIVoiceCopilot.Core.AI.PromptInput(sc.Turn, AIVoiceCopilot.Core.Prediction.TurnAnalyzer.Analyze(sc.Turn, 1000, true),
                    AIVoiceCopilot.Core.AI.ResponseKind.Standard, null, null, "auto", memory.BuildContext(),
                    Array.Empty<AIVoiceCopilot.Core.Knowledge.KnowledgeHit>(), null);
                var prompt = AIVoiceCopilot.Core.AI.PromptBuilder.BuildUserPrompt(input);
                var common = 0;
                while (common < prompt.Length && common < previous.Length && prompt[common] == previous[common]) common++;
                reread.Add(prompt.Length - common);
                line.Append($"{sc.Id}:{(prompt.Length - common) / 4} ");
                previous = prompt;
                memory.AddTurn(sc.Turn, reply, null, answered: true);
            }
            var sorted = reread.OrderBy(x => x).ToList();
            sbp.AppendLine($"{(appendOnly ? "0.5 append-only layout" : "0.4 layout")}: prompt to re-read at each turn's first request, about {sorted[sorted.Count / 2] / 4} tokens median, {sorted[^1] / 4} max, {reread.Sum() / 4} total over {turns.Length} turns (characters / 4)");
            sbp.AppendLine("  per turn (tokens): " + line);
        }
        report = sbp.ToString();
        Console.Write(report);
        break;
    }
    case "rescore-lang":
    {
        // Re-scores the answer language of saved `llm` outputs with the current scorer (no inference).
        var sbr = new System.Text.StringBuilder();
        foreach (var file in args.Skip(1).Where(a => !a.StartsWith("--") && File.Exists(a)))
        {
            string? expected = null, id = null;
            string customer = "";
            int total = 0, match = 0, asks = 0;
            var misses = new List<string>();
            foreach (var line in File.ReadLines(file))
            {
                if (line.StartsWith('[') && line.IndexOf(']') > 0) id = line[1..line.IndexOf(']')];
                var e = line.IndexOf("(expected ", StringComparison.Ordinal);
                if (e >= 0) expected = line.Substring(e + 10, 2);
                if (line.StartsWith("  customer:", StringComparison.Ordinal)) customer = line[11..].Trim();
                if (line.StartsWith("  answer:", StringComparison.Ordinal) && expected is not null)
                {
                    var answer = line[9..].Trim();
                    if (AIVoiceCopilot.Core.AI.EchoGuard.IsEcho(answer, customer)) misses.Add($"  {id} ECHO: {answer}  // customer: {customer}");
                    if (LlmBench.GenericIntro(answer)) misses.Add($"  {id} GENERIC INTRO: {answer}");
                    if (LlmBench.OnlyAsksBack(answer)) { asks++; misses.Add($"  {id} ONLY ASKS BACK: {answer}"); }
                    var got = LlmBench.DetectLanguage(answer);
                    total++;
                    if (got == expected) match++; else misses.Add($"  {id} expected {expected} got {got}: {answer}");
                    expected = null;
                }
            }
            sbr.AppendLine($"{Path.GetFileName(file)}: answered in the customer's language {match}/{total} · only asks questions back {asks}/{total}");
            foreach (var m in misses) sbr.AppendLine(m);
        }
        report = sbr.ToString();
        Console.Write(report);
        break;
    }
    case "langcheck":
    {
        // Language detection on every inquiry and on its 50% and 70% word prefixes (live drafts start early).
        var sbl = new System.Text.StringBuilder();
        int ok = 0, none = 0, wrong = 0;
        foreach (var sc in LlmScenarios.All)
            foreach (var frac in new[] { 0.5, 0.7, 1.0 })
            {
                var w = sc.Turn.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var text = string.Join(' ', w.Take(Math.Max(1, (int)Math.Ceiling(w.Length * frac))));
                var got = AIVoiceCopilot.Core.AI.LanguageGuess.Detect(text);
                if (got == sc.Lang || (got is null && sc.Lang == "en")) ok++;
                else { if (got is null) none++; else wrong++; sbl.AppendLine($"{sc.Id} {frac:P0} expected {sc.Lang} got {got ?? "none"}: {text}"); }
            }
        sbl.Insert(0, $"language detection: correct {ok} / {LlmScenarios.All.Length * 3} (none {none}, wrong {wrong}); English counts as correct when undetected\n");
        report = sbl.ToString();
        break;
    }
    case "export-scenarios":
        File.WriteAllLines(Arg(args, "--out")!, LlmScenarios.All.Where(x => Arg(args, "--lang") is not { } l || x.Lang == l)
                .Select(x => args.Contains("--concepts")
                    ? $"{x.Id}|{string.Join(";", x.MustMentionAnyOf.Select(c => string.Join("/", c)))}"
                    : $"{x.Id}|{x.Turn}"),
            new System.Text.UTF8Encoding(false));
        return 0;
    case "rescore-guard":
        // 0.5.2: re-checks the answers of llm reports ("customer:" / "answer:" lines) with the current sentence guard, so
        // runs made before a guard change can be compared with the same rule.
        foreach (var file in args.Skip(1).Where(a => !a.StartsWith("--")))
        {
            var lines = File.ReadAllLines(file);
            int n = 0, rejected = 0;
            for (var i = 0; i + 1 < lines.Length; i++)
            {
                if (!lines[i].TrimStart().StartsWith("customer:") || !lines[i + 1].TrimStart().StartsWith("answer:")) continue;
                var turn = lines[i].Split("customer:", 2)[1].Trim();
                var answer = lines[i + 1].Split("answer:", 2)[1].Trim();
                n++;
                var v = AIVoiceCopilot.Core.AI.EchoGuard.ValidateAnswer(answer, turn, final: true);
                if (v.Rejected) { rejected++; Console.WriteLine($"  {v.Reason}: {answer}"); }
            }
            Console.WriteLine($"{Path.GetFileName(file)}: answers with a sentence the guard removes {rejected}/{n}");
        }
        return 0;
    case "score-e2e":
        // Scores end-to-end answers ("[tts-en-scn-<id>]" blocks) against the scenario concepts.
        foreach (var file in args.Skip(1).Where(a => !a.StartsWith("--")))
        {
            var lines = File.ReadAllLines(file);
            int hits = 0, totalConcepts = 0, turns = 0, echoes = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"^\[tts-en-scn-(\w+)\]");
                if (!m.Success) continue;
                var sc = LlmScenarios.All.FirstOrDefault(x => x.Id == m.Groups[1].Value);
                var heard = lines.Skip(i + 1).Take(3).FirstOrDefault(l => l.TrimStart().StartsWith("heard:"))?.Split("heard:", 2)[1] ?? "";
                var answer = lines.Skip(i + 1).Take(3).FirstOrDefault(l => l.TrimStart().StartsWith("answer:"))?.Split("answer:", 2)[1] ?? "";
                if (sc is null) continue;
                turns++;
                totalConcepts += sc.MustMentionAnyOf.Length;
                hits += sc.MustMentionAnyOf.Count(c => c.Any(w => answer.ToLowerInvariant().Contains(w)));
                if (AIVoiceCopilot.Core.AI.EchoGuard.IsEcho(answer, heard)) echoes++;
            }
            Console.WriteLine($"{Path.GetFileName(file)}: concepts {hits}/{totalConcepts} ({100.0 * hits / Math.Max(1, totalConcepts):F0}%) over {turns} turns · echoed answers {echoes}");
        }
        return 0;
    case "fetch-stt":
        var data = Arg(args, "--data")!;
        if (Arg(args, "--tts") is { } tts) SttData.AddTts(data, tts);
        if (!args.Contains("--skip-mls")) await SttData.FetchMlsAsync(data, int.Parse(Arg(args, "--per-lang") ?? "8"));
        return 0;
    case "stt":
        var s = new TranscriptionSettings
        {
            Language = "multi",
            EndpointingMinMs = int.Parse(Arg(args, "--endpoint-min") ?? "300"),
            EndpointingMaxMs = int.Parse(Arg(args, "--endpoint-max") ?? "650"),
            InterimIntervalMs = int.Parse(Arg(args, "--interim") ?? "450"),
            Threads = int.Parse(Arg(args, "--threads") ?? "0"),
            Keyterms = (Arg(args, "--keyterms") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).ToList(),
        };
        report = await SttBench.RunAsync(Arg(args, "--provider")!, Arg(args, "--data")!, Arg(args, "--lang"), s, Arg(args, "--label"));
        break;
    case "e2e":
        var cfg = Arg(args, "--config") == "before"
            ? E2eBench.Before()
            : E2eBench.After(Arg(args, "--provider") ?? "sherpa:sherpa-onnx-streaming-zipformer-en-2023-06-26",
                Enum.Parse<AIVoiceCopilot.Core.Settings.ResponseLength>(Arg(args, "--length") ?? "Adaptive", ignoreCase: true));
        report = await E2eBench.RunAsync(cfg, Arg(args, "--data")!, Arg(args, "--url") ?? "http://127.0.0.1:18731/v1/", Arg(args, "--model") ?? "local",
            Arg(args, "--pid") is { } epid ? int.Parse(epid) : null, int.Parse(Arg(args, "--reaction") ?? "1000"), Arg(args, "--prefix") ?? "tts-en-turn");
        break;
    default:
        Console.WriteLine("modes: llm | fetch-stt | stt | e2e");
        return 1;
}
var outPath = Arg(args, "--out");
if (outPath is not null) File.WriteAllText(outPath, report);
return 0;
