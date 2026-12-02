using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;
using AIVoiceCopilot.Core.Transcription;

namespace AIVoiceCopilot.Infrastructure.Transcription;

/// <summary>
/// Optional cloud provider: Deepgram Flux (proprietary service; audio is sent to Deepgram). Off by default; the
/// open-source providers stay the default. Flux streams partial transcripts and detects the end of the speaker's
/// turn itself (TurnInfo: Update, EagerEndOfTurn, TurnResumed, EndOfTurn).
/// <para>Docs: https://developers.deepgram.com/reference/speech-to-text/listen-flux</para>
/// </summary>
public sealed class DeepgramFluxSession : ITranscriptionSession
{
    private const int FrameMs = 80; // Deepgram recommends 80 ms frames
    private readonly string _apiKey;
    private readonly TranscriptionSettings _settings;
    private readonly LatencyMetrics _metrics;

    public DeepgramFluxSession(Speaker speaker, string apiKey, TranscriptionSettings settings, LatencyMetrics? metrics = null)
    {
        Speaker = speaker;
        _apiKey = apiKey;
        _settings = settings;
        _metrics = metrics ?? LatencyMetrics.Shared;
    }

    public Speaker Speaker { get; }
    public TranscriptionStatus Status { get; private set; } = TranscriptionStatus.Disconnected;
    public event Action<TranscriptionStatus, string?>? StatusChanged;

    public static Uri BuildUri(TranscriptionSettings settings)
    {
        var english = settings.Language is "en" or "en-US" or "en-GB";
        var sb = new StringBuilder("wss://api.deepgram.com/v2/listen?model=")
            .Append(english ? "flux-general-en" : "flux-general-multi")
            .Append("&encoding=linear16&sample_rate=16000");
        if (!english && settings.Language is { Length: > 0 } lang && lang is not ("multi" or "auto"))
            sb.Append("&language_hint=").Append(Uri.EscapeDataString(lang));
        // Turn detection tuned for an assistant: end-of-turn a little earlier than the 0.7 default.
        sb.Append("&eot_threshold=0.7&eot_timeout_ms=").Append(Math.Clamp(settings.EndpointingMaxMs * 4, 500, 5000));
        foreach (var term in settings.Keyterms.Where(t => !string.IsNullOrWhiteSpace(t)).Take(50))
            sb.Append("&keyterm=").Append(Uri.EscapeDataString(term.Trim()));
        return new Uri(sb.ToString());
    }

    public async Task RunAsync(ChannelReader<AudioChunk> audio, Func<TranscriptUpdate, ValueTask> sink, CancellationToken ct)
    {
        SetStatus(TranscriptionStatus.Connecting, "Connecting to Deepgram Flux…");
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", "Token " + _apiKey);
        await ws.ConnectAsync(BuildUri(_settings), ct);
        SetStatus(TranscriptionStatus.Connected, "Listening (Deepgram Flux, cloud)");

        var streamStart = Stopwatch.GetTimestamp();
        var receive = ReceiveLoopAsync(ws, sink, ct);
        var frame = new MemoryStream(16000 * 2 * FrameMs / 1000 + 640);
        try
        {
            await foreach (var chunk in audio.ReadAllAsync(ct))
            {
                frame.Write(chunk.Pcm, 0, chunk.Length);
                if (frame.Length * 1000 / (16000 * 2) < FrameMs) continue;
                await ws.SendAsync(frame.GetBuffer().AsMemory(0, (int)frame.Length), WebSocketMessageType.Binary, true, ct);
                frame.SetLength(0);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    if (frame.Length > 0) await ws.SendAsync(frame.GetBuffer().AsMemory(0, (int)frame.Length), WebSocketMessageType.Binary, true, CancellationToken.None);
                    await ws.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"CloseStream\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
                    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await receive.WaitAsync(wait.Token);
                }
            }
            catch { /* closing best effort */ }
            SetStatus(TranscriptionStatus.Disconnected, null);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, Func<TranscriptUpdate, ValueTask> sink, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        var lastInterim = string.Empty;
        while (ws.State == WebSocketState.Open)
        {
            message.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return;
                message.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            if (r.MessageType != WebSocketMessageType.Text) continue;

            var update = Parse(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length), Speaker, ref lastInterim, out var error);
            if (error is not null) SetStatus(TranscriptionStatus.Failed, "Deepgram: " + error);
            if (update is not null) await sink(update);
        }
    }

    /// <summary>Maps one Flux message to a transcript update (public for tests).</summary>
    public static TranscriptUpdate? Parse(string json, Speaker speaker, ref string lastInterim, out string? error)
    {
        error = null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "Error")
        {
            error = root.TryGetProperty("description", out var d) ? d.GetString() : json;
            return null;
        }
        if (type != "TurnInfo") return null;

        var ev = root.TryGetProperty("event", out var e) ? e.GetString() : null;
        var text = root.TryGetProperty("transcript", out var tr) ? tr.GetString()?.Trim() ?? string.Empty : string.Empty;
        var start = TimeSpan.FromSeconds(Seconds(root, "audio_window_start"));
        var end = TimeSpan.FromSeconds(Seconds(root, "audio_window_end"));
        switch (ev)
        {
            case "EndOfTurn":
                lastInterim = string.Empty;
                return new TranscriptUpdate(speaker, text, IsFinal: true, start, end, SpeechFinal: true);
            case "Update" or "StartOfTurn" or "EagerEndOfTurn" or "TurnResumed":
                if (text.Length == 0 || text == lastInterim) return null;
                lastInterim = text;
                return new TranscriptUpdate(speaker, text, IsFinal: false, start, end);
            default:
                return null;
        }
    }

    private static double Seconds(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var v)) return 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            _ => 0,
        };
    }

    private void SetStatus(TranscriptionStatus status, string? detail)
    {
        Status = status;
        StatusChanged?.Invoke(status, detail);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
