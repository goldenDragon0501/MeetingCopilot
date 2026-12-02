using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.Models;
using AIVoiceCopilot.Infrastructure.Security;

namespace AIVoiceCopilot.Infrastructure.Transcription;

/// <summary>Decides which speech provider a live session actually uses, with Whisper as the fallback.</summary>
public static class SpeechProviderPlan
{
    /// <summary>The streaming model folder for the settings ("auto" picks by language), or null when none is installed.</summary>
    public static string? StreamingModelFor(TranscriptionSettings t)
    {
        var fastest = string.Equals(t.StreamingModel, Core.Settings.SpeechModelChoice.Fastest, StringComparison.OrdinalIgnoreCase);
        if (!fastest && !string.Equals(t.StreamingModel, Core.Settings.SpeechModelChoice.Auto, StringComparison.OrdinalIgnoreCase))
            return Installed(t.StreamingModel) ? t.StreamingModel : null;

        // Measured (docs/benchmarks): Nemotron transcribes conversational and technical speech far more accurately
        // and keeps punctuation (question marks drive turn detection). Zipformer is faster but English-only and
        // mis-hears technical terms, so it is used automatically only when Nemotron is not installed.
        var english = t.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var preferred = english && fastest
            ? new[] { ModelCatalog.ZipformerEnglish, ModelCatalog.NemotronMultilingual }
            : english
            ? new[] { ModelCatalog.NemotronMultilingual, ModelCatalog.ZipformerEnglish }
            : new[] { ModelCatalog.NemotronMultilingual };
        return preferred.FirstOrDefault(m => Installed(m.FileName))?.FileName;
    }

    private static bool Installed(string name) => SherpaModelFiles.Find(ModelStore.StreamingModelPath(name)) is not null;

    /// <summary>The provider that will run: the configured one when it can, otherwise the Whisper fallback.</summary>
    public static TranscriptionProviderKind Resolve(TranscriptionSettings t) => t.Provider switch
    {
        TranscriptionProviderKind.DeepgramFlux when CredentialStore.Get(CredentialNames.Deepgram) is not null => TranscriptionProviderKind.DeepgramFlux,
        TranscriptionProviderKind.SherpaOnnx when StreamingModelFor(t) is not null => TranscriptionProviderKind.SherpaOnnx,
        _ => TranscriptionProviderKind.Whisper,
    };

    /// <summary>Returns an error message when no usable speech provider is available, otherwise null.</summary>
    public static string? Validate(TranscriptionSettings t)
    {
        if (Resolve(t) != TranscriptionProviderKind.Whisper) return null;
        if (ModelStore.Exists(t.WhisperModelFile)) return null;
        return t.Provider switch
        {
            TranscriptionProviderKind.SherpaOnnx =>
                "Live transcription needs a streaming speech model. Open Settings → Speech and download one (Zipformer English, or Nemotron for Spanish/Portuguese).",
            TranscriptionProviderKind.DeepgramFlux =>
                "Deepgram Flux needs an API key (Settings → Speech), or download a local speech model as a fallback.",
            _ => "Live transcription needs a speech model. Open Settings → Speech and download one.",
        };
    }
}
