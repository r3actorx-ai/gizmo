using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Gizmo.Controls;
using Gizmo.Core.Downloads;
using Gizmo.Core.Library;
using Gizmo.Core.Playback;
using Gizmo.Core.Spotify;
using Gizmo.Services;
using Gizmo.Themes;

namespace Gizmo.Views;

public partial class MainWindow : Window, IShell
{
    private readonly AppHost _host;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _toast = new();
    private readonly DispatcherTimer _hint = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _seeking, _showingProgress, _quitting;
    private string _tabState = "";
    private object _page = PageKind.Sounds;

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        var s = host.Settings;
        if (s.WindowWidth >= MinWidth && s.WindowHeight >= MinHeight && s.WindowWidth <= SystemParameters.VirtualScreenWidth && s.WindowHeight <= SystemParameters.VirtualScreenHeight) { Width = s.WindowWidth; Height = s.WindowHeight; }
        Entries.Connect(host, this);
        Spotify.Connect(host, this);
        Settings.Connect(host, this);
        Mixer.Connect(host);
        Guide.Connect(host, this);
        Mixer.FixRequested += () => { if (s.SetupDone) OpenPage("settings"); else ShowGuide(); };
        Settings.GuideRequested += ShowGuide;
        Guide.Finished += () => { Guide.Visibility = Visibility.Collapsed; Main.Visibility = LinkBar.Visibility = SettingsButton.Visibility = Visibility.Visible; Mixer.ShowStatus(); };

        host.Toast += ShowToast;
        host.LibraryChanged += OnLibrary;
        host.PlaybackChanged += ShowNow;
        VideoPlace.Child = host.YouTube;
        host.YouTube.NeedsWindow = () =>
        {
            VideoPanel.Visibility = Visibility.Visible;
            if (IsVisible) return;
            ShowActivated = false; // started from a shortcut while Gizmo hides next to the clock: do not jump in front of a game
            WindowState = WindowState.Minimized;
            Show();
            ShowActivated = true;
        };
        host.ThemeChanged += () => { _tabState = ""; BuildTabs(); };
        host.Jobs.CollectionChanged += (_, e) => { foreach (DownloadJob j in e.NewItems ?? Array.Empty<object>()) j.PropertyChanged += OnJob; ShowJobs(); };
        JobList.ItemsSource = host.Jobs;
        _clock.Tick += (_, _) => ShowProgress();
        _clock.Start();
        _toast.Tick += (_, _) => { if (!ToastBox.IsMouseOver) { _toast.Stop(); ToastBox.Visibility = Visibility.Collapsed; } };
        _hint.Tick += (_, _) => { _hint.Stop(); DropHint.Visibility = Visibility.Collapsed; };
        StateChanged += (_, _) => { Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : default; MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922"; };
        SizeChanged += (_, _) => { if (WindowState == WindowState.Normal && IsLoaded) { s.WindowWidth = Width; s.WindowHeight = Height; host.SaveSoon(); } };
        SourceInitialized += (_, _) => RoundCorners();
        PreviewKeyDown += OnShortcutKeys;
        host.Updates.Found += OfferUpdate;
        IsVisibleChanged += (_, _) => { if (IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Background, OfferUpdate); };
        Guide.Finished += OfferUpdate;
        BuildTabs();
        OpenPage(PageKind.Sounds);
        ShowNow();
        ShowProgress();
        if (!s.SetupDone) ShowGuide();
    }

    public event Action? QuitRequested;
    public event Action? RestartRequested;

    /// <summary>Lets the window really close, instead of hiding next to the clock.</summary>
    public void PrepareToQuit() => _quitting = true;

    private void ShowGuide() { Main.Visibility = LinkBar.Visibility = SettingsButton.Visibility = UpdateButton.Visibility = Visibility.Collapsed; Guide.Visibility = Visibility.Visible; }

    // ---- Updates ------------------------------------------------------------------------------

    private bool _offered;

