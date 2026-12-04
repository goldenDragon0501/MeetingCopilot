namespace AIVoiceCopilot.Core.AI;

public enum ModelKind
{
    /// <summary>Whisper speech-recognition weights (ggml format, used by whisper.cpp).</summary>
    Speech,
    /// <summary>Instruction-tuned language model (GGUF format, used by llama.cpp).</summary>
    Language,
    /// <summary>The llama.cpp server program itself (a zip of open-source binaries).</summary>
    Engine,
    /// <summary>True streaming speech model for Sherpa-ONNX (a .tar.bz2 archive extracted to modelssherpa&lt;name&gt;).</summary>
    StreamingSpeech,
}

/// <summary>A downloadable open component. Every entry is open source or openly licensed (MIT, Apache 2.0, OpenMDW).</summary>
public sealed record ModelInfo(
    ModelKind Kind,
    string FileName,
    string DisplayName,
    string Url,
    long SizeBytes,
    string License,
    string Notes)
{
    public string SizeText => SizeBytes >= 1_000_000_000 ? $"{SizeBytes / 1e9:0.0} GB" : $"{SizeBytes / 1e6:0} MB";
    public override string ToString() => $"{DisplayName} · {SizeText}";
}

/// <summary>
/// Open models and engine builds the app can download. Versions are pinned, so the same files can always be
/// fetched again later; you can also copy any compatible file into the models folder yourself.
/// </summary>
public static class ModelCatalog
{
    private const string Whisper = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    /// <summary>Pinned llama.cpp release used by the built-in engine.</summary>
    public const string EngineVersion = "b12918";

    public static readonly ModelInfo WhisperTiny = new(ModelKind.Speech, "ggml-tiny-q5_1.bin",
        "Whisper Tiny (fastest, multilingual)", Whisper + "ggml-tiny-q5_1.bin", 32_152_673, "MIT",
        "For slower computers. Lower accuracy.");

    public static readonly ModelInfo WhisperBase = new(ModelKind.Speech, "ggml-base-q5_1.bin",
        "Whisper Base (balanced, multilingual)", Whisper + "ggml-base-q5_1.bin", 59_707_625, "MIT",
        "Recommended default.");

    public static readonly ModelInfo WhisperSmall = new(ModelKind.Speech, "ggml-small-q5_1.bin",
        "Whisper Small (most accurate, multilingual)", Whisper + "ggml-small-q5_1.bin", 190_085_487, "MIT",
        "Needs a fast CPU or a GPU for live use.");

    public static readonly ModelInfo DefaultFastLlm = new(ModelKind.Language, "qwen2.5-1.5b-instruct-q4_0.gguf",
        "Qwen2.5 1.5B Instruct Q4_0 (recommended)",
        "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_0.gguf",
        1_066_227_232, "Apache-2.0", "Default for every mode. On an AVX2 CPU it generated about 17% faster than Q4_K_M (v0.4 benchmarks) and passed the 102-turn quality test.");

    public static readonly ModelInfo PreviousFastLlm = new(ModelKind.Language, "qwen2.5-1.5b-instruct-q4_k_m.gguf",
        "Qwen2.5 1.5B Instruct Q4_K_M (0.3 default)",
        "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
        1_117_320_736, "Apache-2.0", "The model used by version 0.3. Slower on CPUs.");

    public static readonly ModelInfo TinyLlm = new(ModelKind.Language, "qwen2.5-0.5b-instruct-q4_k_m.gguf",
        "Qwen2.5 0.5B Instruct (fastest)",
        "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
        491_400_032, "Apache-2.0", "For slower computers. Simpler answers.");

    public static readonly ModelInfo Qwen3Small = new(ModelKind.Language, "Qwen3-1.7B-Q4_K_M.gguf",
        "Qwen3 1.7B (alternative, similar speed)",
        "https://huggingface.co/unsloth/Qwen3-1.7B-GGUF/resolve/main/Qwen3-1.7B-Q4_K_M.gguf",
        1_107_409_472, "Apache-2.0", "Measured on a 6-core CPU: similar speed and quality to Qwen2.5 1.5B (77–84% of expected concepts vs 77%).");

