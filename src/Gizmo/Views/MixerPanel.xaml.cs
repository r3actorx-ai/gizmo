using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Gizmo.Core.Audio;
using Gizmo.Services;

namespace Gizmo.Views;

public partial class MixerPanel : UserControl
{
    private AppHost? _host;
    private bool _loading;
    private readonly DispatcherTimer _meters = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private long _voicemeeterCheck;
    private bool _voicemeeterUp = true;

    public MixerPanel() => InitializeComponent();
    public event Action? FixRequested;

    public void Connect(AppHost host)
    {
        _host = host;
        host.MixChanged += Load;
        host.AudioStatusChanged += ShowStatus;
        _meters.Tick += (_, _) => Meter();
        IsVisibleChanged += (_, _) => _meters.IsEnabled = IsVisible;
        _meters.IsEnabled = true;
        Load();
        ShowStatus();
    }

    private void Meter()
    {
        var m = _host!.Engine.Mix;
        VoiceMeter.Push(m.VoicePeak);
        MusicMeter.Push(m.MusicPeak);
        MonitorMeter.Push(m.MonitorPeak);
        if (Environment.TickCount64 > _voicemeeterCheck) { _voicemeeterCheck = Environment.TickCount64 + 5000; CheckVoicemeeter(); }
    }

    private async void CheckVoicemeeter()
    {
        if (!_host!.Route.CarriesVoice) { if (!_voicemeeterUp) { _voicemeeterUp = true; ShowStatus(); } return; }
        bool up = await Task.Run(DeviceCatalog.VoicemeeterRunning);
        if (up == _voicemeeterUp) return;
        _voicemeeterUp = up;
        if (up) { await Task.Delay(3000); await _host.ChooseMicAsync(_host.Settings.MicDevice ?? ""); } // it just started: read its routing again
        ShowStatus();
    }

    private void Load()
    {
        var s = _host!.Settings;
        _loading = true;
        Voice.Value = s.VoiceVolume;
        Music.Value = s.MusicVolume;
        Monitor.Value = s.MonitorVolume;
        VoiceMute.IsChecked = s.VoiceMuted;
        MusicMute.IsChecked = s.MusicMuted;
        MonitorMute.IsChecked = s.MonitorMuted;
        Noise.IsChecked = s.NoiseCancellation;
        Lower.IsChecked = s.AutoLower;
        Self.IsChecked = s.HearMyself;
        if (!_host.Route.CarriesVoice) VoiceValue.Text = $"{s.VoiceVolume * 100:0}%";
        MusicValue.Text = $"{s.MusicVolume * 100:0}%";
        MonitorValue.Text = $"{s.MonitorVolume * 100:0}%";
        _loading = false;
    }

    private void OnFader(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _host == null) return;
        _host.Settings.VoiceVolume = (float)Voice.Value;
        _host.Settings.MusicVolume = (float)Music.Value;
        _host.Settings.MonitorVolume = (float)Monitor.Value;
        _host.ApplyMix();
    }

    private void OnSwitch(object sender, RoutedEventArgs e)
    {
        var s = _host!.Settings;
        s.VoiceMuted = VoiceMute.IsChecked == true;
        s.MusicMuted = MusicMute.IsChecked == true;
        s.MonitorMuted = MonitorMute.IsChecked == true;
        s.NoiseCancellation = Noise.IsChecked == true;
        s.AutoLower = Lower.IsChecked == true;
        s.HearMyself = Self.IsChecked == true;
        _host.ApplyMix();
    }

    public void ShowStatus()
    {
        var s = _host!.Settings;
        var st = _host.Engine.Status;
        var route = _host.Route;
        bool ownVoice = !route.CarriesVoice; // otherwise Voicemeeter handles the voice, and these would do nothing
        Voice.IsEnabled = VoiceMute.IsEnabled = Noise.IsEnabled = Lower.IsEnabled = Self.IsEnabled = ownVoice;
        VoiceValue.Text = ownVoice ? $"{s.VoiceVolume * 100:0}%" : "Voicemeeter";
        VoiceValue.FontSize = ownVoice ? 14 : 11.5;
        VoiceMeter.Opacity = Voice.Opacity = ownVoice ? 1 : 0.35;

        (string text, string light) = true switch
        {
            _ when !s.SetupDone => ("Finish the setup to play into your mic.", "Danger"),
            _ when string.IsNullOrEmpty(s.MicDevice) => ("No mic chosen. Only you can hear Gizmo.", "Danger"),
            _ when route.Kind == MicRouteKind.RealMicrophone => ("Sounds cannot reach this mic yet. Click to fix it.", "Danger"),
            _ when route.Kind == MicRouteKind.VoicemeeterNeedsSetup => ("Voicemeeter needs one change. Click to do it.", "Danger"),
            _ when st.VirtualMic == LinkState.Failed => ("Your mic: " + st.VirtualMicProblem, "Danger"),
            _ when st.VirtualMic == LinkState.Missing || route.Kind == MicRouteKind.None => ("Your mic is not available. Gizmo reconnects when it returns.", "Danger"),
            _ when !_voicemeeterUp => ("Voicemeeter is closed. Open it so others can hear you.", "Danger"),
            _ when ownVoice && s.VoiceEnabled && st.Voice == LinkState.Failed => ("Your mic: " + st.VoiceProblem, "Danger"),
            _ when ownVoice && s.VoiceEnabled && st.Voice == LinkState.Missing => ("Your mic is unplugged. Gizmo reconnects when it returns.", "Danger"),
            _ when st.Monitor is LinkState.Failed or LinkState.Missing => ("Your headphones are not available. Others still hear everything.", "Danger"),
            _ when st.VirtualMic == LinkState.Connected => ($"Live in {route.MicName}. Use that mic in Discord.", "Accent"),
            _ => ("Connecting…", "Muted"),
        };
        StatusText.Text = text;
        Light.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, light);
        System.Windows.Automation.AutomationProperties.SetName(Status, text);
    }

    private void OnStatus(object sender, RoutedEventArgs e) => FixRequested?.Invoke();
}
