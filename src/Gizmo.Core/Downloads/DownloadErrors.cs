namespace Gizmo.Core.Downloads;

public enum FailureKind { Unknown, Unavailable, SiteRefused, NeedsAccount, Network, NoSound, Local }

public sealed class DownloadException(FailureKind kind, string message) : Exception(message)
{
    public FailureKind Kind { get; } = kind;
}

/// <summary>Turns the downloader's technical messages into something a person can act on.</summary>
internal static class DownloadErrors
{
    public static DownloadException Explain(string output)
    {
        bool Has(params string[] any) => any.Any(a => output.Contains(a, StringComparison.OrdinalIgnoreCase));
        if (Has("not a bot"))
            return new(FailureKind.SiteRefused, "YouTube is asking this internet connection to prove it is not a bot, so it will not hand over videos right now. If you use a VPN, turn it off. Otherwise try again later.");
        if (Has("confirm your age", "age-restricted", "inappropriate for some users"))
            return new(FailureKind.NeedsAccount, "This one is age-restricted, so it cannot be saved without an account.");
        if (Has("Private video", "This video is private", "This track is private")) return new(FailureKind.NeedsAccount, "This one is private.");
        if (Has("in your country", "geo restrict", "geo-restrict", "not made this video available")) return new(FailureKind.Unavailable, "This one is not available in your country.");
        if (Has("IP address is blocked")) return new(FailureKind.SiteRefused, "TikTok does not show this post on your connection. It may be limited to other countries.");
        if (Has("DRM")) return new(FailureKind.Unavailable, "This song is copy-protected, so it cannot be saved.");
        if (Has("Could not resolve host", "getaddrinfo", "Failed to connect", "timed out", "Connection reset", "Unable to connect", "502 Bad Gateway", "CONNECT tunnel failed"))
            return new(FailureKind.Network, "The site could not be reached. Check your internet connection and try again.");
        if (Has("login required", "log in", "logged-in", "rate-limit reached", "not granting access", "empty media response", "requires authentication", "use --cookies"))
            return new(FailureKind.NeedsAccount, "The site only shows this to signed-in people. Gizmo can save public posts.");
        if (Has("HTTP Error 429", "Too Many Requests")) return new(FailureKind.SiteRefused, "The site is asking for a break after many downloads. Try again later.");
        if (Has("unavailable", "has been removed", "does not exist", "HTTP Error 404", "no longer available", "account has been terminated"))
            return new(FailureKind.Unavailable, "This one was removed or is not available.");
        if (Has("Unsupported URL", "is not a valid URL")) return new(FailureKind.Unavailable, "Gizmo cannot read links from this page.");
        if (Has("No space left", "not enough space")) return new(FailureKind.Local, "The disk is full.");
        if (Has("no video in this post", "no video formats", "Requested format is not available")) return new(FailureKind.NoSound, "There is no sound in this post.");
        return new(FailureKind.Unknown, "The site did not hand over the sound. It may have changed; Gizmo updates its downloader by itself, so try again later.");
    }
}
