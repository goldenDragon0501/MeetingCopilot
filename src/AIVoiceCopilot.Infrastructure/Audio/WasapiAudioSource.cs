using System.Diagnostics;
using System.Threading.Channels;
using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Transcript;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AIVoiceCopilot.Infrastructure.Audio;

/// <summary>
/// WASAPI capture for one speaker channel, delivering 16 kHz mono PCM16 in small chunks.
/// <list type="bullet">
/// <item><see cref="CaptureMode.ApplicationLoopback"/>: process-tree loopback of the meeting app only (no notifications or music).</item>
/// <item><see cref="CaptureMode.DeviceLoopback"/>: everything rendered on a playback device.</item>
/// <item><see cref="CaptureMode.Microphone"/>: a capture endpoint.</item>
/// </list>
/// Failures (device unplugged, default device changed, meeting app restarted) trigger automatic reconnection.
/// </summary>
public sealed class WasapiAudioSource : IAudioSource
{
    private readonly Func<AudioSourceInfo?> _resolve;
    private readonly int _chunkMs;
    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private MMDeviceEnumerator? _enumerator;
    private MMDeviceNotificationClient? _notifications;
    private volatile bool _restartRequested;

    /// <param name="speaker">Which channel this source feeds.</param>
    /// <param name="resolve">Resolves the concrete source each time capture (re)starts, e.g. re-finding the meeting process.</param>
    public WasapiAudioSource(Speaker speaker, Func<AudioSourceInfo?> resolve, int chunkMs = 20)
    {
        Speaker = speaker;
        _resolve = resolve;
        _chunkMs = Math.Clamp(chunkMs, 10, 100);
        Source = new AudioSourceInfo("", "Not started", CaptureMode.DeviceLoopback);
    }

    public Speaker Speaker { get; }
    public AudioSourceInfo Source { get; private set; }
    public AudioSourceStatus Status { get; private set; } = AudioSourceStatus.Stopped;
    public double Level { get; private set; }
    public event Action<AudioSourceStatus, string?>? StatusChanged;

    public Task StartAsync(ChannelWriter<AudioChunk> output, CancellationToken cancellationToken)
    {
        if (_runTask is not null) throw new InvalidOperationException("Already started.");
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _enumerator = new MMDeviceEnumerator();
        _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notifications.DefaultDeviceChanged += (_, _) => _restartRequested = true;
        _notifications.DeviceRemoved += (_, _) => _restartRequested = true;
        _notifications.DeviceStateChanged += (_, _) => _restartRequested = true;
        _runTask = Task.Run(() => RunAsync(output, _cts.Token));
        return Task.CompletedTask;
    }

    private async Task RunAsync(ChannelWriter<AudioChunk> output, CancellationToken ct)
    {
        var backoffMs = 500;
        while (!ct.IsCancellationRequested)
        {
            var info = _resolve();
            if (info is null)
            {
                SetStatus(AudioSourceStatus.Reconnecting, "Waiting for the audio source (is the meeting app running?)");
                await DelaySafe(1500, ct);
                continue;
            }

            Source = info;
            SetStatus(AudioSourceStatus.Starting, info.DisplayName);
            try
            {
                using var recorder = await BuildRecorderAsync(info);
                SetStatus(AudioSourceStatus.Capturing, info.DisplayName);
                backoffMs = 500;
                _restartRequested = false;

                using var restartCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var watchdog = Task.Run(async () =>
                {
                    // Restart when the default device changes (device modes that follow the default) or the process exits.
                    while (!restartCts.IsCancellationRequested)
                    {
                        await DelaySafe(500, restartCts.Token);
                        if (_restartRequested && info.Mode != CaptureMode.ApplicationLoopback && info.Id.Length == 0)
                        {
                            restartCts.Cancel();
                        }
                        if (info.ProcessId is int pid && !ProcessAlive(pid)) restartCts.Cancel();
                    }
                });

                try
                {
                    await foreach (var buffer in recorder.CaptureAsync(restartCts.Token))
                    {
                        var data = buffer.Data.ToArray();
                        if (data.Length == 0) continue;
                        var rms = AudioMath.Rms(data);
                        Level = rms;
                        // Bounded channel with DropOldest: capture never blocks on a slow consumer.
                        output.TryWrite(new AudioChunk(Speaker, data, data.Length, rms, Stopwatch.GetTimestamp()));
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // restart requested
                }

                restartCts.Cancel();
                await watchdog.ConfigureAwait(false);
                if (!ct.IsCancellationRequested)
                    SetStatus(AudioSourceStatus.Reconnecting, "Audio source changed; reconnecting");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SetStatus(AudioSourceStatus.Reconnecting, $"Capture error: {ex.Message}");
                await DelaySafe(backoffMs, ct);
                backoffMs = Math.Min(backoffMs * 2, 5000);
            }
        }
        Level = 0;
        SetStatus(AudioSourceStatus.Stopped, null);
    }

    private async Task<WasapiRecorder> BuildRecorderAsync(AudioSourceInfo info)
    {
        var format = new WaveFormat(AudioFormat.SampleRate, AudioFormat.BitsPerSample, AudioFormat.Channels);
        var builder = new WasapiRecorderBuilder().WithFormat(format).WithBufferLength(_chunkMs);

        switch (info.Mode)
        {
            case CaptureMode.ApplicationLoopback:
                if (info.ProcessId is not int pid) throw new InvalidOperationException("No process selected for application capture.");
                return await builder.WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree).BuildAsync();

            case CaptureMode.DeviceLoopback:
            {
                var device = info.Id.Length > 0
                    ? _enumerator!.GetDevice(info.Id)
                    : _enumerator!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return await builder.WithDevice(device).WithLoopbackCapture().BuildAsync();
            }

            default:
            {
                var device = info.Id.Length > 0
                    ? _enumerator!.GetDevice(info.Id)
                    : _enumerator!.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                return await builder.WithDevice(device).BuildAsync();
            }
        }
    }

    private static bool ProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private void SetStatus(AudioSourceStatus status, string? detail)
    {
        Status = status;
        StatusChanged?.Invoke(status, detail);
    }

    private static async Task DelaySafe(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); } catch (OperationCanceledException) { }
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_runTask is not null)
        {
            try { await _runTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        _runTask = null;
        _notifications?.Dispose();
        _notifications = null;
        _enumerator?.Dispose();
        _enumerator = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts?.Dispose();
    }
}
