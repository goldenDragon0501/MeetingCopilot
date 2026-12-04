using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Infrastructure.Models;

namespace AIVoiceCopilot.Infrastructure.AI;

/// <summary>
/// Runs open language models locally with the official llama.cpp server (MIT), one server process per model file.
/// <list type="bullet">
/// <item>The server listens on 127.0.0.1 only, on a free port, and exposes the OpenAI-compatible API that
/// <see cref="OpenAiCompatibleProvider"/> already speaks.</item>
/// <item>Each process is placed in a Windows job object, so it always exits together with the app (even after a crash).</item>
/// <item>A crash inside the native engine cannot take the user interface down with it.</item>
/// </list>
/// </summary>
public sealed class LocalLlmEngine : IAsyncDisposable
{
    private readonly AiSettings _settings;
    private readonly Dictionary<string, Server> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly IntPtr _job = JobObject.Create();

    private sealed record Server(Process Process, string BaseUrl, Queue<string> Log);

    public LocalLlmEngine(AiSettings settings) => _settings = settings;

    public event Action<string>? StatusChanged;

    /// <summary>Command-line arguments for llama-server (public for tests).</summary>
    public static string BuildArguments(string modelPath, int port, AiSettings settings, string? draftModelPath = null)
    {
        var args = new List<string>
        {
            "-m", Quote(modelPath),
            "--host", "127.0.0.1",
            "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-c", Math.Clamp(settings.EngineContextSize, 1024, 32768).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--jinja",
            // One request runs at a time (a new draft cancels the old one), so a single slot keeps the whole context
            // for it and always reuses the cached prompt prefix: less prompt processing before the first word.
            "-np", "1",
        };
        if (settings.EngineGpuLayers > 0) args.AddRange(new[] { "-ngl", settings.EngineGpuLayers.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        // 0 = llama.cpp chooses. Measured on 6 vCPUs: reserving cores for speech recognition (4 + 2 threads) made the
        // end-to-end pipeline slower, not faster, so the engine default is kept.
        if (settings.EngineThreads > 0) args.AddRange(new[] { "-t", settings.EngineThreads.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (!string.IsNullOrWhiteSpace(draftModelPath))
            args.AddRange(new[] { "-md", Quote(draftModelPath), "--spec-draft-n-max", "8" });
        return string.Join(' ', args);
    }

    /// <summary>The draft model for speculative decoding, when configured and downloaded (never for itself).</summary>
    private string? DraftModelPathFor(string modelFile)
    {
        var draft = _settings.EngineDraftModelFile;
        if (string.IsNullOrWhiteSpace(draft) || string.Equals(draft, modelFile, StringComparison.OrdinalIgnoreCase)) return null;
        var path = ModelStore.PathFor(draft);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The Windows priority class for a setting; null leaves the engine at normal priority.</summary>
    public static ProcessPriorityClass? PriorityClassFor(EnginePriority priority) => priority switch
    {
        EnginePriority.BelowNormal => ProcessPriorityClass.BelowNormal,
        EnginePriority.Low => ProcessPriorityClass.Idle,
        EnginePriority.AboveNormal => ProcessPriorityClass.AboveNormal,
        _ => null,
    };

    private static string Quote(string s) => "\"" + s.Replace("\"", "") + "\"";

    /// <summary>Starts (or reuses) the server for <paramref name="modelFile"/> and returns its OpenAI-compatible base URL.</summary>
    public async Task<string> EnsureStartedAsync(string modelFile, CancellationToken ct)
    {
        await _startGate.WaitAsync(ct);
        try
        {
            if (_servers.TryGetValue(modelFile, out var running) && !running.Process.HasExited) return running.BaseUrl;
            _servers.Remove(modelFile);

            var exe = ModelStore.FindEngine(_settings.EngineGpuLayers > 0) ?? throw new AiProviderException(
                "The local AI engine (llama.cpp) is not installed. Open Settings → AI and click Download engine.");
            var modelPath = ModelStore.PathFor(modelFile);
            if (!File.Exists(modelPath))
                throw new AiProviderException($"The model file {modelFile} is not in the models folder. Download it in Settings → AI.");

            var port = FreePort();
            var psi = new ProcessStartInfo(exe, BuildArguments(modelPath, port, _settings, DraftModelPathFor(modelFile)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            var log = new Queue<string>();
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            DataReceivedEventHandler collect = (_, e) =>
            {
                if (e.Data is null) return;
                lock (log)
                {
                    log.Enqueue(e.Data);
                    while (log.Count > 40) log.Dequeue();
                }
            };
            process.OutputDataReceived += collect;
            process.ErrorDataReceived += collect;

            StatusChanged?.Invoke($"Starting local AI engine ({modelFile})…");
            process.Start();
            JobObject.Assign(_job, process);
            if (PriorityClassFor(_settings.EnginePriority) is { } priority)
            {
                // Below normal (default): speech recognition (normal priority, in the app) gets the CPU first while the
                // customer talks, so the transcript keeps up; the model still uses every cycle left over.
                try { process.PriorityClass = priority; } catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { } // Above normal can be refused by policy
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var baseUrl = $"http://127.0.0.1:{port}/v1/";
            await WaitHealthyAsync(process, port, log, ct);
            _servers[modelFile] = new Server(process, baseUrl, log);
            StatusChanged?.Invoke($"Local AI engine ready ({modelFile})");
            return baseUrl;
        }
        finally
        {
            _startGate.Release();
        }
    }

    private static async Task WaitHealthyAsync(Process process, int port, Queue<string> log, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromMinutes(3))
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                string tail;
                lock (log) tail = string.Join("\n", log.TakeLast(6));
                throw new AiProviderException(
                    $"The local AI engine stopped while loading (exit code {process.ExitCode}). " +
                    (RuntimeCheck.IsVcRuntimeOutdated(out var v) ? RuntimeCheck.VcRuntimeAdvice(v) + " " : string.Empty) +
                    (tail.Length > 0 ? "Last output: " + tail : string.Empty));
            }
            try
            {
                using var r = await http.GetAsync($"http://127.0.0.1:{port}/health", ct);
                if (r.StatusCode == HttpStatusCode.OK) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            await Task.Delay(250, ct);
        }
        throw new AiProviderException("The local AI engine did not become ready within 3 minutes.");
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public bool IsRunning(string modelFile) => _servers.TryGetValue(modelFile, out var s) && !s.Process.HasExited;

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _servers.Values)
        {
            try
            {
                if (!s.Process.HasExited)
                {
                    s.Process.Kill(entireProcessTree: true);
                    await s.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                }
            }
            catch { /* already gone */ }
            s.Process.Dispose();
        }
        _servers.Clear();
        JobObject.Close(_job);
    }

    /// <summary>Kill-on-close job object: child engine processes never outlive the app.</summary>
    private static class JobObject
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;

        public static IntPtr Create()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = KillOnJobClose;
            var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
            return job;
        }

        public static void Assign(IntPtr job, Process process)
        {
            if (job != IntPtr.Zero) AssignProcessToJobObject(job, process.Handle);
        }

        public static void Close(IntPtr job)
        {
            if (job != IntPtr.Zero) CloseHandle(job);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}

/// <summary>Checks for the Microsoft Visual C++ runtime version that current llama.cpp / whisper.cpp builds need.</summary>
public static class RuntimeCheck
{
    public const string VcRuntimeUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    /// <summary>
    /// Builds made with Visual Studio 17.10 or later crash (access violation) when an older msvcp140.dll (before 14.40)
    /// is loaded. Returns true when the system copy is older than that.
    /// </summary>
    public static bool IsVcRuntimeOutdated(out Version? version)
    {
        version = null;
        try
        {
            var path = Path.Combine(Environment.SystemDirectory, "msvcp140.dll");
            if (!File.Exists(path)) return true;
            var info = FileVersionInfo.GetVersionInfo(path);
            version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            return version < new Version(14, 40);
        }
        catch
        {
            return false;
        }
    }

    public static string VcRuntimeAdvice(Version? v) =>
        $"Windows has an old Microsoft Visual C++ runtime ({v?.ToString() ?? "missing"}); the AI engine needs 14.40 or newer. " +
        $"Install the latest \"Visual C++ Redistributable x64\" from Microsoft ({VcRuntimeUrl}) and try again.";
}
