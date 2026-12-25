namespace Gizmo.Core.Audio;

/// <summary>A short, friendly tune for trying out devices.</summary>
public static class TestTune
{
    public static float[] Create(double seconds = 1.6)
    {
        double[] notes = { 392.00, 493.88, 587.33, 783.99, 587.33, 493.88 };
        var data = new float[(int)(seconds * AudioFormat.Rate) * 2];
        const double beat = 0.2;
        for (int n = 0; n * beat < seconds - 0.3; n++)
        {
            double hz = notes[n % notes.Length];
            int start = (int)(n * beat * AudioFormat.Rate);
            for (int i = 0; i < AudioFormat.Rate * 0.6 && (start + i) * 2 + 1 < data.Length; i++)
            {
                double t = i / (double)AudioFormat.Rate;
                double envelope = Math.Min(1, t / 0.005) * Math.Exp(-t * 7) * Math.Min(1, (data.Length / 2 - start - i) / 2400.0);
                float v = (float)((Math.Sin(2 * Math.PI * hz * t) + 0.3 * Math.Sin(4 * Math.PI * hz * t)) * envelope * 0.28);
                data[(start + i) * 2] += v;
                data[(start + i) * 2 + 1] += v;
            }
        }
        return data;
    }
}
