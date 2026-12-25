using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Gizmo.Controls;
using Gizmo.Core.Downloads;
using Gizmo.Services;
using Gizmo.Themes;
using Microsoft.Win32;

namespace Gizmo.Views;

public partial class SettingsView : UserControl
{
    private AppHost _host = null!;
    private IShell _shell = null!;
    private bool _loading;

    public SettingsView() => InitializeComponent();
    public event Action? GuideRequested;

    public void Connect(AppHost host, IShell shell)
    {
        _host = host;
        _shell = shell;
        Mic.Connect(host, shell);
        IsVisibleChanged += (_, _) => { if (IsVisible) Load(); };
        Version.Text = "Gizmo " + UpdateService.Current;
        CheckUpdate.Visibility = host.Updates.Enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Load()
    {
        var s = _host.Settings;
        _loading = true;
        LoadDevices();
        LowerAmount.Value = s.AutoLowerAmount;
        LowerValue.Text = $"{s.AutoLowerAmount * 100:0}%";
        CustomBase.Text = s.CustomBackground;
        CustomAccent.Text = s.CustomAccent;
        AutoStart.IsChecked = StartupService.Enabled;
        Minimized.IsChecked = s.StartMinimized;
        Minimized.IsEnabled = AutoStart.IsChecked == true;
        Tray.IsChecked = s.CloseToTray;
        Folder.Text = s.MusicFolder;
        Unlink.Visibility = _host.SpotifyAuth.Linked ? Visibility.Visible : Visibility.Collapsed;
        LoadThemes();
        Shortcuts.Children.Clear();
        foreach (var g in _host.GeneralShortcuts())
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var box = new ShortcutBox(_host, g.Get(), k => _host.ShortcutProblem(k, null, g.Name), k => { g.Set(k); _host.SaveSoon(); _host.RefreshHotkeys(true); }, g.Name + " shortcut");
            DockPanel.SetDock(box, Dock.Right);
            var name = Ui.Text(g.Name, "P");
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(box);
            row.Children.Add(name);
            Shortcuts.Children.Add(row);
        }
        _loading = false;
    }

    private void LoadDevices()
    {
        Mic.Load();
        DevicePickers.Fill(Monitor, DevicePickers.Monitors(), _host.Settings.MonitorDevice);
    }

    private void OnDevices(object sender, RoutedEventArgs e) { _loading = true; LoadDevices(); _loading = false; }

    private void OnDevice(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _host.Settings.MonitorDevice = (Monitor.SelectedItem as DevicePickers.Choice)?.Id ?? "";
        _host.ApplyDevices();
    }

    private void OnGuide(object sender, RoutedEventArgs e) => GuideRequested?.Invoke();

