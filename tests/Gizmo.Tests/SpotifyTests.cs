using System.Net;
using System.Net.Sockets;
using System.Text;
using Gizmo.Core.Spotify;

namespace Gizmo.Tests;

public sealed class SpotifyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gizmo-test").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private const string Id = "0123456789abcdef0123456789abcdef";

    private sealed class Server : HttpMessageHandler
    {
        public readonly List<string> Log = new();
        public Func<HttpRequestMessage, string, (int, string)?> Answer = (_, _) => null;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(c);
            var url = r.RequestUri!.PathAndQuery;
            Log.Add($"{r.Method} {url} {body}");
            var (status, text) = Answer(r, url) ?? (url == "/api/token" ? (200, "{\"access_token\":\"A\",\"refresh_token\":\"R\",\"expires_in\":3600}") : (204, ""));
            var reply = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text) };
            if (status == 429) reply.Headers.Add("Retry-After", "120");
            return reply;
        }
    }

    [Fact]
    public void Pkce_challenge_matches_the_standards_example() =>
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", SpotifyAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Theory]
    [InlineData(Id, true)] [InlineData(" " + Id + " ", true)] [InlineData("abc", false)] [InlineData(null, false)]
    public void Client_ids_are_checked(string? s, bool ok) => Assert.Equal(ok, SpotifyAuth.IsClientId(s));

    private static async Task<string> Browser(string url)
    {
        using var http = new HttpClient();
        using var r = await http.GetAsync(url);
        return await r.Content.ReadAsStringAsync();
    }

    private async Task<(SpotifyAuth Auth, Server Server)> Linked()
    {
        var server = new Server();
        var auth = new SpotifyAuth(new HttpClient(server), Path.Combine(_dir, "t"));
        await auth.LinkAsync(Id, url =>
        {
            var q = url.Split('?')[1].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            _ = Task.Run(async () =>
            {
                Assert.Contains("does not belong", await Browser($"{q["redirect_uri"]}?code=evil&state=wrong"));
                Assert.Contains("is linked", await Browser($"{q["redirect_uri"]}?code=C&state={q["state"]}"));
            });
        }, new CancellationTokenSource(10000).Token);
        return (auth, server);
    }

    [Fact]
    public async Task Linking_ignores_forged_answers_and_survives_a_restart_encrypted()
    {
        var (auth, server) = await Linked();
        Assert.Contains("code=C&", server.Log[0]);
        Assert.Contains("code_verifier=", server.Log[0]);
        Assert.DoesNotContain("refresh", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_dir, "t"))), StringComparison.OrdinalIgnoreCase);
        var again = new SpotifyAuth(new HttpClient(server), Path.Combine(_dir, "t"));
        Assert.True(again.Linked);
        Assert.Equal("A", await again.AccessTokenAsync());
        auth.Unlink();
        Assert.False(new SpotifyAuth(new HttpClient(server), Path.Combine(_dir, "t")).Linked);
    }

    [Fact]
    public async Task Saying_no_in_the_browser_is_understood()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var wait = SpotifyAuth.WaitForCodeAsync(listener, "S", new CancellationTokenSource(5000).Token);
        await Browser($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback?error=access_denied&state=S");
        Assert.Contains("chose not", (await Assert.ThrowsAsync<SpotifyException>(() => wait)).Message);
    }

    [Fact]
    public async Task Playlist_songs_are_paged_and_odd_entries_left_out()
    {
        var (auth, server) = await Linked();
        server.Answer = (_, url) => url switch
        {
            "/v1/playlists/P/items?limit=50&offset=0" => (200, """
                {"total":52,"next":"more","items":[
                  {"item":{"uri":"spotify:track:1","name":"One","duration_ms":61000,"artists":[{"name":"A"},{"name":"B"}],"album":{"images":[{"url":"https://i.scdn.co/big","width":640},{"url":"https://i.scdn.co/mid","width":300},{"url":"https://i.scdn.co/small","width":64}]}}},
                  {"item":null},{"item":{"uri":"spotify:episode:9","name":"Podcast"}},
                  {"track":{"uri":"spotify:track:2","name":"Two","artists":[]}}]}
                """),
            "/v1/playlists/P/items?limit=50&offset=4" => (200, "{\"total\":52,\"next\":null,\"items\":[]}"),
            _ => null,
        };
        var client = new SpotifyClient(new HttpClient(server), auth);
        var page = await client.TracksAsync("spotify:playlist:P", 0);
        Assert.Equal(new[] { "One", "Two" }, page.Tracks.Select(t => t.Title));
        Assert.Equal(("A, B", "https://i.scdn.co/mid", 61.0), (page.Tracks[0].Artist, page.Tracks[0].ImageUrl, page.Tracks[0].DurationSeconds));
        Assert.Equal((52, 4), (page.Total, page.NextOffset));
        Assert.Equal(-1, (await client.TracksAsync("spotify:playlist:P", 4)).NextOffset);
    }

    [Fact]
    public async Task Playing_opens_spotify_when_needed_and_uses_this_pc()
    {
        var (auth, server) = await Linked();
        bool opened = false;
        server.Answer = (r, url) => url == "/v1/me/player/devices" ? (200, "{\"devices\":[{\"id\":\"phone\",\"type\":\"Smartphone\",\"name\":\"P\"}" +
            (opened ? $",{{\"id\":\"pc\",\"type\":\"Computer\",\"name\":\"{Environment.MachineName}\"}}" : "") + "]}") : null;
        var client = new SpotifyClient(new HttpClient(server), auth, () => { opened = true; return Task.CompletedTask; }, _ => Task.CompletedTask);
        await client.PlayTracksAsync(new[] { "spotify:track:1" });
        Assert.Equal("PUT /v1/me/player/play?device_id=pc {\"uris\":[\"spotify:track:1\"]}", server.Log[^1]);
    }

    [Theory]
    [InlineData(403, "{\"error\":{\"reason\":\"PREMIUM_REQUIRED\"}}", "Premium")]
    [InlineData(403, "User not registered in the Developer Dashboard", "User Management")]
    [InlineData(404, "{}", "private or removed")]
    [InlineData(503, "", "problem at the moment")]
    [InlineData(429, "{}", "2 minutes")]
    public async Task Spotify_problems_are_explained(int status, string body, string expected)
    {
        var (auth, server) = await Linked();
        server.Answer = (_, url) => url.StartsWith("/v1") ? (status, body) : null;
        var client = new SpotifyClient(new HttpClient(server), auth);
        Assert.Contains(expected, (await Assert.ThrowsAsync<SpotifyException>(() => client.PlaylistsAsync())).Message);
        int asked = server.Log.Count;
        if (status != 429) return;
        await Assert.ThrowsAsync<SpotifyException>(() => client.PlaylistsAsync());
        Assert.Equal(asked, server.Log.Count); // stays quiet for as long as Spotify asked
    }

    [Fact]
    public async Task An_expired_sign_in_is_renewed_once()
    {
        var (auth, server) = await Linked();
        int calls = 0;
        server.Answer = (_, url) => url == "/v1/me" ? (++calls == 1 ? (401, "") : (200, "{\"display_name\":\"Sam\"}")) : null;
        Assert.Equal("Sam", await new SpotifyClient(new HttpClient(server), auth).ProfileNameAsync());
        Assert.Contains(server.Log, l => l.Contains("grant_type=refresh_token"));
    }
}
