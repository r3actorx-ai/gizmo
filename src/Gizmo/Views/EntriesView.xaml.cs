using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Gizmo.Controls;
using Gizmo.Core.Audio;
using Gizmo.Core.Library;
using Gizmo.Services;
using Gizmo.Themes;
using Microsoft.Win32;

namespace Gizmo.Views;

public enum PageKind { Sounds, Music, Playlists, Custom, Playlist }

/// <summary>What pages need from the window around them.</summary>
public interface IShell
{
    Task<string?> ShowAsync(Dialog dialog);
    void OpenPlaylist(Playlist playlist);
    void OpenTab(CustomTab tab);
    void OpenPlaylists();
}

/// <summary>Shows sounds, songs and playlists as pads or rows, with everything you can do to them.</summary>
public partial class EntriesView : UserControl
{
    private const string DragFormat = "gizmo-entry";
    private AppHost _host = null!;
    private IShell _shell = null!;
    private List<EntryVm> _entries = new();
    private Action? _emptyAction;
    private string _filter = "";
    private Point _pressedAt;
    private EntryVm? _pressed;

    public EntriesView()
    {
        InitializeComponent();
        PreviewMouseLeftButtonDown += (_, e) => { _pressedAt = e.GetPosition(this); _pressed = EntryAt(e.OriginalSource); };
        PreviewMouseMove += OnDragStart;
        PreviewDragOver += OnDragOver;
        PreviewDrop += OnDropEntry;
        AllowDrop = true;
    }

    public PageKind Kind { get; private set; }
    public CustomTab? Tab { get; private set; }
    public Playlist? List { get; private set; }

    public void Connect(AppHost host, IShell shell)
    {
        _host = host;
        _shell = shell;
        host.LibraryChanged += Refresh;
        host.PlaybackChanged += () => { foreach (var e in _entries) e.Update(host); };
    }

    public void Show(PageKind kind, CustomTab? tab = null, Playlist? list = null)
    {
        bool moved = kind != Kind || tab != Tab || list != List;
        (Kind, Tab, List) = (kind, tab, list);
        if (moved) { PadsScroll.ScrollToTop(); Rows.ItemsSource = null; }
        Refresh();
    }

    public void Filter(string text) { _filter = text; Refresh(); }

    // ---- Filling the page ---------------------------------------------------------------------

