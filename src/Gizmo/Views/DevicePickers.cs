using System.Windows.Controls;
using Gizmo.Core.Audio;
using Gizmo.Services;
using NAudio.CoreAudioApi;

namespace Gizmo.Views;

/// <summary>Device lists shared by the settings page and the first-run guide.</summary>
public static class DevicePickers
{
    public sealed record Choice(string? Id, string Name) { public override string ToString() => Name; }

    /// <summary>Every recording device Windows has.</summary>
    public static List<Choice> Mics(string none, string? except = null)
    {
        var list = DeviceCatalog.Microphones().Where(m => m.Id != except).Select(m => new Choice(m.Id, m.Name)).ToList();
        list.Add(new Choice("", none));
        return list;
    }

    /// <summary>The mic apps use already, which is most likely the one people hear.</summary>
    public static string BestMic()
    {
        var all = DeviceCatalog.Microphones();
        var usual = new[] { Role.Multimedia, Role.Communications }.Select(r => all.FirstOrDefault(m => m.Id == DeviceCatalog.DefaultId(DataFlow.Capture, r))).OfType<AudioDevice>().ToList();
        return (usual.FirstOrDefault(CanPlayInto) ?? all.FirstOrDefault(CanPlayInto) ?? usual.FirstOrDefault() ?? all.FirstOrDefault())?.Id ?? "";
    }

    /// <summary>A real microphone to talk into, for when Gizmo has to bring the voice along.</summary>
    public static string BestVoice()
    {
        var real = DeviceCatalog.Microphones().Where(m => !CanPlayInto(m) && !m.Name.StartsWith("Voicemeeter", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var role in new[] { Role.Communications, Role.Multimedia })
            if (DeviceCatalog.DefaultId(DataFlow.Capture, role) is { } usual && real.Any(m => m.Id == usual)) return usual;
        return real.FirstOrDefault()?.Id ?? "";
    }

    private static bool CanPlayInto(AudioDevice m) => Voicemeeter.BusOf(m.Name) > 0 || DeviceCatalog.VirtualMics().Any(v => DeviceCatalog.Loops(m, v.Input));

    public static List<Choice> Monitors()
    {
        var list = new List<Choice> { new("", "Whatever Windows uses") };
        list.AddRange(DeviceCatalog.Outputs().Select(o => new Choice(o.Id, o.Name)));
        return list;
    }

    public static string MicButton(GizmoMicState s) => s switch { GizmoMicState.Missing => "Add Gizmo Mic", GizmoMicState.Unnamed => "Use VB-CABLE as Gizmo Mic", _ => "Use Gizmo Mic" };

    public static void Fill(ComboBox box, List<Choice> choices, string? selected)
    {
        if (selected is { Length: > 0 } && choices.All(c => c.Id != selected)) choices.Insert(0, new Choice(selected, "Chosen device (not connected)"));
        box.ItemsSource = choices;
        box.SelectedItem = choices.FirstOrDefault(c => c.Id == (selected ?? "")) ?? choices[^1];
    }

    public static void SetVoice(AppHost host, string? id)
    {
        host.Settings.VoiceEnabled = !string.IsNullOrEmpty(id);
        if (!string.IsNullOrEmpty(id)) host.Settings.VoiceDevice = id;
    }
}
