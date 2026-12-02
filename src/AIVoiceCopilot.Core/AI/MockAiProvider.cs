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

        string answer;
        if (lower.Contains("timeline") || lower.Contains("how long") || lower.Contains("deadline"))
            answer = "That's a fair question. I'd rather give you a realistic timeline than a guess, so let me first confirm the full scope with you. Once we agree on the must-have features, I can send you a phased plan with clear milestones.";
        else if (lower.Contains("price") || lower.Contains("cost") || lower.Contains("budget"))
            answer = "I want to make sure the estimate reflects exactly what you need. Could we walk through the core features first? Then I can prepare a transparent quote broken down by phase, so you can decide what fits your budget.";
        else if (lower.Contains("real-time") || lower.Contains("realtime") || lower.Contains("scale") || lower.Contains("websocket"))
            answer = "For real-time updates at that scale, I'd use a WebSocket gateway in front of a message broker, so each service publishes events once and the gateway fans them out to connected clients. That keeps latency low and lets us scale the gateway horizontally as traffic grows.";
        else
            answer = "Thanks for explaining that. If I understand correctly, the priority is getting a reliable first version in front of your users quickly. I'd suggest we start with the core workflow, validate it with real users, and then iterate on the rest.";

        if (detailed)
            answer += " To go a bit deeper: I'd split the work into discovery, a working prototype, and a production release, with a short review at the end of each phase so you always see progress and can adjust priorities.";
        if (alternative)
            answer = "Another way to look at it: we could begin with a small paid discovery phase. That gives you a concrete plan and estimate before committing to the full build, and it reduces risk on both sides.";

        return $"<answer>{answer}</answer>\n<q1>Which features are must-haves for the first release?</q1>\n<q2>Who will be the main users, and how many do you expect at launch?</q2>";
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
