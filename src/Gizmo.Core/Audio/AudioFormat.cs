namespace Gizmo.Core.Audio;

/// <summary>The one format used inside Gizmo. Devices are converted at the edges.</summary>
public static class AudioFormat
{
    public const int Rate = 48000;
    public const int Channels = 2;
    public const int BlockFrames = 480;
    public const int BlockSamples = BlockFrames * Channels;
}
