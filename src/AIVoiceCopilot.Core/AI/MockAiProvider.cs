using System.Runtime.CompilerServices;
using System.Text;

namespace AIVoiceCopilot.Core.AI;

/// <summary>
/// Offline provider used by the demo simulation, tests and benchmarks. It streams a canned, well-formed response
/// token by token with a configurable delay, so the whole predictive pipeline can be exercised without API keys.
/// It is clearly labelled as simulated in the UI.
/// </summary>
public sealed class MockAiProvider : IAiProvider
{
    private readonly Func<AiRequest, string>? _responder;

    public MockAiProvider(Func<AiRequest, string>? responder = null) => _responder = responder;

    public string Name => "Mock (offline simulation)";

    public TimeSpan TimeToFirstToken { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan PerTokenDelay { get; init; } = TimeSpan.FromMilliseconds(12);

    public int Calls => _calls;
    private int _calls;

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        var full = _responder?.Invoke(request) ?? DefaultResponse(request);

        if (TimeToFirstToken > TimeSpan.Zero) await Task.Delay(TimeToFirstToken, cancellationToken);

        var outTokens = 0;
        foreach (var chunk in Chunk(full))
        {
            cancellationToken.ThrowIfCancellationRequested();
            outTokens++;
            yield return new AiStreamEvent(AiStreamEventKind.TextDelta, chunk);
            if (PerTokenDelay > TimeSpan.Zero) await Task.Delay(PerTokenDelay, cancellationToken);
        }

        yield return new AiStreamEvent(AiStreamEventKind.Completed, StopReason: "end_turn",
            InputTokens: (request.SystemPrompt.Length + request.UserPrompt.Length) / 4, OutputTokens: outTokens);
    }

    private static IEnumerable<string> Chunk(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            sb.Append(ch);
            if (ch == ' ' || ch == '>' || sb.Length >= 6)
            {
                yield return sb.ToString();
                sb.Clear();
            }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static string DefaultResponse(AiRequest request)
    {
        var said = ExtractTag(request.UserPrompt, "customer_just_said") ?? "your question";
        var lower = said.ToLowerInvariant();
        var detailed = request.UserPrompt.Contains("more thorough", StringComparison.Ordinal);
        var alternative = request.UserPrompt.Contains("different answer", StringComparison.Ordinal);

        string answer, q1, q2;
        if (lower.Contains("timeline") || lower.Contains("how long") || lower.Contains("deadline"))
        {
            answer = "That's a fair question, and I'd rather give you a realistic timeline than an optimistic guess. If we agree on the must-haves first, I can come back to you with a phased plan and clear milestones, so you'll know exactly what lands and when.";
            q1 = "Out of curiosity, is the three-month date tied to something specific, like a launch or a busy season?";
            q2 = "If we had to trim scope to hit it, what would you be happiest to push to a second phase?";
        }
        else if (lower.Contains("price") || lower.Contains("cost") || lower.Contains("budget"))
        {
            answer = "Thanks for sharing that, it really helps. I'd like the estimate to reflect exactly what you need, so let's walk through the core features first. Then I can put together a transparent quote, broken down by phase, so you can see what fits comfortably within the budget.";
            q1 = "When you picture the first version, which two or three features would make it a success for you?";
            q2 = "Is that budget meant to cover the first release only, or ongoing support as well?";
        }
        else if (lower.Contains("real-time") || lower.Contains("real time") || lower.Contains("realtime") || lower.Contains("scale") || lower.Contains("websocket"))
        {
            answer = "Good question. For real-time updates at that scale, I'd put a WebSocket gateway in front of a message broker, so each service publishes an event once and the gateway fans it out to the connected drivers. That keeps latency low, and we can scale the gateway out horizontally as traffic grows.";
            q1 = "How are the drivers connecting today, mostly on mobile data out on the road?";
            q2 = "Out of curiosity, is it fine if an update arrives a second or two late, or does it need to be instant?";
        }
        else if (lower.Split(new[] { ' ', ',', '.', '!' }).Any(w => w is "hi" or "hello" or "hey") || lower.Contains("thanks for"))
        {
            answer = "Hi, thanks so much for having me. I'm glad we could find the time, and I'm looking forward to hearing more about what you're working on.";
            q1 = "To get us started, what prompted you to look for help with this right now?";
            q2 = "And what would a great outcome from today's call look like for you?";
        }
        else
        {
            answer = "That makes sense, thanks for explaining it. If I'm hearing you right, the priority is getting a reliable first version in front of your users quickly. The way I'd approach it is to start with the core workflow, validate it with real users, and then build out the rest from there.";
            q1 = "Who would be the first people using it day to day?";
            q2 = "What's the one thing that's frustrating them most at the moment?";
        }

        if (detailed)
            answer += " To go a little deeper, I'd split the work into a short discovery phase, a working prototype and then the production release, with a quick review at the end of each, so you always see real progress and can adjust priorities as we learn.";
        if (alternative)
            answer = "Another way to look at it: we could start with a small, paid discovery phase. That gives you a concrete plan and a firm estimate before committing to the full build, which honestly takes a lot of risk off the table for both of us.";

        return $"<answer>{answer}</answer>\n<q1>{q1}</q1>\n<q2>{q2}</q2>";
    }

    private static string? ExtractTag(string s, string tag)
    {
        var open = $"<{tag}>";
        var i = s.IndexOf(open, StringComparison.Ordinal);
        if (i < 0) return null;
        i += open.Length;
        var j = s.IndexOf($"</{tag}>", i, StringComparison.Ordinal);
        return j < 0 ? s[i..] : s[i..j].Trim();
    }
}
