using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Gizmo.Core;
using Gizmo.Core.Playback;
using Gizmo.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Gizmo.Views;

/// <summary>YouTube's own player, visible in the window. Nothing is downloaded or saved.</summary>
public sealed class YouTubePlayer : Border, IRemotePlayer
{
    private const string Host = "player.gizmo.example"; // exists only inside this control
    private WebView2? _view;
    private Task? _starting;
    private TaskCompletionSource? _ready, _playing;
    private int _volume = 100;

    string IRemotePlayer.Name => "YouTube";
    /// <summary>The process whose sound goes into the mic, or 0 before the first video.</summary>
    public int ProcessId { get; private set; }
    /// <summary>The player started, or something changed in it, for example its own pause button.</summary>
    public event Action? Changed;
    /// <summary>Asks the window to make this control exist on screen, which the player needs once.</summary>
    public Action? NeedsWindow { get; set; }

    private async Task StartAsync()
    {
        NeedsWindow?.Invoke();
        _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
        Child = view;
        try
        {
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Data, "youtube"), options);
            await view.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (WebView2RuntimeNotFoundException)
        {
            throw new PlayerException("YouTube needs Microsoft Edge WebView2, which is missing on this PC. Install it from microsoft.com/edge/webview2, then try again.");
        }
        catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            App.Log(ex);
            throw new PlayerException("The YouTube player did not start. Restart Gizmo and try again.");
        }
        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "Assets", "player"), CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += OnMessage;
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{Host}/")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == "https") AppHost.Open(e.Uri); };
        core.ProcessFailed += (_, e) => { if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) Dispatcher.BeginInvoke(Reset); };
        ProcessId = (int)core.BrowserProcessId;
        core.Navigate($"https://{Host}/index.html");
        try { await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        catch (TimeoutException) { throw new PlayerException("YouTube could not be reached. Check your internet connection."); }
        _view = view;
        await view.ExecuteScriptAsync($"volume({_volume})");
        Changed?.Invoke();
    }

    private void Reset()
    {
        var old = Child as WebView2;
        Child = null;
        _view = null;
        _starting = null;
        ProcessId = 0;
        old?.Dispose();
        _playing?.TrySetException(new PlayerException("The YouTube player closed unexpectedly. Press play again."));
        Changed?.Invoke();
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith($"https://{Host}/")) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var kind = doc.RootElement.GetProperty("e").GetString();
        int n = doc.RootElement.TryGetProperty("n", out var v) ? v.GetInt32() : 0;
        switch (kind)
        {
            case "ready": _ready?.TrySetResult(); break;
            case "offline": _ready?.TrySetException(new PlayerException("YouTube could not be reached. Check your internet connection.")); break;
            case "state":
                if (n == 1) _playing?.TrySetResult();
                Changed?.Invoke();
                break;
            case "error":
                _playing?.TrySetException(n switch
                {
                    100 => new PlayerException("This video was removed or is private.", true),
                    101 or 150 => new PlayerException("The owner of this video only allows it on youtube.com. Try another upload of the song.", true),
                    2 => new PlayerException("YouTube does not know this video.", true),
                    _ => new PlayerException("YouTube could not play this video.", true),
                });
                break;
        }
    }

    private Task OnUi(Func<Task> work) => Dispatcher.CheckAccess() ? work() : Dispatcher.InvokeAsync(work).Task.Unwrap();
    private Task Run(string script) => OnUi(async () => { if (_view != null) await _view.ExecuteScriptAsync(script); });

    public Task PlayTracksAsync(IReadOnlyList<string> uris) => OnUi(async () =>
    {
        var id = uris[0].Split(':')[^1];
        if (id.Length is < 6 or > 20 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) throw new PlayerException("YouTube does not know this video.", true);
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = playing.Task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        _playing = playing;
        if (_view == null)
        {
            _starting ??= StartAsync();
            try { await _starting; } catch { _starting = null; (Child as WebView2)?.Dispose(); Child = null; ProcessId = 0; throw; }
        }
        if (playing.Task.IsCompleted) { await playing.Task; return; }
        await _view!.ExecuteScriptAsync($"load('{id}')");
        try { await playing.Task.WaitAsync(TimeSpan.FromSeconds(25)); }
        catch (TimeoutException) { throw new PlayerException("The video has not started. Look at the YouTube player in Gizmo: it may be asking you something."); }
    });

    public void Interrupt() => _playing?.TrySetCanceled();

    public Task PlayContextAsync(string contextUri, string? startUri, bool shuffle) => throw new NotSupportedException();
    public Task PauseAsync() => Run("player.pauseVideo()");
    public Task ResumeAsync() => Run("player.playVideo()");
    public Task NextAsync() => Task.CompletedTask;
    public Task PreviousAsync() => Task.CompletedTask;
    public Task SeekAsync(TimeSpan position) => Run(FormattableString.Invariant($"player.seekTo({position.TotalSeconds:0.00}, true)"));

    /// <summary>How loud you hear it, from 0 to 1. Returns the factor that gives others the full volume again.</summary>
    public float SetHeard(float level)
    {
        _volume = Math.Clamp((int)Math.Round(level * 100), 1, 100); // at 0 there would be nothing left for the mic
        _ = Run($"volume({_volume})");
        return 100f / _volume;
    }

    public async Task<RemoteState?> GetStateAsync()
    {
        string json = "null";
        await OnUi(async () => { if (_view != null) json = await _view.ExecuteScriptAsync("info()"); });
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var r = doc.RootElement;
        int state = r.GetProperty("state").GetInt32();
        double at = r.GetProperty("at").GetDouble();
        // 0 ended, 1 playing, 2 paused, 3 loading, -1 not started (an advert, for example)
        bool playing = state is 1 or 3 or -1;
        var position = state == 0 ? 0 : playing ? at : Math.Max(at, 1);
        return new RemoteState(playing, "youtube:video:" + r.GetProperty("id").GetString(), "", "", null, TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(r.GetProperty("length").GetDouble()));
    }
}
