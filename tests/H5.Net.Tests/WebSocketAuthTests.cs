using System.Net;
using System.Net.Sockets;
using System.Text;
using H5.Net.Transport;
using H5.TestSupport;

namespace H5.Net.Tests;

/// <summary>"wss://user:password@host/play/" (the hosted server's public name behind basic auth): the credentials travel as an Authorization header, not in the request line.</summary>
public class WebSocketAuthTests
{
    [Fact]
    public async Task UserInfoInTheUrlBecomesABasicAuthorizationHeader()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var request = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            var s = c.GetStream();
            var buf = new byte[8192];
            var sb = new StringBuilder();
            while (!sb.ToString().Contains("\r\n\r\n"))
            {
                int n = await s.ReadAsync(buf);
                if (n == 0) break;
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
            }
            // Refuse the upgrade: only the request matters here.
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            return sb.ToString();
        });
        // Refused by the 401, not by the connect timeout: a short one gave up (and reset the connection) before the
        // fake server, starved on a loaded PC, had read the request.
        await Assert.ThrowsAnyAsync<Exception>(() => WebSocketFrameChannel.ConnectAsync(new Uri($"ws://rowan:p%40ss@127.0.0.1:{port}/play/"), Patience.Connect));
        var text = await request;
        listener.Stop();
        Assert.StartsWith("GET /play/ HTTP/1.1", text);
        Assert.Contains("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("rowan:p@ss")), text);
        Assert.DoesNotContain("rowan:", text.Split("\r\n")[0]);
    }
}
