using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using Gizmo.Core.Audio;
using Gizmo.Services;

namespace Gizmo.Views;

/// <summary>One choice: the mic people hear you through. Gizmo works out how to play into it.</summary>
public partial class MicPicker : UserControl
{
    private AppHost _host = null!;
    private IShell _shell = null!;
    private bool _loading;

    public MicPicker() => InitializeComponent();

    public void Connect(AppHost host, IShell shell)
    {
        _host = host;
        _shell = shell;
        host.AudioStatusChanged += () => { if (IsVisible) ShowState(); };
    }

    public void Load()
    {
        var s = _host.Settings;
        _loading = true;
        DevicePickers.Fill(Mic, DevicePickers.Mics("None, only I hear Gizmo"), s.MicDevice);
        FillVoice();
        _loading = false;
        ShowState();
    }

    private void FillVoice() => DevicePickers.Fill(Voice, DevicePickers.Mics("No microphone, only music", _host.Settings.MicDevice), _host.Settings.VoiceEnabled ? _host.Settings.VoiceDevice : "");

    private async void OnMic(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        await _host.ChooseMicAsync((Mic.SelectedItem as DevicePickers.Choice)?.Id ?? "");
        _loading = true;
        FillVoice();
        _loading = false;
        ShowState();
    }

    private void OnVoice(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        DevicePickers.SetVoice(_host, (Voice.SelectedItem as DevicePickers.Choice)?.Id);
        _host.ApplyDevices();
    }

    private void ShowState()
    {
        if (_host.FindingMic)
        {
            State.Text = "Checking your mic…";
            Light.SetResourceReference(Shape.FillProperty, "Muted");
            Fix.Visibility = Talk.Visibility = Visibility.Collapsed;
            return;
        }
        var r = _host.Route;
        (string text, bool good, string? fix) = r.Kind switch
        {
            MicRouteKind.Voicemeeter when r.HeardTwice => ($"Ready. Your voice and Gizmo's sounds come out of {r.MicName}. You may hear the sounds twice, because Voicemeeter plays them too.", true, "Stop hearing them twice"),
            MicRouteKind.Voicemeeter => ($"Ready. Your voice and Gizmo's sounds come out of {r.MicName}.", true, null),
            MicRouteKind.VoicemeeterClosed => ("Voicemeeter is closed. Open it, then try again.", false, "Try again"),
            MicRouteKind.VoicemeeterNeedsSetup when r.Input != null => ($"Voicemeeter does not send any of its free channels to B{r.Bus} yet. Gizmo can switch that on: {r.Input.DeviceName} would go to B{r.Bus} only.", false, "Set it up for me"),
            MicRouteKind.VoicemeeterNeedsSetup => ($"In Voicemeeter, light up B{r.Bus} on one of the virtual inputs, then try again.", false, "Try again"),
            MicRouteKind.Cable => ($"Ready. Gizmo sends your voice and its sounds into {r.MicName}.", true, null),
            MicRouteKind.RealMicrophone when _host.HasVoicemeeter => ("Windows does not let apps play sound into this mic itself. Choose Voicemeeter Out B1 above, and use that one in Discord too.", false, null),
            MicRouteKind.RealMicrophone => ("Windows does not let apps play sound into this mic itself. Add Gizmo Mic once: it carries this mic and your sounds together.", false, DevicePickers.MicButton(GizmoMic.State())),
            _ => ("Only you hear Gizmo. Choose the mic you use in Discord and games.", false, null),
        };
        State.Text = text;
        Light.SetResourceReference(Shape.FillProperty, good ? "Accent" : "Danger");
        Fix.Content = fix;
        Fix.Visibility = fix == null ? Visibility.Collapsed : Visibility.Visible;
        Talk.Visibility = r.Kind == MicRouteKind.Cable ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnFix(object sender, RoutedEventArgs e)
    {
        Fix.IsEnabled = false;
        var r = _host.Route;
        if (r.Kind == MicRouteKind.RealMicrophone) { if (await _host.CreateMicAsync(_shell)) Load(); }
        else
        {
            if (r.Input != null && (r.HeardTwice || r.Kind == MicRouteKind.VoicemeeterNeedsSetup))
            {
                if (!await Task.Run(() => Voicemeeter.Dedicate(r.Input, r.Bus))) _host.Say("Voicemeeter did not accept the change. Check that it is open.", true);
            }
            await _host.ChooseMicAsync(_host.Settings.MicDevice ?? "");
        }
        Fix.IsEnabled = true;
        ShowState();
    }
}
