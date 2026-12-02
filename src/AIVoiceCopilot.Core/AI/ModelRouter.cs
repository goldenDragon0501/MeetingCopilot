using AIVoiceCopilot.Core.Prediction;

namespace AIVoiceCopilot.Core.AI;

public sealed class AiSettings
{
    public AiProviderKind Provider { get; set; } = AiProviderKind.Mock;

    /// <summary>Anthropic model for straightforward inquiries.</summary>
    public string AnthropicFastModel { get; set; } = "claude-haiku-5-5";

    /// <summary>Anthropic model for complex technical inquiries and F9 detailed answers.</summary>
    public string AnthropicStrongModel { get; set; } = "claude-opus-5-5";

    /// <summary>OpenAI (or OpenAI-compatible) model ids. Defaults are placeholders: set them to models your account can use.</summary>
    public string OpenAiFastModel { get; set; } = "gpt-5-mini";
    public string OpenAiStrongModel { get; set; } = "gpt-5";

    /// <summary>Base URL for the OpenAI-compatible Chat Completions endpoint (lets other compatible providers plug in).</summary>
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1/";

    /// <summary>When false, the fast model is always used (lowest latency and cost).</summary>
    public bool UseStrongModelForComplex { get; set; } = true;

    /// <summary>Anthropic effort level for the fast route ("low" keeps time to first token small).</summary>
    public string FastEffort { get; set; } = "low";
    public string StrongEffort { get; set; } = "medium";
}

/// <summary>Chooses model tier per request. Runs exactly one model per request (no parallel fan-out by default).</summary>
public static class ModelRouter
{
    public static ModelTier ChooseTier(AiSettings settings, ResponseKind kind, TurnAnalysis analysis)
    {
        if (!settings.UseStrongModelForComplex) return ModelTier.Fast;
        if (kind == ResponseKind.Detailed) return ModelTier.Strong;
        return analysis.Complexity == InquiryComplexity.Complex ? ModelTier.Strong : ModelTier.Fast;
    }

    public static string ModelFor(AiSettings settings, ModelTier tier) => settings.Provider switch
    {
        AiProviderKind.Anthropic => tier == ModelTier.Strong ? settings.AnthropicStrongModel : settings.AnthropicFastModel,
        AiProviderKind.OpenAI => tier == ModelTier.Strong ? settings.OpenAiStrongModel : settings.OpenAiFastModel,
        _ => tier == ModelTier.Strong ? "mock-strong" : "mock-fast",
    };
}
