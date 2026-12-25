using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Gizmo.Core.Downloads;

/// <summary>
/// The downloader looks up addresses by itself, which fails behind some routers where Windows has no trouble.
/// This relay runs only during a download, accepts only this PC, and passes encrypted traffic through unread.
/// </summary>
internal sealed class LocalRelay : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    public LocalRelay()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    public string Address => $"http://gizmo:{_secret}@127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); } catch { return; }
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var near = client.GetStream();
                var head = await ReadHeadAsync(near);
                var lines = head.Split("\r\n");
                var request = lines[0].Split(' ');
                var expected = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("gizmo:" + _secret));
                bool known = lines.Any(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase) && l[20..].Trim() == expected);
                if (!known) { await ReplyAsync(near, "407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"gizmo\""); return; }
                if (request.Length < 2 || request[0] != "CONNECT") { await ReplyAsync(near, "405 Method Not Allowed"); return; }
                int colon = request[1].LastIndexOf(':');
                if (colon < 1 || !int.TryParse(request[1][(colon + 1)..], out int port)) { await ReplyAsync(near, "400 Bad Request"); return; }

                using var far = new TcpClient();
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(20));
                    await far.ConnectAsync(request[1][..colon].Trim('[', ']'), port, limit.Token);
                }
                catch { await ReplyAsync(near, "502 Bad Gateway"); return; }
                await near.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), _stop.Token);
                var remote = far.GetStream();
                await Task.WhenAny(near.CopyToAsync(remote, _stop.Token), remote.CopyToAsync(near, _stop.Token));
            }
            catch { /* one side hung up */ }
        }
    }

    private async Task<string> ReadHeadAsync(NetworkStream s)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 16384 && await s.ReadAsync(one, _stop.Token) == 1)
        {
            bytes.Add(one[0]);
            if (bytes.Count >= 4 && bytes[^1] == '\n' && bytes[^2] == '\r' && bytes[^3] == '\n' && bytes[^4] == '\r') break;
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static Task ReplyAsync(NetworkStream s, string status) =>
        s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")).AsTask();

    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
}
