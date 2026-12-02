using System.Threading.Channels;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Core.Audio;

public enum CaptureMode
{
    /// <summary>Capture only the audio rendered by one application's process tree (Windows 10 2004+). Preferred.</summary>
    ApplicationLoopback,
    /// <summary>Capture everything played on a playback device.</summary>
    DeviceLoopback,
    /// <summary>Capture a microphone (the user's own voice). Optional and off by default.</summary>
    Microphone,
}

/// <summary>Canonical format for the whole pipeline: 16 kHz, mono, 16-bit little-endian PCM.</summary>
public static class AudioFormat
{
    public const int SampleRate = 16000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerMs = SampleRate * Channels * BitsPerSample / 8 / 1000; // 32
}

/// <summary>A small chunk (20-40 ms) of 16 kHz mono PCM16 audio.</summary>
public readonly record struct AudioChunk(Speaker Speaker, byte[] Pcm, int Length, double Rms, long CapturedTimestamp)
{
    public double DurationMs => (double)Length / AudioFormat.BytesPerMs;
}

public sealed record AudioSourceInfo(string Id, string DisplayName, CaptureMode Mode, int? ProcessId = null, string? ProcessName = null);

public enum AudioSourceStatus
{
    Stopped,
    Starting,
    Capturing,
    Reconnecting,
    Failed,
}

public interface IAudioSource : IAsyncDisposable
{
    Speaker Speaker { get; }
    AudioSourceInfo Source { get; }
    AudioSourceStatus Status { get; }

    event Action<AudioSourceStatus, string?>? StatusChanged;

    /// <summary>Latest RMS level 0..1 for meters (updated per chunk).</summary>
    double Level { get; }

    /// <summary>Starts capturing into <paramref name="output"/>. Drops oldest chunks if the consumer falls behind.</summary>
    Task StartAsync(ChannelWriter<AudioChunk> output, CancellationToken cancellationToken);

    Task StopAsync();
}

public static class AudioMath
{
    /// <summary>RMS of PCM16 samples normalized to 0..1.</summary>
    public static double Rms(ReadOnlySpan<byte> pcm16)
    {
        var samples = pcm16.Length / 2;
        if (samples == 0) return 0;
        double sum = 0;
        for (var i = 0; i < samples; i++)
        {
            var s = (short)(pcm16[2 * i] | (pcm16[2 * i + 1] << 8)) / 32768.0;
            sum += s * s;
        }
        return Math.Sqrt(sum / samples);
    }

    /// <summary>Converts an RMS level to an approximate dBFS value.</summary>
    public static double ToDb(double rms) => rms <= 1e-9 ? -90 : 20 * Math.Log10(rms);
}

/// <summary>
/// Simple, configurable noise gate and echo guard applied before audio is sent to transcription.
/// <list type="bullet">
/// <item>Noise gate: chunks below <see cref="NoiseGateDb"/> are replaced by silence (keeps the stream continuous).</item>
/// <item>Echo guard: when the customer channel is loud and the microphone level is well below it, the microphone
/// chunk is most likely speaker bleed of the customer's voice and is silenced, so it is not transcribed as the user.</item>
/// </list>
/// </summary>
public sealed class AudioGate
{
    public bool NoiseSuppression { get; set; } = true;
    public double NoiseGateDb { get; set; } = -50;
    public bool EchoGuard { get; set; } = true;
    public double EchoMarginDb { get; set; } = 6;

    private double _customerDb = -90;
    private long _customerTimestamp;

    public void ObserveCustomer(in AudioChunk chunk)
    {
        _customerDb = AudioMath.ToDb(chunk.Rms);
        _customerTimestamp = chunk.CapturedTimestamp;
    }

    /// <summary>Returns true when the chunk should be silenced.</summary>
    public bool ShouldSilence(in AudioChunk chunk)
    {
        var db = AudioMath.ToDb(chunk.Rms);
        if (NoiseSuppression && db < NoiseGateDb) return true;
        if (EchoGuard && chunk.Speaker == Speaker.User)
        {
            var recent = System.Diagnostics.Stopwatch.GetElapsedTime(_customerTimestamp).TotalMilliseconds < 120;
            if (recent && _customerDb > NoiseGateDb && db < _customerDb - EchoMarginDb) return true;
        }
        return false;
    }
}
