using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Simulation;

/// <summary>A scripted line of the demo conversation.</summary>
public sealed record DemoLine(Speaker Speaker, string Text, int PauseAfterMs, string? Label = null);

/// <summary>
/// Mock conversation used by the interactive simulation (Phase 1). It replays realistic streaming transcription:
/// interim results grow word by word, then a final result and an end-of-speech marker are emitted, and a
/// duplicated final is deliberately injected to exercise duplicate prevention.
/// </summary>
public sealed class DemoConversation
{
    public static IReadOnlyList<DemoLine> Script { get; } = new[]
    {
        new DemoLine(Speaker.Customer, "Hi, thanks for joining the call today.", 1800, "Sarah Mitchell"),
        new DemoLine(Speaker.User, "Thanks for having me, happy to help.", 1500),
        new DemoLine(Speaker.Customer, "So we run a logistics platform and our drivers need to see order updates in real time. Right now the app refreshes every thirty seconds and customers complain.", 600, "Sarah Mitchell"),
        new DemoLine(Speaker.Customer, "How would you design real-time updates so it can scale to about fifty thousand active drivers?", 6500, "Sarah Mitchell"),
        new DemoLine(Speaker.User, "Great question, I would use a WebSocket gateway backed by a message broker.", 2000),
        new DemoLine(Speaker.Customer, "Okay, that makes sense. Our budget is around forty thousand dollars and we need a first version within three months.", 700, "Sarah Mitchell"),
        new DemoLine(Speaker.Customer, "What timeline would you realistically propose for that?", 6500, "Sarah Mitchell"),
    };

    private readonly Func<TranscriptUpdate, ValueTask> _sink;
    private readonly double _speed;

    public DemoConversation(Func<TranscriptUpdate, ValueTask> sink, double speed = 1.0)
    {
        _sink = sink;
        _speed = speed <= 0 ? 1 : speed;
    }

    public event Action<int>? LineStarted;

    public async Task RunAsync(CancellationToken ct)
    {
        var clock = TimeSpan.Zero;
        for (var i = 0; i < Script.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var line = Script[i];
            LineStarted?.Invoke(i);
            var words = line.Text.Split(' ');
            var start = clock;

            // Interim hypotheses grow word by word (~3.3 words per second of speech).
            for (var w = 1; w <= words.Length; w++)
            {
                clock += TimeSpan.FromMilliseconds(300);
                if (w % 2 == 0 || w == words.Length)
                {
                    var partial = string.Join(' ', words.Take(w)).TrimEnd('.', '?', ',');
                    await _sink(new TranscriptUpdate(line.Speaker, partial, IsFinal: false, start, clock, SpeakerLabel: line.Label));
                }
                await Delay(300, ct);
            }

            var final = new TranscriptUpdate(line.Speaker, line.Text, IsFinal: true, start, clock, SpeechFinal: true,
                Language: "en", SpeakerLabel: line.Label);
            await _sink(final);

            // Providers occasionally resend a final after a reconnect; the store must ignore it.
            if (i == 2) await _sink(final with { ReceivedTicks = System.Diagnostics.Stopwatch.GetTimestamp() });

            clock += TimeSpan.FromMilliseconds(line.PauseAfterMs);
            await Delay(line.PauseAfterMs, ct);
        }
    }

    private Task Delay(int ms, CancellationToken ct) => Task.Delay(TimeSpan.FromMilliseconds(ms / _speed), ct);
}
