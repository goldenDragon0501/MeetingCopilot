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
        report = await LlmBench.RunAsync(Arg(args, "--url") ?? "http://127.0.0.1:18731/v1/", Arg(args, "--model") ?? "local",
            int.Parse(Arg(args, "--repeats") ?? "2"), Arg(args, "--pid") is { } pid ? int.Parse(pid) : null,
            Arg(args, "--ids") is { } ids ? LlmScenarios.All.Where(x => ids.Split(',').Contains(x.Id)).ToArray()
                : Arg(args, "--set") == "full" ? LlmScenarios.All : null);
        break;
    case "play":
        return await PlayerMode.RunAsync(Arg(args, "--data")!, Arg(args, "--prefix") ?? "tts-en-scn-", args.Contains("--video"), args.Contains("--silent"));
    case "order-ab":
    case "grammar-ab":
        report = await LlmBench.RunOrderAbAsync(Arg(args, "--url") ?? "http://127.0.0.1:18731/v1/", Arg(args, "--model") ?? "local",
            Arg(args, "--ids") is { } abIds ? LlmScenarios.All.Where(x => abIds.Split(',').Contains(x.Id)).ToArray() : LlmScenarios.All,
            grammar: mode == "grammar-ab");
        break;
    case "export-scenarios":
        File.WriteAllLines(Arg(args, "--out")!, LlmScenarios.All.Where(x => Arg(args, "--lang") is not { } l || x.Lang == l)
                .Select(x => args.Contains("--concepts")
                    ? $"{x.Id}|{string.Join(";", x.MustMentionAnyOf.Select(c => string.Join("/", c)))}"
                    : $"{x.Id}|{x.Turn}"),
            new System.Text.UTF8Encoding(false));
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
