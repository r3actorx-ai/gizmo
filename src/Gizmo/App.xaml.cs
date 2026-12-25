using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using Gizmo.Core;
using Gizmo.Services;
using Gizmo.Themes;
using Gizmo.Views;

namespace Gizmo;

public partial class App : Application
{
    private static readonly string Channel = "Gizmo." + Environment.UserName + (Environment.GetEnvironmentVariable("GIZMO_DATA") is not { } data ? "" : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)))[..8]);
    private Mutex? _single;
    private AppHost? _host;
    private TrayService? _tray;
    private bool _crashShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnCrash;
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log(a.ExceptionObject as Exception);

        if (e.Args.Contains("--fetch-tools"))
        {
            Theme.All[0].Apply(Resources);
            var fetch = new FetchToolsWindow();
            fetch.Closed += (_, _) => Shutdown(fetch.Succeeded ? 0 : 1);
            fetch.Show();
            return;
        }

        if (e.Args.Contains("--name-mic")) // started with administrator rights, only for this
        {
            int result = 1;
            try { result = Core.Audio.GizmoMic.Name() ? 0 : 1; }
            catch (Exception ex) { Log(ex); }
            Shutdown(result);
            return;
        }

        if (e.Args is ["--apply-update", var staged])
        {
            Task.Run(() => UpdateService.ApplyElevatedAsync(staged)).ContinueWith(t => Dispatcher.Invoke(() => Shutdown(t.Result)));
            return;
        }
        if (e.Args.Contains("--updated")) // the old Gizmo is still saying goodbye
            for (int i = 0; i < 80 && Mutex.TryOpenExisting(@"Local\" + Channel, out var old); i++) { old.Dispose(); Thread.Sleep(150); }

        if (e.Args.Contains("--quit")) // used by the setup before it replaces files
        {
            Knock(2);
            for (int i = 0; i < 40 && Mutex.TryOpenExisting(@"Local\" + Channel, out var running); i++) { running.Dispose(); Thread.Sleep(150); }
            Shutdown();
            return;
        }

        _single = new Mutex(true, @"Local\" + Channel, out bool first);
        if (!first)
        {
            Knock(1);
            Shutdown();
            return;
        }

        _host = new AppHost(Dispatcher);
        _host.ApplyTheme();
        var window = new MainWindow(_host);
        MainWindow = window;
        _tray = new TrayService(_host, window.Reveal, Quit);
        window.QuitRequested += Quit;
        window.RestartRequested += () => { Quit(); System.Diagnostics.Process.Start(Environment.ProcessPath!, "--updated"); };
        _host.Start(window);
        bool hidden = e.Args.Contains("--tray") && _host.Settings.StartMinimized && _host.Settings.SetupDone;
        if (!hidden) window.Show();
        if (e.Args.Contains("--updated")) _host.Say($"Gizmo is now version {UpdateService.Current}");
        _ = ListenAsync(window);
    }

    /// <summary>Tells the Gizmo that is already running to show itself (1) or to quit (2).</summary>
    private static void Knock(byte word)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Channel, PipeDirection.Out);
            pipe.Connect(1500);
            pipe.WriteByte(word);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { }
    }

    private async Task ListenAsync(MainWindow window)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Channel, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                var word = new byte[1];
                if (await pipe.ReadAsync(word) == 1 && word[0] == 2) { Quit(); return; }
                window.Reveal();
            }
            catch (IOException) { await Task.Delay(1000); }
        }
    }

    private void Quit()
    {
        (MainWindow as MainWindow)?.PrepareToQuit();
        _tray?.Dispose();
        _host?.Dispose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        (MainWindow as MainWindow)?.PrepareToQuit();
        _host?.Dispose();
        base.OnSessionEnding(e);
    }

    private void OnCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        e.Handled = true;
        if (_host != null && MainWindow is { IsLoaded: true }) { _host.Say("Something went wrong. Details were saved in Gizmo's log.", true); return; }
        if (_crashShown) return;
        _crashShown = true;
        MessageBox.Show("Gizmo could not start.\n\nDetails are in " + LogFile, "Gizmo", MessageBoxButton.OK, MessageBoxImage.Error);
        Quit();
    }

    private static string LogFile => Path.Combine(AppPaths.Data, "log.txt");

    internal static void Log(Exception? ex)
    {
        try
        {
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 500_000) File.Delete(LogFile);
            File.AppendAllText(LogFile, $"{DateTime.Now:u} {ex}\n\n");
        }
        catch (IOException) { }
    }
}
