using Gizmo.Core.Audio;

namespace Gizmo.Tests;

public class DspTests
{
    private static float[] Sine(int frames, double hz, float amp, ref double phase)
    {
        var b = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            b[i * 2] = b[i * 2 + 1] = (float)Math.Sin(phase) * amp;
            phase += 2 * Math.PI * hz / AudioFormat.Rate;
        }
        return b;
    }

    private static float MaxStep(IReadOnlyList<float> stereo, int skipFrames = 0)
    {
        float m = 0;
        for (int i = skipFrames * 2 + 2; i < stereo.Count; i += 2) m = Math.Max(m, Math.Abs(stereo[i] - stereo[i - 2]));
        return m;
    }

    [Theory]
    [InlineData(1.003)]
    [InlineData(0.997)]
    [InlineData(1.0)]
    public void Clock_drift_causes_no_gaps_or_clicks(double writerSpeed)
    {
        var buffer = new DriftBuffer(1440);
        double phase = 0, owed = 0;
        var heard = new List<float>();
        var block = new float[960];
        for (int n = 0; n < 6000; n++) // one minute
        {
            owed += 480 * writerSpeed;
            int frames = (int)owed;
            owed -= frames;
            buffer.Write(Sine(frames, 440, 0.5f, ref phase));
            buffer.Read(block);
            if (n > 20) heard.AddRange(block);
        }
        Assert.Equal(0, buffer.Underruns);
        Assert.True(MaxStep(heard) < 0.032, $"step {MaxStep(heard)}"); // a 440 Hz sine at 0.5 moves 0.0288 per sample
        Assert.InRange(buffer.FillFrames, 200, 4000);
    }

    [Fact]
    public void Data_loss_fades_and_recovers_without_a_click()
    {
        var buffer = new DriftBuffer(1440);
        double phase = 0;
        var heard = new List<float>();
        var block = new float[960];
        for (int n = 0; n < 200; n++)
        {
            if (n is < 80 or > 110) buffer.Write(Sine(480, 440, 0.5f, ref phase));
            buffer.Read(block);
            heard.AddRange(block);
        }
        Assert.True(buffer.Underruns >= 1);
        Assert.True(MaxStep(heard) < 0.06, $"step {MaxStep(heard)}");
        Assert.True(heard.TakeLast(960).Max() > 0.45);
    }

    [Fact]
    public void Limiter_never_exceeds_its_ceiling_and_leaves_quiet_sound_alone()
    {
        var limiter = new Limiter();
        var rng = new Random(1);
        for (int n = 0; n < 300; n++)
        {
            var b = new float[960];
            for (int i = 0; i < b.Length; i++) b[i] = (float)(rng.NextDouble() * 2 - 1) * (n % 7 == 0 ? 6f : 0.5f);
            limiter.Process(b);
            Assert.All(b, s => Assert.InRange(s, -0.9801f, 0.9801f));
        }
        var quiet = new Limiter();
        double phase = 0;
        var input = Sine(4800, 300, 0.5f, ref phase);
        var output = input.ToArray();
        quiet.Process(output);
        for (int i = 191 * 2; i < output.Length; i++) Assert.Equal(input[i - 191 * 2], output[i], 4);
    }

    [Fact]
    public void Limiter_gain_is_the_reason_it_stays_under_not_clipping()
    {
        var limiter = new Limiter();
        double phase = 0;
        var b = Sine(48000, 200, 3f, ref phase);
        limiter.Process(b);
        var tail = b.Skip(48000).ToArray();
        int pinned = tail.Count(s => Math.Abs(s) > 0.9799f);
        Assert.True(pinned < tail.Length / 20, $"{pinned} samples pinned to the ceiling");
    }

    [Fact]
    public void Music_dips_only_while_talking()
    {
        var ducker = new Ducker { Enabled = true, Amount = 0.6f };
        var gains = new float[480];
        var voice = Enumerable.Repeat(0.2f, 480).ToArray();
        var silence = new float[480];
        ducker.Process(silence, gains);
        Assert.Equal(1f, gains[^1], 3);
        for (int i = 0; i < 100; i++) ducker.Process(voice, gains);
        Assert.Equal(0.4f, gains[^1], 2);
        for (int i = 0; i < 300; i++) ducker.Process(silence, gains);
        Assert.Equal(1f, gains[^1], 2);
        ducker.Enabled = false;
        for (int i = 0; i < 100; i++) ducker.Process(voice, gains);
        Assert.Equal(1f, gains[^1], 2);
    }

    private sealed class Constant(float level) : IAudioSource
    {
        public bool Read(Span<float> block) { block.Fill(level); return true; }
    }

    private sealed class SilencingCleaner : IVoiceCleaner
    {
        public float Loudest;
        public void Process(Span<float> mono)
        {
            foreach (var s in mono) Loudest = Math.Max(Loudest, Math.Abs(s));
            mono.Clear();
        }
    }

    [Fact]
    public void Noise_cancellation_never_receives_or_removes_music()
    {
        var cleaner = new SilencingCleaner();
        var mix = new MixCore { Cleaner = cleaner, MusicMicVolume = 1 };
        mix.Add(new Constant(0.5f));
        var voice = Enumerable.Repeat(0.1f, 960).ToArray();
        float[] mic = new float[960], mon = new float[960];
        for (int i = 0; i < 20; i++) mix.Render(voice, mic, mon);
        Assert.Equal(0.1f, cleaner.Loudest, 4);
        Assert.Equal(0.5f, mic[^1], 3); // voice removed by the cleaner, music untouched
    }

    [Fact]
    public void Mic_and_monitor_volumes_are_independent_and_voice_stays_out_of_monitor()
    {
        var mix = new MixCore { MusicMicVolume = 0.2f, MonitorVolume = 0.8f, VoiceVolume = 1 };
        mix.Add(new Constant(0.5f));
        mix.LiveMusic = new Constant(0.25f);
        var voice = Enumerable.Repeat(0.3f, 960).ToArray();
        float[] mic = new float[960], mon = new float[960];
        // long enough for the limiter to let go after the start
        for (int i = 0; i < 150; i++) mix.Render(voice, mic, mon);
        Assert.Equal(0.3f + 0.75f * 0.2f, mic[^1], 3);
        Assert.Equal(0.4f, mon[^1], 3); // no voice, and no doubled live music
        mix.VoiceMuted = true;
        for (int i = 0; i < 20; i++) mix.Render(voice, mic, mon);
        Assert.Equal(0.15f, mic[^1], 3);
        mix.HearMyself = true; mix.VoiceMuted = false;
        for (int i = 0; i < 20; i++) mix.Render(voice, mic, mon);
        Assert.Equal(0.7f, mon[^1], 3);
    }

    [Theory]
    [InlineData("Voicemeeter Out B1 (VB-Audio Voicemeeter VAIO)", "Voicemeeter Input (VB-Audio Voicemeeter VAIO)", true)]
    [InlineData("Voicemeeter Out B1 (VB-Audio Voicemeeter VAIO)", "Voicemeeter AUX Input (VB-Audio Voicemeeter VAIO)", false)]
    [InlineData("Gizmo Mic (VB-Audio Virtual Cable)", "Gizmo Mic Input (VB-Audio Virtual Cable)", true)]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", "CABLE Input (VB-Audio Virtual Cable)", true)]
    [InlineData("Microphone (HyperX Cloud III)", "Voicemeeter Input (VB-Audio Voicemeeter VAIO)", false)]
    [InlineData("Microphone (HyperX Cloud III)", "Headphones (HyperX Cloud III)", false)]
    public void Only_the_matching_end_of_a_virtual_mic_loops(string mic, string output, bool loops) =>
        Assert.Equal(loops, DeviceCatalog.Loops(new AudioDevice("a", mic), new AudioDevice("b", output)));

    [Fact]
    public void Muting_is_a_smooth_ramp()
    {
        var mix = new MixCore { MusicMicVolume = 1 };
        mix.Add(new Constant(0.5f));
        float[] mic = new float[960], mon = new float[960], voice = new float[960];
        for (int i = 0; i < 20; i++) mix.Render(voice, mic, mon);
        mix.MusicMicMuted = true;
        var heard = new List<float>();
        for (int i = 0; i < 10; i++) { mix.Render(voice, mic, mon); heard.AddRange(mic); }
        Assert.True(MaxStep(heard) < 0.001);
        Assert.Equal(0f, mic[^1], 4);
    }
}
