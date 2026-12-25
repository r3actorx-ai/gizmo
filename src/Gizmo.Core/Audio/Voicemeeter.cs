using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Gizmo.Core.Audio;

/// <summary>One of Voicemeeter's virtual inputs, with the outputs it is sent to.</summary>
public sealed record VoicemeeterInput(int Strip, string DeviceName, bool Muted, bool[] A, bool[] B);

/// <summary>Talks to Voicemeeter through the remote control library it installs.</summary>
public static class Voicemeeter
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Plain();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInt(out int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int GetFloat([MarshalAs(UnmanagedType.LPStr)] string name, out float value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int SetFloat([MarshalAs(UnmanagedType.LPStr)] string name, float value);

    private static readonly object Gate = new();

    private static string? Library()
    {
        foreach (var root in new[] { @"SOFTWARE\WOW6432Node", "SOFTWARE" })
        {
            using var k = Registry.LocalMachine.OpenSubKey(root + @"\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}");
            if (k?.GetValue("UninstallString") is not string s) continue;
            var dll = Path.Combine(Path.GetDirectoryName(s.Trim('"'))!, "VoicemeeterRemote64.dll");
            if (File.Exists(dll)) return dll;
        }
        return null;
    }

    /// <summary>Which virtual inputs exist and where they go, or null if Voicemeeter is closed or not installed.</summary>
    public static List<VoicemeeterInput>? Inputs() => Connect((kind, get, _) =>
    {
        // Edition: 1 = Voicemeeter, 2 = Banana, 3 = Potato (4 to 6 are their 64-bit versions).
        int edition = kind > 3 ? kind - 3 : kind;
        (int first, string[] names, int a, int b) = edition switch
        {
            1 => (2, new[] { "Voicemeeter Input" }, 1, 1),
            2 => (3, new[] { "Voicemeeter Input", "Voicemeeter AUX Input" }, 3, 2),
            _ => (5, new[] { "Voicemeeter Input", "Voicemeeter AUX Input", "Voicemeeter VAIO3 Input" }, 5, 3),
        };
        return names.Select((n, i) => new VoicemeeterInput(first + i, n, get($"Strip[{first + i}].Mute"),
            Enumerable.Range(1, a).Select(x => get($"Strip[{first + i}].A{x}")).ToArray(),
            Enumerable.Range(1, b).Select(x => get($"Strip[{first + i}].B{x}")).ToArray())).ToList();
    });

    /// <summary>Sends one virtual input only to one B output. Only called after the person agreed.</summary>
    public static bool Dedicate(VoicemeeterInput input, int bus) => Connect<object>((_, _, set) =>
    {
        for (int i = 1; i <= input.A.Length; i++) set($"Strip[{input.Strip}].A{i}", false);
        for (int i = 1; i <= input.B.Length; i++) set($"Strip[{input.Strip}].B{i}", i == bus);
        set($"Strip[{input.Strip}].Mute", false);
        Thread.Sleep(150);
        return "done";
    }) != null;

    /// <summary>The input whose sound already arrives in that B output and nowhere else, or null.</summary>
    public static VoicemeeterInput? Ready(IEnumerable<VoicemeeterInput> inputs, int bus, string? windowsOutput) =>
        inputs.Reverse().FirstOrDefault(i => !i.Muted && bus <= i.B.Length && i.B[bus - 1] && !i.A.Any(a => a) && !Uses(i, windowsOutput));

    /// <summary>The input that is best given to Gizmo: never the one Windows plays all other sound into.</summary>
    public static VoicemeeterInput? Spare(IEnumerable<VoicemeeterInput> inputs, string? windowsOutput) =>
        inputs.Reverse().FirstOrDefault(i => !Uses(i, windowsOutput));

    private static bool Uses(VoicemeeterInput i, string? output) => output != null && output.StartsWith(i.DeviceName + " (", StringComparison.OrdinalIgnoreCase);

    /// <summary>1 to 3 for "Voicemeeter Out B1" to "B3", or 0 for any other microphone.</summary>
    public static int BusOf(string micName) =>
        micName.StartsWith("Voicemeeter Out B", StringComparison.OrdinalIgnoreCase) && micName.Length > 17 && micName[17] is >= '1' and <= '3' ? micName[17] - '0' : 0;

    private static T? Connect<T>(Func<int, Func<string, bool>, Action<string, bool>, T> use) where T : class
    {
        lock (Gate)
        {
            if (!DeviceCatalog.VoicemeeterRunning() || Library() is not { } path || !NativeLibrary.TryLoad(path, out var dll)) return null;
            try
            {
                TD F<TD>(string name) where TD : Delegate => Marshal.GetDelegateForFunctionPointer<TD>(NativeLibrary.GetExport(dll, name));
                if (F<Plain>("VBVMR_Login")() != 0) { F<Plain>("VBVMR_Logout")(); return null; }
                try
                {
                    var dirty = F<Plain>("VBVMR_IsParametersDirty");
                    var get = F<GetFloat>("VBVMR_GetParameterFloat");
                    var set = F<SetFloat>("VBVMR_SetParameterFloat");
                    for (int i = 0; i < 20 && dirty() != 1; i++) Thread.Sleep(25); // the first values arrive a moment after signing in
                    if (F<GetInt>("VBVMR_GetVoicemeeterType")(out int kind) != 0) return null;
                    return use(kind, n => get(n, out var v) == 0 && v > 0.5f, (n, v) => set(n, v ? 1 : 0));
                }
                finally { F<Plain>("VBVMR_Logout")(); }
            }
            catch (EntryPointNotFoundException) { return null; }
        }
    }
}
