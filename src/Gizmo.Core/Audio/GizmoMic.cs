using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Gizmo.Core.Audio;

public enum GizmoMicState { Missing, Unnamed, Ready }

/// <summary>
/// Gizmo's own microphone. Underneath it is VB-CABLE, a free driver by VB-Audio. Its licence does not let other
/// programs install it, so people install it themselves from its makers; Gizmo then names it "Gizmo Mic".
/// </summary>
public static class GizmoMic
{
    public const string MicName = "Gizmo Mic", InputName = "Gizmo Mic Input";
    public const string Page = "https://vb-audio.com/Cable/";

    public static GizmoMicState State()
    {
        var mics = DeviceCatalog.Microphones();
        var outputs = DeviceCatalog.Outputs();
        if (mics.Any(m => Is(m, MicName)) && outputs.Any(o => Is(o, InputName))) return GizmoMicState.Ready;
        return mics.Any(m => Is(m, "CABLE Output") || Is(m, MicName)) && outputs.Any(o => Is(o, "CABLE Input") || Is(o, InputName)) ? GizmoMicState.Unnamed : GizmoMicState.Missing;
    }

    public static string? InputId() => DeviceCatalog.Outputs().FirstOrDefault(o => Is(o, InputName) || Is(o, "CABLE Input"))?.Id;

    // The name is followed by " (device)", which keeps "Gizmo Mic" and "Gizmo Mic Input" apart.
    private static bool Is(AudioDevice d, string name) => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || d.Name.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase);

    /// <summary>Names both ends. Needs administrator rights.</summary>
    public static bool Name()
    {
        bool mic = Rename(DataFlow.Capture, "CABLE Output", MicName);
        bool input = Rename(DataFlow.Render, "CABLE Input", InputName);
        return mic && input;
    }

    private static bool Rename(DataFlow flow, string from, string to)
    {
        var devices = flow == DataFlow.Capture ? DeviceCatalog.Microphones() : DeviceCatalog.Outputs();
        if (devices.Any(d => Is(d, to))) return true;
        if (devices.FirstOrDefault(d => Is(d, from)) is not { } found) return false;
        using var e = new MMDeviceEnumerator();
        using var device = e.GetDevice(found.Id);
        device.GetPropertyInformation(StorageAccessMode.ReadWrite);
        var text = Marshal.StringToCoTaskMemUni(to);
        try
        {
            var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2); // the name shown before the brackets
            device.Properties.SetValue(key, new PropVariant { vt = (short)VarEnum.VT_LPWSTR, pointerValue = text });
            device.Properties.Commit();
        }
        finally { Marshal.FreeCoTaskMem(text); }
        return true;
    }
}
