using RNNoise.NET;

namespace Gizmo.Core.Audio;

/// <summary>Built-in voice noise cancellation (RNNoise).</summary>
public sealed class NoiseCleaner : IVoiceCleaner, IDisposable
{
    private readonly Denoiser _denoiser = new();
    public void Process(Span<float> mono) => _denoiser.Denoise(mono, false);
    public void Dispose() => _denoiser.Dispose();
}