    /// <summary>Shows the button, and once per start the message, unless this version was skipped.</summary>
    private async void OfferUpdate()
    {
        if (_host.Updates.Available is not { } u) return;
        UpdateButton.Visibility = Visibility.Visible;
        UpdateButton.ToolTip = $"Update to Gizmo {u.Version}";
        AutomationProperties.SetName(UpdateButton, (string)UpdateButton.ToolTip);
        if (_offered || !IsVisible || !Main.IsVisible || Layer.IsVisible || _host.Settings.SkippedUpdate == u.Version.ToString()) return;
        _offered = true;
        await AskUpdateAsync(u);
    }

    private void OnUpdate(object sender, RoutedEventArgs e) { if (_host.Updates.Available is { } u) _ = AskUpdateAsync(u); }

    private async Task AskUpdateAsync(Core.Updates.AvailableUpdate u)
    {
        double mb = u.DownloadSize / 1048576.0;
        var d = new Dialog($"Gizmo {u.Version} is here", u.Manifest.Notes.Trim() is { Length: > 0 } notes ? notes : null);
        d.Body.Children.Add(Ui.Text($"Downloads {(mb < 0.1 ? "less than 0.1" : mb.ToString("0.#"))} MB. Your sounds, playlists and settings stay as they are. Gizmo restarts when it is done.", "Small"));
        d.Button("Skip", "skip").Button("Update", "update", true);
        var answer = await ShowAsync(d);
        if (answer != "update")
        {
            if (answer == "skip") { _host.Settings.SkippedUpdate = u.Version.ToString(); _host.SaveSoon(); }
            return;
        }
        if (_host.Jobs.Any(j => j.Active)) { _host.Say("Songs are still downloading. Update when they are done, with the button at the top right.", true); return; }

        var cancel = new CancellationTokenSource();
        var bar = new ProgressBar { Margin = new Thickness(0, 4, 0, 0) };
        var work = new Dialog($"Updating to Gizmo {u.Version}");
        work.Body.Children.Add(bar);
        work.Button("Cancel", "cancel");
        var shown = ShowAsync(work);
        _ = shown.ContinueWith(_ => cancel.Cancel(), TaskScheduler.Default);
        try
        {
            await _host.Updates.InstallAsync(u, p => Dispatcher.BeginInvoke(() => bar.Value = p), cancel.Token);
            RestartRequested?.Invoke();
        }
        catch (OperationCanceledException) { _host.Say("The update was cancelled. The button at the top right starts it again."); }
        catch (Core.Updates.UpdateException ex) { App.Log(ex); work.Close(null); _host.Say(ex.Message, true); }
    }

    // ---- Pages and tabs -----------------------------------------------------------------------

    private void OpenPage(object page)
    {
        _page = page;
        if (Link.Text != "" && LinkParser.Parse(Link.Text) == null) Link.Text = "";
        Spotify.Visibility = page is "spotify" ? Visibility.Visible : Visibility.Collapsed;
        Settings.Visibility = page is "settings" ? Visibility.Visible : Visibility.Collapsed;
        Entries.Visibility = page is string ? Visibility.Collapsed : Visibility.Visible;
        switch (page)
        {
            case PageKind k: Entries.Show(k); break;
            case CustomTab t: Entries.Show(PageKind.Custom, t); break;
            case Playlist p: Entries.Show(PageKind.Playlist, null, p); break;
        }
        BuildTabs();
    }

    public void OpenPlaylist(Playlist playlist) => OpenPage(playlist);
    public void OpenTab(CustomTab tab) => OpenPage(tab);
    public void OpenPlaylists() => OpenPage(PageKind.Playlists);

    private void OnLibrary()
    {
        if (_page is CustomTab t && !_host.Library.Tabs.Contains(t)) OpenPage(PageKind.Sounds);
        else if (_page is Playlist p && !_host.Library.Playlists.Contains(p)) OpenPage(PageKind.Playlists);
        BuildTabs();
    }

    private void BuildTabs()
    {
        var custom = _host.Library.Tabs;
        var state = "tabs" + string.Join("|", custom.Select(t => t.Id + t.Name + t.Icon + t.Color));
        if (state == _tabState) { MarkTab(); return; }
        _tabState = state;
        Tabs.Children.Clear();
        void Add(string name, object page, bool active, CustomTab? tab = null)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            if (tab != null)
            {
                var tint = Theme.Parse(tab.Color, "#8B7CFF");
                label.Children.Add(new Border
                {
                    Width = 20, Height = 20, CornerRadius = new CornerRadius(6), Margin = new Thickness(-3, 0, 8, 0), Background = new SolidColorBrush(tint),
                    Child = new TextBlock { Text = tab.Icon, FontSize = 11, FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI Symbol"), Foreground = new SolidColorBrush(Theme.InkOn(tint)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
            }
            label.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var b = new RadioButton { Content = label, IsChecked = active, Style = (Style)FindResource("Tab"), GroupName = "tabs" };
            AutomationProperties.SetName(b, name);
            b.Tag = page;
            b.Checked += (_, _) => { if (!Equals(_page, page)) OpenPage(page); }; // also when chosen with the arrow keys
            b.Click += (_, _) => { if (!Equals(_page, page)) OpenPage(page); };   // back from a playlist to all playlists
            if (tab != null)
            {
                var m = new ContextMenu();
                m.Items.Add(Ui.Item("Edit tab…", () => _ = EntriesView.EditTabAsync(_host, this, tab)));
                m.Items.Add(Ui.Item("Move left", () => _host.Library.MoveTab(tab, -1)));
                m.Items.Add(Ui.Item("Move right", () => _host.Library.MoveTab(tab, 1)));
                b.ContextMenu = m;
            }
            Tabs.Children.Add(b);
        }
        Add("Sounds", PageKind.Sounds, _page is PageKind.Sounds);
        Add("Music", PageKind.Music, _page is PageKind.Music);
        Add("Playlists", PageKind.Playlists, _page is PageKind.Playlists or Playlist);
        Add("Spotify", "spotify", _page is "spotify");
        foreach (var t in custom) Add(t.Name, t, ReferenceEquals(_page, t), t);
        var plus = new Button { Content = "\uE710", ToolTip = "New tab", FontSize = 13 };
        plus.SetResourceReference(StyleProperty, "Icon");
        AutomationProperties.SetName(plus, "New tab");
        plus.Click += (_, _) => _ = EntriesView.EditTabAsync(_host, this, null);
        Tabs.Children.Add(plus);
    }

    private void MarkTab()
    {
        foreach (var b in Tabs.Children.OfType<RadioButton>()) b.IsChecked = Equals(b.Tag, _page) || (_page is Playlist && b.Tag is PageKind.Playlists);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => OpenPage(_page is "settings" ? PageKind.Sounds : "settings");

    // ---- Links and search ---------------------------------------------------------------------

    private void OnLinkText(object sender, TextChangedEventArgs e)
    {
        bool link = LinkParser.Parse(Link.Text) != null;
        AddButton.Visibility = link ? Visibility.Visible : Visibility.Collapsed;
        Entries.Filter(link ? "" : Link.Text.Trim());
    }

    private void OnLinkKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && AddButton.IsVisible) { e.Handled = true; _ = AddLinkAsync(Link.Text); }
        else if (e.Key == Key.Escape) { Link.Text = ""; e.Handled = true; }
    }

    private void OnAdd(object sender, RoutedEventArgs e) => _ = AddLinkAsync(Link.Text);

    private async Task AddLinkAsync(string text)
    {
        var link = LinkParser.Parse(text);
        Link.Text = "";
        var tab = _page as CustomTab;
        if (link is { Kind: LinkKind.ShortLink })
        {
            var real = await _host.ResolveAsync(link.Url);
            link = LinkParser.Parse(real);
            if (link is null or { Kind: LinkKind.ShortLink }) { _host.Say("That short link could not be opened. Copy the full link instead.", true); return; }
        }
        if (link == null) return;
        if (link.Kind == LinkKind.Unsupported) { _host.Say(link.Problem!, true); return; }
        try
        {
            if (link.Service == LinkService.Spotify) { await AddSpotifyAsync(link, tab); return; }
            if (link.Kind == LinkKind.SingleInPlaylist)
            {
                var d = new Dialog("This song is part of a playlist", "What should Gizmo add?").Button("Cancel", null).Button("Whole playlist", "all").Button("Just this song", "one", true);
                var answer = await ShowAsync(d);
                if (answer == null) return;
                link = answer == "all" ? link with { Kind = LinkKind.Playlist, Url = link.PlaylistUrl! } : link with { Kind = LinkKind.Single };
            }
            if (link.YouTubeId is { } video) await AddVideoAsync(video, tab);
            else if (link.Kind == LinkKind.Playlist) await AddPlaylistAsync(link, tab);
            else await AddSongAsync(link, tab);
        }
        catch (Exception ex) when (ex is DownloadException or ToolException or SpotifyException) { _host.Say(ex.Message, true); }
        catch (HttpRequestException) { _host.Say("The site could not be reached. Check your internet connection.", true); }
        catch (OperationCanceledException) { }
    }

    private async Task AddSongAsync(ParsedLink link, CustomTab? tab)
    {
        if (!_host.Tools.Ready) _host.Say("Getting the link downloader first. This happens once.");
        var job = await _host.Downloads.DownloadAsync(link.Url, link.Service == LinkService.Other ? new Uri(link.Url).Host : $"{link.Service} song");
        if (job.State == JobState.Failed) { _host.Say(job.Status, true); return; }
        if (job.Item == null) return;
        if (tab != null) PutOnTab(tab, job.Item.Id, false);
        _host.Say($"Added {job.Item.Title} to Music{(tab == null ? "" : " and " + tab.Name)}");
    }

    private async Task AddVideoAsync(string id, CustomTab? tab)
    {
        var item = _host.Library.FindYouTube(id);
        if (item == null)
        {
            var (title, channel) = await _host.YouTubeNameAsync(id);
            _host.Library.Add(item = _host.YouTubeItem(id, title, channel));
        }
        if (tab != null) PutOnTab(tab, item.Id, false);
        _host.Say($"Playing {item.Title}. It is in your Music{(tab == null ? "" : " and " + tab.Name)}.");
        if (_host.Playback.Now is { } now && now.ItemId == item.Id && now.Playing) return;
        await _host.Playback.PressAsync(item);
    }

    private async Task AddPlaylistAsync(ParsedLink link, CustomTab? tab)
    {
        var url = link.Url;
        _host.Say("Reading the playlist…");
        var remote = await _host.Downloads.ListAsync(url);
        if (remote == null || remote.Entries.Count == 0) { _host.Say("There are no songs in that playlist, or it is private.", true); return; }
        int n = remote.Entries.Count;
        if (link.Service == LinkService.YouTube)
        {
            var ask = new Dialog($"Add {n} video{(n == 1 ? "" : "s")}?", $"\"{remote.Title}\" becomes a playlist in Gizmo. Play it straight from YouTube, or save the songs as files.")
                .Button("Cancel", null).Button("Save as files", "save").Button("Play from YouTube", "live", true);
            var answer = await ShowAsync(ask);
            if (answer == null) return;
            if (answer == "live") { AddVideos(remote, url, tab); return; }
        }
        else if (await ShowAsync(new Dialog($"Download {n} song{(n == 1 ? "" : "s")}?", $"\"{remote.Title}\" becomes a playlist in Gizmo. The songs are saved in {_host.Settings.MusicFolder}.").Button("Cancel", null).Button("Download playlist", "ok", true)) != "ok") return;
        var playlist = new Playlist { Name = remote.Title, ImageUrl = remote.ImageUrl };
        var work = _host.Downloads.DownloadPlaylistAsync(remote, url, playlist);
        if (tab != null) PutOnTab(tab, playlist.Id, true);
        OpenPlaylist(playlist);
        var o = await work;
        if (o.Saved == 0) _host.Say(o.Reason ?? "None of the songs could be saved. The download list shows why.", true);
        else if (o.Skipped.Count > 0) _host.Say($"{o.Playlist.Name}: {o.Saved} saved, {o.Skipped.Count} skipped ({string.Join(", ", o.Skipped.Take(3))}{(o.Skipped.Count > 3 ? "…" : "")}). {o.Reason}".TrimEnd(), true);
        else _host.Say($"{o.Playlist.Name} is ready");
    }

    private void AddVideos(RemotePlaylist remote, string url, CustomTab? tab)
    {
        var fresh = new List<LibraryItem>();
        var ids = new List<string>();
        foreach (var e in remote.Entries)
        {
            if (LinkParser.Parse(e.Url)?.YouTubeId is not { } id || e.Title is "[Private video]" or "[Deleted video]") continue;
            var item = _host.Library.FindYouTube(id) ?? fresh.FirstOrDefault(f => f.YouTubeId == id);
            if (item == null) fresh.Add(item = _host.YouTubeItem(id, e.Title, null, e.DurationSeconds));
            ids.Add(item.Id);
        }
        var playlist = new Playlist { Name = remote.Title, ImageUrl = remote.ImageUrl, SourceUrl = url, ItemIds = ids, Color = "#FF8370" };
        _host.Library.AddRange(fresh);
        _host.Library.Add(playlist);
        if (tab != null) PutOnTab(tab, playlist.Id, true);
        OpenPlaylist(playlist);
        _host.Say($"{playlist.Name} is ready. Press Play.");
    }

    private async Task AddSpotifyAsync(ParsedLink link, CustomTab? tab)
    {
        if (!_host.SpotifyAuth.Linked) { OpenPage("spotify"); _host.Say("Link your Spotify first, then paste that link again."); return; }
        if (link.Kind == LinkKind.Single)
        {
            var item = _host.Library.FindSpotify(link.SpotifyUri!);
            if (item == null)
            {
                var t = await _host.Spotify.TrackAsync(link.SpotifyUri!);
                item = new LibraryItem { Kind = ItemKind.Spotify, Title = t.Title, Artist = t.Artist, SpotifyUri = t.Uri, ImageUrl = t.ImageUrl, DurationSeconds = t.DurationSeconds };
                _host.Library.Add(item);
            }
            if (tab != null) PutOnTab(tab, item.Id, false);
            _host.Say($"Added {item.Title} to Music. It plays live from Spotify.");
            return;
        }
        var list = _host.Library.Playlists.FirstOrDefault(p => p.SpotifyUri == link.SpotifyUri);
        if (list == null)
        {
            var info = await _host.Spotify.ListAsync(link.SpotifyUri!);
            list = new Playlist { Name = info.Name, SpotifyUri = link.SpotifyUri, ImageUrl = info.ImageUrl, Color = "#58C98B" };
            _host.Library.Add(list);
        }
        if (tab != null) PutOnTab(tab, list.Id, true);
        OpenPlaylist(list);
        _host.Say($"Added {list.Name} to Playlists. It plays live from Spotify.");
    }

    private void PutOnTab(CustomTab tab, string id, bool playlist) =>
        _host.Library.Edit(() => { if (tab.Entries.All(e => e.Id != id)) tab.Entries.Add(new TabEntry { Id = id, IsPlaylist = playlist }); });

    // ---- Downloads ----------------------------------------------------------------------------

    private void OnJob(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName is "State" or "Progress") Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowJobs); }

    private void ShowJobs()
    {
        var jobs = _host.Jobs;
        int active = jobs.Count(j => j.Active), failed = jobs.Count(j => j.State == JobState.Failed);
        if (active == 0 && jobs.Count > 0 && failed == 0) { jobs.Clear(); return; } // everything worked: tidy up
        Jobs.Visibility = jobs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (jobs.Count == 0) return;
        JobsTitle.Text = active == 0 ? $"{failed} could not be saved" : jobs.Count == 1 ? "Downloading" : $"Downloading {jobs.Count - active + 1} of {jobs.Count}";
        JobsAction.Content = active == 0 ? "Clear list" : jobs.Count == 1 ? "Cancel" : "Cancel all";
        JobsBar.Visibility = active > 0 && jobs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        JobsBar.Value = jobs.Average(j => j.Active ? j.Progress : 1);
    }

    private void OnJobsAction(object sender, RoutedEventArgs e)
    {
        if (_host.Jobs.Any(j => j.Active)) foreach (var j in _host.Jobs.Where(j => j.Active).ToList()) DownloadManager.Cancel(j);
        else _host.Jobs.Clear();
    }

    private void OnCancelJob(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { DataContext: DownloadJob j }) DownloadManager.Cancel(j); }

