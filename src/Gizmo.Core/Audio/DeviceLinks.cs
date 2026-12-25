using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Gizmo.Core.Audio;

public enum LinkState { Off, Connected, Missing, Failed }

/// <summary>A connection to one device that heals itself when the device disappears, returns or changes.</summary>
internal abstract class DeviceLink : IDisposable
{
    private long _retryAt;
    protected volatile bool Faulted;
    protected string? OpenId;

    /// <summary>null = off, "" = follow the Windows default, otherwise a device ID.</summary>
    public string? Wanted { get; set; }
    public LinkState State { get; private set; }
    public string? Problem { get; private set; }

    protected abstract DataFlow Flow { get; }
    protected abstract void Open(MMDevice device);
    protected abstract void Close();

    /// <summary>Compares what is open with what is wanted. Returns true if the state changed.</summary>
    public bool Supervise()
    {
        var before = (State, Problem);
        string? id = Wanted == "" ? DeviceCatalog.DefaultId(Flow) : Wanted;
        if (OpenId != null && (Faulted || id != OpenId)) CloseNow();
        if (id == null)
        {
            State = Wanted == null ? LinkState.Off : LinkState.Missing;
            Problem = null;
        }
        else if (OpenId == null && Environment.TickCount64 >= _retryAt)
        {
            try
            {
                using var e = new MMDeviceEnumerator();
                var device = e.GetDevice(id);
                if (device.State != DeviceState.Active) { device.Dispose(); State = LinkState.Missing; Problem = null; _retryAt = Environment.TickCount64 + 800; }
                else
                {
                    Faulted = false;
                    Open(device);
                    OpenId = id;
                    State = LinkState.Connected;
                    Problem = null;
                }
            }
            catch (Exception ex)
            {
                try { Close(); } catch { }
                bool gone = ex is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80070490) };
                State = gone ? LinkState.Missing : LinkState.Failed;
                Problem = gone ? null : Explain(ex);
                _retryAt = Environment.TickCount64 + 2000;
            }
        }
        return before != (State, Problem);
    }

    private static string Explain(Exception ex) => ex.HResult switch
    {
        unchecked((int)0x8889000A) => "Another app is using this device exclusively.",
        unchecked((int)0x80070005) => "Windows is blocking access. Check Settings > Privacy & security > Microphone.",
        unchecked((int)0x88890004) => "The device was disconnected.",
        _ => "The device could not be opened.",
    };

    protected void CloseNow()
    {
        try { Close(); } catch { /* the device is already gone */ }
        OpenId = null;
        _retryAt = 0;
    }

    public void Dispose() => CloseNow();
}

internal sealed class OutputLink(DriftBuffer buffer) : DeviceLink
{
    private WasapiOut? _out;
    private MMDevice? _device;
    protected override DataFlow Flow => DataFlow.Render;

    protected override void Open(MMDevice device)
    {
        _device = device;
        buffer.Clear();
        _out = new WasapiOut(device, AudioClientShareMode.Shared, true, 30);
        _out.PlaybackStopped += (_, _) => Faulted = true;
        _out.Init(new Feed(buffer));
        _out.Play();
    }

    protected override void Close()
    {
        var o = _out; _out = null;
        o?.Dispose();
        _device?.Dispose(); _device = null;
    }

    private sealed class Feed(DriftBuffer buffer) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.Rate, 2);
        public int Read(byte[] bytes, int offset, int count)
        {
            buffer.Read(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan(offset, count)));
            return count;
        }
    }
}

internal sealed class InputLink(DriftBuffer buffer) : DeviceLink
{
    private WasapiCapture? _in;
    private MMDevice? _device;
    protected override DataFlow Flow => DataFlow.Capture;

    protected override void Open(MMDevice device)
    {
        _device = device;
        buffer.Clear();
        _in = new WasapiCapture(device, true, 20) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.Rate, 2) };
        _in.DataAvailable += (_, e) =>
            buffer.Write(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded)));
        _in.RecordingStopped += (_, _) => Faulted = true;
        _in.StartRecording();
    }

    protected override void Close()
    {
        var i = _in; _in = null;
        i?.Dispose();
        _device?.Dispose(); _device = null;
    }
}
