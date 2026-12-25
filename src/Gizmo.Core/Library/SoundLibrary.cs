using System.Text;

namespace Gizmo.Core.Library;

/// <summary>All sounds, songs, playlists and tabs. Every change is saved.</summary>
public sealed class SoundLibrary
{
    private readonly JsonStore<LibraryData> _store;
    private readonly object _gate = new();
    private readonly Dictionary<string, LibraryItem> _byId;
    private LibraryData _data;

    public SoundLibrary(string path)
    {
        _store = new JsonStore<LibraryData>(path);
        (_data, LoadResult) = _store.Load();
        _byId = _data.Items.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
    }

    public LoadResult LoadResult { get; }
    public event Action? Changed;

    public IReadOnlyList<LibraryItem> Items { get { lock (_gate) return _data.Items.ToList(); } }
    public IReadOnlyList<Playlist> Playlists { get { lock (_gate) return _data.Playlists.ToList(); } }
    public IReadOnlyList<CustomTab> Tabs { get { lock (_gate) return _data.Tabs.ToList(); } }

    public LibraryItem? Find(string id) { lock (_gate) return _byId.GetValueOrDefault(id); }
    public List<LibraryItem> ItemsOf(Playlist p) { lock (_gate) return p.ItemIds.Select(i => _byId.GetValueOrDefault(i)).OfType<LibraryItem>().ToList(); }
    public LibraryItem? FindBySource(string url) { lock (_gate) return _data.Items.FirstOrDefault(i => i.SourceUrl == url && !i.IsLive && !i.FileMissing); }
    public LibraryItem? FindSpotify(string uri) { lock (_gate) return _data.Items.FirstOrDefault(i => i.SpotifyUri == uri); }

    public LibraryItem? FindYouTube(string id) { lock (_gate) return _data.Items.FirstOrDefault(i => i.Kind == ItemKind.YouTube && i.YouTubeId == id); }

    /// <summary>Runs a change, saves it and tells the app.</summary>
    public void Edit(Action change)
    {
        lock (_gate)
        {
            change();
            _store.Save(_data);
        }
        Changed?.Invoke();
    }

    public void Add(LibraryItem item) => Edit(() => { _data.Items.Add(item); _byId[item.Id] = item; });
    public void AddRange(IEnumerable<LibraryItem> items) => Edit(() => { foreach (var i in items) { _data.Items.Add(i); _byId[i.Id] = i; } });
    public void Add(Playlist playlist) => Edit(() => _data.Playlists.Add(playlist));
    public void Add(CustomTab tab) => Edit(() => _data.Tabs.Add(tab));

    /// <summary>Takes an item out of Gizmo. Its file stays on disk.</summary>
    public void Remove(LibraryItem item) => Edit(() =>
    {
        _data.Items.Remove(item);
        _byId.Remove(item.Id);
        foreach (var p in _data.Playlists) p.ItemIds.RemoveAll(i => i == item.Id);
        foreach (var t in _data.Tabs) t.Entries.RemoveAll(e => !e.IsPlaylist && e.Id == item.Id);
    });

    public void Remove(Playlist playlist) => Edit(() =>
    {
        _data.Playlists.Remove(playlist);
        foreach (var t in _data.Tabs) t.Entries.RemoveAll(e => e.IsPlaylist && e.Id == playlist.Id);
    });

    public void Remove(CustomTab tab) => Edit(() => _data.Tabs.Remove(tab));

    public void MoveTab(CustomTab tab, int offset) => Edit(() => Move(_data.Tabs, _data.Tabs.IndexOf(tab), offset));

    public static void Move<T>(List<T> list, int index, int offset)
    {
        int to = Math.Clamp(index + offset, 0, list.Count - 1);
        if (index < 0 || to == index) return;
        var x = list[index];
        list.RemoveAt(index);
        list.Insert(to, x);
    }

    /// <summary>Copies a file into the Gizmo folder and adds it, so moving the original later breaks nothing.</summary>
    public LibraryItem Import(string path, ItemKind kind, string folder)
    {
        var duration = Audio.AudioDecoder.GetDuration(path); // throws if it cannot be played
        var item = new LibraryItem
        {
            Kind = kind,
            Title = Path.GetFileNameWithoutExtension(path),
            File = CopyInto(path, Path.Combine(folder, kind == ItemKind.Sound ? "Sounds" : "Music")),
            DurationSeconds = duration.TotalSeconds,
        };
        Add(item);
        return item;
    }

    public static string CopyInto(string path, string folder)
    {
        Directory.CreateDirectory(folder);
        if (Path.GetFullPath(Path.GetDirectoryName(path)!).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) return path;
        var target = UniquePath(folder, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        File.Copy(path, target);
        return target;
    }

    public static string UniquePath(string folder, string name, string extension)
    {
        var clean = SafeName(name);
        var path = Path.Combine(folder, clean + extension);
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{clean} ({n}){extension}");
        return path;
    }

    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name) sb.Append(bad.Contains(c) ? ' ' : c);
        var s = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > 100) s = s[..(char.IsHighSurrogate(s[99]) ? 99 : 100)];
        s = s.Trim('.', ' ');
        string[] reserved = { "CON", "PRN", "AUX", "NUL" };
        var stem = s.Split('.')[0].ToUpperInvariant();
        if (s.Length == 0) return "Sound";
        return reserved.Contains(stem) || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])) ? "_" + s : s;
    }

    /// <summary>Who already uses a shortcut inside Gizmo, as a readable name.</summary>
    public string? HotkeyOwner(string hotkey, object? except = null)
    {
        lock (_gate)
        {
            var item = _data.Items.FirstOrDefault(i => i.Hotkey == hotkey && !ReferenceEquals(i, except));
            if (item != null) return item.Title;
            return _data.Playlists.FirstOrDefault(p => p.Hotkey == hotkey && !ReferenceEquals(p, except))?.Name;
        }
    }
}