    private void OnLower(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _host == null) return;
        _host.Settings.AutoLowerAmount = (float)LowerAmount.Value;
        LowerValue.Text = $"{LowerAmount.Value * 100:0}%";
        _host.ApplyMix();
    }

    // ---- Theme --------------------------------------------------------------------------------

    private void LoadThemes()
    {
        Themes.Children.Clear();
        var s = _host.Settings;
        foreach (var t in Theme.All.Append(Theme.Pick(Theme.CustomName, s.CustomBackground, s.CustomAccent)))
        {
            var ground = Theme.Parse(t.Base, "#000000");
            var ink = Theme.InkOn(ground);
            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            foreach (var c in new[] { t.Voice, t.Accent, t.Monitor })
                dots.Children.Add(new Border { Width = 18, Height = 10, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 4, 0), Background = new SolidColorBrush(Theme.Parse(c, "#FFFFFF")) });
            var grid = new Grid { Width = 128, Height = 66 };
            grid.Children.Add(new TextBlock { Text = t.Name, FontFamily = (FontFamily)FindResource("Label"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ink) });
            grid.Children.Add(dots);
            var b = new RadioButton
            {
                GroupName = "theme", IsChecked = s.Theme == t.Name, Margin = new Thickness(0, 0, 10, 10), Style = (Style)FindResource("ThemeChoice"),
                Content = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Background = new SolidColorBrush(ground), Child = grid },
            };
            System.Windows.Automation.AutomationProperties.SetName(b, t.Name + " theme");
            b.Checked += (_, _) => { s.Theme = t.Name; Custom.Visibility = t.Name == Theme.CustomName ? Visibility.Visible : Visibility.Collapsed; _host.ApplyTheme(); };
            Themes.Children.Add(b);
        }
        Custom.Visibility = s.Theme == Theme.CustomName ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnColour(object sender, TextChangedEventArgs e)
    {
        if (_loading || _host == null) return;
        static bool Good(string t) => t.Length == 7 && t[0] == '#' && t.Skip(1).All(Uri.IsHexDigit);
        if (!Good(CustomBase.Text) || !Good(CustomAccent.Text)) return;
        _host.Settings.CustomBackground = CustomBase.Text;
        _host.Settings.CustomAccent = CustomAccent.Text;
        _host.ApplyTheme();
    }

    private void OnPickBase(object sender, RoutedEventArgs e) => PickColour(CustomBase);
    private void OnPickAccent(object sender, RoutedEventArgs e) => PickColour(CustomAccent);

    private static void PickColour(TextBox box)
    {
        var c = Theme.Parse(box.Text, "#808080");
        using var d = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B) };
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = $"#{d.Color.R:X2}{d.Color.G:X2}{d.Color.B:X2}";
    }

    // ---- App ----------------------------------------------------------------------------------

    private void OnApp(object sender, RoutedEventArgs e)
    {
        try { StartupService.Enabled = AutoStart.IsChecked == true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { AutoStart.IsChecked = false; _host.Say("Windows did not allow that change.", true); }
        _host.Settings.StartWithWindows = AutoStart.IsChecked == true;
        _host.Settings.StartMinimized = Minimized.IsChecked == true;
        _host.Settings.CloseToTray = Tray.IsChecked == true;
        Minimized.IsEnabled = AutoStart.IsChecked == true;
        _host.SaveSoon();
    }

    private void OnFolder(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Choose where downloads go", InitialDirectory = Directory.Exists(Folder.Text) ? Folder.Text : null };
        if (d.ShowDialog() != true) return;
        try
        {
            var probe = Path.Combine(d.FolderName, ".gizmo-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _host.Say("Gizmo is not allowed to save in that folder. Choose another one.", true); return; }
        _host.Settings.DownloadFolder = Folder.Text = d.FolderName;
        _host.SaveSoon();
        _host.Say("New downloads go there. Songs you already have stay where they are.");
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) { Directory.CreateDirectory(Folder.Text); AppHost.Open(Folder.Text); }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        Update.IsEnabled = false;
        Update.Content = "Checking…";
        try
        {
            var p = new Progress<ToolProgress>(x => Update.Content = $"Updating {x.Fraction * 100:0}%");
            _host.Say(await _host.Tools.EnsureAsync(true, p) ? "The link downloader is updated" : "The link downloader is already the newest");
        }
        catch (ToolException ex) { _host.Say(ex.Message, true); }
        Update.IsEnabled = true;
        Update.Content = "Update link downloader";
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        CheckUpdate.IsEnabled = false;
        try { _host.Say(await _host.Updates.CheckAsync() ? $"Gizmo {_host.Updates.Available!.Version} is available. Use the button at the top right." : "You have the newest Gizmo"); }
        catch (Core.Updates.UpdateException ex) { _host.Say(ex.Message, true); }
        CheckUpdate.IsEnabled = true;
    }

    private async void OnUnlink(object sender, RoutedEventArgs e)
    {
        var d = new Dialog("Unlink Spotify?", "Gizmo forgets your sign-in on this PC. Your Spotify account is not changed.").Button("Stay linked", null).Button("Unlink Spotify", "ok", true);
        if (await _shell.ShowAsync(d) != "ok") return;
        await _host.Playback.StopMusicAsync();
        _host.SpotifyAuth.Unlink();
        _host.SpotifyChanged();
        Unlink.Visibility = Visibility.Collapsed;
        _host.Say("Spotify is unlinked");
    }
}
