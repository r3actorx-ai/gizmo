using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace Gizmo.Core.Audio;

public sealed record AudioDevice(string Id, string Name);

/// <summary>A virtual cable: Gizmo plays into <see cref="Input"/>, and other apps pick <see cref="MicName"/> as their mic.</summary>
public sealed record VirtualMic(AudioDevice Input, string MicName, string Product);

public static class DeviceCatalog
{
    private static readonly (string Input, string Mic, string Product)[] Known =
    {
        (GizmoMic.InputName, GizmoMic.MicName, "made by Gizmo"),
        ("CABLE Input", "CABLE Output", "VB-CABLE"),
        ("CABLE-A Input", "CABLE-A Output", "VB-CABLE A"),
        ("CABLE-B Input", "CABLE-B Output", "VB-CABLE B"),
        ("Hi-Fi Cable Input", "Hi-Fi Cable Output", "Hi-Fi Cable"),
        ("Voicemeeter Input", "Voicemeeter Out B1", "Voicemeeter"),
        ("VoiceMeeter Aux Input", "Voicemeeter Out B2", "Voicemeeter"),
        ("Voicemeeter VAIO3 Input", "Voicemeeter Out B3", "Voicemeeter"),
        ("Line 1 (Virtual Audio Cable)", "Line 1 (Virtual Audio Cable)", "Virtual Audio Cable"),
    };

    public static List<AudioDevice> Microphones() => List(DataFlow.Capture);
    public static List<AudioDevice> Outputs() => List(DataFlow.Render);

    private static List<AudioDevice> List(DataFlow flow)
    {
        using var e = new MMDeviceEnumerator();
        var result = new List<AudioDevice>();
        foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (d)
            {
                try { result.Add(new AudioDevice(d.ID, d.FriendlyName)); } catch { /* device vanished while listing */ }
            }
        }
        return result.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string? DefaultId(DataFlow flow, Role role = Role.Multimedia)
    {
        using var e = new MMDeviceEnumerator();
        try
        {
            if (!e.HasDefaultAudioEndpoint(flow, role)) return null;
            using var d = e.GetDefaultAudioEndpoint(flow, role);
            return d.ID;
        }
        catch { return null; }
    }

    public static VirtualMic? Identify(AudioDevice output)
    {
        foreach (var k in Known)
            if (output.Name.StartsWith(k.Input, StringComparison.OrdinalIgnoreCase)) return new VirtualMic(output, k.Mic, k.Product);
        return null;
    }

    /// <summary>
    /// True if a microphone is the far end of the virtual mic Gizmo plays into. Gizmo would then hear itself, over and over.
    /// </summary>
    public static bool Loops(AudioDevice? voice, AudioDevice? playsInto) =>
        voice != null && playsInto != null && Identify(playsInto) is { } v && voice.Name.StartsWith(v.MicName, StringComparison.OrdinalIgnoreCase);

    public static bool Loops(string? voiceId, string? playsIntoId)
    {
        if (string.IsNullOrEmpty(voiceId) || string.IsNullOrEmpty(playsIntoId)) return false;
        return Loops(Microphones().FirstOrDefault(d => d.Id == voiceId), Outputs().FirstOrDefault(d => d.Id == playsIntoId));
    }

    /// <summary>Virtual mics on this PC, simplest first.</summary>
    public static List<VirtualMic> VirtualMics(IEnumerable<AudioDevice>? outputs = null) =>
        (outputs ?? Outputs()).Select(Identify).OfType<VirtualMic>()
        .OrderBy(v => Array.FindIndex(Known, k => k.Mic == v.MicName)).ToList();

    /// <summary>Voicemeeter's devices exist even when it is closed, but carry no sound until it runs.</summary>
    public static bool VoicemeeterRunning()
    {
        var all = Process.GetProcesses();
        try { return all.Any(p => p.ProcessName.StartsWith("voicemeeter", StringComparison.OrdinalIgnoreCase)); }
        finally { foreach (var p in all) p.Dispose(); }
    }
}
