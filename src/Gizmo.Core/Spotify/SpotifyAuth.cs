using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gizmo.Core.Spotify;

/// <summary>Signs in through the browser (Authorization Code with PKCE). Gizmo never sees a password.</summary>
public sealed partial class SpotifyAuth(HttpClient http, string tokenFile)
{
    public const int Port = 43827;
    /// <summary>What people paste into their Spotify app settings.</summary>
    public static readonly string RedirectUri = $"http://127.0.0.1:{Port}/callback";
    public const string Scopes = "playlist-read-private playlist-read-collaborative user-library-read user-read-playback-state user-modify-playback-state user-read-currently-playing";

    private sealed record Tokens(string ClientId, string Access, string Refresh, DateTime Expires);
    private Tokens? _tokens = Load(tokenFile);
    private readonly SemaphoreSlim _refreshing = new(1, 1);

    [GeneratedRegex("^[0-9a-f]{32}$")] private static partial Regex ClientIdPattern();
    public static bool IsClientId(string? s) => s != null && ClientIdPattern().IsMatch(s.Trim());

    public bool Linked => _tokens != null;

    public async Task LinkAsync(string clientId, Action<string> openBrowser, CancellationToken cancel)
    {
        clientId = clientId.Trim();
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var listener = new TcpListener(IPAddress.Loopback, Port);
        try { listener.Start(); }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Loopback, 0); // Spotify accepts any port on this PC with PKCE
            listener.Start();
        }
        try
        {
            var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
            openBrowser(AuthorizeUrl(clientId, redirect, state, verifier));
            var code = await WaitForCodeAsync(listener, state, cancel);
            await ExchangeAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId, ["code_verifier"] = verifier,
            }, clientId, null);
        }
        finally { listener.Stop(); }
    }

    internal static string AuthorizeUrl(string clientId, string redirect, string state, string verifier) =>
        "https://accounts.spotify.com/authorize?response_type=code&client_id=" + Uri.EscapeDataString(clientId) + "&scope=" + Uri.EscapeDataString(Scopes) +
        "&redirect_uri=" + Uri.EscapeDataString(redirect) + "&state=" + state + "&code_challenge_method=S256&code_challenge=" + Challenge(verifier);

    internal static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken cancel)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(5)); // browsers open spare connections that never say anything
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(limit.Token);
                var target = line?.Split(' ') is ["GET", var t, ..] ? t : "";
                if (!target.StartsWith("/callback?")) { await ReplyAsync(stream, "404 Not Found", "", limit.Token); continue; }
                var query = target[10..].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                    .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]));
                bool genuine = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(query.GetValueOrDefault("state", "")), Encoding.UTF8.GetBytes(state));
                if (!genuine) { await ReplyAsync(stream, "400 Bad Request", Page("This sign-in does not belong to Gizmo", "Close this tab and try again from Gizmo."), limit.Token); continue; }
                if (query.TryGetValue("code", out var code))
                {
                    await ReplyAsync(stream, "200 OK", Page("Spotify is linked", "You can close this tab and go back to Gizmo."), limit.Token);
                    return code;
                }
                await ReplyAsync(stream, "200 OK", Page("Spotify was not linked", "You can close this tab and try again from Gizmo."), limit.Token);
                throw new SpotifyException(query.GetValueOrDefault("error") == "access_denied" ? "You chose not to link Spotify." : "Spotify refused the sign-in.");
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    private static async Task ReplyAsync(NetworkStream s, string status, string html, CancellationToken cancel)
    {
        var body = Encoding.UTF8.GetBytes(html);
        await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), cancel);
        await s.WriteAsync(body, cancel);
        await s.FlushAsync(cancel);
    }

    private static string Page(string title, string text) =>
        $"<!doctype html><meta charset=utf-8><title>Gizmo</title><body style=\"background:#16181d;color:#f1efe9;font:16px 'Segoe UI';display:grid;place-content:center;height:90vh;text-align:center\"><h1 style=\"font-weight:600\">{title}</h1><p>{text}</p>";

    public async Task<string> AccessTokenAsync(bool force = false)
    {
        var t = _tokens ?? throw new SpotifyException("Link Spotify first.", 401);
        if (!force && t.Expires > DateTime.UtcNow.AddMinutes(1)) return t.Access;
        await _refreshing.WaitAsync();
        try
        {
            if (_tokens != null && _tokens != t) return _tokens.Access; // someone else just refreshed it
            await ExchangeAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = t.Refresh, ["client_id"] = t.ClientId }, t.ClientId, t.Refresh);
            return _tokens!.Access;
        }
        finally { _refreshing.Release(); }
    }

    private async Task ExchangeAsync(Dictionary<string, string> form, string clientId, string? oldRefresh)
    {
        using var response = await http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            if (oldRefresh != null && body.Contains("invalid_grant")) { Unlink(); throw new SpotifyException("Your Spotify link has expired. Link it again.", 401); }
            throw new SpotifyException(body.Contains("invalid_client") ? "Spotify does not know this Client ID. Check that you copied all of it." : "Spotify refused the sign-in. Try again.", (int)response.StatusCode);
        }
        var j = await response.Content.ReadFromJsonAsync<JsonElement>();
        var refresh = j.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        _tokens = new Tokens(clientId, j.GetProperty("access_token").GetString()!, refresh ?? oldRefresh ?? throw new SpotifyException("Spotify refused the sign-in. Try again."),
            DateTime.UtcNow.AddSeconds(j.GetProperty("expires_in").GetInt32()));
        Directory.CreateDirectory(Path.GetDirectoryName(tokenFile)!);
        File.WriteAllBytes(tokenFile, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_tokens), null, DataProtectionScope.CurrentUser));
    }

    public void Unlink()
    {
        _tokens = null;
        try { File.Delete(tokenFile); } catch (IOException) { }
    }

    private static Tokens? Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Tokens>(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)) : null; }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException) { return null; } // made on another PC or damaged: link again
    }
}
