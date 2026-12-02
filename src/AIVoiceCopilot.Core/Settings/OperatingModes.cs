using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Transcription;

namespace AIVoiceCopilot.Core.Settings;

/// <summary>Free, fully local operating presets. None of them uses a paid or cloud service.</summary>
public enum OperatingMode
{
    /// <summary>Fastest local speech recognition, the fastest local model that passed the quality benchmark, short answers.</summary>
    MaximumSpeed,
    /// <summary>Accurate multilingual speech recognition, the default local model, answer length adapted to the question.</summary>
    Balanced,
    /// <summary>Best local speech recognition, the strongest local model, fuller technical answers when needed.</summary>
    MaximumQuality,
    /// <summary>Settings chosen by hand (also used for settings migrated from earlier versions).</summary>
    Custom,
}

/// <summary>How long the spoken answer should be.</summary>
public enum ResponseLength
{
    /// <summary>One or two short sentences (simple turns about 40-60 output tokens in total).</summary>
    Short,
    /// <summary>Short for simple questions, longer for complex technical ones.</summary>
    Adaptive,
    /// <summary>Fuller technical explanations when the question needs them.</summary>
    Detailed,
}

public static class OperatingModes
{
    /// <summary>Default for new installations, chosen from the v0.4 benchmarks (see DEVELOPMENT_STATUS.md).</summary>
    public const OperatingMode Recommended = OperatingMode.Balanced;

    /// <summary>The model files and speech model each preset uses.</summary>
    public static (string FastModel, string StrongModel, string StreamingModel, ResponseLength Length) Preset(OperatingMode mode) => mode switch
    {
        OperatingMode.MaximumSpeed => (ModelCatalog.SpeedLlm.FileName, string.Empty, SpeechModelChoice.Fastest, ResponseLength.Short),
        OperatingMode.MaximumQuality => (ModelCatalog.QualityLlm.FileName, string.Empty, SpeechModelChoice.Auto, ResponseLength.Detailed),
        _ => (ModelCatalog.DefaultFastLlm.FileName, string.Empty, SpeechModelChoice.Auto, ResponseLength.Adaptive),
    };

    /// <summary>Applies a preset. Custom leaves every setting as it is.</summary>
    public static void Apply(AppSettings s, OperatingMode mode)
    {
        s.Mode = mode;
        if (mode == OperatingMode.Custom) return;
        var p = Preset(mode);
        s.Ai.Provider = AiProviderKind.LocalEngine;
        s.Ai.CloudForComplex = false;
        s.Ai.LocalFastModelFile = p.FastModel;
        s.Ai.LocalStrongModelFile = p.StrongModel;
        s.Transcription.Provider = TranscriptionProviderKind.SherpaOnnx;
        s.Transcription.StreamingModel = p.StreamingModel;
        s.Prediction.ResponseLength = p.Length;
        s.Prediction.LiveDrafting = true;
        s.Prediction.SemanticRestart = true;
    }

    /// <summary>Models a preset needs that are not downloaded yet.</summary>
    public static IReadOnlyList<ModelInfo> MissingModels(OperatingMode mode, Func<ModelInfo, bool> isInstalled)
    {
        if (mode == OperatingMode.Custom) return Array.Empty<ModelInfo>();
        var p = Preset(mode);
        var needed = new List<ModelInfo?> { ModelCatalog.Find(p.FastModel) };
        needed.Add(p.StreamingModel == SpeechModelChoice.Fastest ? ModelCatalog.ZipformerEnglish : ModelCatalog.NemotronMultilingual);
        return needed.OfType<ModelInfo>().Where(m => !isInstalled(m)).Distinct().ToList();
    }
}

/// <summary>Special values for <see cref="TranscriptionSettings.StreamingModel"/>.</summary>
public static class SpeechModelChoice
{
    /// <summary>Most accurate installed model for the language (Nemotron, then Zipformer for English).</summary>
    public const string Auto = "auto";
    /// <summary>Fastest installed model for the language (Zipformer for English, otherwise Nemotron).</summary>
    public const string Fastest = "fastest";
}
