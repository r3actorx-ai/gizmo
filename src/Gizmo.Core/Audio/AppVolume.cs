using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace Gizmo.Core.Audio;

/// <summary>
/// Sets how loud a captured app is for you, while keeping it unchanged for others. Windows applies an app's volume
/// before capture, so the engine multiplies the captured sound back up by the same factor.
/// </summary>
public sealed class AppVolume
{
    public const float Floor = 0.001f; // -60 dB: silent to the ear, still exact enough to restore

    public static float Clamp(float volume) => Math.Clamp(volume, Floor, 1f);
    public static float Compensation(float volume) => 1f / Clamp(volume);

    /// <summary>Applies a volume to every sound session of the app. Returns the previous volume, or null if it has none yet.</summary>
    public static float? Set(string processName, float? volume)
    {
        var ids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName(processName)) using (p) ids.Add((uint)p.Id);
        if (ids.Count == 0) return null;
        float? before = null;
        using var e = new MMDeviceEnumerator();
        foreach (var device in e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        using var session = sessions[i];
                        if (!ids.Contains(session.GetProcessID)) continue;
                        before ??= session.SimpleAudioVolume.Volume;
                        if (volume is { } v) session.SimpleAudioVolume.Volume = Clamp(v);
                    }
                }
                catch { /* devices and sessions can vanish while we look */ }
            }
        }
        return before;
    }
}
