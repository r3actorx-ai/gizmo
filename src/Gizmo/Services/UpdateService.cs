using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows.Threading;
using Gizmo.Core;
using Gizmo.Core.Updates;

namespace Gizmo.Services;

/// <summary>Looks for new versions of Gizmo and installs them when the person agrees.</summary>
public sealed class UpdateService
{
    /// <summary>Where updates come from. Built into the program, so nothing else can point it elsewhere.</summary>
    private static readonly string Source = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateSource")?.Value ?? "";
    public static Version Current { get; } = Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(1, 0, 0);
    private static Updater Create() => new(new HttpClient { Timeout = TimeSpan.FromMinutes(20) }, Source, AppContext.BaseDirectory, Path.Combine(AppPaths.Temp, "..", "update"), Current);

    private readonly Updater? _updater = Source == "" ? null : Create();
    private DispatcherTimer? _timer;

    public bool Enabled => _updater != null;
    public AvailableUpdate? Available { get; private set; }
    /// <summary>A newer version was found.</summary>
    public event Action? Found;

    public void Start()
    {
        if (_updater == null) return;
        _ = Task.Run(_updater.CleanUp);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _timer.Tick += (_, _) => _ = QuietCheckAsync();
        _timer.Start();
        _ = QuietCheckAsync();
    }

    private async Task QuietCheckAsync() { try { await CheckAsync(); } catch (UpdateException) { /* offline: the next check will tell */ } }

    public async Task<bool> CheckAsync()
    {
        if (_updater == null) return false;
        Available = await _updater.CheckAsync() ?? Available;
        if (Available != null) Found?.Invoke();
        return Available != null;
    }

    /// <summary>Downloads and installs. Afterwards Gizmo only needs to restart.</summary>
    public async Task InstallAsync(AvailableUpdate update, Action<double> progress, CancellationToken cancel)
    {
        var staged = await Task.Run(() => _updater!.DownloadAsync(update, progress, cancel), cancel);
        cancel.ThrowIfCancellationRequested();
        if (_updater!.CanWrite()) { await Task.Run(() => _updater.Install(update, staged)); return; }
        try // installed for all users: Windows asks for permission
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", ArgumentList = { "--apply-update", staged } })!;
            await p.WaitForExitAsync(CancellationToken.None);
            if (p.ExitCode != 0) throw new UpdateException("The update could not be installed. Gizmo stays as it was.");
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new UpdateException("Windows needs your permission to update Gizmo. Try again and choose Yes.", ex); }
    }

    /// <summary>The part that runs with administrator rights. It trusts only what it fetches itself, not the files it is handed.</summary>
    public static async Task<int> ApplyElevatedAsync(string staged)
    {
        try
        {
            var u = Create();
            if (await u.CheckAsync() is not { } update) return 1;
            u.Install(update, staged);
            return 0;
        }
        catch (Exception ex) { App.Log(ex); return 1; }
    }
}
