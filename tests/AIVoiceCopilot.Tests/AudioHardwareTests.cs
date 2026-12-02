using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Infrastructure.Audio;

namespace AIVoiceCopilot.Tests;

/// <summary>
/// Exercises real WASAPI capture on the machine running the tests. When the machine has no playback device the
/// tests return early (there is nothing to capture), so they never fail on headless CI.
/// </summary>
public class AudioHardwareTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Device_discovery_lists_default_entries()
    {
        var playback = AudioDeviceCatalog.PlaybackDevices();
        var mics = AudioDeviceCatalog.Microphones();
        Assert.Equal("", playback[0].Id); // "Default playback device" is always offered first
        Assert.Equal("", mics[0].Id);
        var apps = AudioDeviceCatalog.CapturableApplications(); // must not throw
        output.WriteLine("playback: " + string.Join(" | ", playback.Select(p => p.DisplayName)));
        output.WriteLine("mics: " + string.Join(" | ", mics.Select(p => p.DisplayName)));
        output.WriteLine("capturable apps: " + string.Join(" | ", apps.Select(a => a.ProcessName)));
    }

    [Fact]
    public async Task Device_loopback_starts_capturing_and_stops_cleanly()
    {
        if (AudioDeviceCatalog.PlaybackDevices().Count < 2) return; // no render endpoint on this machine

        var statuses = new List<AudioSourceStatus>();
        var channel = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
        await using var source = new WasapiAudioSource(Speaker.Customer,
            () => new AudioSourceInfo("", "Default playback device", CaptureMode.DeviceLoopback), chunkMs: 20);
        source.StatusChanged += (s, _) => { lock (statuses) statuses.Add(s); };

        await source.StartAsync(channel.Writer, CancellationToken.None);
        Assert.True(await Updates.WaitUntil(() => source.Status == AudioSourceStatus.Capturing, 5000),
            $"status sequence: {string.Join(",", statuses)}");
        await Task.Delay(300);
        await source.StopAsync();

        Assert.Equal(AudioSourceStatus.Stopped, source.Status);
        output.WriteLine($"device loopback statuses: {string.Join(",", statuses)}; chunks buffered: {channel.Reader.Count}");
        // Loopback delivers packets only while something is playing; when it does, they must be 16 kHz PCM16 mono.
        while (channel.Reader.TryRead(out var chunk))
            Assert.True(chunk.Length % 2 == 0 && chunk.DurationMs <= 120, $"unexpected chunk {chunk.Length} bytes");
    }

    [Fact]
    public async Task Application_loopback_activates_for_a_running_process()
    {
        if (AudioDeviceCatalog.PlaybackDevices().Count < 2) return;
        if (Environment.OSVersion.Version.Build < 19041) return; // process loopback needs Windows 10 2004+

        // Capture this test process's own (silent) audio tree: proves the process-loopback activation path works.
        var pid = Environment.ProcessId;
        var channel = Channel.CreateBounded<AudioChunk>(10);
        await using var source = new WasapiAudioSource(Speaker.Customer,
            () => new AudioSourceInfo("app:self", "self", CaptureMode.ApplicationLoopback, pid, "testhost"));
        string? lastDetail = null;
        source.StatusChanged += (_, d) => lastDetail = d;
        await source.StartAsync(channel.Writer, CancellationToken.None);
        Assert.True(await Updates.WaitUntil(() => source.Status == AudioSourceStatus.Capturing, 5000), lastDetail);
        output.WriteLine($"process loopback for pid {pid}: {source.Status} ({lastDetail})");
        await source.StopAsync();
    }
}
