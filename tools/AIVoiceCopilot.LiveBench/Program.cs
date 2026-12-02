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
        report = await LlmBench.RunAsync(Arg(args, "--url") ?? "http://127.0.0.1:18731/v1/", Arg(args, "--model") ?? "local",
            int.Parse(Arg(args, "--repeats") ?? "2"), Arg(args, "--pid") is { } pid ? int.Parse(pid) : null);
        break;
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
            : E2eBench.After(Arg(args, "--provider") ?? "sherpa:sherpa-onnx-streaming-zipformer-en-2023-06-26");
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
