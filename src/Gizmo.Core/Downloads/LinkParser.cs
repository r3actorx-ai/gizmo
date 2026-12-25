using System.Text.RegularExpressions;

namespace Gizmo.Core.Downloads;

public enum LinkService { YouTube, SoundCloud, TikTok, Instagram, Spotify, Other }
public enum LinkKind { Single, Playlist, SingleInPlaylist, ShortLink, Unsupported }

/// <param name="Url">The song (or the playlist, for <see cref="LinkKind.Playlist"/>).</param>
/// <param name="PlaylistUrl">Set when the link points at a song inside a playlist.</param>
public sealed record ParsedLink(LinkService Service, LinkKind Kind, string Url, string? PlaylistUrl = null, string? SpotifyUri = null, string? Problem = null)
{
    /// <summary>The video's ID, for links to one YouTube video.</summary>
    public string? YouTubeId => Service == LinkService.YouTube && Kind is LinkKind.Single or LinkKind.SingleInPlaylist && Url.Contains("watch?v=") ? Url[(Url.IndexOf("v=") + 2)..] : null;
}

public static partial class LinkParser
{
    [GeneratedRegex(@"^spotify:(track|playlist|album):([A-Za-z0-9]{10,40})$")] private static partial Regex SpotifyUri();
    [GeneratedRegex(@"^/(?:intl-[a-z-]+/)?(?:embed/)?(?:user/[^/]+/)?(track|playlist|album)/([A-Za-z0-9]{10,40})")] private static partial Regex SpotifyPath();
    [GeneratedRegex(@"^[A-Za-z0-9_-]{6,20}$")] private static partial Regex VideoId();
    [GeneratedRegex(@"^[A-Za-z0-9_-]{2,80}$")] private static partial Regex ListId();

    /// <summary>Understands a pasted link, or returns null if it is not a link at all.</summary>
    public static ParsedLink? Parse(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace)) return null;
        var uri = SpotifyUri().Match(text);
        if (uri.Success) return Spotify(uri.Groups[1].Value, uri.Groups[2].Value);
        if (!text.Contains("://"))
        {
            if (!text.Contains('.') || !text.Contains('/')) return null;
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || !u.Host.Contains('.')) return null;

        var host = u.Host.ToLowerInvariant();
        bool Is(string domain) => host == domain || host.EndsWith("." + domain);
        var path = u.AbsolutePath;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (Is("youtube.com") || Is("youtu.be") || Is("youtube-nocookie.com")) return YouTube(u, host, parts);
        if (Is("spotify.com"))
        {
            var m = SpotifyPath().Match(path);
            return m.Success ? Spotify(m.Groups[1].Value, m.Groups[2].Value)
                : No(LinkService.Spotify, text, "Gizmo can add Spotify songs, playlists and albums. This link is something else.");
        }
        if (Is("spotify.link") || Is("spotify.app.link")) return new(LinkService.Spotify, LinkKind.ShortLink, text);
        if (Is("soundcloud.com")) return SoundCloud(u, host, parts, text);
        if (Is("tiktok.com"))
        {
            if (host is "vm.tiktok.com" or "vt.tiktok.com" || parts is ["t", ..] || parts is [_, "video" or "photo", ..])
                return new(LinkService.TikTok, LinkKind.Single, text);
            return No(LinkService.TikTok, text, "Open the TikTok video itself, then copy its link.");
        }
        if (Is("instagram.com"))
        {
            int at = Array.FindIndex(parts, p => p is "reel" or "reels" or "p" or "tv");
            return at is 0 or 1 && parts.Length > at + 1 && parts[at + 1] != "audio"
                ? new(LinkService.Instagram, LinkKind.Single, $"https://www.instagram.com/{(parts[at] == "reels" ? "reel" : parts[at])}/{parts[at + 1]}/")
                : No(LinkService.Instagram, text, "Open the reel or post itself, then copy its link.");
        }
        return new(LinkService.Other, LinkKind.Single, text);
    }

    private static ParsedLink No(LinkService service, string url, string problem) => new(service, LinkKind.Unsupported, url, Problem: problem);

    private static ParsedLink Spotify(string kind, string id) => new(LinkService.Spotify, kind == "track" ? LinkKind.Single : LinkKind.Playlist,
        $"https://open.spotify.com/{kind}/{id}", SpotifyUri: $"spotify:{kind}:{id}");

    private static ParsedLink YouTube(Uri u, string host, string[] parts)
    {
        var query = Query(u);
        string? list = query.GetValueOrDefault("list"), video = null;
        if (host.EndsWith("youtu.be")) video = parts.FirstOrDefault();
        else if (parts is ["watch", ..]) video = query.GetValueOrDefault("v");
        else if (parts is ["shorts" or "live" or "embed" or "v", _, ..]) video = parts[1];
        if (video != null && !VideoId().IsMatch(video)) video = null;
        if (list != null && !ListId().IsMatch(list)) list = null;

        // Mixes ("RD...") never end, and Watch later / Liked are private to the account.
        bool usable = list != null && !list.StartsWith("RD") && list is not ("WL" or "LL" or "LM");
        var playlist = usable ? $"https://www.youtube.com/playlist?list={list}" : null;
        if (video != null)
        {
            var url = $"https://www.youtube.com/watch?v={video}";
            return playlist == null ? new(LinkService.YouTube, LinkKind.Single, url) : new(LinkService.YouTube, LinkKind.SingleInPlaylist, url, playlist);
        }
        if (playlist != null) return new(LinkService.YouTube, LinkKind.Playlist, playlist);
        return No(LinkService.YouTube, u.ToString(), list != null
            ? "That YouTube list is private to your account or never ends. Use a public or unlisted playlist."
            : "Open the video or playlist itself, then copy its link.");
    }

    private static ParsedLink SoundCloud(Uri u, string host, string[] parts, string text)
    {
        if (host == "on.soundcloud.com") return new(LinkService.SoundCloud, LinkKind.ShortLink, text);
        string[] pages = { "tracks", "albums", "sets", "reposts", "likes", "popular-tracks", "followers", "following" };
        if (parts is [_, "sets", _, ..]) return new(LinkService.SoundCloud, LinkKind.Playlist, $"https://soundcloud.com/{string.Join('/', parts)}");
        if (parts.Length < 2 || pages.Contains(parts[1]) || parts[0] is "discover" or "search" or "you" or "stream")
            return No(LinkService.SoundCloud, text, "Open the song or playlist itself, then copy its link.");
        var url = $"https://soundcloud.com/{string.Join('/', parts)}";
        var inside = Query(u).GetValueOrDefault("in");
        return inside?.Split('/') is [_, "sets", _, ..]
            ? new(LinkService.SoundCloud, LinkKind.SingleInPlaylist, url, $"https://soundcloud.com/{inside}")
            : new(LinkService.SoundCloud, LinkKind.Single, url);
    }

    private static Dictionary<string, string> Query(Uri u)
    {
        var d = new Dictionary<string, string>();
        foreach (var pair in u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            d.TryAdd(kv[0], kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "");
        }
        return d;
    }
}
