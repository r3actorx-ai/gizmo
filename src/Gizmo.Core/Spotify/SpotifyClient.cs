using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Gizmo.Core.Playback;

namespace Gizmo.Core.Spotify;

public sealed record SpotifyTrack(string Uri, string Title, string Artist, string? ImageUrl, double DurationSeconds);
public sealed record SpotifyList(string Uri, string Name, string Owner, string? ImageUrl, int Count);
public sealed record SpotifyPage(List<SpotifyTrack> Tracks, int Total, int NextOffset);

/// <summary>Reads playlists and controls the Spotify app on this PC.</summary>
public sealed class SpotifyClient(HttpClient http, SpotifyAuth auth, Func<Task>? launchSpotify = null, Func<TimeSpan, Task>? wait = null) : IRemotePlayer
{
    private const string Api = "https://api.spotify.com/v1";
    private readonly Func<TimeSpan, Task> _wait = wait ?? Task.Delay;
    private DateTime _quietUntil;
    private string? _device;

    // ---- Reading ------------------------------------------------------------------------------

    public async Task<string> ProfileNameAsync()
    {
        var me = await GetAsync("/me") ?? throw Empty();
        return Str(me, "display_name") ?? "Spotify";
    }

    public async Task<List<SpotifyList>> PlaylistsAsync()
    {
        var all = new List<SpotifyList>();
        for (int offset = 0; ; offset += 50)
        {
            var page = await GetAsync($"/me/playlists?limit=50&offset={offset}") ?? throw Empty();
            foreach (var p in page.GetProperty("items").EnumerateArray())
                if (p.ValueKind == JsonValueKind.Object) all.Add(ReadList(p));
            if (Str(page, "next") == null || all.Count >= 1000) return all;
        }
    }

    public Task<SpotifyPage> LikedAsync(int offset) => PageAsync($"/me/tracks?limit=50&offset={offset}", offset, null);

    /// <summary>Songs of a playlist or album, 50 at a time.</summary>
    public async Task<SpotifyPage> TracksAsync(string uri, int offset)
    {
        var (kind, id) = Split(uri);
        if (kind != "album") return await PageAsync($"/playlists/{id}/items?limit=50&offset={offset}", offset, null);
        var album = await GetAsync($"/albums/{id}") ?? throw Empty();
        return await PageAsync($"/albums/{id}/tracks?limit=50&offset={offset}", offset, Image(album));
    }

    public async Task<SpotifyTrack> TrackAsync(string uri) =>
        ReadTrack(await GetAsync("/tracks/" + Split(uri).Id) ?? throw Empty(), null) ?? throw new SpotifyException("Spotify does not have this song.");

    public async Task<SpotifyList> ListAsync(string uri)
    {
        var (kind, id) = Split(uri);
        return ReadList(await GetAsync(kind == "album" ? $"/albums/{id}" : $"/playlists/{id}") ?? throw Empty());
    }

    private async Task<SpotifyPage> PageAsync(string path, int offset, string? image)
    {
        var page = await GetAsync(path) ?? throw Empty();
        var tracks = new List<SpotifyTrack>();
        int seen = 0;
        foreach (var row in page.GetProperty("items").EnumerateArray())
        {
            seen++;
            var t = Obj(row, "item") ?? Obj(row, "track") ?? (row.TryGetProperty("uri", out _) ? row : null);
            if (t is { } found && ReadTrack(found, image) is { } track) tracks.Add(track); // removed songs and podcasts are left out
        }
        int total = page.TryGetProperty("total", out var n) ? n.GetInt32() : tracks.Count;
        return new SpotifyPage(tracks, total, seen == 0 || Str(page, "next") == null ? -1 : offset + seen);
    }

