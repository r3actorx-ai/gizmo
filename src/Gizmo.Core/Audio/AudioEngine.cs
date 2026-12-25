using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gizmo.Core.Audio;

public sealed record EngineStatus(LinkState Voice, string? VoiceProblem, LinkState VirtualMic, string? VirtualMicProblem,
    LinkState Monitor, string? MonitorProblem, bool AppCapture);

/// <summary>Runs the mixer every 10 ms and keeps all devices connected.</summary>
public sealed class AudioEngine : IDisposable
{
    private readonly DriftBuffer _voiceIn = new(960), _micOut = new(960), _monitorOut = new(960), _appIn = new(1440);
    private readonly InputLink _voice;
    private readonly OutputLink _mic, _monitor;
    private readonly NoiseCleaner _cleaner = new();
    private readonly Thread _mixer, _supervisor;
    private readonly AutoResetEvent _check = new(false);
    private readonly object _config = new();
    private volatile bool _stop;
    private string? _captureApp;
    private int _captureId;
    private ProcessLoopback? _capture;
    private long _captureRetryAt;
    private string? _capturedApp;
    private Recording? _recording;
    private readonly BufferedSource _live;
    private float _appHeard = 1, _appApplied = -1;
    private float? _appOriginal;

    public MixCore Mix { get; } = new();
    public EngineStatus Status { get; private set; } = new(LinkState.Off, null, LinkState.Off, null, LinkState.Off, null, false);
    /// <summary>Raised from a background thread.</summary>
    public event Action<EngineStatus>? StatusChanged;
    public Exception? LastMixerError { get; private set; }

    public AudioEngine()
    {
        _voice = new InputLink(_voiceIn);
        _mic = new OutputLink(_micOut);
        _monitor = new OutputLink(_monitorOut);
        Mix.LiveMusic = _live = new BufferedSource(_appIn);
        _mixer = new Thread(MixLoop) { IsBackground = true, Name = "Gizmo mixer", Priority = ThreadPriority.Highest };
        _supervisor = new Thread(SuperviseLoop) { IsBackground = true, Name = "Gizmo devices" };
        _supervisor.SetApartmentState(ApartmentState.MTA);
        _mixer.Start();
        _supervisor.Start();
    }

    public bool NoiseCancellation
    {
        get => Mix.Cleaner != null;
        set => Mix.Cleaner = value ? _cleaner : null;
    }

    /// <summary>null = off, "" = Windows default, otherwise a device ID.</summary>
    public void SetDevices(string? voice, string? virtualMic, string? monitor)
    {
        lock (_config) { _voice.Wanted = voice; _mic.Wanted = virtualMic; _monitor.Wanted = monitor; }
        _check.Set();
    }

    /// <summary>Sends the sound of a running app into the mic. Pass null to stop.</summary>
    public void CaptureApp(string? processName)
    {
        lock (_config)
        {
            if (processName != _captureApp) RestoreAppVolume(_captureApp);
            _captureApp = processName;
            _captureId = 0;
            _captureRetryAt = 0;
        }
        _check.Set();
    }

    /// <summary>Sends the sound of one process into the mic. Its volume is handled by <see cref="LiveGain"/>.</summary>
    public void CaptureProcess(int processId)
    {
        lock (_config)
        {
            RestoreAppVolume(_captureApp);
            _captureApp = null;
            _captureId = processId;
            _captureRetryAt = 0;
        }
        _check.Set();
    }

    /// <summary>Makes up for a player that was turned down for you, so others hear it unchanged.</summary>
    public float LiveGain { set => _live.Gain.Target = value; }

    /// <summary>How loud the captured app is for you. Others are not affected.</summary>
    public float CapturedAppVolume
    {
        get => _appHeard;
        set { _appHeard = AppVolume.Clamp(value); _check.Set(); }
    }

