using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gizmo.Core.Audio;

/// <summary>Captures the sound of one app (and its child processes) without touching anything else on the PC.</summary>
public sealed class ProcessLoopback : IDisposable
{
    private readonly DriftBuffer _buffer;
    private readonly AutoResetEvent _ready = new(false);
    private readonly Thread _thread;
    private volatile bool _stop;

    public int ProcessId { get; }
    public Exception? Error { get; private set; }
    public bool Running { get; private set; }

    /// <summary>Microsoft documents this feature from build 20348; it has worked in practice since 19041.</summary>
    public static bool IsSupported => Environment.OSVersion.Version.Build >= 19041;
    public static bool IsOfficiallySupported => Environment.OSVersion.Version.Build >= 20348;

    public ProcessLoopback(int processId, DriftBuffer target)
    {
        ProcessId = processId;
        _buffer = target;
        _thread = new Thread(Run) { IsBackground = true, Name = "Gizmo app capture", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Run()
    {
        IAudioClient? client = null;
        IntPtr format = IntPtr.Zero;
        try
        {
            client = Activate(ProcessId);
            format = Marshal.AllocHGlobal(18);
            Marshal.WriteInt16(format, 0, 3); // IEEE float
            Marshal.WriteInt16(format, 2, 2);
            Marshal.WriteInt32(format, 4, AudioFormat.Rate);
            Marshal.WriteInt32(format, 8, AudioFormat.Rate * 8);
            Marshal.WriteInt16(format, 12, 8);
            Marshal.WriteInt16(format, 14, 32);
            Marshal.WriteInt16(format, 16, 0);
            const uint loopback = 0x00020000, eventCallback = 0x00040000, autoConvert = 0x80000000, quality = 0x08000000;
            Check(client.Initialize(0, loopback | eventCallback | autoConvert | quality, 200000, 0, format, IntPtr.Zero));
            Check(client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle()));
            var iid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref iid, out var service));
            var capture = (IAudioCaptureClient)service;
            Check(client.Start());
            Running = true;

            var samples = new float[AudioFormat.Rate / 5 * 2];
            while (!_stop)
            {
                _ready.WaitOne(100);
                while (!_stop && capture.GetNextPacketSize(out uint packet) == 0 && packet > 0)
                {
                    Check(capture.GetBuffer(out var data, out uint frames, out uint flags, out _, out _));
                    int count = (int)frames * 2;
                    if (samples.Length < count) samples = new float[count];
                    if ((flags & 2) != 0) Array.Clear(samples, 0, count);
                    else Marshal.Copy(data, samples, 0, count);
                    capture.ReleaseBuffer(frames);
                    _buffer.Write(samples.AsSpan(0, count));
                }
            }
            client.Stop();
        }
        catch (Exception ex) { Error = ex; }
        finally
        {
            Running = false;
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
            if (client != null) Marshal.ReleaseComObject(client);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _ready.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(500);
    }

    /// <summary>Finds the main process of an app that runs as several processes, or 0 if it is not running.</summary>
    public static int FindRootProcess(string name)
    {
        var all = Process.GetProcessesByName(name);
        try
        {
            var withWindow = all.FirstOrDefault(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } });
            if (withWindow != null) return withWindow.Id;
            return all.OrderBy(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } }).FirstOrDefault()?.Id ?? 0;
        }
        finally { foreach (var p in all) p.Dispose(); }
    }

    private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    private static IAudioClient Activate(int pid)
    {
        var parameters = new ActivationParams { Type = 1, ProcessId = (uint)pid, Mode = 0 };
        IntPtr blob = Marshal.AllocHGlobal(Marshal.SizeOf<ActivationParams>());
        IntPtr variant = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.StructureToPtr(parameters, blob, false);
            for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(variant, i, 0);
            Marshal.WriteInt16(variant, 0, 65); // VT_BLOB
            Marshal.WriteInt32(variant, 8, Marshal.SizeOf<ActivationParams>());
            Marshal.WriteIntPtr(variant, 16, blob);
            var handler = new CompletionHandler();
            var iid = typeof(IAudioClient).GUID;
            Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, variant, handler, out var operation));
            if (!handler.Done.WaitOne(5000)) throw new TimeoutException("Windows did not start the app capture.");
            Check(operation.GetActivateResult(out int result, out var client));
            Check(result);
            return (IAudioClient)client;
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(variant);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams { public int Type; public uint ProcessId; public int Mode; }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid,
        IntPtr activationParams, IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation operation);

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object client);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject { }

    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEvent Done = new(false);
        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) { Done.Set(); return 0; }
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long standard, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
