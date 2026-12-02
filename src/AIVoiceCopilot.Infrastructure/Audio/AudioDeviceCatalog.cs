using System.Diagnostics;
using AIVoiceCopilot.Core.Audio;
using NAudio.CoreAudioApi;

namespace AIVoiceCopilot.Infrastructure.Audio;

/// <summary>Discovers playback devices, microphones and applications that can be captured.</summary>
public static class AudioDeviceCatalog
{
    /// <summary>Process names of common calling apps, used to rank application-capture candidates.</summary>
    public static readonly string[] KnownMeetingProcesses =
    {
        "zoom", "ms-teams", "teams", "msteams", "discord", "telegram", "whatsapp", "skype", "slack", "webex",
        "ciscocollabhost", "chrome", "msedge", "firefox", "brave", "opera",
    };

    public static IReadOnlyList<AudioSourceInfo> PlaybackDevices()
    {
        using var e = new MMDeviceEnumerator();
        var list = new List<AudioSourceInfo> { new("", "Default playback device", CaptureMode.DeviceLoopback) };
        foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            list.Add(new AudioSourceInfo(d.ID, d.FriendlyName, CaptureMode.DeviceLoopback));
            d.Dispose();
        }
        return list;
    }

    public static IReadOnlyList<AudioSourceInfo> Microphones()
    {
        using var e = new MMDeviceEnumerator();
        var list = new List<AudioSourceInfo> { new("", "Default communications microphone", CaptureMode.Microphone) };
        foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            list.Add(new AudioSourceInfo(d.ID, d.FriendlyName, CaptureMode.Microphone));
            d.Dispose();
        }
        return list;
    }

    /// <summary>
    /// Applications that can be captured: windowed processes that are known calling apps or currently own an
    /// audio session on any playback device. Sorted with known meeting apps first.
    /// </summary>
    public static IReadOnlyList<AudioSourceInfo> CapturableApplications()
    {
        var withSessions = ProcessesWithAudioSessions();
        var result = new List<AudioSourceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                var name = p.ProcessName;
                var known = KnownMeetingProcesses.Any(k => name.Equals(k, StringComparison.OrdinalIgnoreCase));
                if (!known && !withSessions.Contains(p.Id)) continue;
                if (!seen.Add(name)) continue;
                var title = string.IsNullOrWhiteSpace(p.MainWindowTitle) ? name : $"{name} - {p.MainWindowTitle}";
                result.Add(new AudioSourceInfo($"app:{name}", title, CaptureMode.ApplicationLoopback, p.Id, name));
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
        return result
            .OrderBy(a => Array.FindIndex(KnownMeetingProcesses, k => k.Equals(a.ProcessName, StringComparison.OrdinalIgnoreCase)) is var i && i < 0 ? 999 : i)
            .ThenBy(a => a.DisplayName)
            .ToList();
    }

    /// <summary>
    /// Resolves a process name to the root process of its tree (the one owning the main window), so that
    /// process-tree loopback includes browser renderer/audio child processes.
    /// </summary>
    public static AudioSourceInfo? ResolveApplication(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            var main = processes.FirstOrDefault(p => SafeHasWindow(p)) ?? processes.FirstOrDefault();
            return main is null
                ? null
                : new AudioSourceInfo($"app:{processName}", $"{processName} (application audio)", CaptureMode.ApplicationLoopback, main.Id, processName);
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    private static bool SafeHasWindow(Process p)
    {
        try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; }
    }

    private static HashSet<int> ProcessesWithAudioSessions()
    {
        var pids = new HashSet<int>();
        try
        {
            using var e = new MMDeviceEnumerator();
            foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    var sessions = d.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        var pid = (int)sessions[i].GetProcessID;
                        if (pid != 0) pids.Add(pid);
                    }
                }
                catch { }
                finally { d.Dispose(); }
            }
        }
        catch { }
        return pids;
    }
}
