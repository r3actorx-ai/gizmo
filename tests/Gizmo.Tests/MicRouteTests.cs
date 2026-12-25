using Gizmo.Core.Audio;

namespace Gizmo.Tests;

public class MicRouteTests
{
    private const string Vaio = " (VB-Audio Voicemeeter VAIO)";
    private static readonly AudioDevice[] Outputs =
    {
        new("hp", "Headphones (HyperX Cloud III)"), new("in", "Voicemeeter Input" + Vaio), new("aux", "Voicemeeter AUX Input" + Vaio), new("cable", "CABLE Input (VB-Audio Virtual Cable)"),
    };

    private static VoicemeeterInput In(int strip, string name, string a, string b, bool muted = false) => new(strip, name, muted, a.Select(c => c == '1').ToArray(), b.Select(c => c == '1').ToArray());
    private static MicRoute Go(string mic, string windows, params VoicemeeterInput[]? inputs) => MicRoute.Resolve(new("m", mic), Outputs, inputs, windows);

    [Fact]
    public void The_free_channel_that_reaches_b1_is_used_and_doubling_is_noticed() // how the first user's PC is set up
    {
        var r = Go("Voicemeeter Out B1" + Vaio, "Headphones (HyperX Cloud III)", In(3, "Voicemeeter Input", "100", "10"), In(4, "Voicemeeter AUX Input", "100", "10"));
        Assert.Equal((MicRouteKind.Voicemeeter, "aux", true, true, "Voicemeeter Out B1"), (r.Kind, r.OutputId, r.HeardTwice, r.CarriesVoice, r.MicName));
    }

    [Fact]
    public void A_channel_that_goes_only_to_b1_wins()
    {
        var r = Go("Voicemeeter Out B1" + Vaio, "Headphones (HyperX Cloud III)", In(3, "Voicemeeter Input", "000", "10"), In(4, "Voicemeeter AUX Input", "100", "10"));
        Assert.Equal(("in", false), (r.OutputId, r.HeardTwice));
    }

    [Fact]
    public void The_channel_windows_plays_into_is_avoided()
    {
        var r = Go("Voicemeeter Out B2" + Vaio, "Voicemeeter AUX Input" + Vaio, In(3, "Voicemeeter Input", "100", "01"), In(4, "Voicemeeter AUX Input", "100", "01"));
        Assert.Equal("in", r.OutputId);
    }

    [Fact]
    public void Nothing_lit_or_muted_asks_for_one_change_on_a_free_channel()
    {
        var r = Go("Voicemeeter Out B1" + Vaio, "Voicemeeter Input" + Vaio, In(3, "Voicemeeter Input", "100", "00"), In(4, "Voicemeeter AUX Input", "100", "10", muted: true));
        Assert.Equal((MicRouteKind.VoicemeeterNeedsSetup, 4, (string?)null), (r.Kind, r.Input!.Strip, r.OutputId));
    }

    [Fact]
    public void Closed_voicemeeter_cables_and_real_mics_are_told_apart()
    {
        Assert.Equal(MicRouteKind.VoicemeeterClosed, Go("Voicemeeter Out B1" + Vaio, "x", null).Kind);
        var cable = Go("CABLE Output (VB-Audio Virtual Cable)", "x", null);
        Assert.Equal((MicRouteKind.Cable, "cable", false), (cable.Kind, cable.OutputId, cable.CarriesVoice));
        Assert.Equal(MicRouteKind.RealMicrophone, Go("Microphone (HyperX Cloud III)", "x", null).Kind);
        Assert.Equal(MicRouteKind.RealMicrophone, Go("Voicemeeter Out A1" + Vaio, "x", null).Kind);
    }
}
