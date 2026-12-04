namespace AIVoiceCopilot.Core.AI;

/// <summary>All providers run open models. No proprietary cloud service is required.</summary>
public enum AiProviderKind
{
    /// <summary>Offline scripted simulator (demo, tests).</summary>
    Mock,
    /// <summary>Built-in local engine: the app runs the open-source llama.cpp server with an open GGUF model.</summary>
    LocalEngine,
    /// <summary>Any OpenAI-compatible server you run yourself (Ollama, llama.cpp, vLLM, LocalAI, LM Studio...).</summary>
    OpenAICompatible,
}

public enum ModelTier
{
    Fast,
    Strong,
}

public enum ResponseKind
{
    /// <summary>Speculatively prepared answer for the current customer turn.</summary>
    Standard,
    /// <summary>F9: a more thorough answer.</summary>
    Detailed,
    /// <summary>F10: a different angle from the previous answer.</summary>
    Alternative,
    /// <summary>Ctrl+F8: generate now regardless of turn detection.</summary>
    Forced,
}

public sealed record AiRequest(
    string SystemPrompt,
    string UserPrompt,
    string Model,
    ModelTier Tier,
    int MaxOutputTokens);

public enum AiStreamEventKind
{
    TextDelta,
    Completed,
}

public readonly record struct AiStreamEvent(
    AiStreamEventKind Kind,
    string? Text = null,
    string? StopReason = null,
    int InputTokens = 0,
    int OutputTokens = 0,
    int CachedInputTokens = 0,
    double PromptMs = 0,
    double GenerationMs = 0);

/// <summary>Streaming LLM provider. Implementations must honour cancellation promptly.</summary>
public interface IAiProvider
{
    string Name { get; }

    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, CancellationToken cancellationToken);
}

public sealed class AiProviderException(string message, Exception? inner = null, bool retryable = false)
    : Exception(message, inner)
{
    public bool Retryable { get; } = retryable;
}
