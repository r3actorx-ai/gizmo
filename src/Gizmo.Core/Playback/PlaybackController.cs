using Gizmo.Core.Audio;
using Gizmo.Core.Library;

namespace Gizmo.Core.Playback;

public interface ITrack
{
    TrackState State { get; }
    string? Error { get; }
    bool StoppedByUser { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    float Volume { get; set; }
    void Pause();
    void Resume();
    void Seek(TimeSpan position);
    void Stop();
    event Action<ITrack>? Finished;
}

public sealed record RemoteState(bool Playing, string? Uri, string Title, string Artist, string? ImageUrl, TimeSpan Position, TimeSpan Duration);

/// <summary>A player whose sound Gizmo borrows: the Spotify app, or YouTube's own player.</summary>
public interface IRemotePlayer
{
    string Name => "Spotify";
    /// <summary>Gives up on a song that is still loading, because something else was chosen.</summary>
    void Interrupt() { }
    Task PlayTracksAsync(IReadOnlyList<string> uris);
    Task PlayContextAsync(string contextUri, string? startUri, bool shuffle);
    Task PauseAsync();
    Task ResumeAsync();
    Task NextAsync();
    Task PreviousAsync();
    Task SeekAsync(TimeSpan position);
    Task<RemoteState?> GetStateAsync();
}

public sealed record NowPlaying(string Title, string? Artist, string? ImageUrl, bool Playing, bool FromSpotify, string? ItemId, string? PlaylistId, bool FromYouTube = false);

/// <summary>Decides what plays: sounds on top of each other, music one song at a time.</summary>
public sealed class PlaybackController
{
    private readonly Func<string, float, ITrack> _start;
    private readonly IRemotePlayer _spotify;
    private readonly IRemotePlayer? _youTube;
    private IRemotePlayer _remote;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<ITrack>> _sounds = new();
    private readonly SemaphoreSlim _remoteLock = new(1, 1);
    private ITrack? _music;
    private bool _remoteActive, _remoteWholeContext, _remotePlaying, _remoteSeen;
    private string? _remoteUri;
    private TimeSpan _remotePosition, _remoteDuration;
    private long _remoteStamp, _nextPoll, _graceUntil;
    private int _turn, _failures;

    public PlaybackController(Func<string, float, ITrack> start, IRemotePlayer spotify, PlayQueue? queue = null, IRemotePlayer? youTube = null)
    {
        _start = start;
        _remote = _spotify = spotify;
        _youTube = youTube;
        Queue = queue ?? new PlayQueue();
    }

    public PlayQueue Queue { get; }
    public NowPlaying? Now { get; private set; }
    /// <summary>Raised from any thread.</summary>
    public event Action? Changed;
    public event Action<string>? Problem;

    public bool IsSoundPlaying(string itemId) { lock (_gate) return _sounds.TryGetValue(itemId, out var l) && l.Count > 0; }

    public (TimeSpan Position, TimeSpan Duration) Progress
    {
        get
        {
            lock (_gate)
            {
                if (_music != null) return (_music.Position, _music.Duration);
                if (!_remoteActive) return default;
                var p = _remotePosition + (_remotePlaying ? TimeSpan.FromMilliseconds(Environment.TickCount64 - _remoteStamp) : TimeSpan.Zero);
                return (p > _remoteDuration ? _remoteDuration : p, _remoteDuration);
            }
        }
    }

    // ---- Sounds -------------------------------------------------------------------------------

    /// <summary>Plays a sound on top of everything. Pressing it again stops or restarts it.</summary>
    public void PressSound(LibraryItem item)
    {
        if (item.FileMissing) { Problem?.Invoke($"\"{item.Title}\" was moved or deleted."); return; }
        lock (_gate)
        {
            if (_sounds.TryGetValue(item.Id, out var playing) && playing.Count > 0)
            {
                foreach (var t in playing.ToArray()) t.Stop();
                playing.Clear();
                if (item.PressAgain == PressAgain.Stop) { RaiseChanged(); return; }
            }
            var track = _start(item.File!, item.Volume);
            if (!_sounds.TryGetValue(item.Id, out var list)) _sounds[item.Id] = list = new();
            list.Add(track);
            track.Finished += t =>
            {
                lock (_gate) list.Remove(t);
                if (t.Error != null) Problem?.Invoke($"\"{item.Title}\": {t.Error}");
                RaiseChanged();
            };
        }
        RaiseChanged();
    }

