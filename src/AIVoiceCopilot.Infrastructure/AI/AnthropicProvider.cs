using System.Runtime.CompilerServices;
using AIVoiceCopilot.Core.AI;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace AIVoiceCopilot.Infrastructure.AI;

/// <summary>
/// Claude via the official Anthropic C# SDK, streaming.
/// <list type="bullet">
/// <item>One long-lived <see cref="AnthropicClient"/> (persistent HTTP connections).</item>
/// <item>The constant system prompt carries a cache breakpoint (cached only once it exceeds the model's minimum prefix).</item>
/// <item>Effort is set per tier: <c>low</c> on the fast route keeps time to first token small.</item>
/// <item>On models that support it, the server-side refusal fallback is enabled (<c>fallbacks: "default"</c>).</item>
/// </list>
/// </summary>
public sealed class AnthropicProvider : IAiProvider
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly AnthropicClient _client;
    private readonly AiSettings _settings;

    public AnthropicProvider(string apiKey, AiSettings settings)
    {
        _client = new AnthropicClient { ApiKey = apiKey, MaxRetries = 1 };
        _settings = settings;
    }

    public string Name => "Anthropic Claude";

    /// <summary>Server-side fallbacks exist for the Opus/Sonnet/Fable 5.x line, not for Haiku.</summary>
    internal static bool SupportsServerFallback(string model) =>
        model.StartsWith("claude-opus-5", StringComparison.Ordinal) ||
        model.StartsWith("claude-sonnet-5-5", StringComparison.Ordinal) ||
        model.StartsWith("claude-fable-5", StringComparison.Ordinal);

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var effort = (request.Tier == ModelTier.Strong ? _settings.StrongEffort : _settings.FastEffort).ToLowerInvariant() switch
        {
            "medium" => Effort.Medium,
            "high" => Effort.High,
            _ => Effort.Low,
        };

        var parameters = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = request.MaxOutputTokens,
            System = new List<BetaTextBlockParam>
            {
                new() { Text = request.SystemPrompt, CacheControl = new BetaCacheControlEphemeral() },
            },
            Messages = [new BetaUserMessageParam { Content = request.UserPrompt }],
            OutputConfig = new BetaOutputConfig { Effort = effort },
        };
        if (SupportsServerFallback(request.Model))
        {
            parameters = parameters with { Betas = [FallbackBeta], Fallbacks = new Default() };
        }

        IAsyncEnumerator<BetaRawMessageStreamEvent> stream;
        try
        {
            stream = _client.Beta.Messages.CreateStreaming(parameters, ct).GetAsyncEnumerator(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Wrap(ex);
        }

        int inputTokens = 0, cachedTokens = 0, outputTokens = 0;
        string? stopReason = null;
        try
        {
            while (true)
            {
                bool hasNext;
                try
                {
                    hasNext = await stream.MoveNextAsync();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw Wrap(ex);
                }
                if (!hasNext) break;

                var ev = stream.Current;
                if (ev.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
                {
                    yield return new AiStreamEvent(AiStreamEventKind.TextDelta, text.Text);
                }
                else if (ev.TryPickStart(out var start))
                {
                    inputTokens = (int)start.Message.Usage.InputTokens;
                    cachedTokens = (int)(start.Message.Usage.CacheReadInputTokens ?? 0);
                }
                else if (ev.TryPickDelta(out var messageDelta))
                {
                    outputTokens = (int)messageDelta.Usage.OutputTokens;
                    stopReason = messageDelta.Delta.StopReason?.ToString();
                }
            }
        }
        finally
        {
            await stream.DisposeAsync();
        }

        yield return new AiStreamEvent(AiStreamEventKind.Completed, StopReason: NormalizeStop(stopReason),
            InputTokens: inputTokens, OutputTokens: outputTokens, CachedInputTokens: cachedTokens);
    }

    private static string? NormalizeStop(string? raw) =>
        raw is null ? null : raw.Contains("refusal", StringComparison.OrdinalIgnoreCase) ? "refusal" : raw;

    private static Exception Wrap(Exception ex) => ex switch
    {
        AnthropicRateLimitException => new AiProviderException("Claude rate limit reached.", ex, retryable: true),
        Anthropic5xxException => new AiProviderException("Claude service error; retrying.", ex, retryable: true),
        AnthropicUnauthorizedException => new AiProviderException("Claude rejected the API key.", ex),
        AnthropicApiException api => new AiProviderException($"Claude API error: {api.Message}", ex),
        HttpRequestException => new AiProviderException("Network error contacting Claude.", ex, retryable: true),
        _ => ex,
    };
}
