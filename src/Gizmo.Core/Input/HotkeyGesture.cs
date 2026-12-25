namespace Gizmo.Core.Input;

[Flags]
public enum HotkeyModifiers : uint { None = 0, Alt = 1, Ctrl = 2, Shift = 4, Win = 8 }

/// <summary>A keyboard shortcut such as Ctrl+Alt+1.</summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, uint Key)
{
    private static readonly Dictionary<uint, string> Names = BuildNames();
    private static readonly Dictionary<string, uint> Keys = Names.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<uint, string> BuildNames()
    {
        var d = new Dictionary<uint, string>
        {
            [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x20] = "Space", [0x21] = "PageUp", [0x22] = "PageDown",
            [0x23] = "End", [0x24] = "Home", [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2D] = "Insert", [0x2E] = "Delete",
            [0x6A] = "Num*", [0x6B] = "NumPlus", [0x6D] = "Num-", [0x6E] = "Num.", [0x6F] = "Num/", [0x91] = "ScrollLock",
            [0xAD] = "VolumeMute", [0xAE] = "VolumeDown", [0xAF] = "VolumeUp", [0xB0] = "MediaNext", [0xB1] = "MediaPrevious", [0xB2] = "MediaStop", [0xB3] = "MediaPlay",
            [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".", [0xBF] = "/", [0xC0] = "`", [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'", [0xE2] = "<",
        };
        for (uint i = 0; i < 10; i++) { d[0x30 + i] = i.ToString(); d[0x60 + i] = "Num" + i; }
        for (uint i = 0; i < 26; i++) d[0x41 + i] = ((char)('A' + i)).ToString();
        for (uint i = 1; i <= 24; i++) d[0x6F + i] = "F" + i;
        return d;
    }

    /// <summary>Why this shortcut is a bad idea, or null if it is fine.</summary>
    public string? Problem
    {
        get
        {
            if (!Names.ContainsKey(Key)) return "That key cannot be used as a shortcut.";
            bool standalone = Key is >= 0x70 and <= 0x87 or >= 0x60 and <= 0x6F or >= 0xAD and <= 0xB3 or 0x13 or 0x91;
            if ((Modifiers & ~HotkeyModifiers.Shift) == 0 && !standalone)
                return "Add Ctrl or Alt, otherwise this key stops working for typing.";
            if (Modifiers == HotkeyModifiers.Ctrl && Key is 0x41 or 0x43 or 0x53 or 0x56 or 0x58 or 0x59 or 0x5A && Modifiers == HotkeyModifiers.Ctrl)
                return "That would replace a common shortcut such as copy or paste.";
            if (Modifiers == HotkeyModifiers.Alt && Key is 0x73 or 0x09 && Modifiers == HotkeyModifiers.Alt) return "Windows needs that shortcut.";
            return null;
        }
    }

    public static HotkeyGesture? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var mods = HotkeyModifiers.None;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (!Enum.TryParse<HotkeyModifiers>(parts[i], true, out var m) || m == 0 || char.IsDigit(parts[i].FirstOrDefault('0'))) return null;
            mods |= m;
        }
        return Keys.TryGetValue(parts[^1], out var key) ? new HotkeyGesture(mods, key) : null;
    }

    public override string ToString()
    {
        var s = "";
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) s += "Ctrl+";
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) s += "Alt+";
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) s += "Shift+";
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) s += "Win+";
        return s + Names.GetValueOrDefault(Key, "?");
    }
}
