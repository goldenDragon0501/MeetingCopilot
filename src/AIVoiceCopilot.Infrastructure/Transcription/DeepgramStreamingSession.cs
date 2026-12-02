using System.Buffers;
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
/// Deepgram live transcription over a persistent WebSocket (Nova-3 by default, <c>language=multi</c> for multilingual).
/// <list type="bullet">
/// <item>Sends raw 16 kHz PCM16 chunks as they arrive (20-40 ms), plus KeepAlive during silence.</item>
/// <item>Emits interim and final results; <c>speech_final</c>/<c>UtteranceEnd</c> become end-of-speech hints.</item>
/// <item>Reconnects with backoff. Timestamps are offset by the audio already streamed so they stay monotonic, and
/// finals at or before the last delivered end time are never re-emitted.</item>
/// </list>
/// </summary>
public sealed class DeepgramStreamingSession : ITranscriptionSession
{
    private static readonly byte[] KeepAliveMessage = Encoding.UTF8.GetBytes("{\"type\":\"KeepAlive\"}");
    private static readonly byte[] CloseStreamMessage = Encoding.UTF8.GetBytes("{\"type\":\"CloseStream\"}");

    private readonly string _apiKey;
    private readonly TranscriptionSettings _settings;
    private readonly LatencyMetrics _metrics;
    private TimeSpan _connectionOffset;
    private TimeSpan _audioSentOnConnection;
    private TimeSpan _lastFinalEnd = TimeSpan.MinValue;
    private long _connectionStartTimestamp;

    public DeepgramStreamingSession(Speaker speaker, string apiKey, TranscriptionSettings settings, LatencyMetrics? metrics = null)
    {
        Speaker = speaker;
        _apiKey = apiKey;
        _settings = settings;
        _metrics = metrics ?? LatencyMetrics.Shared;
    }

    public Speaker Speaker { get; }
    public TranscriptionStatus Status { get; private set; } = TranscriptionStatus.Disconnected;
    public event Action<TranscriptionStatus, string?>? StatusChanged;

    public Uri BuildUri()
    {
        var q = new List<string>
        {
            $"model={Uri.EscapeDataString(_settings.DeepgramModel)}",
            $"language={Uri.EscapeDataString(string.IsNullOrWhiteSpace(_settings.Language) ? "multi" : _settings.Language)}",
            "encoding=linear16",
            $"sample_rate={AudioFormat.SampleRate}",
            $"channels={AudioFormat.Channels}",
            "interim_results=true",
            "punctuate=true",
            "smart_format=true",
            $"endpointing={_settings.EndpointingMs}",
            $"utterance_end_ms={Math.Max(1000, _settings.UtteranceEndMs)}",
            "vad_events=true",
        };
        if (_settings.Diarize) q.Add("diarize=true");
        foreach (var term in _settings.Keyterms.Where(t => !string.IsNullOrWhiteSpace(t)).Take(50))
            q.Add($"keyterm={Uri.EscapeDataString(term.Trim())}");
        return new Uri("wss://api.deepgram.com/v1/listen?" + string.Join('&', q));
    }

