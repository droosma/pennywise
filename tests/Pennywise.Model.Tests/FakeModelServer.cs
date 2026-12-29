using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Pennywise.Model.Tests;

public sealed class FakeModelServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private int _connections;

    public FakeModelServer(IPAddress? address = null)
    {
        _listener = new TcpListener(address ?? IPAddress.Loopback, 0);
        _listener.Start();
        _ = Serve();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public Uri Url => new($"http://{_listener.LocalEndpoint}/v1");

    public int Connections => _connections;

    public ConcurrentQueue<(string Head, string Body)> Requests { get; } = new();

    public string? Response { get; set; } = Reply("""{"line":"food"}""");

    public static string Reply(string content, string finish = "stop") => Http(200, JsonSerializer.Serialize(new
    {
        choices = new[] { new { finish_reason = finish, message = new { role = "assistant", content } } },
    }));

    public static string Http(int status, string body, string headers = "") =>
        $"HTTP/1.1 {status} Test\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n" +
        $"Connection: close\r\n{headers}\r\n{body}";

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    private async Task Serve()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _connections);
                _ = Answer(client);
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task Answer(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var head = new StringBuilder();
        var length = 0;
        while (await reader.ReadLineAsync() is { Length: > 0 } line)
        {
            head.AppendLine(line);
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line["Content-Length:".Length..]);
        }

        var body = new char[length];
        await reader.ReadBlockAsync(body);
        Requests.Enqueue((head.ToString(), new string(body)));

        if (Response is null)
        {
            await Task.Delay(Timeout.Infinite, _stop.Token);
            return;
        }

        await stream.WriteAsync(Encoding.UTF8.GetBytes(Response));
    }
}
