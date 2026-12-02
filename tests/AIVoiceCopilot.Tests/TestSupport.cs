using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Tests;

/// <summary>Manually advanced clock for deterministic timing tests.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private long _ticks = 1_000_000;
    private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by)
    {
        Interlocked.Add(ref _ticks, by.Ticks);
        _now += by;
    }
}

public static class Updates
{
    public static TranscriptUpdate Interim(string text, double startS, double endS, Speaker speaker = Speaker.Customer) =>
        new(speaker, text, false, TimeSpan.FromSeconds(startS), TimeSpan.FromSeconds(endS));

    public static TranscriptUpdate Final(string text, double startS, double endS, Speaker speaker = Speaker.Customer, bool speechFinal = true) =>
        new(speaker, text, true, TimeSpan.FromSeconds(startS), TimeSpan.FromSeconds(endS), speechFinal);

    public static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }
}