    private void Refresh()
    {
        if (!IsVisible && _entries.Count == 0 && _host == null) return;
        var lib = _host!.Library;
        if (Kind == PageKind.Custom && !lib.Tabs.Contains(Tab!) || Kind == PageKind.Playlist && !lib.Playlists.Contains(List!)) return; // just deleted; the window moves on

        IEnumerable<EntryVm> source = Kind switch
        {
            PageKind.Sounds => lib.Items.Where(i => i.Kind == ItemKind.Sound).Select(i => new EntryVm(i)),
            PageKind.Music => lib.Items.Where(i => i.Kind != ItemKind.Sound).OrderByDescending(i => i.Added).Select(i => new EntryVm(i)),
            PageKind.Playlists => lib.Playlists.Select(p => new EntryVm(p, lib)),
            PageKind.Custom => Tab!.Entries.Select(e => e.IsPlaylist
                ? lib.Playlists.FirstOrDefault(p => p.Id == e.Id) is { } p ? new EntryVm(p, lib) : null
                : lib.Find(e.Id) is { } i ? new EntryVm(i) : null).OfType<EntryVm>(),
            _ => lib.ItemsOf(List!).Select(i => new EntryVm(i)),
        };
        var all = source.ToList();
        _entries = _filter == "" ? all : all.Where(e => e.Title.Contains(_filter, StringComparison.CurrentCultureIgnoreCase) || e.Subtitle.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        foreach (var e in _entries) e.Update(_host);

        bool pads = Kind is PageKind.Sounds or PageKind.Custom;
        PadsScroll.Visibility = pads ? Visibility.Visible : Visibility.Collapsed;
        Rows.Visibility = pads ? Visibility.Collapsed : Visibility.Visible;
        if (pads) Pads.ItemsSource = _entries;
        else
        {
            var scroll = FindScroll(Rows);
            double at = scroll?.VerticalOffset ?? 0;
            Rows.ItemsSource = _entries;
            if (scroll != null && at > 0) { Rows.UpdateLayout(); scroll.ScrollToVerticalOffset(at); }
        }
        Header(all.Count);
        ShowEmpty(all.Count);
    }

    private static ScrollViewer? FindScroll(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) if (FindScroll(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private void Header(int total)
    {
        Back.Visibility = Kind == PageKind.Playlist ? Visibility.Visible : Visibility.Collapsed;
        bool chip = Kind is PageKind.Playlist or PageKind.Custom;
        Chip.Visibility = chip ? Visibility.Visible : Visibility.Collapsed;
        if (chip)
        {
            var c = Theme.Parse(List?.Color ?? Tab!.Color, "#8B7CFF");
            Chip.Background = new SolidColorBrush(c);
            ChipText.Foreground = new SolidColorBrush(Theme.InkOn(c));
            ChipText.Text = List?.Icon ?? Tab!.Icon;
        }
        if (Kind != PageKind.Playlist) List = null;
        if (Kind != PageKind.Custom) Tab = null;
        Heading.Text = Kind switch { PageKind.Sounds => "Sounds", PageKind.Music => "Music", PageKind.Playlists => "Playlists", PageKind.Custom => Tab!.Name, _ => List!.Name };
        string noun = Kind switch { PageKind.Sounds => "sound", PageKind.Playlists => "playlist", PageKind.Custom => "pad", _ => "song" };
        Count.Text = List?.SpotifyUri != null ? "Plays live from Spotify" : _filter != "" ? $"{_entries.Count} of {total} match" : total == 1 ? $"1 {noun}" : $"{total} {noun}s";
        if (List?.Hotkey != null) Count.Text += ", shortcut " + List.Hotkey;

        Actions.Children.Clear();
        switch (Kind)
        {
            case PageKind.Sounds: Act("Add files", AddFiles); break;
            case PageKind.Music:
                if (total > 0) { Act("Play all", () => PlayAll(false), true); Act("Shuffle", () => PlayAll(true)); }
                Act("Add files", AddFiles);
                break;
            case PageKind.Playlists: Act("New playlist", NewPlaylist, true); Act("Import", ImportPlaylist); break;
            case PageKind.Custom: Act("Add pads", PickForPage, true); Act("Add files", AddFiles); Act("Edit tab", () => _ = EditTabAsync(_host, _shell, Tab)); break;
            case PageKind.Playlist:
                if (total > 0 || List!.SpotifyUri != null) Act("Play", () => _ = _host.Playback.PlayPlaylistAsync(List!, _host.Library.ItemsOf(List!)), true);
                if (List!.SpotifyUri == null) Act("Add songs", PickForPage);
                Act("Edit", () => _ = EditPlaylistAsync(List!));
                Act("Export", () => _ = ExportAsync(List!));
                break;
        }
    }

    private void Act(string text, Action run, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0) };
        if (primary) b.SetResourceReference(StyleProperty, "Primary");
        b.Click += (_, e) => { e.Handled = true; run(); };
        Actions.Children.Add(b);
    }

    private void ShowEmpty(int total)
    {
        Empty.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_entries.Count > 0) return;
        if (total > 0) { Say("Nothing matches", $"No title here contains \"{_filter}\".", null, null); return; }
        switch (Kind)
        {
            case PageKind.Sounds: Say("Add your first sound", "Drop audio files anywhere in this window, or choose them from your PC. Click a pad to play it in your mic.", "Add files", AddFiles); break;
            case PageKind.Music: Say("No music yet", "Paste a link at the top. YouTube and Spotify play straight away; SoundCloud, TikTok and Instagram are saved first. You can also add files from your PC.", "Add files", AddFiles); break;
            case PageKind.Playlists: Say("No playlists yet", "Make one from your music, paste a playlist link at the top, or import a playlist file from a friend.", "New playlist", NewPlaylist); break;
            case PageKind.Custom: Say("This tab is empty", "Fill it with any mix of sounds, songs and playlists.", "Add pads", PickForPage); break;
            default:
                if (List!.SpotifyUri != null) Say("Spotify plays this playlist", "Press Play and Spotify goes through it in its own order. To see its songs, open the Spotify tab.", null, null);
                else Say("This playlist is empty", "Add songs you already have. A playlist that is still downloading fills up by itself.", "Add songs", PickForPage);
                break;
        }
    }

