using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;
using AIVoiceCopilot.Infrastructure.Models;
using AIVoiceCopilot.Infrastructure.Storage;
using AIVoiceCopilot.Infrastructure.Transcription;

namespace AIVoiceCopilot.App.Services;

/// <summary>Offline check of the packaged speech pipeline: WAV file → streaming session → Whisper → text file.</summary>
public static class SpeechSelfTest
{
    public static async Task RunAsync(string wavPath, string outputPath)
    {
        var lines = new List<string>();
        try
        {
            var settings = SettingsStore.Load().Transcription;
            var model = ModelStore.PathFor(settings.WhisperModelFile);
            lines.Add($"model: {model} (exists: {File.Exists(model)})");

            var wav = await File.ReadAllBytesAsync(wavPath);
            var pcm = wav[44..]; // 16 kHz mono PCM16, canonical header
            var channel = Channel.CreateUnbounded<AudioChunk>();
            for (var i = 0; i + 640 <= pcm.Length; i += 640) channel.Writer.TryWrite(new AudioChunk(Speaker.Customer, pcm[i..(i + 640)], 640, 0, 0));
            for (var i = 0; i < 60; i++) channel.Writer.TryWrite(new AudioChunk(Speaker.Customer, new byte[640], 640, 0, 0));
            channel.Writer.Complete();

            var sw = Stopwatch.StartNew();
            await using var recognizer = new WhisperRecognizer(model, settings);
            lines.Add($"model load: {sw.ElapsedMilliseconds} ms");
            sw.Restart();
            await new StreamingSpeechSession(Speaker.Customer, recognizer, settings, new LatencyMetrics())
                .RunAsync(channel.Reader, u =>
                {
                    lines.Add($"{(u.IsFinal ? "final" : "interim")} [{u.Start.TotalSeconds:0.00}-{u.End.TotalSeconds:0.00}s]: {u.Text}");
                    return ValueTask.CompletedTask;
                }, CancellationToken.None);
            lines.Add($"recognition: {sw.ElapsedMilliseconds} ms for {pcm.Length / 32000.0:0.0} s of audio");
        }
        catch (Exception ex)
        {
            lines.Add("ERROR " + ex);
        }
        await File.WriteAllLinesAsync(outputPath, lines);
    }
}
