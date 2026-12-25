namespace Gizmo.Core.Audio;

/// <summary>
/// Joins two devices whose clocks run at slightly different speeds. Playback is stretched by up to 0.5%
/// to hold the buffer near its target, so it neither runs dry nor grows. If data does stop, it fades.
/// </summary>
public sealed class DriftBuffer
{
    private const int FadeFrames = 240;
    private const double MaxCorrection = 0.005;

    private readonly object _gate = new();
    private readonly float[] _ring;
    private readonly int _capacity;
    private readonly int _target;
    private long _written;
    private double _read;
    private double _averageFill;
    private bool _primed;
    private float _fade;
    private float _lastL, _lastR;

    public DriftBuffer(int targetFrames, int capacityFrames = AudioFormat.Rate)
    {
        _target = targetFrames;
        _capacity = capacityFrames;
        _ring = new float[capacityFrames * 2];
    }

    public long Underruns { get; private set; }
    public double FillFrames { get { lock (_gate) return _written - _read; } }

    public void Write(ReadOnlySpan<float> interleaved)
    {
        lock (_gate)
        {
            int frames = interleaved.Length / 2;
            for (int i = 0; i < frames; i++)
            {
                int p = (int)(_written % _capacity) * 2;
                _ring[p] = interleaved[i * 2];
                _ring[p + 1] = interleaved[i * 2 + 1];
                _written++;
            }
            // Far too much waiting (a device stalled): skip ahead instead of playing late forever.
            if (_written - _read > Math.Min(_capacity - 8, _target * 5 + 4800))
            {
                _read = _written - _target;
                _averageFill = _target;
                _fade = 0;
            }
        }
    }

    public void Read(Span<float> destination)
    {
        lock (_gate)
        {
            int frames = destination.Length / 2;
            if (!_primed)
            {
                if (_written - _read >= _target + frames)
                {
                    _primed = true;
                    _read = _written - _target - frames;
                    if (_read < 1) _read = 1;
                    _averageFill = _written - _read;
                    _fade = 0;
                }
                else
                {
                    Decay(destination);
                    return;
                }
            }

            _averageFill += (_written - _read - _averageFill) * 0.02;
            double error = (_averageFill - (_target + frames)) / Math.Max(_target, 1);
            double ratio = 1 + Math.Clamp(error * 0.01, -MaxCorrection, MaxCorrection);

            for (int i = 0; i < frames; i++)
            {
                long index = (long)_read;
                if (index + 2 >= _written)
                {
                    _primed = false;
                    Underruns++;
                    Decay(destination[(i * 2)..]);
                    return;
                }
                float t = (float)(_read - index);
                _lastL = Cubic(index, 0, t) * _fade;
                _lastR = Cubic(index, 1, t) * _fade;
                destination[i * 2] = _lastL;
                destination[i * 2 + 1] = _lastR;
                if (_fade < 1) _fade = Math.Min(1, _fade + 1f / FadeFrames);
                _read += ratio;
            }
        }
    }

    public void Clear()
    {
        lock (_gate) { _read = _written; _primed = false; }
    }

    private void Decay(Span<float> rest)
    {
        for (int i = 0; i < rest.Length; i += 2)
        {
            _lastL *= 0.97f;
            _lastR *= 0.97f;
            rest[i] = _lastL;
            rest[i + 1] = _lastR;
        }
    }

    private float At(long frame, int channel) => _ring[(int)(Math.Max(frame, 0) % _capacity) * 2 + channel];

    private float Cubic(long i, int c, float t)
    {
        float a = At(i - 1, c), b = At(i, c), d = At(i + 1, c), e = At(i + 2, c);
        float c1 = 0.5f * (d - a);
        float c2 = a - 2.5f * b + 2 * d - 0.5f * e;
        float c3 = 0.5f * (e - a) + 1.5f * (b - d);
        return ((c3 * t + c2) * t + c1) * t + b;
    }
}
