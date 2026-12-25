using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Gizmo.Core.Updates;

public sealed class UpdateFile
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/// <summary>A group of files that is downloaded together, for example only Gizmo's own programs.</summary>
public sealed class UpdatePart
{
    /// <summary>Address below the update source, for example "gizmo-1.2.0.zip".</summary>
    public string Url { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public List<UpdateFile> Files { get; set; } = new();
}

public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string Notes { get; set; } = "";
    public List<UpdatePart> Parts { get; set; } = new();
}

public sealed record AvailableUpdate(UpdateManifest Manifest, Version Version, List<UpdatePart> Needed, List<UpdateFile> Changed)
{
    public long DownloadSize => Needed.Sum(p => p.Size);
}

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Updates Gizmo in place. It compares every installed file with the new version, downloads only the parts that
/// differ, checks them, and swaps them in. Sounds and settings live elsewhere and are never touched.
/// </summary>
public sealed class Updater(HttpClient http, string source, string appFolder, string stagingRoot, Version current)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly string _source = source.TrimEnd('/') + "/";

    /// <summary>Returns the newer version, or null if this one is the newest.</summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancel = default)
    {
        UpdateManifest m;
        try { m = JsonSerializer.Deserialize<UpdateManifest>(await http.GetStringAsync(_source + "update.json", cancel), Json) ?? new(); }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; } // nothing published yet
        catch (HttpRequestException ex) { throw new UpdateException("Gizmo could not look for updates. Check your internet connection.", ex); }
        catch (JsonException ex) { throw new UpdateException("The update information could not be read.", ex); }
        catch (TaskCanceledException ex) when (!cancel.IsCancellationRequested) { throw new UpdateException("Looking for updates took too long.", ex); }
        if (!Version.TryParse(m.Version, out var version) || version <= current) return null;
        if (m.Parts.SelectMany(p => p.Files).Any(f => !IsSafe(f.Path)) || m.Parts.Any(p => !IsSafe(p.Url))) throw new UpdateException("The update was refused because it is not built correctly.");

        return await Task.Run(() =>
        {
            var needed = new List<UpdatePart>();
            var changed = new List<UpdateFile>();
            foreach (var part in m.Parts)
            {
                var differ = part.Files.Where(f => !Matches(Path.Combine(appFolder, f.Path), f.Sha256)).ToList();
                if (differ.Count == 0) continue;
                needed.Add(part);
                changed.AddRange(differ);
            }
            return new AvailableUpdate(m, version, needed, changed);
        }, cancel);
    }

    internal static bool IsSafe(string path) =>
        path.Length is > 0 and < 200 && !Path.IsPathRooted(path) && !path.Contains(':') && path.Split('/', '\\').All(p => p is not ("" or "." or ".."));

    /// <summary>Downloads and checks the changed files. Returns the folder that holds them.</summary>
    public async Task<string> DownloadAsync(AvailableUpdate update, Action<double>? progress, CancellationToken cancel)
    {
        var folder = Path.Combine(stagingRoot, update.Version.ToString());
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            long total = Math.Max(1, update.DownloadSize), got = 0;
            foreach (var part in update.Needed)
            {
                var zip = Path.Combine(folder, "part.zip");
                using (var response = await http.GetAsync(_source + part.Url, HttpCompletionOption.ResponseHeadersRead, cancel))
                {
                    response.EnsureSuccessStatusCode();
                    await using var from = await response.Content.ReadAsStreamAsync(cancel);
                    await using var to = File.Create(zip);
                    var buffer = new byte[81920];
                    int n;
                    while ((n = await from.ReadAsync(buffer, cancel)) > 0)
                    {
                        await to.WriteAsync(buffer.AsMemory(0, n), cancel);
                        got += n;
                        if (got > total + 1024) throw new UpdateException("The update was refused because it is larger than announced.");
                        progress?.Invoke(Math.Min(1, (double)got / total));
                    }
                }
                if (!Matches(zip, part.Sha256)) throw new UpdateException("The update arrived damaged. Try again.");
                using (var archive = ZipFile.OpenRead(zip))
                    foreach (var file in part.Files.Where(update.Changed.Contains))
                    {
                        var entry = archive.GetEntry(file.Path.Replace('\\', '/')) ?? throw new UpdateException("The update is incomplete.");
                        var target = Path.Combine(folder, "files", file.Path);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        entry.ExtractToFile(target);
                        if (!Matches(target, file.Sha256)) throw new UpdateException("The update arrived damaged. Try again.");
                    }
                File.Delete(zip);
            }
            return Path.Combine(folder, "files");
        }
        catch (HttpRequestException ex) { throw new UpdateException("The update could not be downloaded. Check your internet connection.", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { throw new UpdateException("The update could not be saved. Check that the disk is not full.", ex); }
    }

    /// <summary>
    /// Swaps the new files in. Windows allows renaming programs while they run, so Gizmo can do this itself.
    /// If any step fails, everything goes back to how it was.
    /// </summary>
    public void Install(AvailableUpdate update, string staged)
    {
        var swapped = new List<(string Target, string? Old)>();
        try
        {
            foreach (var f in update.Changed) // first bring everything over, so the swap itself is quick
            {
                var target = Path.Combine(appFolder, f.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(staged, f.Path), target + ".new", true);
                if (!Matches(target + ".new", f.Sha256)) throw new UpdateException("The update was changed on its way. Nothing was installed.");
            }
            foreach (var f in update.Changed)
            {
                var target = Path.Combine(appFolder, f.Path);
                string? old = null;
                if (File.Exists(target))
                {
                    old = target + "." + Guid.NewGuid().ToString("N")[..6] + ".old";
                    File.Move(target, old);
                }
                swapped.Add((target, old));
                File.Move(target + ".new", target);
            }
        }
        catch (Exception ex)
        {
            foreach (var (target, old) in Enumerable.Reverse(swapped))
                try
                {
                    if (File.Exists(target)) File.Delete(target);
                    if (old != null) File.Move(old, target);
                }
                catch (IOException) { }
            CleanUp();
            if (ex is UpdateException) throw;
            throw new UpdateException("The update could not be installed. Gizmo stays as it was.", ex);
        }
        try { Directory.Delete(Path.GetDirectoryName(staged)!, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>True if this person may change the folder Gizmo is installed in.</summary>
    public bool CanWrite()
    {
        var probe = Path.Combine(appFolder, "." + Guid.NewGuid().ToString("N"));
        try { File.WriteAllText(probe, ""); File.Delete(probe); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Removes what an earlier update left behind.</summary>
    public void CleanUp()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(appFolder, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".old") || f.EndsWith(".new")).ToList())
                try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Matches(string file, string sha256)
    {
        try
        {
            using var s = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(s)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
