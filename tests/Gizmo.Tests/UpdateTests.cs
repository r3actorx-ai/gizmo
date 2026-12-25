using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gizmo.Core.Updates;

namespace Gizmo.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gizmo-test").FullName;
    private string App => Path.Combine(_dir, "app");
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Server : HttpMessageHandler
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public readonly List<string> Asked = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            var path = r.RequestUri!.ToString()["https://up.test/".Length..];
            Asked.Add(path);
            return Task.FromResult(Files.TryGetValue(path, out var b) ? new HttpResponseMessage { Content = new ByteArrayContent(b) } : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private readonly Server _server = new();
    private static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    private UpdatePart Part(string url, params (string Path, string Text)[] files)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var f in files) { using var s = zip.CreateEntry(f.Path).Open(); s.Write(Encoding.UTF8.GetBytes(f.Text)); }
        var bytes = ms.ToArray();
        _server.Files[url] = bytes;
        return new() { Url = url, Size = bytes.Length, Sha256 = Hash(bytes), Files = files.Select(f => new UpdateFile { Path = f.Path, Sha256 = Hash(Encoding.UTF8.GetBytes(f.Text)) }).ToList() };
    }

    private void Publish(string version, params UpdatePart[] parts) =>
        _server.Files["update.json"] = JsonSerializer.SerializeToUtf8Bytes(new UpdateManifest { Version = version, Notes = "New", Parts = parts.ToList() });

    private Updater New(string current = "1.0.0")
    {
        Directory.CreateDirectory(Path.Combine(App, "Assets"));
        File.WriteAllText(Path.Combine(App, "Gizmo.dll"), "old");
        File.WriteAllText(Path.Combine(App, "Assets", "page.html"), "same");
        File.WriteAllText(Path.Combine(App, "windows.dll"), "big");
        return new Updater(new HttpClient(_server), "https://up.test", App, Path.Combine(_dir, "staging"), Version.Parse(current));
    }

    [Fact]
    public async Task Only_the_changed_part_is_downloaded_and_other_files_stay()
    {
        var u = New();
        Publish("1.1.0", Part("download/v1.1.0/app.zip", ("Gizmo.dll", "new"), ("Assets/page.html", "same"), ("Extra.dll", "added")), Part("download/v1.0.0/windows.zip", ("windows.dll", "big")));
        File.WriteAllText(Path.Combine(App, "unins000.exe"), "mine");
        var found = (await u.CheckAsync())!;
        Assert.Equal(new[] { "Gizmo.dll", "Extra.dll" }, found.Changed.Select(c => c.Path));
        using (File.Open(Path.Combine(App, "Gizmo.dll"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) // like a program that is running
            u.Install(found, await u.DownloadAsync(found, null, default));
        Assert.DoesNotContain("download/v1.0.0/windows.zip", _server.Asked);
        Assert.Equal(("new", "added", "same", "mine"), (Read("Gizmo.dll"), Read("Extra.dll"), Read("Assets/page.html"), Read("unins000.exe")));
        u.CleanUp();
        Assert.Equal(5, Directory.GetFiles(App, "*", SearchOption.AllDirectories).Length);
        string Read(string f) => File.ReadAllText(Path.Combine(App, f));
    }

    [Theory]
    [InlineData("1.0.0")] [InlineData("0.9.0")] [InlineData("nonsense")]
    public async Task Same_older_or_broken_versions_are_ignored(string version)
    {
        var u = New();
        Publish(version, Part("download/a.zip", ("Gizmo.dll", "x")));
        Assert.Null(await u.CheckAsync());
    }

    [Fact]
    public async Task Nothing_published_yet_is_not_an_error() => Assert.Null(await New().CheckAsync());

    [Fact]
    public async Task A_damaged_download_is_never_installed()
    {
        var u = New();
        Publish("1.1.0", Part("download/a.zip", ("Gizmo.dll", "new")));
        var found = (await u.CheckAsync())!;
        _server.Files["download/a.zip"][10] ^= 1;
        await Assert.ThrowsAsync<UpdateException>(() => u.DownloadAsync(found, null, default));
        Assert.Equal("old", File.ReadAllText(Path.Combine(App, "Gizmo.dll")));
    }

    [Theory]
    [InlineData("../evil.dll")] [InlineData("C:/evil.dll")] [InlineData("a//b")] [InlineData("/x")]
    public async Task Files_outside_gizmos_folder_are_refused(string path)
    {
        var u = New();
        Publish("1.1.0", Part("download/a.zip", (path, "x")));
        await Assert.ThrowsAsync<UpdateException>(() => u.CheckAsync());
    }

    [Fact]
    public async Task A_failed_install_puts_everything_back()
    {
        var u = New();
        Publish("1.1.0", Part("download/a.zip", ("Gizmo.dll", "new"), ("windows.dll", "newer")));
        var found = (await u.CheckAsync())!;
        var staged = await u.DownloadAsync(found, null, default);
        using (File.Open(Path.Combine(App, "windows.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) // cannot be moved
            Assert.Throws<UpdateException>(() => u.Install(found, staged));
        Assert.Equal("old", File.ReadAllText(Path.Combine(App, "Gizmo.dll")));
        Assert.Equal("big", File.ReadAllText(Path.Combine(App, "windows.dll")));
        Assert.Equal(3, Directory.GetFiles(App, "*", SearchOption.AllDirectories).Length);
    }
}
