using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Gizmo.Controls;
using Gizmo.Core.Audio;
using Gizmo.Services;

namespace Gizmo.Views;

/// <summary>Four steps from a fresh install to playing music in Discord.</summary>
public partial class GuideView : UserControl
{
    private static readonly string[] Names = { "Your mic", "Your headphones", "Discord", "Test" };
    private readonly DispatcherTimer _bar = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private AppHost _host = null!;
    private IShell _shell = null!;
    private StackPanel[] _pages = null!;
    private int _step;
    private bool _loading;
    private double _level;

    public GuideView() => InitializeComponent();
    public event Action? Finished;

    public void Connect(AppHost host, IShell shell)
    {
        _host = host;
        _shell = shell;
        Mic.Connect(host, shell);
        host.AudioStatusChanged += () => { if (IsVisible) ShowVoice(); };
        _pages = new[] { S0, S1, S2, S3 };
        _bar.Tick += (_, _) =>
        {
            var p = _host.Engine.Mix.VoicePeak;
            double v = p <= 0.0005 ? 0 : Math.Clamp((20 * Math.Log10(p) + 54) / 54, 0, 1);
            _level = Math.Max(v, _level - 0.04);
            VoiceBar.Width = _level * ((FrameworkElement)VoiceBar.Parent).ActualWidth;
        };
        IsVisibleChanged += (_, _) => { _bar.IsEnabled = IsVisible; if (IsVisible) Start(); };
    }

    private async void Start()
    {
        var s = _host.Settings;
        Go(0);
        RecordNote.Text = "";
        _loading = true;
        DevicePickers.Fill(Monitor, DevicePickers.Monitors(), s.MonitorDevice);
        Noise.IsChecked = s.NoiseCancellation;
        _loading = false;
        await _host.ChooseMicAsync(s.MicDevice ?? DevicePickers.BestMic());
        Mic.Load();
        ShowVoice();
    }

    /// <summary>The voice bar only makes sense when the voice comes through Gizmo.</summary>
    private void ShowVoice() => VoiceTest.Visibility = _host.Route.Kind == MicRouteKind.Cable ? Visibility.Visible : Visibility.Collapsed;

    private void Go(int step)
    {
        _step = step;
        for (int i = 0; i < _pages.Length; i++) _pages[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;
        Steps.Children.Clear();
        for (int i = 0; i < Names.Length; i++)
        {
            var t = Ui.Text($"{i + 1}   {Names[i]}", i == step ? "H2" : "P");
            t.Margin = new Thickness(0, 0, 0, 12);
            t.FontSize = 15;
            if (i != step) t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Steps.Children.Add(t);
        }
        Back.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        Next.Content = step == Names.Length - 1 ? "Start using Gizmo" : "Next";
        Skip.Visibility = step == Names.Length - 1 ? Visibility.Collapsed : Visibility.Visible;
        DiscordMic.Text = _host.Route.OutputId == null
            ? "Sounds cannot reach your mic yet, so only you will hear Gizmo. Go back to the first step to fix that, or do it later in Settings."
            : $"In Discord, open User Settings, then Voice & Video. Your input device should be {_host.Route.MicName}.";
    }

    private void OnMonitor(object sender, SelectionChangedEventArgs e) { if (_loading) return; _host.Settings.MonitorDevice = (Monitor.SelectedItem as DevicePickers.Choice)?.Id ?? ""; _host.ApplyDevices(); }
    private void OnNoise(object sender, RoutedEventArgs e) { _host.Settings.NoiseCancellation = Noise.IsChecked == true; _host.ApplyMix(); }
    private void OnTune(object sender, RoutedEventArgs e) => _host.Engine.PlayPrivately(TestTune.Create());

    private async void OnRecord(object sender, RoutedEventArgs e)
    {
        Record.IsEnabled = false;
        RecordBar.Visibility = Visibility.Visible;
        RecordNote.Text = "Recording. Say something over the tune.";
        var length = TimeSpan.FromSeconds(5);
        var route = _host.Route;
        _host.TryingMic = true;
        _host.ApplyDevices();
        await Task.Delay(900); // devices connect
        var recording = route.OutputId != null ? AudioEngine.RecordDeviceAsync(_host.Settings.MicDevice!, length) : _host.Engine.RecordMicAsync(length);
        _host.Engine.PlaySample(TestTune.Create(4.6));
        await Run(length);
        var mix = await recording;
        _host.TryingMic = false;
        _host.ApplyDevices();
        RecordNote.Text = "Playing back what others hear.";
        _host.Engine.PlayPrivately(mix);
        await Run(length);
        RecordBar.Visibility = Visibility.Hidden;
        RecordNote.Text = mix.All(s => Math.Abs(s) < 0.002f) ? route.CarriesVoice ? "Nothing came out of your mic. Check in Voicemeeter that your own mic and the channel Gizmo uses are not muted."
            : "Nothing came out of your mic. Check that Music in mic is not muted and that you chose the right one."
            : "If your voice and the tune were both clear, you are ready. For the last check, call a friend: Discord's own settings come after this.";
        Record.Content = "Test again";
        Record.IsEnabled = true;
    }

    private async Task Run(TimeSpan length)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < length) { RecordBar.Value = clock.Elapsed / length; await Task.Delay(33); }
        RecordBar.Value = 1;
    }

    private void OnBack(object sender, RoutedEventArgs e) => Go(_step - 1);
    private void OnNext(object sender, RoutedEventArgs e) { if (_step < Names.Length - 1) Go(_step + 1); else Finish(); }
    private void OnSkip(object sender, RoutedEventArgs e) => Finish();

    private void Finish()
    {
        _host.Settings.SetupDone = true;
        _host.ApplyDevices();
        Finished?.Invoke();
    }
}
