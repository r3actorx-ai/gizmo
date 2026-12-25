using System.IO.Compression;
using Gizmo.Core.Input;
using Gizmo.Core.Library;
using NAudio.Wave;

namespace Gizmo.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gizmo-test").FullName;
    private string P(string name) => Path.Combine(_dir, name);
    public void Dispose() => Directory.Delete(_dir, true);

    private string Wav(string name, double seconds = 0.2)
    {
        var path = P(name);
        using var w = new WaveFileWriter(path, new WaveFormat(8000, 16, 1));
        w.Write(new byte[(int)(8000 * seconds) * 2], 0, (int)(8000 * seconds) * 2);
        return path;
    }

    [Fact]
    public void Everything_survives_a_restart()
    {
        var lib = new SoundLibrary(P("lib.json"));
        Assert.Equal(LoadResult.New, lib.LoadResult);
        var item = lib.Import(Wav("Airhorn.wav"), ItemKind.Sound, P("music"));
        lib.Edit(() => { item.Hotkey = "Ctrl+Alt+1"; item.PressAgain = PressAgain.Restart; });
        var list = new Playlist { Name = "Mix", ItemIds = { item.Id } };
        lib.Add(list);
        lib.Add(new CustomTab { Name = "Gaming", Entries = { new TabEntry { Id = item.Id }, new TabEntry { Id = list.Id, IsPlaylist = true } } });

        var again = new SoundLibrary(P("lib.json"));
        Assert.Equal(LoadResult.Ok, again.LoadResult);
        var loaded = Assert.Single(again.Items);
        Assert.Equal(("Airhorn", "Ctrl+Alt+1", PressAgain.Restart), (loaded.Title, loaded.Hotkey, loaded.PressAgain));
        Assert.StartsWith(P("music"), loaded.File);
        Assert.Equal(item.Id, Assert.Single(again.ItemsOf(again.Playlists[0])).Id);
        Assert.Equal(2, again.Tabs[0].Entries.Count);
    }

    [Fact]
    public void A_damaged_library_comes_back_from_its_backup()
    {
        var lib = new SoundLibrary(P("lib.json"));
        lib.Add(new Playlist { Name = "One" });
        lib.Add(new Playlist { Name = "Two" });
        File.WriteAllText(P("lib.json"), "{\"Items\": [");
        var again = new SoundLibrary(P("lib.json"));
        Assert.Equal(LoadResult.RestoredFromBackup, again.LoadResult);
        Assert.Equal("One", again.Playlists[0].Name);
        Assert.True(File.Exists(P("lib.json.damaged")));
    }

    [Fact]
    public void A_library_that_cannot_be_read_is_reported_not_hidden()
    {
        File.WriteAllText(P("lib.json"), "garbage");
        var lib = new SoundLibrary(P("lib.json"));
        Assert.Equal(LoadResult.Unreadable, lib.LoadResult);
        Assert.Equal("garbage", File.ReadAllText(P("lib.json.damaged")));
    }

    [Fact]
    public void Deleting_a_tab_keeps_the_sounds_and_deleting_a_sound_cleans_every_list()
    {
        var lib = new SoundLibrary(P("lib.json"));
        var item = lib.Import(Wav("a.wav"), ItemKind.Sound, P("music"));
        var list = new Playlist { ItemIds = { item.Id } };
        lib.Add(list);
        var tab = new CustomTab { Entries = { new TabEntry { Id = item.Id } } };
        var other = new CustomTab { Entries = { new TabEntry { Id = item.Id } } };
        lib.Add(tab); lib.Add(other);
        lib.Remove(tab);
        Assert.Single(lib.Items);
        Assert.True(File.Exists(item.File));
        lib.Remove(item);
        Assert.Empty(list.ItemIds);
        Assert.Empty(other.Entries);
        Assert.True(File.Exists(item.File));
    }

    [Fact]
    public void Same_file_name_never_overwrites()
    {
        var lib = new SoundLibrary(P("lib.json"));
        Directory.CreateDirectory(P("x"));
        var a = lib.Import(Wav("a.wav"), ItemKind.Sound, P("music"));
        var b = lib.Import(Wav("x/a.wav", 0.4), ItemKind.Sound, P("music"));
        Assert.NotEqual(a.File, b.File);
        Assert.True(File.Exists(a.File) && File.Exists(b.File));
    }

    [Theory]
    [InlineData("a/b:c*?", "a b c")]
    [InlineData("...", "Sound")]
    [InlineData("CON", "_CON")]
    [InlineData("  song  ", "song")]
    public void Titles_become_safe_file_names(string title, string expected) => Assert.Equal(expected, SoundLibrary.SafeName(title));

    [Fact]
    public void Export_and_import_keep_audio_order_and_shortcuts()
    {
        var lib = new SoundLibrary(P("lib.json"));
        var a = lib.Import(Wav("a.wav"), ItemKind.Music, P("m1"));
        var b = lib.Import(Wav("b.wav", 0.5), ItemKind.Sound, P("m1"));
        var s = new LibraryItem { Kind = ItemKind.Spotify, Title = "Live", SpotifyUri = "spotify:track:4iV5W9uYEdYUVa79Axb7Rh" };
        lib.Add(s);
        var y = new LibraryItem { Kind = ItemKind.YouTube, Title = "Clip", YouTubeId = "jNQXAC9IVRw" };
        lib.Add(y);
        lib.Edit(() => { a.Hotkey = "Ctrl+Alt+1"; a.Volume = 0.5f; });
        var list = new Playlist { Name = "Party", ItemIds = { b.Id, s.Id, a.Id, b.Id, y.Id }, Hotkey = "Ctrl+Alt+P", Shuffle = true, Color = "#112233" };
        lib.Add(list);
        Assert.Empty(PlaylistPackage.Export(list, lib.ItemsOf(list), P("party.gizmo")));

        var friend = new SoundLibrary(P("friend.json"));
        var result = PlaylistPackage.Import(P("party.gizmo"), friend, P("m2"));
        Assert.Empty(result.Skipped);
        var items = friend.ItemsOf(result.Playlist);
        Assert.Equal(new[] { "b", "Live", "a", "b", "Clip" }, items.Select(i => i.Title));
        Assert.Equal(4, friend.Items.Count);
        Assert.Equal("jNQXAC9IVRw", items[4].YouTubeId);
        Assert.Equal(("Ctrl+Alt+P", true, "#112233"), (result.Playlist.Hotkey, result.Playlist.Shuffle, result.Playlist.Color));
        Assert.Equal(("Ctrl+Alt+1", 0.5f), (items[2].Hotkey, items[2].Volume));
        Assert.All(items.Where(i => !i.IsLive), i => Assert.True(File.Exists(i.File)));

        var second = PlaylistPackage.Import(P("party.gizmo"), friend, P("m2")); // importing twice: shortcuts clash
        Assert.Equal(new[] { "a", "Party" }, second.DroppedShortcuts);
    }

    private string Package(string manifest, params (string Name, byte[] Data)[] files)
    {
        var path = P(Guid.NewGuid() + ".gizmo");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("playlist.json").Open())) w.Write(manifest);
        foreach (var f in files) { using var s = zip.CreateEntry(f.Name).Open(); s.Write(f.Data); }
        return path;
    }

    [Fact]
    public void A_hostile_package_cannot_write_outside_or_bring_programs()
    {
        var wav = File.ReadAllBytes(Wav("ok.wav"));
        var path = Package("""
            {"Format":"gizmo-playlist","Version":1,"Name":"x","Items":[
              {"Kind":"Sound","Title":"..\\..\\evil","Audio":"../../evil.wav"},
              {"Kind":"Sound","Title":"program","Audio":"audio/run.exe"},
              {"Kind":"Sound","Title":"fake","Audio":"audio/fake.wav"},
              {"Kind":"Spotify","Title":"bad link","SpotifyUri":"file:///c:/windows"}]}
            """, ("../../evil.wav", wav), ("audio/run.exe", wav), ("audio/fake.wav", new byte[] { 1, 2, 3 }));
        var lib = new SoundLibrary(P("lib.json"));
        var result = PlaylistPackage.Import(path, lib, P("safe"));
        Assert.Equal(new[] { "program", "fake", "bad link" }, result.Skipped);
        var file = Assert.Single(lib.Items).File!;
        Assert.Equal(P("safe/Sounds").Replace('/', '\\'), Path.GetDirectoryName(file));
        Assert.Single(Directory.GetFiles(P("safe"), "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"Format\":\"other\"}")]
    [InlineData("{\"Format\":\"gizmo-playlist\",\"Version\":9}")]
    public void Wrong_packages_give_a_clear_error(string manifest) =>
        Assert.Throws<PackageException>(() => PlaylistPackage.Import(Package(manifest), new SoundLibrary(P("lib.json")), P("safe")));

    [Fact]
    public void A_file_that_is_no_package_gives_a_clear_error() =>
        Assert.Throws<PackageException>(() => PlaylistPackage.Import(Wav("a.wav"), new SoundLibrary(P("lib.json")), P("safe")));

    [Theory]
    [InlineData("ctrl+alt+1", "Ctrl+Alt+1", true)]
    [InlineData("Alt+Ctrl+Shift+F5", "Ctrl+Alt+Shift+F5", true)]
    [InlineData("Num5", "Num5", true)]
    [InlineData("Ctrl+NumPlus", "Ctrl+NumPlus", true)]
    [InlineData("G", "G", false)]
    [InlineData("Shift+G", "Shift+G", false)]
    [InlineData("Ctrl+C", "Ctrl+C", false)]
    [InlineData("Alt+F4", "Alt+F4", false)]
    public void Shortcuts_are_read_and_checked(string text, string shown, bool fine)
    {
        var g = HotkeyGesture.Parse(text)!;
        Assert.Equal(shown, g.ToString());
        Assert.Equal(fine, g.Problem == null);
        Assert.Equal(g, HotkeyGesture.Parse(g.ToString()));
    }

    [Theory]
    [InlineData("")] [InlineData("Ctrl+")] [InlineData("Foo+A")] [InlineData("2+A")] [InlineData("+")]
    public void Nonsense_is_not_a_shortcut(string text) => Assert.Null(HotkeyGesture.Parse(text));
}
