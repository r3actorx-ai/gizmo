using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Gizmo.Controls;
using Gizmo.Core.Library;
using Gizmo.Core.Spotify;
using Gizmo.Services;

namespace Gizmo.Views;

public partial class SpotifyView : UserControl
{
    private const string Liked = "liked";
    public sealed record ListVm(string Uri, string Name, string Detail, string? Image, string Glyph);

    private AppHost _host = null!;
    private IShell _shell = null!;
    private readonly ObservableCollection<EntryVm> _tracks = new();
    private readonly Dictionary<string, (List<SpotifyTrack> Tracks, int Total, int Next)> _cache = new(); // asks Spotify once per list
    private CancellationTokenSource? _linking;
    private bool _loadedLists, _loadingPage;
    private int _turn;

    public SpotifyView() => InitializeComponent();

    public void Connect(AppHost host, IShell shell)
    {
        _host = host;
        _shell = shell;
        Tracks.ItemsSource = _tracks;
        Redirect.Text = SpotifyAuth.RedirectUri;
        ClientId.Text = host.Settings.SpotifyClientId ?? "";
        host.PlaybackChanged += Mark;
        host.SpotifyLinkChanged += () => { _loadedLists = false; _cache.Clear(); _tracks.Clear(); Lists.ItemsSource = null; if (IsVisible) Open(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Open(); };
        OnClientId(this, null!);
    }

    private void Open()
    {
        bool linked = _host.SpotifyAuth.Linked;
        LinkPage.Visibility = linked ? Visibility.Collapsed : Visibility.Visible;
        Browser.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        ToMic.IsChecked = _host.Settings.SpotifyToMic;
        if (linked && !_loadedLists) _ = LoadListsAsync();
    }

    // ---- Linking ------------------------------------------------------------------------------

    private void OnDashboard(object sender, RoutedEventArgs e) => AppHost.Open("https://developer.spotify.com/dashboard");

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetDataObject(Redirect.Text, true); Copy.Content = "Copied"; }
        catch (System.Runtime.InteropServices.COMException) { Redirect.Focus(); Redirect.SelectAll(); }
    }

    private void OnClientId(object sender, TextChangedEventArgs e)
    {
        if (_linking != null) return;
        bool ok = SpotifyAuth.IsClientId(ClientId.Text);
        LinkButton.IsEnabled = ok;
        LinkNote.Text = ok || ClientId.Text.Trim() == "" ? "" : "A Client ID has 32 characters: digits and the letters a to f.";
    }

    private async void OnLink(object sender, RoutedEventArgs e)
    {
        if (_linking != null) { _linking.Cancel(); return; }
        _linking = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        LinkButton.Content = "Cancel";
        LinkNote.Text = "Say yes to Gizmo in your browser. This page continues by itself.";
        string? problem = null;
        try
        {
            await _host.SpotifyAuth.LinkAsync(ClientId.Text, AppHost.Open, _linking.Token);
            _host.Settings.SpotifyClientId = ClientId.Text.Trim();
            _host.SaveSoon();
        }
        catch (OperationCanceledException) { problem = "Linking was cancelled."; }
        catch (SpotifyException ex) { problem = ex.Message; }
        catch (HttpRequestException) { problem = "Spotify could not be reached. Check your internet connection."; }
        _linking = null;
        LinkButton.Content = "Link Spotify";
        LinkNote.Text = problem ?? "";
        if (problem != null) return;
        _host.Say("Spotify is linked");
        _host.SpotifyChanged();
    }

    // ---- Lists --------------------------------------------------------------------------------

    private async Task LoadListsAsync()
    {
        _loadedLists = true;
        TrackNote.Text = "Loading your playlists…";
        try
        {
            var lists = await _host.Spotify.PlaylistsAsync();
            var all = lists.Select(l => new ListVm(l.Uri, l.Name, l.Count > 0 ? $"{l.Count} songs" : l.Owner, l.ImageUrl, "\uE8D6")).Prepend(new ListVm(Liked, "Liked songs", "Your saved songs", null, "\uEB52")).ToList();
            Lists.ItemsSource = all;
            Lists.SelectedIndex = 0;
        }
        catch (Exception ex) when (ex is SpotifyException or HttpRequestException or TaskCanceledException)
        {
            _loadedLists = false;
            TrackNote.Text = Explain(ex);
            if (!_host.SpotifyAuth.Linked) Open();
        }
    }

    private static string Explain(Exception ex) => ex is SpotifyException ? ex.Message : "Spotify could not be reached. Check your internet connection, then choose Refresh.";

    private ListVm? Current => Lists.SelectedItem as ListVm;

    private async void OnList(object sender, SelectionChangedEventArgs e)
    {
        _turn++;
        _tracks.Clear();
        if (Current is not { } list) return;
        ListName.Text = list.Name;
        ListCount.Text = "";
        SaveButton.Visibility = list.Uri == Liked ? Visibility.Collapsed : Visibility.Visible;
        if (_cache.TryGetValue(list.Uri, out var known)) { Append(known.Tracks); Done(known.Total); return; }
        TrackNote.Text = "Loading songs…";
        await LoadPageAsync();
    }

    private async Task LoadPageAsync()
    {
        if (Current is not { } list || _loadingPage) return;
        var state = _cache.GetValueOrDefault(list.Uri, (new List<SpotifyTrack>(), 0, 0));
        if (state.Item3 < 0) return;
        _loadingPage = true;
        int turn = _turn;
        try
        {
            var page = list.Uri == Liked ? await _host.Spotify.LikedAsync(state.Item3) : await _host.Spotify.TracksAsync(list.Uri, state.Item3);
            state.Item1.AddRange(page.Tracks);
            _cache[list.Uri] = (state.Item1, page.Total, page.NextOffset);
            if (turn != _turn) return;
            Append(page.Tracks);
            Done(page.Total);
        }
        catch (Exception ex) when (ex is SpotifyException or HttpRequestException or TaskCanceledException)
        {
            if (turn == _turn) TrackNote.Text = _tracks.Count > 0 ? "" : ex is SpotifyException { Status: 403 or 404 } ? "Spotify does not show the songs of this playlist to apps. You can still play it." : Explain(ex);
        }
        finally
        {
            _loadingPage = false;
            if (turn != _turn && Current is { } now && !_cache.ContainsKey(now.Uri)) _ = LoadPageAsync();
        }
    }

    private void Append(IEnumerable<SpotifyTrack> tracks)
    {
        foreach (var t in tracks)
        {
            var vm = new EntryVm(_host.Library.FindSpotify(t.Uri) ?? ToItem(t));
            vm.Update(_host);
            _tracks.Add(vm);
        }
    }

    private void Done(int total)
    {
        ListCount.Text = total == 1 ? "1 song" : $"{total} songs";
        TrackNote.Text = _tracks.Count == 0 ? "There are no songs here." : "";
    }

    private static LibraryItem ToItem(SpotifyTrack t) => new() { Kind = ItemKind.Spotify, Title = t.Title, Artist = t.Artist, SpotifyUri = t.Uri, ImageUrl = t.ImageUrl, DurationSeconds = t.DurationSeconds };

    private void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalOffset > 0 && e.VerticalOffset + e.ViewportHeight > e.ExtentHeight - 600) _ = LoadPageAsync();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _host.SpotifyChanged();
    private void Mark() { foreach (var t in _tracks) t.Update(_host); }
    private void OnToMic(object sender, RoutedEventArgs e) { _host.Settings.SpotifyToMic = ToMic.IsChecked == true; _host.SaveSoon(); if (_host.Playback.Now is { FromSpotify: true }) _host.Engine.CaptureApp(_host.Settings.SpotifyToMic ? "Spotify" : null); }

    // ---- Playing ------------------------------------------------------------------------------

    private void OnPlay(object sender, RoutedEventArgs e) => Start(null, false);
    private void OnShuffle(object sender, RoutedEventArgs e) => Start(null, true);

    private void Start(EntryVm? from, bool shuffle)
    {
        if (Current is not { } list) return;
        if (list.Uri != Liked) { _ = _host.Playback.PlaySpotifyContextAsync(list.Uri, from?.Item!.SpotifyUri, shuffle, from?.Title ?? list.Name, from?.Image ?? list.Image, null); return; }
        // Liked songs have no address of their own, so hand over the songs themselves.
        var uris = _tracks.Select(t => t.Item!.SpotifyUri!).ToList();
        if (uris.Count == 0) return;
        if (shuffle) uris = uris.OrderBy(_ => Random.Shared.Next()).ToList();
        else if (from != null) uris = uris.Skip(_tracks.IndexOf(from)).ToList();
        var first = _tracks.First(t => t.Item!.SpotifyUri == uris[0]);
        _ = _host.Playback.PlaySpotifyTracksAsync(uris, first.Title, first.Item!.Artist, first.Image, Liked);
    }

    private void OnTrack(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { DataContext: EntryVm t } f) return;
        e.Handled = true;
        if (f.Name == "More") Menu(t, f); else Start(t, false);
    }

    private void OnTrackMenu(object sender, ContextMenuEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: EntryVm t }) { e.Handled = true; Menu(t, (FrameworkElement)sender); return; }
    }

    private void Menu(EntryVm t, FrameworkElement at)
    {
        var m = new ContextMenu { PlacementTarget = at };
        LibraryItem Saved()
        {
            var item = _host.Library.FindSpotify(t.Item!.SpotifyUri!);
            if (item == null) _host.Library.Add(item = t.Item);
            return item;
        }
        m.Items.Add(Ui.Item("Play", () => Start(t, false)));
        m.Items.Add(Ui.Item("Add to Music", () => { Saved(); _host.Say($"Added {t.Title} to Music"); }, _host.Library.FindSpotify(t.Item!.SpotifyUri!) != null));
        var lists = new MenuItem { Header = "Add to playlist", IsEnabled = _host.Library.Playlists.Any(p => p.SpotifyUri == null) };
        foreach (var p in _host.Library.Playlists.Where(p => p.SpotifyUri == null)) lists.Items.Add(Ui.Item(p.Name, () => { var i = Saved(); _host.Library.Edit(() => p.ItemIds.Add(i.Id)); _host.Say($"Added to {p.Name}"); }));
        var tabs = new MenuItem { Header = "Add to tab", IsEnabled = _host.Library.Tabs.Count > 0 };
        foreach (var tab in _host.Library.Tabs) tabs.Items.Add(Ui.Item(tab.Name, () => { var i = Saved(); _host.Library.Edit(() => { if (tab.Entries.All(x => x.Id != i.Id)) tab.Entries.Add(new TabEntry { Id = i.Id }); }); _host.Say($"Added to {tab.Name}"); }));
        m.Items.Add(lists);
        m.Items.Add(tabs);
        m.IsOpen = true;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Current is not { } list || list.Uri == Liked) return;
        var known = _host.Library.Playlists.FirstOrDefault(p => p.SpotifyUri == list.Uri);
        if (known == null) _host.Library.Add(known = new Playlist { Name = list.Name, SpotifyUri = list.Uri, ImageUrl = list.Image, Color = "#58C98B" });
        _host.Say($"{list.Name} is in your playlists");
        _shell.OpenPlaylist(known);
    }
}