    // ---- Now playing --------------------------------------------------------------------------

    private void ShowNow()
    {
        var now = _host.Playback.Now;
        NowTitle.Text = now?.Title ?? "Nothing playing";
        NowArtist.Text = now == null ? "Pick a song, or press a pad" : now.Artist ?? "";
        NowArtist.Visibility = NowArtist.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        Cover.ImageSource = PictureConverter.Get(now?.ImageUrl);
        ShowVideo(now is { FromYouTube: true });
        VideoTitle.Text = now?.Title ?? "";
        bool playing = now is { Playing: true };
        PlayPause.Content = playing ? "\uE769" : "\uE768";
        PlayPause.ToolTip = playing ? "Pause" : "Play";
        AutomationProperties.SetName(PlayPause, playing ? "Pause" : "Play");
        PlayPause.IsEnabled = Seek.IsEnabled = now != null;
        var q = _host.Playback.Queue;
        Shuffle.IsChecked = q.Shuffle;
        Repeat.IsChecked = q.Repeat != RepeatMode.Off;
        Repeat.Content = q.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        Repeat.ToolTip = q.Repeat switch { RepeatMode.Off => "Repeat is off", RepeatMode.All => "Repeating the list", _ => "Repeating this song" };
        AutomationProperties.SetName(Repeat, (string)Repeat.ToolTip);
        ShowProgress();
    }

