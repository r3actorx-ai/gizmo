using System.ComponentModel;
using System.Runtime.CompilerServices;
using Gizmo.Core.Library;

namespace Gizmo.Core.Downloads;

public enum JobState { Waiting, Working, Done, Failed, Cancelled }

/// <summary>One song on its way, for the progress list.</summary>
public sealed class DownloadJob : INotifyPropertyChanged
{
    private string _title;
    private JobState _state;
    private double _progress;
    private string _status = "Waiting";

    internal DownloadJob(string url, string title) { Url = url; _title = title; }

    public string Url { get; }
    public string Title { get => _title; internal set => Set(ref _title, value); }
    public JobState State { get => _state; internal set { Set(ref _state, value); Raise(nameof(Active)); } }
    public double Progress { get => _progress; internal set => Set(ref _progress, value); }
    public string Status { get => _status; internal set => Set(ref _status, value); }
    public bool Active => State is JobState.Waiting or JobState.Working;
    public LibraryItem? Item { get; internal set; }
    internal FailureKind? Failure;
    internal readonly CancellationTokenSource Cancel = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }
}

public sealed record PlaylistOutcome(Playlist Playlist, int Saved, List<string> Skipped, string? Reason, bool Cancelled);

/// <summary>Downloads songs into the library, two at a time.</summary>
public sealed class DownloadManager(IDownloader downloader, SoundLibrary library, Func<string> musicFolder)
{
    private readonly SemaphoreSlim _slots = new(2, 2);

    /// <summary>Raised from any thread.</summary>
    public event Action<DownloadJob>? JobAdded;

    public Task<RemotePlaylist?> ListAsync(string url, CancellationToken cancel = default) => downloader.ListAsync(url, cancel);

    public async Task<DownloadJob> DownloadAsync(string url, string title, ItemKind kind = ItemKind.Music)
    {
        var job = new DownloadJob(url, title);
        JobAdded?.Invoke(job);
        await RunAsync(job, kind, null);
        return job;
    }

    public static void Cancel(DownloadJob job) => job.Cancel.Cancel();

    /// <summary>Creates the playlist at once and fills it, in the original order, as songs arrive.</summary>
    public async Task<PlaylistOutcome> DownloadPlaylistAsync(RemotePlaylist remote, string url, Playlist playlist, CancellationToken cancel = default)
    {
        playlist.SourceUrl = url;
        library.Add(playlist);
        var jobs = remote.Entries.Select(e => new DownloadJob(e.Url, e.Title)).ToList();
        foreach (var j in jobs) JobAdded?.Invoke(j);
        int refused = 0;
        using var giveUp = new CancellationTokenSource();
        string? reason = null;
        using var stopAll = cancel.Register(() => { foreach (var j in jobs) j.Cancel.Cancel(); });

        await Task.WhenAll(jobs.Select(job => RunAsync(job, ItemKind.Music, () =>
        {
            if (job.State == JobState.Done) { refused = 0; library.Edit(() => InsertInOrder(playlist, jobs, job)); }
            else if (job.State == JobState.Failed)
            {
                // A site that turns us away will do so for every song. Stop instead of asking hundreds of times.
                if (job.Failure is FailureKind.SiteRefused or FailureKind.Network && Interlocked.Increment(ref refused) >= 3)
                {
                    reason ??= job.Status;
                    giveUp.Cancel();
                    foreach (var j in jobs.Where(j => j.State == JobState.Waiting)) j.Cancel.Cancel();
                }
            }
        }, giveUp.Token)));
        return new PlaylistOutcome(playlist, jobs.Count(j => j.State == JobState.Done),
            jobs.Where(j => j.State != JobState.Done).Select(j => j.Title).ToList(), reason, cancel.IsCancellationRequested);
    }

    private static void InsertInOrder(Playlist playlist, List<DownloadJob> jobs, DownloadJob done)
    {
        int at = 0;
        foreach (var earlier in jobs.TakeWhile(j => j != done))
            if (earlier.Item != null && playlist.ItemIds.LastIndexOf(earlier.Item.Id) is >= 0 and var i) at = Math.Max(at, i + 1);
        playlist.ItemIds.Insert(at, done.Item!.Id);
    }

    private async Task RunAsync(DownloadJob job, ItemKind kind, Action? finished, CancellationToken giveUp = default)
    {
        bool slot = false;
        try
        {
            await _slots.WaitAsync(job.Cancel.Token);
            slot = true;
            giveUp.ThrowIfCancellationRequested();
            if (library.FindBySource(job.Url) is { } known)
            {
                job.Item = known;
                job.Progress = 1;
                job.Status = "Already in Gizmo";
                job.State = JobState.Done;
                return;
            }
            job.State = JobState.Working;
            job.Status = "Getting ready";
            var folder = Path.Combine(musicFolder(), kind == ItemKind.Sound ? "Sounds" : "Music");
            var song = await downloader.FetchAsync(job.Url, folder, (stage, p) =>
            {
                job.Status = stage switch { DownloadStage.Preparing => "Getting ready", DownloadStage.Downloading => "Downloading", _ => "Finishing" };
                job.Progress = stage switch { DownloadStage.Preparing => 0, DownloadStage.Downloading => p * 0.9, _ => 0.9 + p * 0.1 };
            }, job.Cancel.Token);
            job.Title = song.Title;
            job.Item = new LibraryItem
            {
                Kind = kind, Title = song.Title, Artist = song.Artist, File = song.File, SourceUrl = job.Url, ImageUrl = song.ImageUrl, DurationSeconds = song.DurationSeconds,
            };
            library.Add(job.Item);
            job.Progress = 1;
            job.Status = "Done";
            job.State = JobState.Done;
        }
        catch (OperationCanceledException) { job.Status = "Cancelled"; job.State = JobState.Cancelled; }
        catch (Exception ex)
        {
            job.Failure = (ex as DownloadException)?.Kind ?? FailureKind.Local;
            job.Status = ex is DownloadException or ToolException ? ex.Message
                : ex is IOException or UnauthorizedAccessException ? "The song could not be saved. Check the download folder and free disk space."
                : "Something went wrong with this download.";
            job.State = JobState.Failed;
        }
        finally
        {
            finished?.Invoke();
            if (slot) _slots.Release();
        }
    }
}