    public async Task RunAsync(ChannelReader<AudioChunk> audio, Func<TranscriptUpdate, ValueTask> sink, CancellationToken ct)
    {
        var backoff = 250;
        while (!ct.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket();
            ws.Options.SetRequestHeader("Authorization", "Token " + _apiKey);
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
            try
            {
                SetStatus(_connectionOffset == TimeSpan.Zero ? TranscriptionStatus.Connecting : TranscriptionStatus.Reconnecting, null);
                await ws.ConnectAsync(BuildUri(), ct);
                SetStatus(TranscriptionStatus.Connected, null);
                backoff = 250;
                _audioSentOnConnection = TimeSpan.Zero;
                _connectionStartTimestamp = Stopwatch.GetTimestamp();

                using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var send = SendLoopAsync(ws, audio, connCts.Token);
                var receive = ReceiveLoopAsync(ws, sink, connCts.Token);
                var finished = await Task.WhenAny(send, receive);
                connCts.Cancel();
                try { await Task.WhenAll(send, receive); } catch (OperationCanceledException) { }
                await finished; // surface errors
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (WebSocketException ex) when (ex.Message.Contains("401") || ex.Message.Contains("403"))
            {
                SetStatus(TranscriptionStatus.Failed, "Deepgram rejected the API key (401/403).");
                return;
            }
            catch (Exception ex)
            {
                SetStatus(TranscriptionStatus.Reconnecting, ex.Message);
            }
            finally
            {
                // Keep timestamps monotonic across connections.
                _connectionOffset += _audioSentOnConnection;
                if (ws.State == WebSocketState.Open)
                {
                    try
                    {
                        await ws.SendAsync(CloseStreamMessage, WebSocketMessageType.Text, true, CancellationToken.None);
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    }
                    catch { }
                }
            }

            if (ct.IsCancellationRequested) break;
            try { await Task.Delay(backoff, ct); } catch (OperationCanceledException) { break; }
            backoff = Math.Min(backoff * 2, 5000);
        }
        SetStatus(TranscriptionStatus.Disconnected, null);
    }

    private async Task SendLoopAsync(ClientWebSocket ws, ChannelReader<AudioChunk> audio, CancellationToken ct)
    {
        var lastSend = Stopwatch.GetTimestamp();
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(TimeSpan.FromSeconds(3));
            AudioChunk chunk;
            try
            {
                chunk = await audio.ReadAsync(waitCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // No audio for 3 s (loopback delivers nothing while the app is silent): keep the socket alive.
                await ws.SendAsync(KeepAliveMessage, WebSocketMessageType.Text, true, ct);
                continue;
            }
            catch (ChannelClosedException)
            {
                return;
            }

            await ws.SendAsync(chunk.Pcm.AsMemory(0, chunk.Length), WebSocketMessageType.Binary, true, ct);
            _audioSentOnConnection += TimeSpan.FromMilliseconds(chunk.DurationMs);
            _metrics.Record(MetricNames.AudioCapture, Stopwatch.GetElapsedTime(chunk.CapturedTimestamp).TotalMilliseconds);
            lastSend = Stopwatch.GetTimestamp();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, Func<TranscriptUpdate, ValueTask> sink, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new WebSocketException($"Deepgram closed the connection: {result.CloseStatus} {result.CloseStatusDescription}");
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;

                var update = Parse(message.GetBuffer().AsSpan(0, (int)message.Length));
                message.SetLength(0);
                if (update is not null) await sink(update);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Parses one Deepgram message. Public for unit testing.</summary>
    public TranscriptUpdate? Parse(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

        if (type == "UtteranceEnd")
        {
            // End-of-speech hint without text: lets the engine raise its end-of-turn score.
            var end = _connectionOffset + TimeSpan.FromSeconds(root.TryGetProperty("last_word_end", out var lwe) ? lwe.GetDouble() : 0);
            return new TranscriptUpdate(Speaker, string.Empty, IsFinal: true, end, end, SpeechFinal: true);
        }
        if (type != "Results") return null;

        var alt = root.GetProperty("channel").GetProperty("alternatives")[0];
        var text = alt.GetProperty("transcript").GetString() ?? string.Empty;
        var isFinal = root.TryGetProperty("is_final", out var f) && f.GetBoolean();
        var speechFinal = root.TryGetProperty("speech_final", out var sf) && sf.GetBoolean();
        var start = _connectionOffset + TimeSpan.FromSeconds(root.GetProperty("start").GetDouble());
        var endTime = start + TimeSpan.FromSeconds(root.GetProperty("duration").GetDouble());
        var confidence = alt.TryGetProperty("confidence", out var c) ? c.GetDouble() : 1.0;

        string? language = null;
        if (alt.TryGetProperty("languages", out var langs) && langs.ValueKind == JsonValueKind.Array && langs.GetArrayLength() > 0)
            language = langs[0].GetString();

        string? speakerLabel = null;
        if (_settings.Diarize && alt.TryGetProperty("words", out var words) && words.GetArrayLength() > 0 &&
            words[0].TryGetProperty("speaker", out var spk))
            speakerLabel = $"Speaker {spk.GetInt32() + 1}";

        if (isFinal)
        {
            // Never deliver a final that ends at or before one already delivered (replays after reconnect).
            if (text.Length > 0 && endTime <= _lastFinalEnd) return null;
            if (text.Length > 0)
            {
                _lastFinalEnd = endTime;
                var audioClock = Stopwatch.GetElapsedTime(_connectionStartTimestamp) + _connectionOffset;
                var lag = (audioClock - endTime).TotalMilliseconds;
                if (lag is > 0 and < 30_000) _metrics.Record(MetricNames.Transcription, lag);
            }
        }

        return new TranscriptUpdate(Speaker, text, isFinal, start, endTime, speechFinal, language, confidence, speakerLabel);
    }

    private void SetStatus(TranscriptionStatus s, string? detail)
    {
        Status = s;
        StatusChanged?.Invoke(s, detail);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
