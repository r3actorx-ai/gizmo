using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Gizmo.Core.Audio;
using Gizmo.Core.Library;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Gizmo.Core.Downloads;

public sealed record RemoteEntry(string Url, string Title, double DurationSeconds);
public sealed record RemotePlaylist(string Title, string? ImageUrl, List<RemoteEntry> Entries);
public sealed record DownloadedSong(string File, string Title, string? Artist, string? ImageUrl, double DurationSeconds);
public enum DownloadStage { Preparing, Downloading, Finishing }

public interface IDownloader
{
    /// <summary>Lists a playlist, or returns null if the link is a single song.</summary>
    Task<RemotePlaylist?> ListAsync(string url, CancellationToken cancel);
    Task<DownloadedSong> FetchAsync(string url, string folder, Action<DownloadStage, double> progress, CancellationToken cancel);
}

/// <summary>Runs yt-dlp and turns what it brings into a normal .m4a or .mp3 file.</summary>
public sealed class Downloader(ToolManager tools) : IDownloader
{
    private volatile bool _useRelay;

    public async Task<RemotePlaylist?> ListAsync(string url, CancellationToken cancel)
    {
        var output = await RunWithRetryAsync(url, new[] { "--flat-playlist", "-J" }, null, cancel);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;
        if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return null;
        var list = new List<RemoteEntry>();
        foreach (var e in entries.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var link = Text(e, "url") ?? Text(e, "webpage_url");
            if (link == null || !Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) continue;
            var title = Text(e, "title") ?? TitleFromLink(u);
            list.Add(new RemoteEntry(link, title, Number(e, "duration")));
        }
        return new RemotePlaylist(Text(root, "title") ?? "Playlist", LastThumbnail(root), list);
    }

