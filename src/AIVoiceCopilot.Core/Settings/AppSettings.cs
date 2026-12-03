using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Transcription;

namespace AIVoiceCopilot.Core.Settings;

public sealed class HotkeySettings
{
    public string Reveal { get; set; } = "F8";
    public string Detailed { get; set; } = "F9";
    public string Alternative { get; set; } = "F10";
    public string Hide { get; set; } = "F11";
    public string Force { get; set; } = "Ctrl+F8";
    public string TogglePause { get; set; } = "Ctrl+F9";

    public IEnumerable<(EngineCommand Command, string Gesture)> All() => new[]
    {
        (EngineCommand.Reveal, Reveal), (EngineCommand.Detailed, Detailed), (EngineCommand.Alternative, Alternative),
        (EngineCommand.Hide, Hide), (EngineCommand.Force, Force), (EngineCommand.TogglePause, TogglePause),
    };
}

public sealed class AudioSettings
{
    public CaptureMode CustomerCaptureMode { get; set; } = CaptureMode.ApplicationLoopback;

    /// <summary>Process name of the meeting app for application capture, e.g. "Zoom", "ms-teams", "chrome".</summary>
    public string? CustomerProcessName { get; set; }

    /// <summary>Playback device id for device loopback; null = default device.</summary>
    public string? CustomerDeviceId { get; set; }

    /// <summary>Microphone capture is opt-in.</summary>
    public bool CaptureMicrophone { get; set; }
    public string? MicrophoneDeviceId { get; set; }

    public bool NoiseSuppression { get; set; } = true;
    public double NoiseGateDb { get; set; } = -50;
    public bool EchoGuard { get; set; } = true;

    /// <summary>Audio chunk length in milliseconds (20-40 recommended).</summary>
    public int ChunkMs { get; set; } = 20;
}

public sealed class UiSettings
{
    public double ResponseFontSize { get; set; } = 21;
    public double TranscriptFontSize { get; set; } = 15;
    public double FollowUpFontSize { get; set; } = 15;

    /// <summary>Scales all interface text (0.85 to 1.5), on top of the per-panel sizes.</summary>
    public double TextScale { get; set; } = 1.0;

    /// <summary>Show the live draft (prepared while the customer speaks) above the final response.</summary>
    public bool ShowLiveDraft { get; set; } = true;
    public string Layout { get; set; } = "Balanced";
    public bool ShowWaveform { get; set; } = true;
    /// <summary>Show your own speech (microphone) on the right side of the transcript.</summary>
    public bool ShowUserSpeechInTranscript { get; set; }
    public string CustomerName { get; set; } = "Customer";
    public string ProfileInitials { get; set; } = "ME";
}

public sealed class PrivacySettings
{
    /// <summary>Persist transcripts and responses to the local SQLite database. Off by default.</summary>
    public bool PersistSessions { get; set; }

    /// <summary>Raw audio is never stored; this flag documents the guarantee and is not configurable in the UI.</summary>
    public bool StoreRawAudio => false;
}

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 4;

    /// <summary>Operating preset. New installations start with the recommended one; migrated settings are Custom.</summary>
    public OperatingMode Mode { get; set; } = OperatingModes.Recommended;

    /// <summary>What the session follows: video call, voice call, any audio, or typed text (0.5). Missing in older
    /// settings files, which then keep the 0.4 behaviour (video call).</summary>
    public CallMode CallMode { get; set; } = CallMode.VideoCall;

    /// <summary>Settings format version (2 = open models only).</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public AiSettings Ai { get; set; } = new();
    public PredictionSettings Prediction { get; set; } = new();
    public TranscriptionSettings Transcription { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public PrivacySettings Privacy { get; set; } = new();
    public string? KnowledgeFolder { get; set; }
}
