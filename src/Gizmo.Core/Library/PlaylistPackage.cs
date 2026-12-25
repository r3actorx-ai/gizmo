using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Gizmo.Core.Audio;

namespace Gizmo.Core.Library;

public sealed class PackageException(string message) : Exception(message);

/// <summary>One .gizmo file holding a playlist with its audio, order and shortcuts.</summary>
public static partial class PlaylistPackage
{
    public const string Extension = ".gizmo";
    private const string FormatName = "gizmo-playlist";
    private const long MaxFile = 1L << 30, MaxTotal = 8L << 30;
    private const int MaxItems = 5000;

    private sealed class Manifest
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public string Name { get; set; } = "";
        public string? Icon { get; set; }
        public string? Color { get; set; }
        public string? Hotkey { get; set; }
        public bool Shuffle { get; set; }
        public string? SpotifyUri { get; set; }
        public string? SourceUrl { get; set; }
        public List<Entry> Items { get; set; } = new();
    }

    private sealed class Entry
    {
        public ItemKind Kind { get; set; }
        public string Title { get; set; } = "";
        public string? Artist { get; set; }
        public double DurationSeconds { get; set; }
        public float Volume { get; set; } = 1;
        public string? Hotkey { get; set; }
        public PressAgain PressAgain { get; set; }
        public string? SpotifyUri { get; set; }
        public string? YouTubeId { get; set; }
        public string? SourceUrl { get; set; }
        public string? ImageUrl { get; set; }
        public string? Audio { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    [GeneratedRegex("^spotify:(track|playlist|album):[A-Za-z0-9]{10,40}$")] private static partial Regex SpotifyUriPattern();
    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")] private static partial Regex YouTubePattern();
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")] private static partial Regex ColorPattern();

    /// <summary>Writes the file and returns the titles of songs whose audio is missing.</summary>
    public static List<string> Export(Playlist playlist, IReadOnlyList<LibraryItem> items, string path, IProgress<double>? progress = null)
    {
        var missing = new List<string>();
        var manifest = new Manifest
        {
            Format = FormatName, Version = 1, Name = playlist.Name, Icon = playlist.Icon, Color = playlist.Color, Hotkey = playlist.Hotkey,
            Shuffle = playlist.Shuffle, SpotifyUri = playlist.SpotifyUri, SourceUrl = playlist.SourceUrl,
        };
        var temp = path + ".part";
        try
        {
            using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
            {
                var stored = new Dictionary<string, string>();
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var entry = new Entry
                    {
                        Kind = item.Kind, Title = item.Title, Artist = item.Artist, DurationSeconds = item.DurationSeconds, Volume = item.Volume,
                        Hotkey = item.Hotkey, PressAgain = item.PressAgain, SpotifyUri = item.SpotifyUri, YouTubeId = item.YouTubeId, SourceUrl = item.SourceUrl, ImageUrl = item.ImageUrl,
                    };
                    if (!item.IsLive)
                    {
                        if (item.FileMissing) { missing.Add(item.Title); continue; }
                        if (!stored.TryGetValue(item.Id, out var name))
                        {
                            stored[item.Id] = name = $"audio/{i + 1:0000}{Path.GetExtension(item.File)!.ToLowerInvariant()}";
                            zip.CreateEntryFromFile(item.File!, name, CompressionLevel.NoCompression);
                        }
                        entry.Audio = name;
                    }
                    manifest.Items.Add(entry);
                    progress?.Report((i + 1.0) / items.Count);
                }
                using var s = zip.CreateEntry("playlist.json").Open();
                JsonSerializer.Serialize(s, manifest, Options);
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return missing;
    }

    public sealed record ImportResult(Playlist Playlist, List<string> Skipped, List<string> DroppedShortcuts);

    /// <summary>Reads a file someone else may have made, so nothing in it is trusted.</summary>
    public static ImportResult Import(string path, SoundLibrary library, string musicFolder, Func<string, bool>? hotkeyFree = null, IProgress<double>? progress = null)
    {
        var written = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = ReadManifest(zip);
            var skipped = new List<string>();
            var dropped = new List<string>();
            var used = new HashSet<string>();
            string? Shortcut(string? hotkey, string owner)
            {
                if (hotkey == null) return null;
                var g = Input.HotkeyGesture.Parse(hotkey);
                if (g is { Problem: null } && used.Add(g.ToString()) && library.HotkeyOwner(g.ToString()) == null && (hotkeyFree?.Invoke(g.ToString()) ?? true))
                    return g.ToString();
                dropped.Add(owner);
                return null;
            }

            long total = 0;
            var items = new List<LibraryItem>();
            var ids = new List<string>();
            var byAudio = new Dictionary<string, LibraryItem>();
            for (int i = 0; i < manifest.Items.Count; i++)
            {
                var e = manifest.Items[i];
                var title = Trim(e.Title, 300) is { Length: > 0 } t ? t : "Untitled";
                progress?.Report((i + 1.0) / manifest.Items.Count);
                if (e.Kind == ItemKind.Spotify)
                {
                    if (e.SpotifyUri == null || !SpotifyUriPattern().IsMatch(e.SpotifyUri)) { skipped.Add(title); continue; }
                    var known = library.FindSpotify(e.SpotifyUri) ?? items.FirstOrDefault(x => x.SpotifyUri == e.SpotifyUri);
                    if (known != null) { ids.Add(known.Id); continue; }
                }
                else if (e.Kind == ItemKind.YouTube)
                {
                    if (e.YouTubeId == null || !YouTubePattern().IsMatch(e.YouTubeId)) { skipped.Add(title); continue; }
                    var known = library.FindYouTube(e.YouTubeId) ?? items.FirstOrDefault(x => x.YouTubeId == e.YouTubeId);
                    if (known != null) { ids.Add(known.Id); continue; }
                }
                else
                {
                    if (e.Audio != null && byAudio.TryGetValue(e.Audio, out var same)) { ids.Add(same.Id); continue; }
                    var entry = e.Audio == null ? null : zip.GetEntry(e.Audio);
                    var ext = Path.GetExtension(e.Audio ?? "").ToLowerInvariant();
                    if (entry == null || !AudioDecoder.Extensions.Contains(ext)) { skipped.Add(title); continue; }
                    var folder = Path.Combine(musicFolder, e.Kind == ItemKind.Sound ? "Sounds" : "Music");
                    Directory.CreateDirectory(folder);
                    var target = SoundLibrary.UniquePath(folder, title, ext); // never a path from the package
                    written.Add(target);
                    total += Extract(entry, target, MaxTotal - total);
                    try { AudioDecoder.GetDuration(target); }
                    catch { File.Delete(target); written.Remove(target); skipped.Add(title); continue; }
                    e.Audio = entry.FullName;
                    e.SourceUrl = SafeUrl(e.SourceUrl);
                    var item = Create(e, title, target);
                    byAudio[e.Audio] = item;
                    items.Add(item);
                    ids.Add(item.Id);
                    continue;
                }
                var spotify = Create(e, title, null);
                items.Add(spotify);
                ids.Add(spotify.Id);
            }

            LibraryItem Create(Entry e, string title, string? file) => new()
            {
                Kind = e.Kind, Title = title, Artist = Trim(e.Artist, 300), File = file, SpotifyUri = e.Kind == ItemKind.Spotify ? e.SpotifyUri : null, YouTubeId = e.Kind == ItemKind.YouTube ? e.YouTubeId : null,
                SourceUrl = SafeUrl(e.SourceUrl), ImageUrl = SafeImage(e.ImageUrl), DurationSeconds = double.IsFinite(e.DurationSeconds) ? Math.Max(0, e.DurationSeconds) : 0,
                Volume = float.IsFinite(e.Volume) ? Math.Clamp(e.Volume, 0, 2) : 1, PressAgain = e.PressAgain, Hotkey = Shortcut(e.Hotkey, title),
            };

            var name = Trim(manifest.Name, 100) is { Length: > 0 } n ? n : "Imported playlist";
            var playlist = new Playlist
            {
                Name = name, Icon = Trim(manifest.Icon, 8) ?? "♪", Color = manifest.Color != null && ColorPattern().IsMatch(manifest.Color) ? manifest.Color : "#8B7CFF",
                Shuffle = manifest.Shuffle, ItemIds = ids, SourceUrl = SafeUrl(manifest.SourceUrl),
                SpotifyUri = manifest.SpotifyUri != null && SpotifyUriPattern().IsMatch(manifest.SpotifyUri) ? manifest.SpotifyUri : null,
                Hotkey = Shortcut(manifest.Hotkey, name),
            };
            library.AddRange(items);
            library.Add(playlist);
            written.Clear();
            return new ImportResult(playlist, skipped, dropped);
        }
        catch (InvalidDataException) { throw new PackageException("This is not a Gizmo playlist, or the file is damaged."); }
        finally { foreach (var f in written) try { File.Delete(f); } catch { } }
    }

    private static Manifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry("playlist.json");
        if (entry == null || entry.Length > 20_000_000) throw new PackageException("This is not a Gizmo playlist.");
        Manifest? m;
        try { using var s = entry.Open(); m = JsonSerializer.Deserialize<Manifest>(s, Options); }
        catch (JsonException) { throw new PackageException("This playlist file is damaged."); }
        if (m == null || m.Format != FormatName) throw new PackageException("This is not a Gizmo playlist.");
        if (m.Version > 1) throw new PackageException("This playlist was made with a newer Gizmo. Update Gizmo to open it.");
        if (m.Items.Count > MaxItems) throw new PackageException("This playlist has too many songs.");
        return m;
    }

    private static long Extract(ZipArchiveEntry entry, string target, long budget)
    {
        using var from = entry.Open();
        using var to = new FileStream(target, FileMode.CreateNew);
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = from.Read(buffer)) > 0)
        {
            total += n; // counted while unpacking, because the size written in a zip can lie
            if (total > MaxFile || total > budget) throw new PackageException("This playlist file is too large.");
            to.Write(buffer, 0, n);
        }
        return total;
    }

    private static string? Trim(string? s, int max) => s == null ? null : (s.Length > max ? s[..max] : s).Trim();
    private static string? SafeUrl(string? s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? s : null;
    private static string? SafeImage(string? s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme == "https" && (u.Host.EndsWith(".scdn.co") || u.Host == "i.ytimg.com") ? s : null;
}
