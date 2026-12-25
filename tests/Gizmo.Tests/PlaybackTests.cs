using Gizmo.Core.Audio;
using Gizmo.Core.Library;
using Gizmo.Core.Playback;
using Gizmo.Core.Spotify;

namespace Gizmo.Tests;

public sealed class PlaybackTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gizmo-test").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class FakeTrack(string file, float volume) : ITrack
    {
        public string File => file;
        public TrackState State { get; set; } = TrackState.Playing;
        public string? Error { get; set; }
        public bool StoppedByUser { get; private set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration => TimeSpan.FromSeconds(60);
        public float Volume { get; set; } = volume;
        public void Pause() => State = TrackState.Paused;
        public void Resume() => State = TrackState.Playing;
        public void Seek(TimeSpan p) => Position = p;
        public void Stop() { StoppedByUser = true; End(); }
        public void End(string? error = null) { Error = error; State = TrackState.Ended; Finished?.Invoke(this); }
        public event Action<ITrack>? Finished;
    }

    private sealed class FakeSpotify : IRemotePlayer
    {
        public readonly List<string> Log = new();
        public RemoteState? State;
        public Exception? Fail;
        private Task Do(string s) { Log.Add(s); return Fail == null ? Task.CompletedTask : Task.FromException(Fail); }
        public Task PlayTracksAsync(IReadOnlyList<string> uris) => Do("play " + string.Join(",", uris));
        public Task PlayContextAsync(string c, string? s, bool shuffle) => Do($"context {c} {shuffle}");
        public Task PauseAsync() => Do("pause");
        public Task ResumeAsync() => Do("resume");
        public Task NextAsync() => Do("next");
        public Task PreviousAsync() => Do("previous");
        public Task SeekAsync(TimeSpan p) => Do("seek " + p.TotalSeconds);
        public Task<RemoteState?> GetStateAsync() => Task.FromResult(State);
    }

    private readonly List<FakeTrack> _tracks = new();
    private readonly FakeSpotify _spotify = new(), _tube = new();
    private readonly List<string> _problems = new();
    private PlaybackController New()
    {
        var c = new PlaybackController((f, v) => { var t = new FakeTrack(f, v); _tracks.Add(t); return t; }, _spotify, new PlayQueue(new Random(3)), _tube);
        c.Problem += _problems.Add;
        return c;
    }

    private LibraryItem Item(string title, ItemKind kind = ItemKind.Music, bool exists = true)
    {
        if (kind == ItemKind.Spotify) return new() { Kind = kind, Title = title, SpotifyUri = "spotify:track:" + title };
        if (kind == ItemKind.YouTube) return new() { Kind = kind, Title = title, YouTubeId = title };
        var file = Path.Combine(_dir, title + ".mp3");
        if (exists) File.WriteAllText(file, "x");
        return new() { Kind = kind, Title = title, File = file };
    }

    [Fact]
    public async Task Sounds_play_on_top_of_music_and_a_second_press_stops_or_restarts()
    {
        var c = New();
        await c.PressAsync(Item("song"));
        var horn = Item("horn", ItemKind.Sound);
        await c.PressAsync(horn);
        Assert.Equal(TrackState.Playing, _tracks[0].State);
        Assert.True(c.IsSoundPlaying(horn.Id));
        await c.PressAsync(horn);
        Assert.False(c.IsSoundPlaying(horn.Id));
        Assert.Equal(2, _tracks.Count);
        horn.PressAgain = PressAgain.Restart;
        await c.PressAsync(horn);
        await c.PressAsync(horn);
        Assert.Equal(4, _tracks.Count);
        Assert.True(c.IsSoundPlaying(horn.Id));
        Assert.Equal("song", c.Now!.Title);
    }

    [Fact]
    public async Task Playlist_plays_through_and_stops_at_the_end()
    {
        var c = New();
        var items = new[] { Item("a"), Item("b") };
        var p = new Playlist();
        await c.PlayPlaylistAsync(p, items);
        _tracks[0].End();
        Assert.Equal("b", c.Now!.Title);
        await c.PlayPlaylistAsync(p, items); // the playlist shortcut again: pause
        Assert.Equal(TrackState.Paused, _tracks[1].State);
        await c.PlayPlaylistAsync(p, items);
        Assert.Equal(TrackState.Playing, _tracks[1].State);
        _tracks[1].End();
        Assert.Null(c.Now);
    }

    [Fact]
    public async Task Missing_and_broken_files_are_skipped_with_a_message()
    {
        var c = New();
        await c.PlayListAsync(new[] { Item("gone", exists: false), Item("bad"), Item("good") }, 0, null);
        Assert.Equal("bad", c.Now!.Title);
        _tracks[0].End("This file could not be played.");
        Assert.Equal("good", c.Now!.Title);
        Assert.Equal(2, _problems.Count);
    }

    [Fact]
    public async Task A_list_of_only_missing_files_ends_even_on_repeat()
    {
        var c = New();
        c.Queue.Repeat = RepeatMode.All;
        await c.PlayListAsync(new[] { Item("x", exists: false), Item("y", exists: false) }, 0, null);
        Assert.Null(c.Now);
        Assert.Equal(2, _problems.Count);
    }

    [Fact]
    public async Task Next_previous_repeat_and_stop_all()
    {
        var c = New();
        var items = new[] { Item("a"), Item("b"), Item("c") };
        await c.PlayListAsync(items, 0, null);
        await c.NextAsync(); Assert.Equal("b", c.Now!.Title);
        await c.PreviousAsync(); Assert.Equal("a", c.Now!.Title);
        c.Queue.Repeat = RepeatMode.One;
        _tracks[^1].End(); Assert.Equal("a", c.Now!.Title);
        c.Queue.Repeat = RepeatMode.All;
        await c.NextAsync(); await c.NextAsync(); _tracks[^1].End();
        Assert.Equal("a", c.Now!.Title);
        _tracks[^1].Position = TimeSpan.FromSeconds(20);
        await c.PreviousAsync(); // far into a song: back to its start
        Assert.Equal(TimeSpan.Zero, _tracks[^1].Position);
        await c.PressAsync(Item("s", ItemKind.Sound));
        await c.StopEverythingAsync();
        Assert.Null(c.Now);
        Assert.All(_tracks, t => Assert.Equal(TrackState.Ended, t.State));
    }

    [Fact]
    public void Shuffle_plays_every_song_once()
    {
        var q = new PlayQueue(new Random(5));
        var items = Enumerable.Range(0, 20).Select(i => new LibraryItem { Title = i.ToString() }).ToList();
        q.SetShuffle(true);
        q.Set(items, 4);
        Assert.Equal("4", q.Current!.Title);
        var seen = new List<string> { q.Current.Title };
        while (q.Next(true) is { } n) seen.Add(n.Title);
        Assert.Equal(20, seen.Distinct().Count());
        Assert.NotEqual(items.Select(i => i.Title), seen);
        q.Set(items, 7);
        q.SetShuffle(false);
        Assert.Equal("8", q.Next(false)!.Title); // back to the normal order from here
    }

    private static async Task Tick(PlaybackController c)
    {
        typeof(PlaybackController).GetField("_nextPoll", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(c, 0L);
        await c.TickAsync();
    }

    [Fact]
    public async Task A_mixed_playlist_moves_from_spotify_to_files_and_back()
    {
        var c = New();
        await c.PlayListAsync(new[] { Item("one", ItemKind.Spotify), Item("file"), Item("two", ItemKind.Spotify) }, 0, "p");
        Assert.Equal("play spotify:track:one", _spotify.Log[^1]);
        _spotify.State = new RemoteState(true, "spotify:track:old", "old", "", null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        await Tick(c); // Spotify still reports the previous song: wait, do not skip
        Assert.Equal("one", c.Now!.Title);
        _spotify.State = new RemoteState(true, "spotify:track:one", "One", "Band", null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        await Tick(c);
        Assert.Equal(("One", "Band"), (c.Now!.Title, c.Now.Artist));
        _spotify.State = new RemoteState(true, "spotify:track:autoplay", "Other", "", null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        await Tick(c); // Spotify went on by itself
        Assert.Equal("pause", _spotify.Log[^1]);
        Assert.Equal("file", c.Now!.Title);
        _tracks[0].End();
        Assert.Equal("play spotify:track:two", _spotify.Log[^1]);
    }

    [Fact]
    public async Task A_spotify_song_that_ends_moves_on()
    {
        var c = New();
        await c.PlayListAsync(new[] { Item("one", ItemKind.Spotify), Item("file") }, 0, null);
        _spotify.State = new RemoteState(true, "spotify:track:one", "One", "", null, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(10));
        await Tick(c);
        _spotify.State = new RemoteState(false, "spotify:track:one", "One", "", null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        await Tick(c);
        Assert.Equal("file", c.Now!.Title);
    }

    [Fact]
    public async Task Pausing_in_the_spotify_app_is_not_mistaken_for_the_end()
    {
        var c = New();
        await c.PlayListAsync(new[] { Item("one", ItemKind.Spotify), Item("file") }, 0, null);
        _spotify.State = new RemoteState(true, "spotify:track:one", "One", "", null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        await Tick(c);
        _spotify.State = _spotify.State with { Playing = false };
        await Tick(c);
        Assert.Equal("One", c.Now!.Title);
        Assert.False(c.Now.Playing);
        await c.PlayPauseAsync();
        Assert.Equal("resume", _spotify.Log[^1]);
    }

    [Fact]
    public async Task A_whole_spotify_playlist_uses_spotifys_own_order_and_buttons()
    {
        var c = New();
        await c.PlayPlaylistAsync(new Playlist { Name = "Hits", SpotifyUri = "spotify:playlist:x", Shuffle = true }, Array.Empty<LibraryItem>());
        Assert.Equal("context spotify:playlist:x True", _spotify.Log[^1]);
        await c.NextAsync();
        Assert.Equal("next", _spotify.Log[^1]);
        await c.PressAsync(Item("file")); // starting something else silences Spotify
        await c.TickAsync();
        Assert.Equal("pause", _spotify.Log[^1]);
    }

    [Fact]
    public async Task Youtube_and_spotify_take_turns_and_never_play_together()
    {
        var c = New();
        await c.PlayListAsync(new[] { Item("vid", ItemKind.YouTube), Item("spot", ItemKind.Spotify), Item("file") }, 0, "p");
        Assert.Equal("play youtube:video:vid", _tube.Log[^1]);
        Assert.True(c.Now is { FromYouTube: true, FromSpotify: false });
        await c.NextAsync();
        Assert.Equal("pause", _tube.Log[^1]);
        Assert.Equal("play spotify:track:spot", _spotify.Log[^1]);
        Assert.True(c.Now is { FromYouTube: false, FromSpotify: true });
        await c.PreviousAsync();
        Assert.Equal("pause", _spotify.Log[^1]);
        Assert.Equal("play youtube:video:vid", _tube.Log[^1]);
    }

    [Fact]
    public async Task A_video_that_ends_moves_on_and_keeps_the_name_you_gave_it()
    {
        var c = New();
        await c.PlayListAsync(new[] { Item("vid", ItemKind.YouTube), Item("file") }, 0, null);
        _tube.State = new RemoteState(true, "youtube:video:vid", "", "", null, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(10));
        await Tick(c);
        Assert.Equal("vid", c.Now!.Title);
        _tube.State = _tube.State with { Playing = false, Position = TimeSpan.Zero };
        c.PollSoon();
        await c.TickAsync();
        Assert.Equal("file", c.Now!.Title);
    }

    [Fact]
    public async Task A_video_that_cannot_be_embedded_is_skipped()
    {
        _tube.Fail = new PlayerException("Its owner does not allow it.", songOnly: true);
        var c = New();
        await c.PlayListAsync(new[] { Item("vid", ItemKind.YouTube), Item("file") }, 0, null);
        Assert.Equal("file", c.Now!.Title);
        Assert.Single(_problems);
    }

    [Fact]
    public async Task A_spotify_problem_is_shown_and_nothing_pretends_to_play()
    {
        _spotify.Fail = new SpotifyException("Playing from Gizmo needs Spotify Premium.", 403);
        var c = New();
        await c.PressAsync(Item("one", ItemKind.Spotify));
        Assert.Null(c.Now);
        Assert.Contains("Premium", _problems[0]);
    }
}