    /// <summary>What a click or a shortcut on any item does.</summary>
    public Task PressAsync(LibraryItem item, IReadOnlyList<LibraryItem>? context = null, string? playlistId = null)
    {
        if (item.Kind == ItemKind.Sound && playlistId == null) { PressSound(item); return Task.CompletedTask; }
        if (Now is { } now && now.ItemId == item.Id && now.PlaylistId == playlistId && (_music != null || _remoteActive))
        {
            if (item.PressAgain == PressAgain.Restart && now.Playing) return SeekAsync(TimeSpan.Zero);
            return PlayPauseAsync();
        }
        var list = context ?? new[] { item };
        int index = 0;
        for (int i = 0; i < list.Count; i++) if (list[i].Id == item.Id) { index = i; break; }
        return PlayListAsync(list, index, playlistId);
    }

    public void SetVolume(LibraryItem item)
    {
        lock (_gate)
        {
            if (_sounds.TryGetValue(item.Id, out var l)) foreach (var t in l) t.Volume = item.Volume;
            if (_music != null && Now?.ItemId == item.Id) _music.Volume = item.Volume;
        }
    }

    // ---- Music --------------------------------------------------------------------------------

    /// <param name="index">First song, or -1 to let shuffle choose.</param>
    public Task PlayListAsync(IReadOnlyList<LibraryItem> items, int index, string? playlistId)
    {
        if (items.Count == 0) { Problem?.Invoke("This playlist is empty."); return Task.CompletedTask; }
        lock (_gate)
        {
            _failures = 0;
            Queue.Set(items, index);
        }
        return PlayAsync(Queue.Current!, playlistId);
    }

    public async Task PlayPlaylistAsync(Playlist playlist, IReadOnlyList<LibraryItem> items)
    {
        if (Now?.PlaylistId == playlist.Id && (_music != null || _remoteActive)) { await PlayPauseAsync(); return; }
        if (playlist.SpotifyUri != null) { await PlaySpotifyContextAsync(playlist.SpotifyUri, null, playlist.Shuffle, playlist.Name, playlist.ImageUrl, playlist.Id); return; }
        if (playlist.Shuffle) Queue.SetShuffle(true);
        await PlayListAsync(items, playlist.Shuffle ? -1 : 0, playlist.Id);
    }

    /// <summary>Hands a whole Spotify playlist or album to Spotify, which then moves through it by itself.</summary>
    public async Task PlaySpotifyContextAsync(string contextUri, string? startUri, bool shuffle, string name, string? image, string? playlistId)
    {
        int turn = StopMusicOnly();
        SetNow(new NowPlaying(name, "Spotify", image, true, true, null, playlistId ?? contextUri));
        await RemoteStart(turn, _spotify, true, null, () => _spotify.PlayContextAsync(contextUri, startUri, shuffle));
    }

    /// <summary>Plays a run of Spotify songs, for example from Liked songs.</summary>
    public async Task PlaySpotifyTracksAsync(IReadOnlyList<string> uris, string title, string? artist, string? image, string listId)
    {
        int turn = StopMusicOnly();
        SetNow(new NowPlaying(title, artist, image, true, true, null, listId));
        await RemoteStart(turn, _spotify, true, null, () => _spotify.PlayTracksAsync(uris));
    }

    private async Task PlayAsync(LibraryItem item, string? playlistId)
    {
        int turn = StopMusicOnly();
        if (item.IsLive)
        {
            bool tube = item.Kind == ItemKind.YouTube;
            var player = tube ? _youTube ?? throw new InvalidOperationException("No YouTube player") : _spotify;
            SetNow(new NowPlaying(item.Title, item.Artist, item.ImageUrl, true, !tube, item.Id, playlistId, tube));
            await RemoteStart(turn, player, false, item.LiveUri, () => player.PlayTracksAsync(new[] { item.LiveUri! }));
            return;
        }
        if (item.FileMissing)
        {
            Problem?.Invoke($"\"{item.Title}\" was moved or deleted.");
            await SkipBroken(turn, playlistId);
            return;
        }
        lock (_gate)
        {
            if (turn != _turn) return;
            var track = _start(item.File!, item.Volume);
            _music = track;
            track.Finished += async t =>
            {
                lock (_gate) { if (_music != t) return; _music = null; }
                if (t.Error != null) { Problem?.Invoke($"\"{item.Title}\": {t.Error}"); await SkipBroken(turn, playlistId); return; }
                _failures = 0;
                if (!t.StoppedByUser) await AdvanceAsync(turn, playlistId);
            };
        }
        SetNow(new NowPlaying(item.Title, item.Artist, item.ImageUrl, true, false, item.Id, playlistId));
    }

