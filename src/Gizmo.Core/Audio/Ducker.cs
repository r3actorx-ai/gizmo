namespace Gizmo.Core.Audio;

/// <summary>Lowers music while someone talks, then brings it back.</summary>
public sealed class Ducker
{
    private const float Threshold = 0.012f; // about -38 dB
    private const int HoldFrames = AudioFormat.Rate * 4 / 10;
    private readonly float _down = 1f - MathF.Exp(-1f / (0.05f * AudioFormat.Rate));
    private readonly float _up = 1f - MathF.Exp(-1f / (0.30f * AudioFormat.Rate));
    private int _hold;
    private float _gain = 1;

    public bool Enabled { get; set; }
    /// <summary>How much music is removed while talking, 0 to 1.</summary>
    public float Amount { get; set; } = 0.6f;

    /// <summary>Fills <paramref name="gains"/> with one music volume per frame.</summary>
    public void Process(ReadOnlySpan<float> voice, Span<float> gains)
    {
        double sum = 0;
        foreach (var s in voice) sum += s * s;
        float rms = voice.Length == 0 ? 0 : (float)Math.Sqrt(sum / voice.Length);
        if (rms > Threshold) _hold = HoldFrames;
        else _hold = Math.Max(0, _hold - gains.Length);

        float target = Enabled && _hold > 0 ? 1 - Math.Clamp(Amount, 0, 1) : 1;
        for (int i = 0; i < gains.Length; i++)
        {
            _gain += (target - _gain) * (target < _gain ? _down : _up);
            gains[i] = _gain;
        }
    }
}
