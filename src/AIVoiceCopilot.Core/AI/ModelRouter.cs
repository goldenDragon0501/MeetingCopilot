using AIVoiceCopilot.Core.Prediction;

namespace AIVoiceCopilot.Core.AI;

public sealed class AiSettings
{
    public AiProviderKind Provider { get; set; } = AiProviderKind.LocalEngine;

    // ---- Built-in local engine (llama.cpp server + open GGUF model files in the models folder)

    /// <summary>GGUF file for everyday answers. Default: Qwen2.5 1.5B Instruct (Apache 2.0), fast on a CPU.</summary>
    public string LocalFastModelFile { get; set; } = ModelCatalog.DefaultFastLlm.FileName;

    /// <summary>Optional GGUF file for complex questions and F9. Empty = always use the fast model.</summary>
    public string LocalStrongModelFile { get; set; } = string.Empty;

    /// <summary>CPU threads for the engine (0 = automatic).</summary>
    public int EngineThreads { get; set; }

    /// <summary>Layers to offload to the GPU when a GPU build of llama.cpp is installed (0 = CPU only).</summary>
    public int EngineGpuLayers { get; set; }

    public int EngineContextSize { get; set; } = 4096;

    /// <summary>
    /// Run the local engine at below-normal Windows priority, so speech recognition is never starved while the
    /// customer talks. On by default since 0.5: in the same-session benchmark answers completed just as fast and the
    /// transcript was complete at F8 twice as often.
    /// </summary>
    public bool EngineBelowNormalPriority { get; set; } = true;

    /// <summary>
    /// Optional small draft model for speculative decoding (same tokenizer family, e.g. Qwen2.5 0.5B for Qwen2.5
    /// 1.5B). Output is identical to the main model; it is only faster when the draft is accepted often enough.
    /// Empty = off.
    /// </summary>
    public string EngineDraftModelFile { get; set; } = string.Empty;

    // ---- Self-hosted OpenAI-compatible server (Ollama, llama.cpp, vLLM, LocalAI...)

    /// <summary>Base URL of the server's OpenAI-compatible API. Default: Ollama on this computer.</summary>
    public string ServerBaseUrl { get; set; } = "http://127.0.0.1:11434/v1/";
    public string ServerFastModel { get; set; } = "qwen2.5:1.5b";
    public string ServerStrongModel { get; set; } = "qwen3:4b";

    // ---- Optional cloud provider for complex questions (off by default; proprietary services)

    /// <summary>
    /// Send complex questions and F9 to a cloud OpenAI-compatible API (OpenAI, Groq, OpenRouter, Together...). Off by
    /// default: when on, the customer's words for those requests leave this computer. Everyday answers stay local.
    /// </summary>
    public bool CloudForComplex { get; set; }
    public string CloudBaseUrl { get; set; } = "https://api.openai.com/v1/";
    public string CloudModel { get; set; } = string.Empty;

    public bool CloudConfigured => CloudForComplex && !string.IsNullOrWhiteSpace(CloudModel) && !string.IsNullOrWhiteSpace(CloudBaseUrl);

    /// <summary>When false, the fast model is always used (lowest latency).</summary>
    public bool UseStrongModelForComplex { get; set; } = true;

    /// <summary>Sampling temperature. Low values keep answers focused; a little variety sounds more natural.</summary>
    public double Temperature { get; set; } = 0.6;
}

/// <summary>Chooses model tier per request. Runs exactly one model per request (no parallel fan-out by default).</summary>
public static class ModelRouter
{
    public static bool HasStrongModel(AiSettings settings) => settings.CloudConfigured || settings.Provider switch
    {
        AiProviderKind.LocalEngine => !string.IsNullOrWhiteSpace(settings.LocalStrongModelFile),
        AiProviderKind.OpenAICompatible => !string.IsNullOrWhiteSpace(settings.ServerStrongModel),
        _ => true,
    };

    public static ModelTier ChooseTier(AiSettings settings, ResponseKind kind, TurnAnalysis analysis)
    {
        if (!settings.UseStrongModelForComplex || !HasStrongModel(settings)) return ModelTier.Fast;
        if (kind == ResponseKind.Detailed) return ModelTier.Strong;
        return analysis.Complexity == InquiryComplexity.Complex ? ModelTier.Strong : ModelTier.Fast;
    }

    public static string ModelFor(AiSettings settings, ModelTier tier) => tier == ModelTier.Strong && settings.CloudConfigured && settings.Provider != AiProviderKind.Mock
        ? settings.CloudModel
        : settings.Provider switch
    {
        AiProviderKind.LocalEngine => tier == ModelTier.Strong && HasStrongModel(settings) ? settings.LocalStrongModelFile : settings.LocalFastModelFile,
        AiProviderKind.OpenAICompatible => tier == ModelTier.Strong && HasStrongModel(settings) ? settings.ServerStrongModel : settings.ServerFastModel,
        _ => tier == ModelTier.Strong ? "mock-strong" : "mock-fast",
    };
}