    private async Task SkipBroken(int turn, string? playlistId)
    {
        if (++_failures >= Math.Max(1, Math.Min(Queue.Count, 10))) { if (turn == _turn) SetNow(null); return; } // never loop over broken files
        await AdvanceAsync(turn, playlistId);
    }

    private async Task AdvanceAsync(int turn, string? playlistId)
    {
        LibraryItem? next;
        lock (_gate)
        {
            if (turn != _turn) return;
            next = Queue.Next(true);
        }
        if (next == null) { SetNow(null); return; }
        await PlayAsync(next, playlistId);
    }

    public async Task PlayPauseAsync()
    {
        if (_music is { } m)
        {
            bool playing = Now is { Playing: true };
            if (playing) m.Pause(); else m.Resume();
            SetPlaying(!playing);
            return;
        }
        if (!_remoteActive) return;
        bool wasPlaying = _remotePlaying;
        FreezeRemote(!wasPlaying);
        SetPlaying(!wasPlaying);
        await Remote(() => wasPlaying ? _remote.PauseAsync() : _remote.ResumeAsync());
    }

    public async Task NextAsync()
    {
        if (_remoteActive && _remoteWholeContext) { await Remote(_remote.NextAsync); _nextPoll = Environment.TickCount64 + 400; return; }
        LibraryItem? next;
        var id = Now?.PlaylistId;
        lock (_gate) next = Queue.Next(false);
        if (next == null) await StopMusicAsync(); else await PlayAsync(next, id);
    }

    public async Task PreviousAsync()
    {
        if (Progress.Position > TimeSpan.FromSeconds(4)) { await SeekAsync(TimeSpan.Zero); return; }
        if (_remoteActive && _remoteWholeContext) { await Remote(_remote.PreviousAsync); _nextPoll = Environment.TickCount64 + 400; return; }
        LibraryItem? previous;
        lock (_gate) previous = Queue.Previous();
        if (previous != null) await PlayAsync(previous, Now?.PlaylistId);
    }

    public async Task SeekAsync(TimeSpan position)
    {
        if (_music is { } m) { m.Seek(position); return; }
        if (!_remoteActive) return;
        _remotePosition = position;
        _remoteStamp = Environment.TickCount64;
        await Remote(() => _remote.SeekAsync(position));
    }

    public async Task StopMusicAsync()
    {
        bool pauseRemote = _remoteActive && _remotePlaying;
        StopMusicOnly();
        SetNow(null);
        if (pauseRemote) await Remote(_remote.PauseAsync);
    }

    /// <summary>Silence, right now.</summary>
    public Task StopEverythingAsync()
    {
        lock (_gate)
        {
            foreach (var list in _sounds.Values) { foreach (var t in list.ToArray()) t.Stop(); list.Clear(); }
        }
        return StopMusicAsync();
    }

    private int StopMusicOnly()
    {
        ITrack? old;
        bool pause;
        int turn;
        lock (_gate)
        {
            turn = ++_turn;
            old = _music;
            _music = null;
            pause = _remoteActive && _remotePlaying;
            _remoteActive = false;
        }
        old?.Stop();
        _remote.Interrupt();
        if (pause) _pauseBeforeNext = _remote;
        return turn;
    }
    private IRemotePlayer? _pauseBeforeNext;

    // ---- Spotify ------------------------------------------------------------------------------

    private async Task RemoteStart(int turn, IRemotePlayer player, bool wholeContext, string? uri, Func<Task> start)
    {
        if (_pauseBeforeNext is { } other && other != player) { _pauseBeforeNext = null; await Remote(other.PauseAsync); }
        lock (_gate)
        {
            if (turn != _turn) return;
            _remote = player;
            _remoteActive = true;
            _remoteWholeContext = wholeContext;
            _remoteUri = uri;
            _remoteSeen = false;
            _remotePlaying = true;
            _remotePosition = _remoteDuration = TimeSpan.Zero;
            _remoteStamp = Environment.TickCount64;
            _graceUntil = Environment.TickCount64 + 6000;
            _pauseBeforeNext = null;
        }
        if (!await Remote(start) && turn == _turn)
        {
            lock (_gate) _remoteActive = false;
            if (_songOnly) { await SkipBroken(turn, Now?.PlaylistId); return; }
            SetNow(null);
        }
        else if (turn == _turn) _failures = 0;
        _nextPoll = Environment.TickCount64 + 700;
    }

