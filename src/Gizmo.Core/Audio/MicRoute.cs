namespace Gizmo.Core.Audio;

public enum MicRouteKind
{
    /// <summary>No mic chosen: only you hear Gizmo.</summary>
    None,
    /// <summary>A Voicemeeter B output. It already carries the voice; Gizmo adds its sounds.</summary>
    Voicemeeter,
    /// <summary>Voicemeeter is closed, so its routing cannot be read right now.</summary>
    VoicemeeterClosed,
    /// <summary>Voicemeeter needs one change before sounds reach this output.</summary>
    VoicemeeterNeedsSetup,
    /// <summary>A virtual cable such as Gizmo Mic. Gizmo must bring the voice along.</summary>
    Cable,
    /// <summary>A real microphone. Windows lets no app play into it.</summary>
    RealMicrophone,
}

/// <summary>How Gizmo gets its sounds into the one mic the person chose.</summary>
/// <param name="Input">The Voicemeeter input Gizmo uses or would use.</param>
/// <param name="HeardTwice">That input also plays in Voicemeeter's own speakers or headphones.</param>
public sealed record MicRoute(MicRouteKind Kind, string MicName = "", string? OutputId = null, VoicemeeterInput? Input = null, int Bus = 0, bool HeardTwice = false)
{
    /// <summary>True if the chosen mic has the voice in it already.</summary>
    public bool CarriesVoice => Kind is MicRouteKind.Voicemeeter or MicRouteKind.VoicemeeterClosed or MicRouteKind.VoicemeeterNeedsSetup;

    public static MicRoute Find(string? micId)
    {
        if (string.IsNullOrEmpty(micId) || DeviceCatalog.Microphones().FirstOrDefault(m => m.Id == micId) is not { } mic) return new(MicRouteKind.None);
        var outputs = DeviceCatalog.Outputs();
        var windows = DeviceCatalog.DefaultId(NAudio.CoreAudioApi.DataFlow.Render);
        return Resolve(mic, outputs, Voicemeeter.BusOf(mic.Name) > 0 ? Voicemeeter.Inputs() : null, outputs.FirstOrDefault(o => o.Id == windows)?.Name);
    }

    internal static MicRoute Resolve(AudioDevice mic, IReadOnlyList<AudioDevice> outputs, IReadOnlyList<VoicemeeterInput>? inputs, string? windowsOutput)
    {
        var name = mic.Name.Split(" (")[0];
        int bus = Voicemeeter.BusOf(mic.Name);
        if (bus > 0)
        {
            if (inputs == null) return new(MicRouteKind.VoicemeeterClosed, name, Bus: bus);
            string? Id(VoicemeeterInput i) => outputs.FirstOrDefault(o => o.Name.StartsWith(i.DeviceName + " (", StringComparison.OrdinalIgnoreCase))?.Id;
            var usable = inputs.Where(i => Id(i) != null && bus <= i.B.Length).ToList();
            if (Voicemeeter.Ready(usable, bus, windowsOutput) is { } ready) return new(MicRouteKind.Voicemeeter, name, Id(ready), ready, bus);
            var lit = usable.Where(i => !i.Muted && i.B[bus - 1]).ToList();
            var open = Voicemeeter.Spare(lit, windowsOutput) ?? lit.FirstOrDefault();
            if (open != null) return new(MicRouteKind.Voicemeeter, name, Id(open), open, bus, open.A.Any(a => a));
            return new(MicRouteKind.VoicemeeterNeedsSetup, name, Input: Voicemeeter.Spare(usable, windowsOutput), Bus: bus);
        }
        var pair = outputs.Select(DeviceCatalog.Identify).FirstOrDefault(v => v != null && v.Product != "Voicemeeter" && DeviceCatalog.Loops(mic, v.Input));
        return pair != null ? new(MicRouteKind.Cable, name, pair.Input.Id) : new(MicRouteKind.RealMicrophone, name);
    }
}