    public static readonly ModelInfo SmolLm3 = new(ModelKind.Language, "SmolLM3-Q4_K_M.gguf",
        "SmolLM3 3B (better Portuguese and Spanish, slower)",
        "https://huggingface.co/ggml-org/SmolLM3-3B-GGUF/resolve/main/SmolLM3-Q4_K_M.gguf",
        1_915_305_312, "Apache-2.0", "0.5 benchmark (25 Portuguese and Spanish questions): 96% of expected concepts vs 77% for Qwen2.5 1.5B, but about 2× the time to a complete answer on a 6-core VPS. Measure it on your PC first (configuration utility).");
    public static readonly ModelInfo StrongLlm = new(ModelKind.Language, "Qwen3-4B-Q4_K_M.gguf",
        "Qwen3 4B (stronger reasoning)",
        "https://huggingface.co/Qwen/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf",
        2_497_280_256, "Apache-2.0", "Optional, for complex questions and F9. Best with a GPU.");

    public static readonly ModelInfo EngineCpu = new(ModelKind.Engine, "llama-cpu",
        $"llama.cpp {EngineVersion} (CPU)",
        $"https://github.com/ggml-org/llama.cpp/releases/download/{EngineVersion}/llama-{EngineVersion}-bin-win-cpu-x64.zip",
        25_556_016, "MIT", "Runs on any x64 CPU.");

    public static readonly ModelInfo EngineVulkan = new(ModelKind.Engine, "llama-vulkan",
        $"llama.cpp {EngineVersion} (GPU, Vulkan)",
        $"https://github.com/ggml-org/llama.cpp/releases/download/{EngineVersion}/llama-{EngineVersion}-bin-win-vulkan-x64.zip",
        38_084_869, "MIT", "Uses an AMD, NVIDIA or Intel GPU. Set GPU layers in Settings.");

    private const string Sherpa = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";

    public static readonly ModelInfo ZipformerEnglish = new(ModelKind.StreamingSpeech, "sherpa-onnx-streaming-zipformer-en-2023-06-26",
        "Zipformer English (streaming, fastest)", Sherpa + "sherpa-onnx-streaming-zipformer-en-2023-06-26.tar.bz2", 296_000_000, "Apache-2.0",
        "True streaming recognition for English calls. Recommended when the customer speaks English.");

    public static readonly ModelInfo NemotronMultilingual = new(ModelKind.StreamingSpeech, "sherpa-onnx-nemotron-3.5-asr-streaming-0.6b-320ms-int8-2026-06-11",
        "Nemotron 3.5 multilingual (streaming; English, Spanish, Portuguese and more)",
        Sherpa + "sherpa-onnx-nemotron-3.5-asr-streaming-0.6b-320ms-int8-2026-06-11.tar.bz2", 453_000_000, "OpenMDW-1.1",
        "True streaming recognition in 19 transcription-ready languages. Needs a recent 6+ core CPU.");

    public static IReadOnlyList<ModelInfo> StreamingSpeechModels { get; } = new[] { ZipformerEnglish, NemotronMultilingual };

    public static IReadOnlyList<ModelInfo> SpeechModels { get; } = new[] { WhisperTiny, WhisperBase, WhisperSmall };
    /// <summary>Model used by the Maximum Speed mode (chosen from the v0.4 benchmarks).</summary>
    public static ModelInfo SpeedLlm => DefaultFastLlm; // 0.5B and 0.6B failed the quality benchmark (echoes, wrong language)

    /// <summary>Model used by the Maximum Quality mode (chosen from the v0.4 benchmarks).</summary>
    public static ModelInfo QualityLlm => DefaultFastLlm; // Qwen3 1.7B was not better; Quality mode uses longer answers instead

    public static IReadOnlyList<ModelInfo> LanguageModels { get; } = new[] { DefaultFastLlm, SmolLm3, PreviousFastLlm, TinyLlm, Qwen3Small, StrongLlm };
    public static IReadOnlyList<ModelInfo> Engines { get; } = new[] { EngineCpu, EngineVulkan };

    public static ModelInfo? Find(string fileName) =>
        SpeechModels.Concat(StreamingSpeechModels).Concat(LanguageModels).Concat(Engines)
            .FirstOrDefault(m => string.Equals(m.FileName, fileName, StringComparison.OrdinalIgnoreCase));
}
