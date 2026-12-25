using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gizmo.Core.Downloads;

public sealed class ToolException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record ToolProgress(string Name, double Fraction, int Step, int Steps);

/// <summary>
/// Fetches the programs that read links, from their official GitHub releases. Each file is compared with
/// the checksum its makers publish before it is ever run.
/// </summary>
public sealed partial class ToolManager
{
    private sealed record Tool(string Name, string File, string Repo, string Asset, string Checksums);

    private static readonly Tool[] Tools =
    {
        new("Link downloader (yt-dlp)", "yt-dlp.exe", "yt-dlp/yt-dlp", "yt-dlp.exe", "SHA2-256SUMS"),
        new("YouTube helper (Deno)", "deno.exe", "denoland/deno", "deno-x86_64-pc-windows-msvc.zip", "deno-x86_64-pc-windows-msvc.zip.sha256sum"),
    };

    [GeneratedRegex("[0-9A-Fa-f]{64}")] private static partial Regex Hash();

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly SemaphoreSlim _one = new(1, 1);

    public ToolManager(HttpClient? http = null, string? folder = null)
    {
        _folder = folder ?? AppPaths.Tools;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0) _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Gizmo", "1.0"));
    }

    public string Downloader => Path.Combine(_folder, "yt-dlp.exe");
    public string Deno => Path.Combine(_folder, "deno.exe");
    public bool Ready => File.Exists(Downloader) && File.Exists(Deno);
    private string VersionFile => Path.Combine(_folder, "versions.json");

    /// <summary>Fetches whatever is missing. With <paramref name="update"/>, also replaces outdated tools.</summary>
    /// <returns>True if something new was installed.</returns>
    public async Task<bool> EnsureAsync(bool update, IProgress<ToolProgress>? progress = null, CancellationToken cancel = default)
    {
        await _one.WaitAsync(cancel);
        try
        {
            Directory.CreateDirectory(_folder);
            var versions = ReadVersions();
            var needed = new List<(Tool Tool, string Tag)>();
            foreach (var t in Tools)
            {
                bool present = File.Exists(Path.Combine(_folder, t.File));
                if (present && !update) continue;
                var tag = await LatestTagAsync(t, cancel);
                if (!present || versions.GetValueOrDefault(t.File) != tag) needed.Add((t, tag));
            }
            for (int i = 0; i < needed.Count; i++)
            {
                var (tool, tag) = needed[i];
                int step = i;
                await InstallAsync(tool, tag, f => progress?.Report(new ToolProgress(tool.Name, f, step + 1, needed.Count)), cancel);
                versions[tool.File] = tag;
                File.WriteAllText(VersionFile, JsonSerializer.Serialize(versions));
            }
            if (update) File.WriteAllText(Path.Combine(_folder, "checked"), DateTime.UtcNow.ToString("O"));
            return needed.Count > 0;
        }
        catch (HttpRequestException ex) { throw new ToolException("The download tools could not be fetched. Check your internet connection and try again.", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ToolException("The download tools could not be saved. Check that the disk is not full.", ex); }
        catch (TaskCanceledException ex) when (!cancel.IsCancellationRequested) { throw new ToolException("The download tools took too long to arrive. Try again.", ex); }
        finally { _one.Release(); }
    }

    /// <summary>Sites change often, so the downloader is refreshed every few days.</summary>
    public bool UpdateDue
    {
        get
        {
            try { return DateTime.UtcNow - File.GetLastWriteTimeUtc(Path.Combine(_folder, "checked")) > TimeSpan.FromDays(3); }
            catch { return true; }
        }
    }

    private Dictionary<string, string> ReadVersions()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(VersionFile)) ?? new(); }
        catch { return new(); }
    }

    private async Task<string> LatestTagAsync(Tool tool, CancellationToken cancel)
    {
        // The "latest" page redirects to the newest version. Unlike GitHub's API it has no hourly limit.
        using var request = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{tool.Repo}/releases/latest");
        using var response = await _http.SendAsync(request, cancel);
        response.EnsureSuccessStatusCode();
        var final = response.RequestMessage!.RequestUri!.AbsolutePath;
        int at = final.LastIndexOf("/tag/", StringComparison.Ordinal);
        if (at < 0) throw new ToolException($"{tool.Name}: no release was found.");
        return Uri.UnescapeDataString(final[(at + 5)..]);
    }

    private async Task InstallAsync(Tool tool, string tag, Action<double> progress, CancellationToken cancel)
    {
        var root = $"https://github.com/{tool.Repo}/releases/download/{Uri.EscapeDataString(tag)}/";
        var sums = await _http.GetStringAsync(root + tool.Checksums, cancel);
        var expected = FindHash(sums, tool.Asset) ?? throw new ToolException($"{tool.Name}: the published checksum was not found.");
        var part = Path.Combine(_folder, tool.Asset + ".part");
        try
        {
            string actual;
            using (var response = await _http.GetAsync(root + tool.Asset, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0, got = 0;
                using var sha = SHA256.Create();
                await using var from = await response.Content.ReadAsStreamAsync(cancel);
                await using var to = File.Create(part);
                var buffer = new byte[81920];
                int n;
                while ((n = await from.ReadAsync(buffer, cancel)) > 0)
                {
                    await to.WriteAsync(buffer.AsMemory(0, n), cancel);
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    got += n;
                    if (total > 0) progress((double)got / total);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                actual = Convert.ToHexString(sha.Hash!);
            }
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new ToolException($"{tool.Name}: the file did not match its published checksum, so it was not installed.");

            var fresh = part;
            if (tool.Asset.EndsWith(".zip"))
            {
                fresh = Path.Combine(_folder, tool.File + ".new");
                using var zip = ZipFile.OpenRead(part);
                (zip.GetEntry(tool.File) ?? throw new ToolException($"{tool.Name}: the download was incomplete.")).ExtractToFile(fresh, true);
            }
            var target = Path.Combine(_folder, tool.File);
            var old = target + ".old";
            if (File.Exists(target))
            {
                try { File.Delete(old); } catch { old = target + "." + Guid.NewGuid().ToString("N")[..6] + ".old"; }
                File.Move(target, old); // a running program can be renamed, but not overwritten
            }
            File.Move(fresh, target);
            foreach (var f in Directory.GetFiles(_folder, "*.old")) try { File.Delete(f); } catch { }
        }
        finally { try { File.Delete(part); } catch { } }
    }

    internal static string? FindHash(string sums, string asset)
    {
        var lines = sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
            if (line.EndsWith(" " + asset) || line.EndsWith("*" + asset))
                if (Hash().Match(line) is { Success: true } m) return m.Value;
        var all = Hash().Matches(sums);
        return all.Count == 1 ? all[0].Value : null; // a checksum file for a single download
    }
}