    private void Say(string title, string text, string? action, Action? run)
    {
        EmptyTitle.Text = title;
        EmptyText.Text = text;
        EmptyAction.Content = action;
        EmptyAction.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _emptyAction = run;
    }

    private void OnEmptyAction(object sender, RoutedEventArgs e) => _emptyAction?.Invoke();
    private void OnBack(object sender, RoutedEventArgs e) => _shell.OpenPlaylists();

    // ---- Clicking -----------------------------------------------------------------------------

    private static EntryVm? EntryAt(object source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: EntryVm e }) return e;
        return null;
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { DataContext: EntryVm entry } f) return;
        e.Handled = true;
        if (f.Name == "More") { OpenMenu(entry, f); return; }
        if (entry.Playlist is { } p)
        {
            if (Kind == PageKind.Playlists) _shell.OpenPlaylist(p);
            else _ = _host.Playback.PlayPlaylistAsync(p, _host.Library.ItemsOf(p));
            return;
        }
        var songs = Kind is PageKind.Music or PageKind.Playlist ? _entries.Select(x => x.Item).OfType<LibraryItem>().ToList() : null;
        _ = _host.Playback.PressAsync(entry.Item!, songs, List?.Id);
    }

    private void PlayAll(bool shuffle)
    {
        var songs = _entries.Select(x => x.Item).OfType<LibraryItem>().ToList();
        _host.Playback.Queue.SetShuffle(shuffle);
        _host.Settings.Shuffle = shuffle;
        _host.SaveSoon();
        _ = _host.Playback.PlayListAsync(songs, shuffle ? -1 : 0, null);
    }

    // ---- Menus --------------------------------------------------------------------------------

    private void OnMenu(object sender, ContextMenuEventArgs e)
    {
        if (EntryAt(e.OriginalSource) is not { } entry) return;
        e.Handled = true;
        OpenMenu(entry, (FrameworkElement)sender, e.CursorLeft < 0);
    }

    private void OpenMenu(EntryVm entry, FrameworkElement at, bool below = false)
    {
        var m = new ContextMenu { PlacementTarget = at };
        if (at.Name == "More" || below) m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        void Add(string text, Action run, bool check = false) => m.Items.Add(Ui.Item(text, run, check));

        if (entry.Playlist is { } p)
        {
            Add("Play", () => _ = _host.Playback.PlayPlaylistAsync(p, _host.Library.ItemsOf(p)));
            if (Kind != PageKind.Playlists) Add("Open", () => _shell.OpenPlaylist(p));
            Add("Edit and shortcut…", () => _ = EditPlaylistAsync(p));
            m.Items.Add(TabMenu(p.Id, true));
            Add("Export…", () => _ = ExportAsync(p));
            m.Items.Add(new Separator());
            if (Kind == PageKind.Custom) { MoveItems(entry); Add("Take off this tab", () => TakeOff(entry)); }
            Add("Delete playlist…", () => _ = DeletePlaylistAsync(p));
        }
        else if (entry.Item is { } item)
        {
            Add("Edit and shortcut…", () => _ = EditItemAsync(item));
            var lists = new MenuItem { Header = "Add to playlist" };
            lists.Items.Add(Ui.Item("New playlist…", () => _ = NewPlaylistWithAsync(item)));
            foreach (var list in _host.Library.Playlists.Where(x => x.SpotifyUri == null))
                lists.Items.Add(Ui.Item(list.Name, () => { _host.Library.Edit(() => list.ItemIds.Add(item.Id)); _host.Say($"Added to {list.Name}"); }, list.ItemIds.Contains(item.Id)));
            m.Items.Add(lists);
            m.Items.Add(TabMenu(item.Id, false));
            if (item.Kind == ItemKind.Music) Add("Move to Sounds", () => _host.Library.Edit(() => item.Kind = ItemKind.Sound));
            if (item.Kind == ItemKind.Sound) Add("Move to Music", () => _host.Library.Edit(() => item.Kind = ItemKind.Music));
            if (item.Kind == ItemKind.YouTube) { Add("Save as file", () => _ = _host.SaveVideoAsync(item)); Add("Open on YouTube", () => AppHost.Open(item.SourceUrl!)); }
            if (item.File != null && !item.FileMissing) Add("Show file", () => AppHost.ShowInFolder(item.File));
            if (item.FileMissing) Add("Find file…", () => FindFile(item));
            m.Items.Add(new Separator());
            if (Kind is PageKind.Custom or PageKind.Playlist)
            {
                MoveItems(entry);
                Add(Kind == PageKind.Custom ? "Take off this tab" : "Remove from playlist", () => TakeOff(entry));
            }
            Add("Remove from Gizmo…", () => _ = RemoveItemAsync(item));
        }
        m.IsOpen = true;

        void MoveItems(EntryVm x)
        {
            Add("Move earlier", () => Reorder(x, -1));
            Add("Move later", () => Reorder(x, 1));
        }
    }

    private MenuItem TabMenu(string id, bool playlist)
    {
        var menu = new MenuItem { Header = "Add to tab" };
        menu.Items.Add(Ui.Item("New tab…", async () =>
        {
            if (await EditTabAsync(_host, _shell, null) is { } made) _host.Library.Edit(() => made.Entries.Add(new TabEntry { Id = id, IsPlaylist = playlist }));
        }));
        foreach (var t in _host.Library.Tabs)
        {
            bool on = t.Entries.Any(e => e.Id == id);
            menu.Items.Add(Ui.Item(t.Name, () => _host.Library.Edit(() =>
            {
                if (on) t.Entries.RemoveAll(e => e.Id == id);
                else t.Entries.Add(new TabEntry { Id = id, IsPlaylist = playlist });
            }), on));
        }
        return menu;
    }

    private void TakeOff(EntryVm entry)
    {
        int at = _entries.IndexOf(entry);
        _host.Library.Edit(() =>
        {
            if (Tab != null) Tab.Entries.RemoveAll(e => e.Id == entry.Id);
            else if (List != null) RemoveAtPosition(List.ItemIds, entry.Id, _entries.Take(at).Count(e => e.Id == entry.Id));
        });
    }

    /// <summary>The same song can be in a playlist twice; remove the one that was clicked.</summary>
    private static void RemoveAtPosition(List<string> ids, string id, int skip)
    {
        for (int i = 0; i < ids.Count; i++) if (ids[i] == id && skip-- == 0) { ids.RemoveAt(i); return; }
    }

    private void Reorder(EntryVm entry, int by)
    {
        int from = _entries.IndexOf(entry), to = Math.Clamp(from + by, 0, _entries.Count - 1);
        MoveTo(from, to);
    }

    private void MoveTo(int from, int to)
    {
        if (from < 0 || from == to || _filter != "") return;
        _host.Library.Edit(() =>
        {
            if (Tab != null) SoundLibrary.Move(Tab.Entries, from, to - from);
            else if (List != null) SoundLibrary.Move(List.ItemIds, from, to - from);
        });
    }

    // ---- Dragging -----------------------------------------------------------------------------

    private void OnDragStart(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressed == null || Kind is not (PageKind.Custom or PageKind.Playlist) || _filter != "") return;
        var d = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(d.X) < 8 && Math.Abs(d.Y) < 8) return;
        var moving = _pressed;
        _pressed = null;
        Mouse.Capture(null);
        DragDrop.DoDragDrop(this, new DataObject(DragFormat, moving), DragDropEffects.Move);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragFormat)) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnDropEntry(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not EntryVm moving) return;
        e.Handled = true;
        if (EntryAt(e.OriginalSource) is { } target) MoveTo(_entries.IndexOf(moving), _entries.IndexOf(target));
    }

    // ---- Adding -------------------------------------------------------------------------------

    public void AddFiles()
    {
        var d = new OpenFileDialog { Multiselect = true, Title = "Add sounds", Filter = "Audio and video|" + string.Join(";", AudioDecoder.Extensions.Select(x => "*" + x)) };
        if (d.ShowDialog() == true) _ = AddFilesAsync(d.FileNames);
    }

    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var (tab, list, kind) = (Tab, List?.SpotifyUri == null ? List : null, Kind);
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Take(2000) : new[] { p }).ToList();
        foreach (var package in files.Where(f => f.EndsWith(PlaylistPackage.Extension, StringComparison.OrdinalIgnoreCase)).ToList()) { files.Remove(package); await ImportAsync(package); }
        var good = files.Where(AudioDecoder.IsSupported).ToList();
        if (good.Count == 0) { if (files.Count > 0) _host.Say("Gizmo cannot play that kind of file.", true); return; }
        var target = kind is PageKind.Music or PageKind.Playlist or PageKind.Playlists ? ItemKind.Music : ItemKind.Sound;
        var added = new List<LibraryItem>();
        int failed = files.Count - good.Count;
        string? reason = null;
        if (good.Count > 20) _host.Say($"Adding {good.Count} files…");
        await Task.Run(() =>
        {
            foreach (var f in good)
                try { added.Add(_host.Library.Import(f, target, _host.Settings.MusicFolder)); }
                catch (IOException) { failed++; reason = "Check that the disk is not full."; }
                catch (Exception) { failed++; }
        });
        if (added.Count > 0 && (tab != null || list != null))
            _host.Library.Edit(() =>
            {
                tab?.Entries.AddRange(added.Select(a => new TabEntry { Id = a.Id }));
                list?.ItemIds.AddRange(added.Select(a => a.Id));
            });
        if (failed > 0) _host.Say($"{added.Count} added. {failed} could not be read. {reason}".TrimEnd(), true);
        else _host.Say(added.Count == 1 ? $"Added {added[0].Title}" : $"Added {added.Count} files");
    }

    private async void PickForPage()
    {
        var (tab, list) = (Tab, List);
        var d = new Dialog(tab != null ? "Add pads" : "Add songs", null, 520);
        var search = new TextBox { Tag = "Search" };
        var box = new ListBox { Height = 340, Margin = new Thickness(0, 10, 0, 0) };
        var chosen = new List<EntryVm>();
        var all = _host.Library.Items.OrderByDescending(i => i.Added).Select(i => new EntryVm(i)).ToList();
        if (tab != null) all.InsertRange(0, _host.Library.Playlists.Select(p => new EntryVm(p, _host.Library)));
        void Fill()
        {
            box.Items.Clear();
            foreach (var x in all.Where(x => x.Title.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase)).Take(300))
            {
                var c = new CheckBox { Content = new TextBlock { Text = x.Title + (x.IsPlaylist ? " (playlist)" : ""), TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = chosen.Contains(x), Margin = new Thickness(4, 7, 10, 7) };
                System.Windows.Automation.AutomationProperties.SetName(c, x.Title);
                c.Click += (_, _) => { if (c.IsChecked == true) chosen.Add(x); else chosen.Remove(x); };
                box.Items.Add(new ListBoxItem { Content = c, Style = (Style)FindResource("BareItem") });
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        if (all.Count == 0) d.Body.Children.Add(Ui.Text("There is nothing in Gizmo yet. Add files or paste a link first.", "P"));
        else { d.Body.Children.Add(search); d.Body.Children.Add(box); }
        d.Button("Cancel", null).Button("Add", "ok", true);
        if (await _shell.ShowAsync(d) != "ok" || chosen.Count == 0) return;
        _host.Library.Edit(() =>
        {
            tab?.Entries.AddRange(chosen.Where(c => tab.Entries.All(e => e.Id != c.Id)).Select(c => new TabEntry { Id = c.Id, IsPlaylist = c.IsPlaylist }));
            list?.ItemIds.AddRange(chosen.Select(c => c.Id));
        });
    }

    // ---- Editing ------------------------------------------------------------------------------

    private async Task EditItemAsync(LibraryItem item)
    {
        var d = new Dialog("Edit");
        var title = new TextBox { Text = item.Title };
        d.Field("Name", title);
        string? hotkey = item.Hotkey;
        d.Field("Shortcut, works in any app or game", new ShortcutBox(_host, hotkey, k => _host.ShortcutProblem(k, item), k => hotkey = k, "Shortcut"));
        float before = item.Volume, volume = before;
        if (!item.IsLive)
        {
            var row = new DockPanel();
            var value = Ui.Text($"{volume * 100:0}%", "P");
            value.Width = 48; value.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(value, Dock.Right);
            var slider = new Slider { Maximum = 2, Value = volume };
            System.Windows.Automation.AutomationProperties.SetName(slider, "Volume");
            slider.ValueChanged += (_, e) => { volume = (float)e.NewValue; value.Text = $"{volume * 100:0}%"; item.Volume = volume; _host.Playback.SetVolume(item); };
            row.Children.Add(value); row.Children.Add(slider);
            d.Field("Volume of this one", row);
        }
        var again = new ComboBox { ItemsSource = new[] { item.Kind == ItemKind.Sound ? "Stop it" : "Pause it", "Start it over" }, SelectedIndex = item.PressAgain == PressAgain.Stop ? 0 : 1 };
        d.Field("When pressed again while playing", again);
        d.Button("Cancel", null).Button("Save", "ok", true);
        if (await _shell.ShowAsync(d) != "ok") { item.Volume = before; _host.Playback.SetVolume(item); return; }
        _host.Library.Edit(() =>
        {
            if (title.Text.Trim() is { Length: > 0 } t) item.Title = t;
            item.Hotkey = hotkey;
            item.Volume = volume;
            item.PressAgain = again.SelectedIndex == 0 ? PressAgain.Stop : PressAgain.Restart;
        });
    }

    private static readonly string[] Swatches = { "#8B7CFF", "#FF8370", "#FFC24B", "#58C98B", "#4FB7E8", "#F27DBB", "#B7BDC6", "#C9F27B" };
    private static readonly string[] IconChoices = { "★", "♪", "🎮", "🔥", "😂", "🎉", "👻", "🎧", "⚽", "🐸", "💀", "❤" };

    private static (WrapPanel Panel, Func<string> Value) Choices(string[] options, string current, bool colours)
    {
        string value = current;
        var panel = new WrapPanel();
        var group = Guid.NewGuid().ToString();
        foreach (var o in options.Contains(current) ? options : options.Prepend(current))
        {
            var content = colours ? (object)new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(Theme.Parse(o, "#8B7CFF")) }
                : new TextBlock { Text = o, FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI Symbol"), FontSize = 18 };
            var b = new RadioButton { Content = content, GroupName = group, IsChecked = o == current, Margin = new Thickness(0, 0, 4, 4), Style = (Style)Application.Current.FindResource("Choice") };
            System.Windows.Automation.AutomationProperties.SetName(b, o);
            b.Checked += (_, _) => value = o;
            panel.Children.Add(b);
        }
        return (panel, () => value);
    }

    public static async Task<CustomTab?> EditTabAsync(AppHost host, IShell shell, CustomTab? tab)
    {
        bool fresh = tab == null;
        tab ??= new CustomTab { Name = "" };
        var d = new Dialog(fresh ? "New tab" : "Edit tab");
        var name = new TextBox { Text = tab.Name, Tag = "Gaming, memes, party…", MaxLength = 40 };
        d.Field("Name", name);
        var (icons, icon) = Choices(IconChoices, tab.Icon, false);
        d.Field("Icon", icons);
        var (colours, colour) = Choices(Swatches, tab.Color, true);
        d.Field("Colour", colours);
        if (!fresh) d.Button("Delete tab", "delete");
        d.Button("Cancel", null).Button(fresh ? "Create tab" : "Save", "ok", true, () => { if (name.Text.Trim() != "") return true; name.Focus(); return false; });
        name.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        switch (await shell.ShowAsync(d))
        {
            case "delete":
                var sure = new Dialog($"Delete the tab \"{tab.Name}\"?", "Its sounds and playlists stay in Gizmo.").Button("Keep tab", null).Button("Delete tab", "ok", true);
                if (await shell.ShowAsync(sure) == "ok") host.Library.Remove(tab);
                return null;
            case "ok":
                void Fill() { tab.Name = name.Text.Trim(); tab.Icon = icon(); tab.Color = colour(); }
                if (fresh) { Fill(); host.Library.Add(tab); shell.OpenTab(tab); } else host.Library.Edit(Fill);
                return tab;
        }
        return null;
    }

    private async void NewPlaylist() { if (await EditPlaylistAsync(null) is { } p) _shell.OpenPlaylist(p); }

    private async Task NewPlaylistWithAsync(LibraryItem item)
    {
        if (await EditPlaylistAsync(null) is not { } p) return;
        _host.Library.Edit(() => p.ItemIds.Add(item.Id));
        _host.Say($"Added to {p.Name}");
    }

    private async Task<Playlist?> EditPlaylistAsync(Playlist? playlist)
    {
        bool fresh = playlist == null;
        playlist ??= new Playlist { Name = "", Shuffle = false };
        var d = new Dialog(fresh ? "New playlist" : "Edit playlist");
        var name = new TextBox { Text = playlist.Name, MaxLength = 80 };
        d.Field("Name", name);
        string? hotkey = playlist.Hotkey;
        d.Field("Shortcut: press to play, press again to pause", new ShortcutBox(_host, hotkey, k => _host.ShortcutProblem(k, playlist), k => hotkey = k, "Shortcut"));
        var (icons, icon) = Choices(IconChoices, playlist.Icon, false);
        d.Field("Icon", icons);
        var (colours, colour) = Choices(Swatches, playlist.Color, true);
        d.Field("Colour", colours);
        var shuffle = new CheckBox { Content = "Shuffle when it starts", IsChecked = playlist.Shuffle, Margin = new Thickness(0, 14, 0, 0) };
        d.Body.Children.Add(shuffle);
        d.Button("Cancel", null).Button(fresh ? "Create playlist" : "Save", "ok", true, () => { if (name.Text.Trim() != "") return true; name.Focus(); return false; });
        name.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        if (await _shell.ShowAsync(d) != "ok") return null;
        void Fill() { playlist.Name = name.Text.Trim(); playlist.Hotkey = hotkey; playlist.Icon = icon(); playlist.Color = colour(); playlist.Shuffle = shuffle.IsChecked == true; }
        if (fresh) { Fill(); _host.Library.Add(playlist); } else _host.Library.Edit(Fill);
        return playlist;
    }

    private async Task DeletePlaylistAsync(Playlist p)
    {
        var d = new Dialog($"Delete \"{p.Name}\"?", "The songs stay in Music, and their files stay on your PC.").Button("Keep playlist", null).Button("Delete playlist", "ok", true);
        if (await _shell.ShowAsync(d) == "ok") _host.Library.Remove(p);
    }

    private async Task RemoveItemAsync(LibraryItem item)
    {
        var d = new Dialog($"Remove \"{item.Title}\"?", item.IsLive ? "It leaves every tab and playlist in Gizmo." : "It leaves every tab and playlist. The file stays in your Gizmo folder.")
            .Button("Keep it", null).Button("Remove", "ok", true);
        if (await _shell.ShowAsync(d) == "ok") _host.Library.Remove(item);
    }

    private void FindFile(LibraryItem item)
    {
        var d = new OpenFileDialog { Title = "Find " + item.Title, Filter = "Audio and video|" + string.Join(";", AudioDecoder.Extensions.Select(x => "*" + x)) };
        if (d.ShowDialog() == true) _host.Library.Edit(() => item.File = d.FileName);
    }

    // ---- Export and import --------------------------------------------------------------------

    private async Task ExportAsync(Playlist p)
    {
        var d = new SaveFileDialog { Title = "Export playlist", FileName = SoundLibrary.SafeName(p.Name), DefaultExt = PlaylistPackage.Extension, Filter = "Gizmo playlist|*" + PlaylistPackage.Extension };
        if (d.ShowDialog() != true) return;
        var items = _host.Library.ItemsOf(p);
        try
        {
            var missing = await Task.Run(() => PlaylistPackage.Export(p, items, d.FileName));
            _host.Say(missing.Count == 0 ? $"Exported {p.Name}" : $"Exported without {missing.Count} missing: {string.Join(", ", missing.Take(3))}", missing.Count > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _host.Say("The playlist could not be saved there. Check free space or choose another folder.", true); }
    }

    private void ImportPlaylist()
    {
        var d = new OpenFileDialog { Title = "Import playlist", Filter = "Gizmo playlist|*" + PlaylistPackage.Extension };
        if (d.ShowDialog() == true) _ = ImportAsync(d.FileName);
    }

    public async Task ImportAsync(string path)
    {
        try
        {
            var r = await Task.Run(() => PlaylistPackage.Import(path, _host.Library, _host.Settings.MusicFolder, k => Dispatcher.Invoke(() => _host.ShortcutProblem(k, null) == null)));
            var notes = new List<string> { $"Imported {r.Playlist.Name}." };
            if (r.Skipped.Count > 0) notes.Add($"{r.Skipped.Count} could not be read.");
            if (r.DroppedShortcuts.Count > 0) notes.Add($"{r.DroppedShortcuts.Count} shortcuts were already in use and left out.");
            _host.Say(string.Join(" ", notes), r.Skipped.Count > 0);
            _shell.OpenPlaylist(r.Playlist);
        }
        catch (PackageException ex) { _host.Say(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _host.Say("The playlist could not be imported. Check free disk space.", true); }
    }
}
