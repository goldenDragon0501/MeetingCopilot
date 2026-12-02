using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AIVoiceCopilot.Infrastructure.Windows;

public sealed record MeetingWindow(IntPtr Handle, string Title, string ProcessName, int ProcessId, string Platform)
{
    public string Display => $"{Platform} — {Title}";
}

/// <summary>Finds top-level windows of calling apps and arranges them (the native-arrangement fallback).</summary>
public static class MeetingWindows
{
    private static readonly (string Process, string? TitleHint, string Platform)[] Rules =
    {
        ("zoom", null, "Zoom"),
        ("ms-teams", null, "Microsoft Teams"),
        ("teams", null, "Microsoft Teams"),
        ("msteams", null, "Microsoft Teams"),
        ("discord", null, "Discord"),
        ("telegram", null, "Telegram"),
        ("whatsapp", null, "WhatsApp"),
        ("whatsapp.root", null, "WhatsApp"),
        ("skype", null, "Skype"),
        ("slack", null, "Slack"),
        ("webex", null, "Webex"),
        ("chrome", "Meet", "Google Meet"),
        ("msedge", "Meet", "Google Meet"),
        ("firefox", "Meet", "Google Meet"),
        ("brave", "Meet", "Google Meet"),
        ("chrome", "Workana", "Workana"),
        ("msedge", "Workana", "Workana"),
        ("firefox", "Workana", "Workana"),
        ("chrome", "Teams", "Microsoft Teams (web)"),
        ("msedge", "Teams", "Microsoft Teams (web)"),
        ("chrome", "Zoom", "Zoom (web)"),
        ("msedge", "Zoom", "Zoom (web)"),
    };

    /// <summary>All visible titled windows, with likely meeting windows first.</summary>
    public static IReadOnlyList<MeetingWindow> Enumerate(bool meetingAppsOnly = false)
    {
        var self = Environment.ProcessId;
        var list = new List<MeetingWindow>();
        var names = new Dictionary<int, string>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
            var len = GetWindowTextLength(hwnd);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            if (!names.TryGetValue((int)pid, out var pname))
            {
                try { using var p = Process.GetProcessById((int)pid); pname = p.ProcessName; }
                catch { pname = "unknown"; }
                names[(int)pid] = pname;
            }
            var title = sb.ToString();
            var platform = Classify(pname, title);
            if (meetingAppsOnly && platform is null) return true;
            list.Add(new MeetingWindow(hwnd, title, pname, (int)pid, platform ?? pname));
            return true;
        }, IntPtr.Zero);

        return list.OrderBy(w => Classify(w.ProcessName, w.Title) is null ? 1 : 0).ThenBy(w => w.Platform).ToList();
    }

    public static string? Classify(string processName, string title)
    {
        foreach (var (process, hint, platform) in Rules)
        {
            if (!processName.Equals(process, StringComparison.OrdinalIgnoreCase)) continue;
            if (hint is null || title.Contains(hint, StringComparison.OrdinalIgnoreCase)) return platform;
        }
        return null;
    }

    public static bool IsAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

    /// <summary>Restores and moves a window to the given rectangle (physical pixels).</summary>
    public static bool Arrange(IntPtr hwnd, int x, int y, int width, int height)
    {
        if (!IsAlive(hwnd)) return false;
        ShowWindow(hwnd, SW_RESTORE);
        return SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static bool BringToFront(IntPtr hwnd) => IsAlive(hwnd) && SetForegroundWindow(hwnd);

    public static string? ProcessNameOfForegroundWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return null; }
    }

    private const uint GW_OWNER = 4;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}
