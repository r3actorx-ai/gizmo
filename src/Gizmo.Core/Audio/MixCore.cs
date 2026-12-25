namespace Gizmo.Core.Audio;

public interface IAudioSource
{
    /// <summary>Fills one stereo block. Returns false once finished; the source is then removed.</summary>
    bool Read(Span<float> block);
}

public interface IVoiceCleaner
{
    /// <summary>Cleans one 480-frame mono block in place.</summary>
    void Process(Span<float> mono);
}

/// <summary>
/// Combines voice and music into two results: what others hear (mic) and what you hear (monitor).
/// The voice is cleaned before music is added, so noise cancellation never touches the music.
/// </summary>
public sealed class MixCore
{
    private readonly object _gate = new();
    private readonly List<IAudioSource> _sources = new();
    private readonly float[] _music = new float[AudioFormat.BlockSamples];
    private readonly float[] _live = new float[AudioFormat.BlockSamples];
    private readonly float[] _scratch = new float[AudioFormat.BlockSamples];
    private readonly float[] _mono = new float[AudioFormat.BlockFrames];
    private readonly float[] _duck = new float[AudioFormat.BlockFrames];
    private readonly GainRamp _voice = new(1, 60), _musicMic = new(1, 60), _monitor = new(1, 60), _self = new(0, 60);
    private readonly Limiter _micLimiter = new(), _monitorLimiter = new();

    public float VoiceVolume { get; set; } = 1;
    public bool VoiceMuted { get; set; }
    public float MusicMicVolume { get; set; } = 0.7f;
    public bool MusicMicMuted { get; set; }
    public float MonitorVolume { get; set; } = 0.7f;
    public bool MonitorMuted { get; set; }
    public bool HearMyself { get; set; }
    public Ducker Ducker { get; } = new();
    public IVoiceCleaner? Cleaner { get; set; }
    /// <summary>Live audio another app already plays aloud (Spotify). It only goes to the mic.</summary>
    public IAudioSource? LiveMusic { get; set; }
    /// <summary>Played only to you, never into the mic (the mic test playback).</summary>
    public IAudioSource? Private { get; set; }

    public float VoicePeak { get; private set; }
    public float MusicPeak { get; private set; }
    public float MicPeak { get; private set; }
    public float MonitorPeak { get; private set; }

    public void Add(IAudioSource source) { lock (_gate) _sources.Add(source); }

    public void Render(ReadOnlySpan<float> voiceStereo, Span<float> mic, Span<float> monitor)
    {
        for (int i = 0; i < _mono.Length; i++) _mono[i] = (voiceStereo[i * 2] + voiceStereo[i * 2 + 1]) * 0.5f;
        Cleaner?.Process(_mono);

        Array.Clear(_music);
        lock (_gate)
        {
            for (int s = _sources.Count - 1; s >= 0; s--)
            {
                Array.Clear(_scratch);
                bool alive = _sources[s].Read(_scratch);
                for (int i = 0; i < _music.Length; i++) _music[i] += _scratch[i];
                if (!alive) _sources.RemoveAt(s);
            }
        }
        Array.Clear(_live);
        LiveMusic?.Read(_live);

        _voice.Target = VoiceMuted ? 0 : VoiceVolume;
        _musicMic.Target = MusicMicMuted ? 0 : MusicMicVolume;
        _monitor.Target = MonitorMuted ? 0 : MonitorVolume;
        _self.Target = HearMyself && !VoiceMuted ? 1 : 0;
        Ducker.Process(VoiceMuted ? default : _mono, _duck);

        float voicePeak = 0, musicPeak = 0;
        for (int f = 0; f < AudioFormat.BlockFrames; f++)
        {
            float v = _mono[f] * _voice.Next();
            float mg = _musicMic.Next() * _duck[f];
            float out_ = _monitor.Next();
            float self = _self.Next() * v;
            for (int c = 0; c < 2; c++)
            {
                int i = f * 2 + c;
                float toMic = (_music[i] + _live[i]) * mg;
                mic[i] = v + toMic;
                monitor[i] = _music[i] * out_ + self;
                musicPeak = Math.Max(musicPeak, Math.Abs(toMic));
            }
            voicePeak = Math.Max(voicePeak, Math.Abs(v));
        }
        if (Private is { } own)
        {
            Array.Clear(_scratch);
            if (!own.Read(_scratch)) Private = null;
            for (int i = 0; i < _scratch.Length; i++) monitor[i] += _scratch[i];
        }
        _micLimiter.Process(mic);
        _monitorLimiter.Process(monitor);

        VoicePeak = voicePeak;
        MusicPeak = musicPeak;
        MicPeak = Peak(mic);
        MonitorPeak = Peak(monitor);
    }

    private static float Peak(ReadOnlySpan<float> s)
    {
        float p = 0;
        foreach (var x in s) p = Math.Max(p, Math.Abs(x));
        return p;
    }
}
