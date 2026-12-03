using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Settings;

/// <summary>
/// What kind of conversation the session follows. Separate from <see cref="OperatingMode"/> (speed and quality):
/// it decides what is captured and processed, so modes without video or speech leave more CPU to the answer model.
/// </summary>
public enum CallMode
{
    /// <summary>Meeting app audio plus the customer's live video (DWM thumbnails). The 0.4 behaviour.</summary>
    VideoCall,

    /// <summary>Meeting app audio only. The video panels are not attached (no thumbnail composition).</summary>
    VoiceCall,

    /// <summary>
    /// Any audio heard on the computer (the playback device: a phone link, a softphone, speakers), with no meeting
    /// window to link. The video panels are not attached.
    /// </summary>
    AudioOnly,

    /// <summary>
    /// The customer writes (chat in Workana, WhatsApp, Telegram…): their messages are pasted or typed into the app.
    /// No audio capture and no speech recognition, so the whole CPU goes to the answer model.
    /// </summary>
    Text,
}

public static class CallModes
{
    public static bool UsesSpeech(CallMode mode) => mode != CallMode.Text;

    public static bool ShowsVideo(CallMode mode) => mode == CallMode.VideoCall;

    public static string Label(CallMode mode) => mode switch
    {
        CallMode.VideoCall => "Video call",
        CallMode.VoiceCall => "Voice call",
        CallMode.AudioOnly => "Audio only",
        CallMode.Text => "Text",
        _ => mode.ToString(),
    };

    public static string Description(CallMode mode) => mode switch
    {
        CallMode.VideoCall => "Meeting app audio and the customer's video.",
        CallMode.VoiceCall => "Meeting app audio, no video panels.",
        CallMode.AudioOnly => "Everything played on this computer (phone link, softphone), no window to link.",
        CallMode.Text => "Paste or type the customer's messages; nothing is listened to.",
        _ => string.Empty,
    };

    /// <summary>
    /// The customer capture used in <paramref name="mode"/>. Audio Only always listens to the playback device
    /// (the configured one, or the default); the other audio modes keep the configured capture.
    /// </summary>
    public static CaptureMode CustomerCapture(CallMode mode, AudioSettings audio) =>
        mode == CallMode.AudioOnly ? CaptureMode.DeviceLoopback : audio.CustomerCaptureMode;

    /// <summary>
    /// A customer message typed or pasted in Text mode, as a final transcript update. Line breaks become spaces;
    /// empty input returns null. <paramref name="elapsed"/> is the session time, used for transcript ordering.
    /// </summary>
    public static TranscriptUpdate? TextMessage(string? text, TimeSpan elapsed)
    {
        var clean = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length == 0) return null;
        return new TranscriptUpdate(Speaker.Customer, clean, IsFinal: true, elapsed, elapsed, SpeechFinal: true);
    }
}