    private void SuperviseAppVolume()
    {
        if (_captureApp == null || _capture is not { Running: true }) return;
        float wanted = _appHeard;
        // Windows forgets nothing but apps can open new sessions or reset themselves, so compare with reality.
        float? actual = AppVolume.Set(_captureApp, null);
        if (actual == null) { _appApplied = -1; return; }
        _appOriginal ??= actual;
        if (Math.Abs(actual.Value - wanted) < 0.0005f && _appApplied == wanted) return;
        // The order guarantees a brief dip at worst, never a blast, in the mic.
        if (wanted < actual) { AppVolume.Set(_captureApp, wanted); Thread.Sleep(60); _live.Gain.Target = AppVolume.Compensation(wanted); }
        else { _live.Gain.Target = AppVolume.Compensation(wanted); Thread.Sleep(60); AppVolume.Set(_captureApp, wanted); }
        _appApplied = wanted;
    }

    private void RestoreAppVolume(string? app)
    {
        if (app != null && _appOriginal is { } original) AppVolume.Set(app, original);
        _appOriginal = null;
        _appApplied = -1;
    }

    /// <summary>Records exactly what others would hear.</summary>
    public Task<float[]> RecordMicAsync(TimeSpan length)
    {
        var r = new Recording((int)(length.TotalSeconds * AudioFormat.Rate) * 2);
        _recording = r;
        return r.Done.Task;
    }

    /// <summary>Records a real microphone device: the sound Discord would get from it.</summary>
    public static async Task<float[]> RecordDeviceAsync(string micId, TimeSpan length)
    {
        var data = new float[(int)(length.TotalSeconds * AudioFormat.Rate) * 2];
        var buffer = new DriftBuffer(1440);
        var link = new InputLink(buffer) { Wanted = micId };
        return await Task.Run(() =>
        {
            using (link)
            {
                link.Supervise();
                var clock = Stopwatch.StartNew();
                for (int at = 0; at < data.Length; at += AudioFormat.BlockSamples)
                {
                    while (clock.ElapsedMilliseconds < at / AudioFormat.BlockSamples * 10L) Thread.Sleep(2);
                    buffer.Read(data.AsSpan(at, Math.Min(AudioFormat.BlockSamples, data.Length - at)));
                }
            }
            return data;
        });
    }

    /// <summary>Plays into the mic and to you, like any sound.</summary>
    public void PlaySample(float[] stereo) => Mix.Add(new ArraySource(stereo));

    public void PlayPrivately(float[] stereo) => Mix.Private = new ArraySource(stereo);

    private void MixLoop()
    {
        const uint highResolution = 2, allAccess = 0x1F0003;
        IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, highResolution, allAccess);
        var throttling = new PowerThrottling { Version = 1, ControlMask = 1 | 4, StateMask = 0 };
        SetProcessInformation(GetCurrentProcess(), 4, ref throttling, Marshal.SizeOf<PowerThrottling>()); // full speed while in the tray

