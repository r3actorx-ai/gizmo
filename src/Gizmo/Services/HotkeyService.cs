using System.Runtime.InteropServices;
using System.Windows.Interop;
using Gizmo.Core.Input;

namespace Gizmo.Services;

/// <summary>Shortcuts that work everywhere in Windows, also while a game is in front.</summary>
public sealed class HotkeyService : IDisposable
{
    private const int Message = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource _window = new(new HwndSourceParameters("Gizmo shortcuts") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
    private readonly Dictionary<int, (HotkeyGesture Gesture, Action Run)> _active = new();
    private int _next = 1;

    public HotkeyService() => _window.AddHook(OnMessage);

    /// <summary>While true, key presses are left alone so a new shortcut can be recorded.</summary>
    public bool Suspended { get; private set; }
    private List<(string? Keys, string Owner, Action Run)> _wanted = new();

    /// <summary>Replaces all shortcuts. Returns the ones another app already holds.</summary>
    public List<string> Set(IEnumerable<(string? Keys, string Owner, Action Run)> wanted)
    {
        _wanted = wanted.ToList();
        return Suspended ? new() : Register();
    }

    private List<string> Register()
    {
        Clear();
        var refused = new List<string>();
        foreach (var (keys, owner, run) in _wanted)
        {
            if (HotkeyGesture.Parse(keys) is not { Problem: null } g) continue;
            int id = _next++ % 0xBFFF + 1;
            if (RegisterHotKey(_window.Handle, id, (uint)g.Modifiers | NoRepeat, g.Key)) _active[id] = (g, run);
            else refused.Add($"{g} ({owner})");
        }
        return refused;
    }

    public void Suspend() { Suspended = true; Clear(); }
    public void Resume() { Suspended = false; Register(); }

    /// <summary>True if no other app holds this shortcut.</summary>
    public bool IsFree(string keys)
    {
        if (HotkeyGesture.Parse(keys) is not { } g) return false;
        if (_active.Values.Any(a => a.Gesture == g)) return true; // Gizmo's own; the library reports those clashes
        if (!RegisterHotKey(_window.Handle, 0xBFFF, (uint)g.Modifiers | NoRepeat, g.Key)) return false;
        UnregisterHotKey(_window.Handle, 0xBFFF);
        return true;
    }

    private void Clear()
    {
        foreach (var id in _active.Keys) UnregisterHotKey(_window.Handle, id);
        _active.Clear();
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Message && _active.TryGetValue(w.ToInt32(), out var hit)) { handled = true; hit.Run(); }
        return IntPtr.Zero;
    }

    public void Dispose() { Clear(); _window.Dispose(); }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}
