using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using AIVoiceCopilot.Core.Prediction;

namespace AIVoiceCopilot.App.Services;

/// <summary>
/// Global hotkeys via Win32 <c>RegisterHotKey</c>, so they work while Zoom/Teams/Meet/etc. has focus.
/// Registration conflicts (another app already owns the key) are reported, not silently ignored.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, EngineCommand> _registered = new();
    private int _nextId = 0xB000;

    public HotkeyManager(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _source = HwndSource.FromHwnd(helper.EnsureHandle())!;
        _source.AddHook(WndProc);
    }

    public event Action<EngineCommand>? Pressed;

    /// <summary>Registers all bindings and returns human-readable conflicts.</summary>
    public IReadOnlyList<string> RegisterAll(IEnumerable<(EngineCommand Command, string Gesture)> bindings)
    {
        UnregisterAll();
        var conflicts = new List<string>();
        foreach (var (command, gesture) in bindings)
        {
            if (string.IsNullOrWhiteSpace(gesture)) continue;
            if (!TryParse(gesture, out var mods, out var vk))
            {
                conflicts.Add($"{gesture}: not a valid shortcut");
                continue;
            }
            var id = _nextId++;
            if (NativeMethods.RegisterHotKey(_source.Handle, id, mods | NativeMethods.MOD_NOREPEAT, vk))
                _registered[id] = command;
            else
                conflicts.Add($"{gesture} ({command}) is already used by another application");
        }
        return conflicts;
    }

    public static bool TryParse(string gesture, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var mod in parts[..^1])
        {
            switch (mod.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= NativeMethods.MOD_CONTROL; break;
                case "alt": modifiers |= NativeMethods.MOD_ALT; break;
                case "shift": modifiers |= NativeMethods.MOD_SHIFT; break;
                case "win" or "windows": modifiers |= NativeMethods.MOD_WIN; break;
                default: return false;
            }
        }
        if (!Enum.TryParse<Key>(parts[^1], ignoreCase: true, out var key)) return false;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return vk != 0;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && _registered.TryGetValue(wParam.ToInt32(), out var command))
        {
            handled = true;
            Pressed?.Invoke(command);
        }
        return IntPtr.Zero;
    }

    public void UnregisterAll()
    {
        foreach (var id in _registered.Keys) NativeMethods.UnregisterHotKey(_source.Handle, id);
        _registered.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
    }
}