    // The video is a real window inside Gizmo and would cover dialogs, so it steps aside for them.
    private void ShowVideo(bool on) => VideoPanel.Visibility = on ? Layer.IsVisible ? Visibility.Hidden : Visibility.Visible : Visibility.Collapsed;
    private void OnVideoClose(object sender, RoutedEventArgs e) => _ = _host.Playback.StopMusicAsync();

    private void OnVideoSize(object sender, RoutedEventArgs e)
    {
        bool grow = double.IsNaN(VideoPanel.Height) == false;
        VideoSize.Content = grow ? "Smaller" : "Bigger";
        VideoPanel.Height = grow ? double.NaN : 224;
        VideoPlace.Width = grow ? Math.Max(356, Main.ColumnDefinitions[0].ActualWidth - 250) : 356;
        Pages.Visibility = grow ? Visibility.Collapsed : Visibility.Visible;
        DockPanel.SetDock(VideoPanel, grow ? Dock.Top : Dock.Bottom);
        ((DockPanel)VideoPanel.Parent).LastChildFill = true;
        if (grow) VideoPanel.MinHeight = ((DockPanel)VideoPanel.Parent).ActualHeight - 12; else VideoPanel.MinHeight = 0;
    }

    private void ShowProgress()
    {
        if (!IsVisible && IsLoaded) return;
        var (at, length) = _host.Playback.Progress;
        At.Text = length > TimeSpan.Zero ? at.TotalSeconds < 1 ? "0:00" : Ui.Time(at.TotalSeconds) : "";
        Length.Text = Ui.Time(length.TotalSeconds);
        if (_seeking) return;
        _showingProgress = true;
        Seek.Value = length > TimeSpan.Zero ? at / length : 0;
        _showingProgress = false;
    }

