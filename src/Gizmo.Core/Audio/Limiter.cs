namespace Gizmo.Core.Audio;

/// <summary>Look-ahead limiter: turns loud moments down smoothly before they would distort.</summary>
public sealed class Limiter
{
    public const float Ceiling = 0.98f;
    private const int Window = 192; // 4 ms

    private readonly float[] _delay = new float[Window * 2];
    private readonly float[] _needed = new float[Window];
    private readonly float[] _held = new float[Window];
    private readonly float _release = 1f - MathF.Exp(-1f / (0.12f * AudioFormat.Rate));
    private double _heldSum = Window;
    private float _envelope = 1;
    private int _pos;

    public Limiter()
    {
        Array.Fill(_needed, 1f);
        Array.Fill(_held, 1f);
    }

    public void Process(Span<float> block)
    {
        for (int i = 0; i < block.Length; i += 2)
        {
            float l = float.IsFinite(block[i]) ? block[i] : 0;
            float r = float.IsFinite(block[i + 1]) ? block[i + 1] : 0;
            float peak = Math.Max(Math.Abs(l), Math.Abs(r));
            _needed[_pos] = peak > Ceiling ? Ceiling / peak : 1f;

            float min = 1f;
            if (_envelope < 1f || _needed[_pos] < 1f)
                foreach (var g in _needed) if (g < min) min = g;
            _envelope = min < _envelope ? min : Math.Min(min, _envelope + (1.0001f - _envelope) * _release);

            _heldSum += _envelope - _held[_pos];
            _held[_pos] = _envelope;
            float gain = Math.Min(1f, (float)(_heldSum / Window));

            _delay[_pos * 2] = l;
            _delay[_pos * 2 + 1] = r;
            _pos = (_pos + 1) % Window; // now points at the oldest sample
            block[i] = Math.Clamp(_delay[_pos * 2] * gain, -Ceiling, Ceiling);
            block[i + 1] = Math.Clamp(_delay[_pos * 2 + 1] * gain, -Ceiling, Ceiling);
        }
    }
}
