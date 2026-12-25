namespace Gizmo.Core.Playback;

/// <summary>A live player could not do something, worded for the person using Gizmo.</summary>
/// <param name="songOnly">True if only this song is affected, so a playlist can go on with the next one.</param>
public class PlayerException(string message, bool songOnly = false) : Exception(message)
{
    public bool SongOnly { get; } = songOnly;
}