    private void OnSeekStart(object sender, MouseButtonEventArgs e) => _seeking = true;
    private void OnSeekEnd(object sender, MouseButtonEventArgs e) { _seeking = false; SeekNow(); }
    private void OnSeek(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_showingProgress && !_seeking) SeekNow(); }
    private void SeekNow() { var length = _host.Playback.Progress.Duration; if (length > TimeSpan.Zero) _ = _host.Playback.SeekAsync(length * Seek.Value); }
    private void OnPlayPause(object sender, RoutedEventArgs e) => _ = _host.Playback.PlayPauseAsync();
    private void OnNext(object sender, RoutedEventArgs e) => _ = _host.Playback.NextAsync();
    private void OnPrevious(object sender, RoutedEventArgs e) => _ = _host.Playback.PreviousAsync();
    private void OnStopAll(object sender, RoutedEventArgs e) => _ = _host.Playback.StopEverythingAsync();

    private void OnShuffle(object sender, RoutedEventArgs e)
    {
        _host.Settings.Shuffle = Shuffle.IsChecked == true;
        _host.Playback.Queue.SetShuffle(_host.Settings.Shuffle);
        _host.SaveSoon();
    }

    private void OnRepeat(object sender, RoutedEventArgs e)
    {
        var q = _host.Playback.Queue;
        q.Repeat = q.Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        _host.Settings.Repeat = q.Repeat.ToString();
        _host.SaveSoon();
        ShowNow();
    }

    // ---- Dialogs and messages -----------------------------------------------------------------

    public async Task<string?> ShowAsync(Dialog dialog)
    {
        var before = Keyboard.FocusedElement;
        foreach (UIElement x in LayerContent.Children) x.Visibility = Visibility.Collapsed;
        LayerContent.Children.Add(dialog);
        Layer.Visibility = Visibility.Visible;
        if (VideoPanel.IsVisible) VideoPanel.Visibility = Visibility.Hidden;
        Main.IsEnabled = LinkBar.IsEnabled = UpdateButton.IsEnabled = false;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (!dialog.IsKeyboardFocusWithin) dialog.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); });
        try { return await dialog.Answer; }
        finally
        {
            LayerContent.Children.Remove(dialog);
            if (LayerContent.Children.Count > 0) LayerContent.Children[^1].Visibility = Visibility.Visible;
            else
            {
                Layer.Visibility = Visibility.Collapsed;
                ShowVideo(_host.Playback.Now is { FromYouTube: true });
                Main.IsEnabled = LinkBar.IsEnabled = UpdateButton.IsEnabled = true;
                before?.Focus();
            }
        }
    }

    private void ShowToast(string text, bool problem)
    {
        ToastText.Text = text;
        ToastDot.Visibility = problem ? Visibility.Visible : Visibility.Collapsed;
        ToastBox.Visibility = Visibility.Visible;
        _toast.Stop();
        _toast.Interval = TimeSpan.FromSeconds((problem ? 6 : 3) + text.Length / 25.0);
        _toast.Start();
        AutomationProperties.SetName(ToastBox, text);
        UIElementAutomationPeer.CreatePeerForElement(ToastText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnToastClose(object sender, RoutedEventArgs e) { _toast.Stop(); ToastBox.Visibility = Visibility.Collapsed; }

    // ---- Dropping files -----------------------------------------------------------------------

    private bool CanDrop(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop) && Main.IsVisible && Main.IsEnabled;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!CanDrop(e)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = DragDropEffects.Copy;
        DropHint.Visibility = Visibility.Visible;
        _hint.Stop();
        _hint.Start();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (!CanDrop(e)) return;
        if (_page is string) OpenPage(PageKind.Sounds);
        _ = Entries.AddFilesAsync((string[])e.Data.GetData(DataFormats.FileDrop));
    }

    // ---- Window -------------------------------------------------------------------------------

    private void OnShortcutKeys(object sender, KeyEventArgs e)
    {
        if (!Main.IsVisible || !Main.IsEnabled || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key is Key.F or Key.L) { Link.Focus(); Link.SelectAll(); e.Handled = true; }
    }

    public void Reveal()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximise(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_quitting) return;
        e.Cancel = true;
        if (_host.Settings.CloseToTray && _host.Settings.SetupDone)
        {
            Hide();
            return;
        }
        _quitting = true;
        Dispatcher.BeginInvoke(() => QuitRequested?.Invoke());
    }

    private void RoundCorners()
    {
        int round = 2;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int)); // Windows 11; older versions ignore it
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
