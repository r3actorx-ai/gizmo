namespace Gizmo.Core.Spotify;

/// <summary>A Spotify problem, worded for the person using Gizmo.</summary>
public sealed class SpotifyException(string message, int status = 0, TimeSpan? retryAfter = null) : Playback.PlayerException(message)
{
    public int Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
