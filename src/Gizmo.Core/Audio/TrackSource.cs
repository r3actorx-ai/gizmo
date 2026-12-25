using NAudio.MediaFoundation;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Gizmo.Core.Audio;

public enum TrackState { Loading, Playing, Paused, Ended, Failed }

/// <summary>
/// Plays one file. A background thread decodes ahead, so slow disks never reach the audio thread.
/// Every start, pause, seek and stop is faded.
/// </summary>
public sealed class TrackSource : IAudioSource, Playback.ITrack, IDisposable
{
    private const int RingFrames = AudioFormat.Rate * 2;
    private const int StartFrames = AudioFormat.Rate / 25; // 40 ms

    private enum Action { None, Pause, Stop, Seek }

    private readonly object _gate = new();
    private readonly float[] _ring = new float[RingFrames * 2];
    private readonly GainRamp _fade = new(0, 25);
    private readonly GainRamp _volume;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _wake = new(false);
    private long _written, _played;
    private int _epoch;
    private double _seekTo = -1;
    private long _baseFrames;
    private bool _decoderDone, _disposed, _started;
    private Action _pending;
    private double _pendingSeek;
    private volatile bool _paused;

    public TrackSource(string path, float volume = 1)
    {
        Path = path;
        _volume = new GainRamp(volume, 60);
        _thread = new Thread(DecodeLoop) { IsBackground = true, Name = "Gizmo decode", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public string Path { get; }
    public string? Error { get; private set; }
    public TrackState State { get; private set; } = TrackState.Loading;
    public TimeSpan Duration { get; private set; }
    public TimeSpan Position
    {
        get { lock (_gate) return _pending == Action.Seek ? TimeSpan.FromSeconds(_pendingSeek) : TimeSpan.FromSeconds((_baseFrames + _played) / (double)AudioFormat.Rate); }
    }
    public float Volume { get => _volume.Target; set => _volume.Target = Math.Clamp(value, 0, 2); }

    /// <summary>Raised once from a background thread, when the file finished, was stopped or failed.</summary>
    public event Action<Playback.ITrack>? Finished;
    public bool StoppedByUser { get; private set; }

    public void Pause()
    {
        lock (_gate)
        {
            if (State is TrackState.Ended or TrackState.Failed) return;
            _paused = true;
            if (_started) { _pending = Action.Pause; _fade.Target = 0; }
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
            if (_pending == Action.Pause) _pending = Action.None;
            if (State == TrackState.Paused) State = TrackState.Playing;
            _fade.Target = 1;
        }
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (State is TrackState.Ended or TrackState.Failed) return;
            _pendingSeek = Math.Clamp(position.TotalSeconds, 0, Math.Max(0, Duration.TotalSeconds - 0.05));
            _pending = Action.Seek;
            _fade.Target = 0;
            if (State == TrackState.Paused) ApplySeek();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StoppedByUser = true;
            _paused = false;
            _pending = Action.Stop;
            _fade.Target = 0;
            if (State == TrackState.Paused) State = TrackState.Playing; // let the fade run out
        }
    }

    public bool Read(Span<float> block)
    {
        bool ended = false;
        lock (_gate)
        {
            if (State is TrackState.Ended or TrackState.Failed) return false;
            long ready = _written - _played;
            if (_pending == Action.Stop && (_fade.Current == 0 || !_started)) ended = true;
            else if (!_started)
            {
                if (ready < StartFrames && !_decoderDone) return true;
                if (_paused) { State = TrackState.Paused; return true; }
                _started = true;
                State = TrackState.Playing;
                _fade.Target = 1;
            }

            if (!ended && State != TrackState.Paused)
            {
                int frames = block.Length / 2;
                for (int f = 0; f < frames; f++)
                {
                    float g = _fade.Next() * _volume.Next();
                    if (_pending != Action.None && _fade.Current == 0)
                    {
                        if (_pending == Action.Stop) ended = true;
                        else if (_pending == Action.Pause) { State = TrackState.Paused; _pending = Action.None; }
                        else ApplySeek();
                        break;
                    }
                    if (_played >= _written)
                    {
                        if (_decoderDone && _pending != Action.Seek) ended = true;
                        break; // momentary shortage: silence until the decoder catches up
                    }
                    int p = (int)(_played % RingFrames) * 2;
                    block[f * 2] = _ring[p] * g;
                    block[f * 2 + 1] = _ring[p + 1] * g;
                    _played++;
                }
            }
            if (ended) State = TrackState.Ended;
        }
        _wake.Set();
        if (ended) Finish();
        return !ended;
    }

    private void ApplySeek() // inside the lock
    {
        _seekTo = _pendingSeek;
        _baseFrames = (long)(_pendingSeek * AudioFormat.Rate);
        _written = _played = 0;
        _decoderDone = false;
        _epoch++;
        _pending = Action.None;
        _started = false;
        if (!_paused) State = TrackState.Loading;
        _wake.Set();
    }

    private void Finish()
    {
        _disposed = true;
        _wake.Set();
        ThreadPool.QueueUserWorkItem(_ => Finished?.Invoke(this));
    }

    private void DecodeLoop()
    {
        WaveStream? reader = null;
        try
        {
            (reader, var provider) = AudioDecoder.Open(Path);
            lock (_gate) Duration = reader.TotalTime;
            var chunk = new float[4800];
            while (!_disposed)
            {
                double seek;
                int epoch;
                bool full;
                lock (_gate)
                {
                    seek = _seekTo;
                    _seekTo = -1;
                    epoch = _epoch;
                    full = _decoderDone || _written - _played > RingFrames - chunk.Length;
                }
                if (seek >= 0)
                {
                    reader.CurrentTime = TimeSpan.FromSeconds(seek);
                    provider = AudioDecoder.ToInternalFormat(reader);
                    full = false;
                }
                if (full)
                {
                    _wake.Wait(200);
                    _wake.Reset();
                    continue;
                }
                int read = provider.Read(chunk, 0, chunk.Length);
                lock (_gate)
                {
                    if (epoch != _epoch) continue; // a seek happened meanwhile; this audio is stale
                    if (read <= 0) { _decoderDone = true; continue; }
                    for (int i = 0; i + 1 < read; i += 2)
                    {
                        int p = (int)(_written % RingFrames) * 2;
                        _ring[p] = chunk[i];
                        _ring[p + 1] = chunk[i + 1];
                        _written++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                Error = ex is FileNotFoundException or DirectoryNotFoundException
                    ? "This file was moved or deleted."
                    : "This file could not be played. It may be damaged or in a format Windows cannot read.";
                State = TrackState.Failed;
            }
            Finish();
        }
        finally { reader?.Dispose(); }
    }

    public void Dispose() { _disposed = true; _wake.Set(); }
}

public static class AudioDecoder
{
    public static readonly string[] Extensions =
        { ".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac", ".wma", ".mp4", ".opus", ".webm", ".mov", ".aiff", ".aif" };

    static AudioDecoder() => MediaFoundationApi.Startup();

    public static bool IsSupported(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    public static (WaveStream Reader, ISampleProvider Provider) Open(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Missing sound file", path);
        WaveStream reader = OpenReader(path);
        return (reader, ToInternalFormat(reader));
    }

    private static WaveStream OpenReader(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".ogg")
        {
            try { return new VorbisWaveReader(path); } catch (Exception) { /* Opus inside .ogg: let Windows try */ }
        }
        if (ext is ".aif" or ".aiff") return new AiffFileReader(path);
        if (ext == ".wav")
        {
            var wav = new WaveFileReader(path);
            if (wav.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat) return wav;
            wav.Dispose();
        }
        return new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
    }

    public static ISampleProvider ToInternalFormat(WaveStream reader)
    {
        ISampleProvider p = reader as ISampleProvider ?? reader.ToSampleProvider();
        if (p.WaveFormat.Channels == 1) p = new MonoToStereoSampleProvider(p);
        else if (p.WaveFormat.Channels > 2) p = new DownmixProvider(p);
        if (p.WaveFormat.SampleRate != AudioFormat.Rate) p = new WdlResamplingSampleProvider(p, AudioFormat.Rate);
        return p;
    }

    public static TimeSpan GetDuration(string path)
    {
        var (reader, _) = Open(path);
        using (reader) return reader.TotalTime;
    }

    private sealed class DownmixProvider(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _buffer = Array.Empty<float>();
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            if (_buffer.Length < frames * _channels) _buffer = new float[frames * _channels];
            int got = source.Read(_buffer, 0, frames * _channels) / _channels;
            for (int f = 0; f < got; f++)
            {
                float l = _buffer[f * _channels], r = _buffer[f * _channels + 1];
                for (int c = 2; c < _channels; c++)
                {
                    float s = _buffer[f * _channels + c] * (c == 3 && _channels >= 6 ? 0 : 0.5f); // skip the subwoofer channel
                    l += s; r += s;
                }
                buffer[offset + f * 2] = l * 0.7f;
                buffer[offset + f * 2 + 1] = r * 0.7f;
            }
            return got * 2;
        }
    }
}