    private bool _songOnly;

    /// <summary>The player knows something new; do not wait for the next regular question.</summary>
    public void PollSoon() => _nextPoll = 0;

    private async Task<bool> Remote(Func<Task> action)
    {
        int turn = _turn;
        await _remoteLock.WaitAsync();
        try { await action(); return true; }
        catch (Exception ex) when (ex is PlayerException or HttpRequestException or OperationCanceledException)
        {
            _songOnly = ex is PlayerException { SongOnly: true };
            if (turn == _turn) Problem?.Invoke(ex is PlayerException ? ex.Message : $"{_remote.Name} could not be reached. Check your internet connection.");
            return false;
        }
        finally { _remoteLock.Release(); }
    }

    /// <summary>Call a few times per second. Keeps up with Spotify while asking it as rarely as possible.</summary>
    public async Task TickAsync()
    {
        if (_pauseBeforeNext is { } quiet && _music != null) { _pauseBeforeNext = null; await Remote(quiet.PauseAsync); }
        if (!_remoteActive || Environment.TickCount64 < _nextPoll) return;
        _nextPoll = Environment.TickCount64 + 60000; // no second question while one is on its way
        int turn = _turn;
        RemoteState? s;
        try { s = await _remote.GetStateAsync(); }
        catch (Exception ex) when (ex is PlayerException or HttpRequestException or OperationCanceledException)
        {
            _nextPoll = Environment.TickCount64 + Math.Max(10000, (ex as Spotify.SpotifyException)?.RetryAfter?.TotalMilliseconds is { } ms ? (long)ms : 0);
            return;
        }
        if (turn != _turn || !_remoteActive) return;
        bool grace = Environment.TickCount64 < _graceUntil && !_remoteSeen;
        if (s == null) { _nextPoll = Environment.TickCount64 + (grace ? 1000 : 5000); return; }

        bool ours = _remoteWholeContext || s.Uri == _remoteUri || _remoteSeen && s.Uri == null;
        if (!_remoteWholeContext)
        {
            if (ours && s.Playing) _remoteSeen = true;
            bool finished = _remoteSeen && (!ours || (!s.Playing && _remotePlaying && s.Position < TimeSpan.FromSeconds(1)));
            if (finished)
            {
                if (s.Playing) await Remote(_remote.PauseAsync); // Spotify wandered on to a song of its own
                if (turn != _turn) return;
                lock (_gate) _remoteActive = false;
                await AdvanceAsync(turn, Now?.PlaylistId);
                return;
            }
            if (!ours) { _nextPoll = Environment.TickCount64 + 1000; return; }
        }
        else if (s.Playing) _remoteSeen = true;
        if (grace && !s.Playing) { _nextPoll = Environment.TickCount64 + 1000; return; }

        lock (_gate)
        {
            _remotePosition = s.Position;
            _remoteDuration = s.Duration;
            _remotePlaying = s.Playing;
            _remoteStamp = Environment.TickCount64;
        }
        var left = s.Duration - s.Position;
        _nextPoll = Environment.TickCount64 + (s.Playing && left < TimeSpan.FromSeconds(5) ? Math.Max(300, (long)left.TotalMilliseconds + 300) : 5000);
        if (Now is { } now) SetNow(now with { Title = s.Title == "" ? now.Title : s.Title, Artist = s.Title == "" ? now.Artist : s.Artist, ImageUrl = s.ImageUrl ?? now.ImageUrl, Playing = s.Playing });
    }

    private void FreezeRemote(bool playing)
    {
        lock (_gate)
        {
            _remotePosition = Progress.Position;
            _remoteStamp = Environment.TickCount64;
            _remotePlaying = playing;
            _nextPoll = Environment.TickCount64 + 1500;
        }
    }

    private void SetPlaying(bool playing) { if (Now != null) SetNow(Now with { Playing = playing }); }

    private void SetNow(NowPlaying? now)
    {
        if (Now == now) return;
        Now = now;
        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke();
}