        float[] voice = new float[AudioFormat.BlockSamples], mic = new float[AudioFormat.BlockSamples], monitor = new float[AudioFormat.BlockSamples];
        var clock = Stopwatch.StartNew();
        long done = 0;
        while (!_stop)
        {
            long due = clock.ElapsedMilliseconds / 10;
            if (due - done > 30) done = due - 1; // the PC slept or froze: do not race through the gap
            while (done < due)
            {
                done++;
                try
                {
                    _voiceIn.Read(voice);
                    Mix.Render(voice, mic, monitor);
                    _micOut.Write(mic);
                    _monitorOut.Write(monitor);
                    if (_recording is { } r && r.Add(mic)) _recording = null;
                }
                catch (Exception ex) { LastMixerError = ex; }
            }
            long wait100ns = -Math.Max(5000, ((done + 1) * 10 * TimeSpan.TicksPerMillisecond) - clock.Elapsed.Ticks);
            if (timer != IntPtr.Zero && SetWaitableTimer(timer, ref wait100ns, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(timer, 100);
            else Thread.Sleep(2);
        }
        if (timer != IntPtr.Zero) CloseHandle(timer);
    }

    private void SuperviseLoop()
    {
        while (!_stop)
        {
            bool changed = false;
            lock (_config)
            {
                try
                {
                    changed |= _voice.Supervise();
                    changed |= _mic.Supervise();
                    // Playing "what you hear" into the virtual mic would send everything twice.
                    string? monitor = _monitor.Wanted;
                    if (monitor != null && _mic.Wanted != null && (monitor == "" ? DeviceCatalog.DefaultId(NAudio.CoreAudioApi.DataFlow.Render) : monitor) == _mic.Wanted) _monitor.Wanted = null;
                    changed |= _monitor.Supervise();
                    _monitor.Wanted = monitor;
                    SuperviseCapture();
                    SuperviseAppVolume();
                }
                catch (Exception ex) { LastMixerError = ex; }
                bool capturing = _capture is { Running: true };
                changed |= capturing != Status.AppCapture;
                if (changed)
                    Status = new EngineStatus(_voice.State, _voice.Problem, _mic.State, _mic.Problem, _monitor.State, _monitor.Problem, capturing);
            }
            if (changed) StatusChanged?.Invoke(Status);
            _check.WaitOne(700);
        }
    }

    private void SuperviseCapture()
    {
        if ((_captureApp == null && _captureId == 0) || !ProcessLoopback.IsSupported)
        {
            _capture?.Dispose();
            _capture = null;
            return;
        }
        if (_capture != null)
        {
            bool alive;
            try { using var p = Process.GetProcessById(_capture.ProcessId); alive = !p.HasExited; } catch { alive = false; }
            bool wanted = _captureId == 0 ? _capturedApp == _captureApp : _capture.ProcessId == _captureId;
            if (alive && wanted && _capture.Error == null) return;
            _capture.Dispose();
            _capture = null;
        }
        if (Environment.TickCount64 < _captureRetryAt) return;
        _captureRetryAt = Environment.TickCount64 + 1500;
        int pid = _captureId != 0 ? _captureId : ProcessLoopback.FindRootProcess(_captureApp!);
        if (pid == 0) return;
        _capture = new ProcessLoopback(pid, _appIn);
        _capturedApp = _captureId == 0 ? _captureApp : null;
    }

    public void Dispose()
    {
        _stop = true;
        _check.Set();
        _mixer.Join(500);
        _supervisor.Join(3000);
        _capture?.Dispose();
        RestoreAppVolume(_captureApp);
        _voice.Dispose();
        _mic.Dispose();
        _monitor.Dispose();
        _cleaner.Dispose();
    }

    private sealed class BufferedSource(DriftBuffer buffer) : IAudioSource
    {
        // 1000x is the largest compensation, so the ramp must cover that range quickly.
        public readonly FastGain Gain = new();
        public bool Read(Span<float> block)
        {
            buffer.Read(block);
            for (int i = 0; i + 1 < block.Length; i += 2)
            {
                float g = Gain.Next();
                block[i] *= g;
                block[i + 1] *= g;
            }
            return true;
        }
    }

    /// <summary>Glides by ratio instead of by amount, which suits a gain between 1 and 1000.</summary>
    private sealed class FastGain
    {
        private const float Step = 1.004f;
        private float _now = 1;
        public volatile float Target = 1;
        public float Next()
        {
            float t = Target;
            if (_now < t) _now = Math.Min(t, _now * Step);
            else if (_now > t) _now = Math.Max(t, _now / Step);
            return _now;
        }
    }

    private sealed class ArraySource(float[] data) : IAudioSource
    {
        private int _pos;
        public bool Read(Span<float> block)
        {
            int n = Math.Min(block.Length, data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(block);
            _pos += n;
            return _pos < data.Length;
        }
    }

    private sealed class Recording(int samples)
    {
        private readonly float[] _data = new float[samples];
        private int _pos;
        public readonly TaskCompletionSource<float[]> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Add(ReadOnlySpan<float> block)
        {
            int n = Math.Min(block.Length, _data.Length - _pos);
            block[..n].CopyTo(_data.AsSpan(_pos));
            _pos += n;
            if (_pos < _data.Length) return false;
            Done.TrySetResult(_data);
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(IntPtr process, int kind, ref PowerThrottling info, int size);
}
