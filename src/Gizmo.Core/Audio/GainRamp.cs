namespace Gizmo.Core.Audio;

/// <summary>Moves a volume to its target gradually, so changes never click.</summary>
public sealed class GainRamp
{
    private volatile float _target;
    private readonly float _step;

    public GainRamp(float initial, double fullRangeMs)
    {
        Current = initial;
        _target = initial;
        _step = (float)(1.0 / (fullRangeMs / 1000.0 * AudioFormat.Rate));
    }

    public float Current { get; private set; }
    public float Target { get => _target; set => _target = value; }
    public bool Settled => Current == _target;

    public float Next()
    {
        var t = _target;
        if (Current < t) Current = Math.Min(t, Current + _step);
        else if (Current > t) Current = Math.Max(t, Current - _step);
        return Current;
    }

    public void Jump(float value) { _target = value; Current = value; }
}
