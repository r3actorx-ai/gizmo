using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Gizmo.Core;
using Gizmo.Core.Audio;
using Gizmo.Core.Downloads;
using Gizmo.Core.Library;
using Gizmo.Core.Playback;
using Gizmo.Core.Spotify;
using Gizmo.Themes;

namespace Gizmo.Services;

/// <summary>Everything behind the window: one place that owns the library, the sound and the connections.</summary>
public sealed class AppHost : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly JsonStore<AppSettings> _settingsStore = new(Path.Combine(AppPaths.Data, "settings.json"));
    private readonly DispatcherTimer _save, _tick;
    private readonly HttpClient _http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(30) };
    private long _spotifyQuietSince;
    private bool _ticking, _disposed;

    public AppHost(Dispatcher ui)
    {
        _ui = ui;
        (Settings, var settingsResult) = _settingsStore.Load();
        Library = new SoundLibrary(Path.Combine(AppPaths.Data, "library.json"));
        Startup = settingsResult == LoadResult.Unreadable || Library.LoadResult == LoadResult.Unreadable
            ? "Your saved Gizmo data was damaged, so Gizmo started fresh. The damaged file was kept in its data folder."
            : Library.LoadResult == LoadResult.RestoredFromBackup ? "Your library was damaged and has been restored from its last backup." : null;

        Engine = new AudioEngine();
        Tools = new ToolManager();
        Downloads = new DownloadManager(new Downloader(Tools), Library, () => Settings.MusicFolder);
        SpotifyAuth = new SpotifyAuth(_http, Path.Combine(AppPaths.Data, "spotify.bin"));
        Spotify = new SpotifyClient(_http, SpotifyAuth);
        Playback = new PlaybackController(Begin, Spotify, null, YouTube);
        YouTube.Changed += () => { RouteLive(); Playback.PollSoon(); };
        Playback.Queue.SetShuffle(Settings.Shuffle);
        Playback.Queue.Repeat = Enum.TryParse<RepeatMode>(Settings.Repeat, out var r) ? r : RepeatMode.Off;
        Hotkeys = new HotkeyService();

        _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _save.Tick += (_, _) => { _save.Stop(); SaveNow(); };
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += OnTick;

        Library.Changed += () => OnUi(() => { RefreshHotkeys(false); LibraryChanged?.Invoke(); });
        Playback.Changed += () => OnUi(() => { RouteLive(); PlaybackChanged?.Invoke(); });
        Playback.Problem += m => Say(m, true);
        Engine.StatusChanged += _ => OnUi(() => AudioStatusChanged?.Invoke());
        Downloads.JobAdded += j => OnUi(() => Jobs.Add(j));
    }

    public AppSettings Settings { get; }
    public SoundLibrary Library { get; }
    public AudioEngine Engine { get; }
    public PlaybackController Playback { get; }
    public ToolManager Tools { get; }
    public DownloadManager Downloads { get; }
    public SpotifyAuth SpotifyAuth { get; }
    public SpotifyClient Spotify { get; }
    public Views.YouTubePlayer YouTube { get; } = new();
    public HotkeyService Hotkeys { get; }
    public UpdateService Updates { get; } = new();
    public ObservableCollection<DownloadJob> Jobs { get; } = new();
    public string? Startup { get; }

    // All raised on the window's thread.
    public event Action? LibraryChanged, PlaybackChanged, AudioStatusChanged, MixChanged, ThemeChanged, SpotifyLinkChanged;
    public event Action<string, bool>? Toast;

    public void Start(Window window)
    {
        ApplyMix();
        ApplyDevices();
        if (Settings.MicDevice != null) _ = ChooseMicAsync(Settings.MicDevice);
        RefreshHotkeys(true);
        _tick.Start();
        Updates.Start();
        if (Startup != null) window.Loaded += (_, _) => Say(Startup, true);
        _ = Task.Run(async () =>
        {
            try { foreach (var d in Directory.GetDirectories(AppPaths.Temp)) Directory.Delete(d, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            await Task.Delay(8000);
            if (Tools.Ready && Tools.UpdateDue) try { await Tools.EnsureAsync(true); } catch (ToolException) { /* next time */ }
        });
    }

    private void OnUi(Action a) { if (_ui.CheckAccess()) a(); else _ui.BeginInvoke(a); }
    public void Say(string message, bool problem = false) => OnUi(() => Toast?.Invoke(message, problem));

    private ITrack Begin(string file, float volume)
    {
        var track = new TrackSource(file, volume);
        Engine.Mix.Add(track);
        return track;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            await Playback.TickAsync();
            // Spotify's sound is only taken while Gizmo plays it, never while someone listens privately in Spotify.
            if (_spotifyQuietSince != 0 && Environment.TickCount64 - _spotifyQuietSince > 1500) { _spotifyQuietSince = 0; Engine.CaptureApp(null); }
        }
        finally { _ticking = false; }
    }

    private void RouteLive()
    {
        var now = Playback.Now;
        if (now is { FromSpotify: true }) { _spotifyQuietSince = 0; Engine.CaptureApp(Settings.SpotifyToMic ? "Spotify" : null); }
        else if (now is { FromYouTube: true } && YouTube.ProcessId != 0) { _spotifyQuietSince = 0; Engine.CaptureProcess(YouTube.ProcessId); HearYouTube(); }
        else if (_spotifyQuietSince == 0) _spotifyQuietSince = Environment.TickCount64;
    }

    private float _tubeHeard = -1;

    private async void HearYouTube(bool force = false)
    {
        float level = Settings.MonitorMuted ? 0 : Curve(Settings.MonitorVolume);
        if (level == _tubeHeard && !force) return;
        bool quieter = level < _tubeHeard;
        _tubeHeard = level;
        // Whichever order it takes, the mic may dip for a moment but never gets louder.
        if (quieter) { float gain = YouTube.SetHeard(level); await Task.Delay(120); if (_tubeHeard == level) Engine.LiveGain = gain; }
        else { Engine.LiveGain = 100f / Math.Clamp((float)Math.Round(level * 100), 1, 100); await Task.Delay(60); if (_tubeHeard == level) YouTube.SetHeard(level); }
    }

    // ---- Settings -----------------------------------------------------------------------------

    public void SaveSoon() { _save.Stop(); _save.Start(); }

    private void SaveNow()
    {
        try { _settingsStore.Save(Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); Say("Your settings could not be saved. Check that the disk is not full.", true); }
    }

    /// <summary>Sliders move evenly to the ear when the real volume is the square of their position.</summary>
    private static float Curve(float position) => position * position;

    public void ApplyMix()
    {
        var m = Engine.Mix;
        var s = Settings;
        m.VoiceVolume = Curve(s.VoiceVolume);
        m.VoiceMuted = s.VoiceMuted;
        m.MusicMicVolume = Curve(s.MusicVolume);
        m.MusicMicMuted = s.MusicMuted;
        m.MonitorVolume = Curve(s.MonitorVolume);
        m.MonitorMuted = s.MonitorMuted;
        m.HearMyself = s.HearMyself;
        m.Ducker.Enabled = s.AutoLower;
        m.Ducker.Amount = s.AutoLowerAmount;
        Engine.NoiseCancellation = s.NoiseCancellation;
        Engine.CapturedAppVolume = s.MonitorMuted ? 0 : Curve(s.MonitorVolume);
        if (Playback.Now is { FromYouTube: true }) HearYouTube();
        SaveSoon();
        MixChanged?.Invoke();
    }

    public void ApplyDevices()
    {
        var s = Settings;
        // Nothing reaches the mic before the guide is finished, except during its own test.
        bool live = s.SetupDone || TryingMic;
        bool loops = DeviceCatalog.Loops(s.VoiceDevice, s.VirtualMicDevice);
        Engine.SetDevices(s.VoiceEnabled && s.VoiceDevice != "" && !Route.CarriesVoice && !loops ? s.VoiceDevice : null, live ? s.VirtualMicDevice : null, s.MonitorDevice);
        SaveSoon();
        AudioStatusChanged?.Invoke();
    }

    /// <summary>Walks through adding "Gizmo Mic" and starts using it. Returns true once it is ready.</summary>
    public async Task<bool> CreateMicAsync(Views.IShell shell)
    {
        if (await Task.Run(GizmoMic.State) == GizmoMicState.Missing)
        {
            var d = new Controls.Dialog("Add Gizmo Mic", "Gizmo Mic runs on VB-CABLE, a free driver by VB-Audio. Its makers want you to install it from their page.", 500);
            foreach (var step in new[] { "1.  Open the page and download VB-CABLE for Windows.", "2.  Unzip it, right-click VBCABLE_Setup_x64 and choose Run as administrator.", "3.  Click Install Driver. Leave this open: Gizmo notices when it is there." })
            {
                var t = Controls.Ui.Text(step, "P");
                t.Margin = new Thickness(0, 4, 0, 4);
                d.Body.Children.Add(t);
            }
            var note = Controls.Ui.Text("Still not found after installing? Restart your PC, then press the button in Gizmo again. If you like VB-CABLE, its makers accept donations.", "Small");
            note.Margin = new Thickness(0, 10, 0, 0);
            d.Body.Children.Add(note);
            d.Button("Close", null).Button("Open the VB-CABLE page", null, true, () => { Open(GizmoMic.Page); return false; });
            var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            watch.Tick += async (_, _) => { if (await Task.Run(GizmoMic.State) != GizmoMicState.Missing) d.Close("found"); };
            watch.Start();
            var answer = await shell.ShowAsync(d);
            watch.Stop();
            if (answer != "found") return false;
        }

        bool named = await Task.Run(GizmoMic.State) == GizmoMicState.Ready;
        if (!named)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--name-mic") { UseShellExecute = true, Verb = "runas" })!;
                await p.WaitForExitAsync();
                named = p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception) { /* permission refused: it still works under its original name */ }
        }
        if (await Task.Run(GizmoMic.InputId) is not { } id) return false;
        var mic = DeviceCatalog.Microphones().FirstOrDefault(m => DeviceCatalog.Loops(m, DeviceCatalog.Outputs().FirstOrDefault(o => o.Id == id)));
        if (mic == null) return false;
        await ChooseMicAsync(mic.Id);
        Say(named ? "Gizmo Mic is ready. Choose it as your microphone in Discord or your game."
            : "Your virtual mic works, but kept the name CABLE Output. Choose that in Discord, or press the button again to rename it.", !named);
        return true;
    }

    /// <summary>How sounds get into the chosen mic.</summary>
    public MicRoute Route { get; private set; } = new(MicRouteKind.None);
    /// <summary>Lets the guide's test use the mic before the guide is finished.</summary>
    public bool TryingMic { get; set; }
    public bool HasVoicemeeter { get; private set; }

    public bool FindingMic { get; private set; }

    public async Task ChooseMicAsync(string micId)
    {
        var s = Settings;
        FindingMic = true; // asking Voicemeeter takes a few seconds
        AudioStatusChanged?.Invoke();
        (Route, HasVoicemeeter) = await Task.Run(() => (MicRoute.Find(micId), DeviceCatalog.Microphones().Any(m => Voicemeeter.BusOf(m.Name) > 0)));
        FindingMic = false;
        bool changed = s.MicDevice != micId;
        s.MicDevice = micId;
        // While Voicemeeter is closed or the mic is unplugged, keep the last known way in.
        if (changed || Route.OutputId != null) s.VirtualMicDevice = Route.OutputId;
        if (Route.Kind == MicRouteKind.RealMicrophone) { s.VoiceDevice = micId; s.VoiceEnabled = true; }
        else if (Route.Kind == MicRouteKind.Cable && (s.VoiceDevice == "" || s.VoiceDevice == micId)) { s.VoiceDevice = Views.DevicePickers.BestVoice(); s.VoiceEnabled = s.VoiceDevice != ""; }
        ApplyDevices();
    }

    public void ToggleVoiceMute()
    {
        if (Route.CarriesVoice) { Say("Your voice runs through Voicemeeter. Mute it there.", true); return; }
        Settings.VoiceMuted = !Settings.VoiceMuted;
        ApplyMix();
        Say(Settings.VoiceMuted ? "Your mic is muted" : "Your mic is on");
    }

    private void NudgeMusic(float by)
    {
        Settings.MusicVolume = Math.Clamp(Settings.MusicVolume + by, 0, 1);
        ApplyMix();
    }

    public void ApplyTheme()
    {
        Theme.Pick(Settings.Theme, Settings.CustomBackground, Settings.CustomAccent).Apply(Application.Current.Resources);
        SaveSoon();
        ThemeChanged?.Invoke();
    }

    public void SpotifyChanged() => SpotifyLinkChanged?.Invoke();

    // ---- Shortcuts ----------------------------------------------------------------------------

    public IEnumerable<(string Name, Func<string?> Get, Action<string?> Set, Action Run)> GeneralShortcuts()
    {
        var s = Settings;
        yield return ("Stop all sounds", () => s.StopAllHotkey, v => s.StopAllHotkey = v, () => _ = Playback.StopEverythingAsync());
        yield return ("Play or pause music", () => s.PlayPauseHotkey, v => s.PlayPauseHotkey = v, () => _ = Playback.PlayPauseAsync());
        yield return ("Next song", () => s.NextHotkey, v => s.NextHotkey = v, () => _ = Playback.NextAsync());
        yield return ("Mute my mic", () => s.MuteMicHotkey, v => s.MuteMicHotkey = v, ToggleVoiceMute);
        yield return ("Music in mic louder", () => s.VolumeUpHotkey, v => s.VolumeUpHotkey = v, () => NudgeMusic(0.05f));
        yield return ("Music in mic quieter", () => s.VolumeDownHotkey, v => s.VolumeDownHotkey = v, () => NudgeMusic(-0.05f));
    }

    private string _hotkeyState = "";

    public void RefreshHotkeys(bool force)
    {
        var wanted = GeneralShortcuts().Select(g => (g.Get(), g.Name, g.Run))
            .Concat(Library.Items.Where(i => i.Hotkey != null).Select(i => (i.Hotkey, i.Title, (Action)(() => _ = Playback.PressAsync(i)))))
            .Concat(Library.Playlists.Where(p => p.Hotkey != null).Select(p => (p.Hotkey, p.Name, (Action)(() => _ = Playback.PlayPlaylistAsync(p, Library.ItemsOf(p))))))
            .ToList();
        var state = string.Join('|', wanted.Select(w => w.Item1 + ">" + w.Item2));
        if (!force && state == _hotkeyState) return;
        _hotkeyState = state;
        var refused = Hotkeys.Set(wanted);
        if (refused.Count > 0) Say($"Another app already uses {string.Join(", ", refused.Take(3))}. Choose a different shortcut.", true);
    }

    /// <summary>Why a shortcut cannot be used, or null if it is free.</summary>
    public string? ShortcutProblem(string keys, object? owner, string? generalName = null)
    {
        if (Core.Input.HotkeyGesture.Parse(keys) is not { } g) return "That key cannot be used as a shortcut.";
        if (g.Problem != null) return g.Problem;
        if (Library.HotkeyOwner(keys, owner) is { } other) return $"\"{other}\" already uses {keys}.";
        if (GeneralShortcuts().FirstOrDefault(x => x.Get() == keys && x.Name != generalName).Name is { } general) return $"\"{general}\" already uses {keys}.";
        return Hotkeys.IsFree(keys) ? null : $"Another app already uses {keys}.";
    }

    // ---- Links --------------------------------------------------------------------------------

    /// <summary>Asks YouTube for a video's name and channel. Works without one too.</summary>
    public async Task<(string Title, string? Channel)> YouTubeNameAsync(string id)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await _http.GetStringAsync("https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString("https://www.youtube.com/watch?v=" + id)));
            return (doc.RootElement.GetProperty("title").GetString() ?? "YouTube video", doc.RootElement.GetProperty("author_name").GetString());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException) { return ("YouTube video", null); }
    }

    public LibraryItem YouTubeItem(string id, string title, string? channel, double seconds = 0) => new()
    {
        Kind = ItemKind.YouTube, YouTubeId = id, Title = title, Artist = channel, DurationSeconds = seconds,
        SourceUrl = "https://www.youtube.com/watch?v=" + id, ImageUrl = $"https://i.ytimg.com/vi/{id}/mqdefault.jpg",
    };

    /// <summary>Turns a live video into a saved song, keeping its shortcut and its place in every list.</summary>
    public async Task SaveVideoAsync(LibraryItem item)
    {
        if (!Tools.Ready) Say("Getting the link downloader first. This happens once.");
        var job = await Downloads.DownloadAsync(item.SourceUrl!, item.Title);
        if (job.State == JobState.Failed) { Say(job.Status, true); return; }
        if (job.Item is not { } saved || saved == item) return;
        Library.Edit(() => { item.Kind = ItemKind.Music; item.File = saved.File; item.DurationSeconds = saved.DurationSeconds; });
        Library.Remove(saved);
        Say($"Saved {item.Title}");
    }

    /// <summary>Short links hide what they point at; follow them to the real address.</summary>
    public async Task<string?> ResolveAsync(string url)
    {
        try
        {
            using var r = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            return r.RequestMessage?.RequestUri?.ToString();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public static void ShowInFolder(string file) => Process.Start("explorer.exe", $"/select,\"{file}\"");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tick.Stop();
        _save.Stop();
        foreach (var j in Jobs.Where(j => j.Active)) DownloadManager.Cancel(j);
        if (Playback.Now is { FromSpotify: true, Playing: true }) Task.Run(() => Playback.StopMusicAsync()).Wait(1500);
        SaveNow();
        Hotkeys.Dispose();
        Engine.Dispose();
    }
}
