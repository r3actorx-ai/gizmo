using Gizmo.Core.Downloads;
using Gizmo.Core.Library;

namespace Gizmo.Tests;

public sealed class DownloadTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gizmo-test").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw", LinkService.YouTube, LinkKind.Single)]
    [InlineData("https://youtu.be/jNQXAC9IVRw?si=abc", LinkService.YouTube, LinkKind.Single)]
    [InlineData("youtube.com/shorts/jNQXAC9IVRw", LinkService.YouTube, LinkKind.Single)]
    [InlineData("https://music.youtube.com/watch?v=jNQXAC9IVRw&list=RDAMVMjNQXAC9IVRw", LinkService.YouTube, LinkKind.Single)] // endless mix
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=WL", LinkService.YouTube, LinkKind.Single)] // private list
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=PLabc123&index=4", LinkService.YouTube, LinkKind.SingleInPlaylist)]
    [InlineData("https://youtu.be/jNQXAC9IVRw?list=PLabc123", LinkService.YouTube, LinkKind.SingleInPlaylist)]
    [InlineData("https://www.youtube.com/playlist?list=PLabc123", LinkService.YouTube, LinkKind.Playlist)]
    [InlineData("https://www.youtube.com/playlist?list=LL", LinkService.YouTube, LinkKind.Unsupported)]
    [InlineData("https://www.youtube.com/@somebody", LinkService.YouTube, LinkKind.Unsupported)]
    [InlineData("https://soundcloud.com/a/song", LinkService.SoundCloud, LinkKind.Single)]
    [InlineData("https://soundcloud.com/a/sets/mix", LinkService.SoundCloud, LinkKind.Playlist)]
    [InlineData("https://soundcloud.com/a/song?in=b/sets/mix", LinkService.SoundCloud, LinkKind.SingleInPlaylist)]
    [InlineData("https://on.soundcloud.com/AbCd", LinkService.SoundCloud, LinkKind.ShortLink)]
    [InlineData("https://soundcloud.com/a/likes", LinkService.SoundCloud, LinkKind.Unsupported)]
    [InlineData("https://www.tiktok.com/@a/video/123", LinkService.TikTok, LinkKind.Single)]
    [InlineData("https://vm.tiktok.com/ZMabc/", LinkService.TikTok, LinkKind.Single)]
    [InlineData("https://www.tiktok.com/@a", LinkService.TikTok, LinkKind.Unsupported)]
    [InlineData("https://www.instagram.com/reel/Cabc/?igsh=x", LinkService.Instagram, LinkKind.Single)]
    [InlineData("https://www.instagram.com/someone/reel/Cabc/", LinkService.Instagram, LinkKind.Single)]
    [InlineData("https://www.instagram.com/someone/", LinkService.Instagram, LinkKind.Unsupported)]
    [InlineData("https://open.spotify.com/track/4iV5W9uYEdYUVa79Axb7Rh?si=1", LinkService.Spotify, LinkKind.Single)]
    [InlineData("https://open.spotify.com/intl-de/album/4iV5W9uYEdYUVa79Axb7Rh", LinkService.Spotify, LinkKind.Playlist)]
    [InlineData("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M", LinkService.Spotify, LinkKind.Playlist)]
    [InlineData("https://open.spotify.com/artist/4iV5W9uYEdYUVa79Axb7Rh", LinkService.Spotify, LinkKind.Unsupported)]
    [InlineData("https://spotify.link/abc", LinkService.Spotify, LinkKind.ShortLink)]
    [InlineData("https://notyoutube.com/watch?v=jNQXAC9IVRw", LinkService.Other, LinkKind.Single)]
    public void Links_are_sorted(string text, LinkService service, LinkKind kind)
    {
        var p = LinkParser.Parse(text)!;
        Assert.Equal((service, kind), (p.Service, p.Kind));
        Assert.Equal(kind == LinkKind.Unsupported, p.Problem != null);
        Assert.Equal(kind == LinkKind.SingleInPlaylist, p.PlaylistUrl != null);
    }

    [Theory]
    [InlineData("")] [InlineData("hello there")] [InlineData("file:///c:/x")] [InlineData("javascript:alert(1)")] [InlineData("--exec calc")]
    public void Other_text_is_not_a_link(string text) => Assert.Null(LinkParser.Parse(text));

    [Fact]
    public void A_song_in_a_playlist_keeps_only_the_song_in_its_link() =>
        Assert.Equal("https://www.youtube.com/watch?v=jNQXAC9IVRw", LinkParser.Parse("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=PLabc123")!.Url);

    [Fact]
    public void Spotify_links_become_uris() =>
        Assert.Equal("spotify:playlist:37i9dQZF1DXcBWIGoYBM5M", LinkParser.Parse("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=9")!.SpotifyUri);

    [Theory]
    [InlineData("GZP|50|200|NA|NA|NA", 0.25)]
    [InlineData("GZP|50|NA|100.5|NA|NA", 0.4975)]
    [InlineData("GZP|50|60|NA|3|12", 0.25)]
    [InlineData("GZP|50|NA|NA|NA|NA", null)]
    public void Progress_is_read(string line, double? expected)
    {
        var got = Downloader.ReadProgress(line);
        if (expected == null) Assert.Null(got); else Assert.Equal(expected.Value, got!.Value, 3);
    }

    [Fact]
    public void Checksums_are_found_for_the_right_file()
    {
        string a = new('a', 64), b = new('b', 64);
        Assert.Equal(b, ToolManager.FindHash($"{a}  yt-dlp\n{b}  yt-dlp.exe\n", "yt-dlp.exe"));
        Assert.Equal(a, ToolManager.FindHash($"Algorithm : SHA256\r\nHash      : {a}\r\nPath : D:\\deno.zip", "deno.zip"));
        Assert.Null(ToolManager.FindHash($"{a}  one\n{b}  two\n", "three"));
    }

    private sealed class FakeGitHub(byte[] exe, string hash) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            var url = r.RequestUri!.ToString();
            var reply = new HttpResponseMessage { RequestMessage = r };
            if (url.EndsWith("/latest")) reply.RequestMessage = new HttpRequestMessage(HttpMethod.Head, "https://github.com/x/y/releases/tag/v1");
            else if (url.Contains("SUMS")) reply.Content = new StringContent($"{hash}  yt-dlp.exe");
            else reply.Content = new ByteArrayContent(exe);
            return Task.FromResult(reply);
        }
    }

    [Fact]
    public async Task A_tool_with_the_wrong_checksum_is_never_installed()
    {
        var tools = new ToolManager(new HttpClient(new FakeGitHub(new byte[] { 1, 2, 3 }, new string('a', 64))), _dir);
        var ex = await Assert.ThrowsAsync<ToolException>(() => tools.EnsureAsync(false));
        Assert.Contains("checksum", ex.Message);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    private sealed class FakeSite(string dir, Func<string, Exception?> fail, Func<string, int>? delay = null) : IDownloader
    {
        public int Asked;
        public Task<RemotePlaylist?> ListAsync(string url, CancellationToken cancel) => Task.FromResult<RemotePlaylist?>(null);
        public async Task<DownloadedSong> FetchAsync(string url, string folder, Action<DownloadStage, double> progress, CancellationToken cancel)
        {
            Interlocked.Increment(ref Asked);
            await Task.Delay(delay?.Invoke(url) ?? 5, cancel);
            if (fail(url) is { } ex) throw ex;
            var file = Path.Combine(dir, Guid.NewGuid() + ".mp3");
            File.WriteAllText(file, "x");
            return new DownloadedSong(file, "Song " + url[^1], null, null, 10);
        }
    }

    private static RemotePlaylist List(int n) => new("List", null, Enumerable.Range(0, n).Select(i => new RemoteEntry($"https://x.test/{(char)('A' + i)}", $"T{i}", 1)).ToList());

    [Fact]
    public async Task A_playlist_keeps_its_order_and_names_what_was_skipped()
    {
        var lib = new SoundLibrary(Path.Combine(_dir, "l.json"));
        var site = new FakeSite(_dir, u => u.EndsWith('C') ? new DownloadException(FailureKind.Unavailable, "gone") : null, u => u.EndsWith('A') ? 120 : 5);
        var o = await new DownloadManager(site, lib, () => _dir).DownloadPlaylistAsync(List(5), "https://x.test/list", new Playlist());
        Assert.Equal(new[] { "Song A", "Song B", "Song D", "Song E" }, lib.ItemsOf(o.Playlist).Select(i => i.Title));
        Assert.Equal(new[] { "T2" }, o.Skipped);
        Assert.Null(o.Reason);
    }

    [Fact]
    public async Task A_site_that_refuses_is_not_asked_for_every_song()
    {
        var lib = new SoundLibrary(Path.Combine(_dir, "l.json"));
        var site = new FakeSite(_dir, _ => new DownloadException(FailureKind.SiteRefused, "not now"));
        var o = await new DownloadManager(site, lib, () => _dir).DownloadPlaylistAsync(List(20), "https://x.test/list", new Playlist());
        Assert.InRange(site.Asked, 3, 5);
        Assert.Equal("not now", o.Reason);
        Assert.Equal(20, o.Skipped.Count);
    }

    [Fact]
    public async Task The_same_song_is_not_downloaded_twice()
    {
        var lib = new SoundLibrary(Path.Combine(_dir, "l.json"));
        var site = new FakeSite(_dir, _ => null);
        var m = new DownloadManager(site, lib, () => _dir);
        var a = await m.DownloadAsync("https://x.test/A", "a");
        var b = await m.DownloadAsync("https://x.test/A", "a");
        Assert.Equal(1, site.Asked);
        Assert.Same(a.Item, b.Item);
        File.Delete(a.Item!.File!);
        await m.DownloadAsync("https://x.test/A", "a");
        Assert.Equal(2, site.Asked); // the file is gone, so fetching again is right
    }

    [Fact]
    public async Task Cancelling_stops_a_download()
    {
        var lib = new SoundLibrary(Path.Combine(_dir, "l.json"));
        var m = new DownloadManager(new FakeSite(_dir, _ => null, _ => 5000), lib, () => _dir);
        m.JobAdded += j => Task.Delay(50).ContinueWith(_ => DownloadManager.Cancel(j));
        Assert.Equal(JobState.Cancelled, (await m.DownloadAsync("https://x.test/A", "a")).State);
        Assert.Empty(lib.Items);
    }

    [Theory]
    [InlineData("ERROR: [youtube] x: Sign in to confirm you’re not a bot.", FailureKind.SiteRefused)]
    [InlineData("ERROR: Could not resolve host: www.tiktok.com", FailureKind.Network)]
    [InlineData("ERROR: [youtube] x: This video is unavailable", FailureKind.Unavailable)]
    [InlineData("ERROR: [youtube] x: Private video. Sign in", FailureKind.NeedsAccount)]
    [InlineData("ERROR: something new", FailureKind.Unknown)]
    public void Failures_are_understood(string output, FailureKind kind) => Assert.Equal(kind, DownloadErrors.Explain(output).Kind);
}
