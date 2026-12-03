using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Settings;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Infrastructure.Storage;
using static AIVoiceCopilot.Tests.Updates;

namespace AIVoiceCopilot.Tests;

public class CallModeTests
{
    [Theory]
    [InlineData(CallMode.VideoCall, true, true)]
    [InlineData(CallMode.VoiceCall, true, false)]
    [InlineData(CallMode.AudioOnly, true, false)]
    [InlineData(CallMode.Text, false, false)]
    public void Modes_decide_speech_and_video(CallMode mode, bool speech, bool video)
    {
        Assert.Equal(speech, CallModes.UsesSpeech(mode));
        Assert.Equal(video, CallModes.ShowsVideo(mode));
        Assert.False(string.IsNullOrWhiteSpace(CallModes.Label(mode)));
    }

    [Fact]
    public void Audio_only_listens_to_the_playback_device_other_modes_keep_the_configured_capture()
    {
        var audio = new AudioSettings { CustomerCaptureMode = CaptureMode.ApplicationLoopback };
        Assert.Equal(CaptureMode.DeviceLoopback, CallModes.CustomerCapture(CallMode.AudioOnly, audio));
        Assert.Equal(CaptureMode.ApplicationLoopback, CallModes.CustomerCapture(CallMode.VideoCall, audio));
        Assert.Equal(CaptureMode.ApplicationLoopback, CallModes.CustomerCapture(CallMode.VoiceCall, audio));
    }

    [Fact]
    public void Text_message_becomes_one_final_customer_update()
    {
        var u = CallModes.TextMessage("  Can you also\r\nhost it   for us? ", TimeSpan.FromSeconds(12))!;
        Assert.Equal(Speaker.Customer, u.Speaker);
        Assert.Equal("Can you also host it for us?", u.Text);
        Assert.True(u.IsFinal);
        Assert.True(u.SpeechFinal);
        Assert.Null(CallModes.TextMessage("   \n ", TimeSpan.Zero));
        Assert.Null(CallModes.TextMessage(null, TimeSpan.Zero));
    }

    [Fact]
    public void Settings_default_to_video_call_and_old_files_keep_it()
    {
        Assert.Equal(CallMode.VideoCall, new AppSettings().CallMode);
        var folder = Path.Combine(Path.GetTempPath(), "aivc-callmode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "settings.json");
            File.WriteAllText(file, """{ "SchemaVersion": 4, "Mode": "Balanced" }""");
            Assert.Equal(CallMode.VideoCall, SettingsStore.Load(file).CallMode);
            var s = new AppSettings { CallMode = CallMode.Text };
            SettingsStore.Save(s, file);
            Assert.Equal(CallMode.Text, SettingsStore.Load(file).CallMode);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Text_mode_message_is_drafted_and_published_on_F8_with_two_follow_ups()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var provider = new MockAiProvider { TimeToFirstToken = TimeSpan.Zero, PerTokenDelay = TimeSpan.Zero };
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new ConversationMemory(), () => provider,
            new AiSettings(), new PredictionSettings(), new LatencyMetrics(), time, tickInterval: TimeSpan.Zero);

        await engine.PostAsync(CallModes.TextMessage("Could you also take care of the hosting for our store?", TimeSpan.FromSeconds(3))!);
        await engine.FlushAsync();
        Assert.True(await WaitUntil(() => buffer.State == BufferState.Ready));

        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        var shown = buffer.Revealed!;
        Assert.False(string.IsNullOrWhiteSpace(shown.Answer));
        Assert.Equal(2, shown.FollowUps.Count);
        Assert.Contains("hosting", shown.BasisText);
    }
}