    private static SpotifyTrack? ReadTrack(JsonElement t, string? image)
    {
        var uri = Str(t, "uri");
        if (uri == null || !uri.StartsWith("spotify:track:")) return null;
        return new SpotifyTrack(uri, Str(t, "name") ?? "Untitled", Artists(t), (Obj(t, "album") is { } a ? Image(a) : null) ?? image,
            t.TryGetProperty("duration_ms", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() / 1000 : 0);
    }

    private static SpotifyList ReadList(JsonElement p) => new(Str(p, "uri") ?? "", Str(p, "name") ?? "Playlist",
        Obj(p, "owner") is { } o ? Str(o, "display_name") ?? "" : Artists(p), Image(p),
        (Obj(p, "items") ?? Obj(p, "tracks")) is { } t && t.TryGetProperty("total", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0);

    private static (string Kind, string Id) Split(string uri) => uri.Split(':') is [_, var kind, var id] ? (kind, id) : throw new SpotifyException("That is not a Spotify link.");
    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static JsonElement? Obj(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
    private static string Artists(JsonElement t) => t.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array
        ? string.Join(", ", a.EnumerateArray().Select(x => Str(x, "name")).Where(x => x != null)) : "";

    private static string? Image(JsonElement e)
    {
        if (!e.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array) return null;
        var all = images.EnumerateArray().Select(i => (Url: Str(i, "url"), Width: i.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 300)).Where(i => i.Url != null).ToList();
        return all.Where(i => i.Width >= 150).OrderBy(i => i.Width).FirstOrDefault().Url ?? all.FirstOrDefault().Url;
    }

    // ---- Playing ------------------------------------------------------------------------------

    public Task PlayTracksAsync(IReadOnlyList<string> uris) => PlayAsync(new { uris = uris.Take(100).ToArray() });

    public async Task PlayContextAsync(string contextUri, string? startUri, bool shuffle)
    {
        await PlayAsync(startUri == null ? new { context_uri = contextUri } : new { context_uri = contextUri, offset = new { uri = startUri } });
        try { await SendAsync(HttpMethod.Put, $"/me/player/shuffle?state={(shuffle ? "true" : "false")}"); }
        catch (SpotifyException ex) when (ex.Status is 403 or 404) { /* playing in the old order is fine */ }
    }

    private async Task PlayAsync(object body)
    {
        _device ??= await FindDeviceAsync();
        try { await SendAsync(HttpMethod.Put, "/me/player/play?device_id=" + Uri.EscapeDataString(_device), body); }
        catch (SpotifyException ex) when (ex.Status == 404)
        {
            _device = await FindDeviceAsync(); // Spotify was closed or restarted since last time
            await SendAsync(HttpMethod.Put, "/me/player/play?device_id=" + Uri.EscapeDataString(_device), body);
        }
    }

    private async Task<string> FindDeviceAsync()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var devices = (await GetAsync("/me/player/devices"))?.GetProperty("devices").EnumerateArray()
                .Where(d => Str(d, "type") == "Computer" && Str(d, "id") != null).ToList() ?? new();
            var mine = devices.FirstOrDefault(d => string.Equals(Str(d, "name"), Environment.MachineName, StringComparison.OrdinalIgnoreCase));
            if (mine.ValueKind == JsonValueKind.Object) return Str(mine, "id")!;
            if (attempt >= 3 && devices.Count == 1) return Str(devices[0], "id")!; // renamed PC
            if (attempt == 0) await (launchSpotify ?? LaunchAsync)();
            await _wait(TimeSpan.FromSeconds(2));
        }
        throw new SpotifyException("The Spotify app did not answer. Open Spotify on this PC, play any song once, then try again.", 404);
    }

    private static Task LaunchAsync()
    {
        if (Process.GetProcessesByName("Spotify").Length > 0) return Task.CompletedTask;
        try { Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized }); }
        catch (System.ComponentModel.Win32Exception) { throw new SpotifyException("The Spotify app is not installed on this PC. Gizmo plays Spotify through it."); }
        return Task.CompletedTask;
    }

    public Task PauseAsync() => SendAsync(HttpMethod.Put, "/me/player/pause");
    public Task ResumeAsync() => SendAsync(HttpMethod.Put, "/me/player/play");
    public Task NextAsync() => SendAsync(HttpMethod.Post, "/me/player/next");
    public Task PreviousAsync() => SendAsync(HttpMethod.Post, "/me/player/previous");
    public Task SeekAsync(TimeSpan position) => SendAsync(HttpMethod.Put, $"/me/player/seek?position_ms={(long)position.TotalMilliseconds}");

    public async Task<RemoteState?> GetStateAsync()
    {
        if (await GetAsync("/me/player") is not { } s) return null;
        bool playing = s.TryGetProperty("is_playing", out var p) && p.ValueKind == JsonValueKind.True;
        var at = TimeSpan.FromMilliseconds(s.TryGetProperty("progress_ms", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetDouble() : 0);
        if (Obj(s, "item") is not { } item) return new RemoteState(playing, null, "Spotify", "", null, at, TimeSpan.Zero);
        var t = ReadTrack(item, null);
        return new RemoteState(playing, t?.Uri ?? Str(item, "uri"), t?.Title ?? Str(item, "name") ?? "Spotify", t?.Artist ?? "", t?.ImageUrl, at, TimeSpan.FromSeconds(t?.DurationSeconds ?? 0));
    }

    // ---- Talking to Spotify -------------------------------------------------------------------

    private static SpotifyException Empty() => new("Spotify sent an empty answer. Try again.");
    private Task<JsonElement?> GetAsync(string path) => SendAsync(HttpMethod.Get, path);

    private async Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body = null)
    {
        if (_quietUntil > DateTime.UtcNow) throw Busy(_quietUntil - DateTime.UtcNow);
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, Api + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await auth.AccessTokenAsync(attempt > 0));
            if (body != null) request.Content = JsonContent.Create(body);
            else if (method != HttpMethod.Get) request.Content = new ByteArrayContent(Array.Empty<byte>());
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode)
            {
                if (string.IsNullOrWhiteSpace(text) || response.StatusCode == HttpStatusCode.NoContent) return null;
                try { using var doc = JsonDocument.Parse(text); return doc.RootElement.Clone(); }
                catch (JsonException) { return null; } // player commands sometimes answer with plain text
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) continue;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var pause = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
                _quietUntil = DateTime.UtcNow + pause;
                throw Busy(pause);
            }
            throw Explain((int)response.StatusCode, text);
        }
    }

    private static SpotifyException Busy(TimeSpan t) => new(
        $"Spotify is asking Gizmo to slow down. Try again in {(t.TotalMinutes < 1.5 ? "a minute" : t.TotalHours < 1.5 ? $"{Math.Ceiling(t.TotalMinutes)} minutes" : $"{Math.Ceiling(t.TotalHours)} hours")}.", 429, t);

    private static SpotifyException Explain(int status, string body)
    {
        bool Has(string s) => body.Contains(s, StringComparison.OrdinalIgnoreCase);
        var message = status switch
        {
            401 => "Your Spotify link has expired. Link it again in the Spotify tab.",
            403 when Has("PREMIUM") => "Playing from Gizmo needs Spotify Premium.",
            403 when Has("registered") || Has("allowlist") || Has("developer.spotify.com") => "This Spotify account is not on the list for this Client ID. Its owner can add you under User Management.",
            403 when Has("Restriction") => "Spotify cannot do that right now.",
            403 => "Spotify did not allow that.",
            404 when Has("NO_ACTIVE_DEVICE") || Has("device") => "Spotify is not running on this PC.",
            404 => "Spotify could not find that. It may be private or removed.",
            >= 500 => "Spotify has a problem at the moment. Try again shortly.",
            _ => "Spotify did not accept that.",
        };
        return new SpotifyException(message, status);
    }
}