    public async Task<DownloadedSong> FetchAsync(string url, string folder, Action<DownloadStage, double> progress, CancellationToken cancel)
    {
        var work = Directory.CreateDirectory(Path.Combine(AppPaths.Temp, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string? file = null;
            JsonElement info = default;
            progress(DownloadStage.Preparing, 0);
            await RunWithRetryAsync(url, new[]
            {
                "--no-playlist", "--no-mtime", "--no-simulate", "--progress", "--newline", "--playlist-items", "1",
                "-f", "ba[ext=m4a]/ba[ext=mp3]/ba/b[acodec!=none]/b", "-o", Path.Combine(work, "sound.%(ext)s"),
                "--print", "before_dl:GZI|%(.{title,track,artist,uploader,duration,thumbnail})j", "--print", "after_move:GZF|%(filepath)s",
                "--progress-template", "download:GZP|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.fragment_index)s|%(progress.fragment_count)s",
            }, line =>
            {
                if (line.StartsWith("GZP|")) { if (ReadProgress(line) is { } p) progress(DownloadStage.Downloading, p); }
                else if (line.StartsWith("GZI|")) { try { info = JsonDocument.Parse(line[4..]).RootElement.Clone(); } catch (JsonException) { } }
                else if (line.StartsWith("GZF|")) file = line[4..].Trim();
            }, cancel);

            if (file == null || !File.Exists(file)) file = Directory.GetFiles(work).FirstOrDefault(f => !f.EndsWith(".part"));
            if (file == null) throw new DownloadException(FailureKind.Unknown, "The site did not hand over any sound.");

            var track = Text(info, "track");
            if (track != null && track.StartsWith("original sound", StringComparison.OrdinalIgnoreCase)) track = null; // TikTok's name for everything
            var title = OneLine(track ?? Text(info, "title") ?? "Untitled");
            progress(DownloadStage.Finishing, 0);
            var target = await Task.Run(() => Finish(file, folder, title, p => progress(DownloadStage.Finishing, p), cancel), cancel);
            return new DownloadedSong(target, title, Text(info, "artist") ?? Text(info, "uploader"), HttpsOnly(Text(info, "thumbnail")),
                AudioDecoder.GetDuration(target).TotalSeconds);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    /// <summary>Rewrites streamed files as ordinary ones. As delivered, they have no length and cannot be skipped through.</summary>
    private static string Finish(string file, string folder, string title, Action<double> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        if (Path.GetExtension(file).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            var mp3 = SoundLibrary.UniquePath(folder, title, ".mp3");
            File.Move(file, mp3);
            return mp3;
        }
        var ready = file + ".ready.m4a";
        WaveStream reader;
        ISampleProvider samples;
        try { (reader, samples) = AudioDecoder.Open(file); }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            throw unchecked((uint)ex.HResult) == 0xC00D36B3
                ? new DownloadException(FailureKind.NoSound, "There is no sound in this post.")
                : new DownloadException(FailureKind.Local, "The sound arrived in a format Windows cannot read.");
        }
        using (reader)
        {
            var counted = new CountingProvider(samples, reader.TotalTime, progress, cancel);
            MediaFoundationEncoder.EncodeToAac(new SampleToWaveProvider16(counted), ready, 192000);
        }
        cancel.ThrowIfCancellationRequested();
        var target = SoundLibrary.UniquePath(folder, title, ".m4a");
        File.Move(ready, target);
        return target;
    }

    private sealed class CountingProvider(ISampleProvider source, TimeSpan total, Action<double> progress, CancellationToken cancel) : ISampleProvider
    {
        private long _read;
        private int _tick;
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            cancel.ThrowIfCancellationRequested();
            int n = source.Read(buffer, offset, count);
            _read += n;
            if (total > TimeSpan.Zero && _tick++ % 20 == 0) progress(Math.Min(1, _read / (total.TotalSeconds * AudioFormat.BlockSamples * 100)));
            return n;
        }
    }

    private async Task<string> RunWithRetryAsync(string url, string[] args, Action<string>? onLine, CancellationToken cancel)
    {
        await tools.EnsureAsync(false, null, cancel);
        bool updated = false;
        while (true)
        {
            bool relayed = _useRelay;
            try { return await RunAsync(url, args, onLine, relayed, cancel); }
            catch (DownloadException ex) when (ex.Kind == FailureKind.Network && !relayed) { _useRelay = true; } // address lookup trouble: go through Windows
            catch (DownloadException ex) when (ex.Kind == FailureKind.Unknown && !updated)
            {
                updated = true;
                bool fresh;
                try { fresh = await tools.EnsureAsync(true, null, cancel); } catch (ToolException) { fresh = false; }
                if (!fresh) throw;
            }
        }
    }

    private async Task<string> RunAsync(string url, string[] args, Action<string>? onLine, bool relayed, CancellationToken cancel)
    {
        using var relay = relayed ? new LocalRelay() : null;
        var start = new ProcessStartInfo(tools.Downloader)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = AppPaths.Temp,
        };
        foreach (var a in new[] { "--no-config", "--no-warnings", "--encoding", "utf-8", "--socket-timeout", "20", "--retries", "3", "--no-cache-dir",
                     "--no-js-runtimes", "--js-runtimes", "deno:" + tools.Deno }) start.ArgumentList.Add(a);
        if (relay != null) { start.ArgumentList.Add("--proxy"); start.ArgumentList.Add(relay.Address); }
        foreach (var a in args) start.ArgumentList.Add(a);
        start.ArgumentList.Add("--"); // everything after this is a link, never an option
        start.ArgumentList.Add(url);

        using var process = new Process { StartInfo = start };
        var output = new StringBuilder();
        var errors = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) { if (onLine != null) onLine(e.Data); else output.AppendLine(e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) { if (e.Data.StartsWith("GZP|")) onLine?.Invoke(e.Data); else errors.AppendLine(e.Data); } };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(cancel); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); process.WaitForExit(3000); } catch { }
            throw;
        }
        process.WaitForExit(); // lets the last lines arrive
        if (process.ExitCode != 0) throw DownloadErrors.Explain(errors.ToString());
        return output.ToString();
    }

    internal static double? ReadProgress(string line)
    {
        var p = line.Split('|');
        double? N(int i) => i < p.Length && double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        if (N(5) is > 1 and { } pieces && N(4) is { } piece) return Math.Clamp(piece / pieces, 0, 1);
        var total = N(2) ?? N(3);
        return total > 0 && N(1) is { } got ? Math.Clamp(got / total.Value, 0, 1) : null;
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
    private static double Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static string? HttpsOnly(string? s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme == "https" ? s : null;
    private static string OneLine(string s)
    {
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); // captions can be long and have line breaks
        return s.Length > 90 ? s[..(char.IsHighSurrogate(s[88]) ? 88 : 89)].TrimEnd() + "…" : s;
    }
    private static string TitleFromLink(Uri u) => Uri.UnescapeDataString(u.Segments.Last().Trim('/')).Replace('-', ' ');
    private static string? LastThumbnail(JsonElement e) =>
        e.TryGetProperty("thumbnails", out var t) && t.ValueKind == JsonValueKind.Array && t.GetArrayLength() > 0 ? HttpsOnly(Text(t[t.GetArrayLength() - 1], "url")) : null;
}
