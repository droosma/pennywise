using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pennywise.Host.Tests;

public sealed class Chrome : IAsyncDisposable
{
    // Only a stop for a browser that hangs. It is no measure of speed: a busy machine needs time to start one.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(120);

    private readonly Process _process;
    private readonly ClientWebSocket _socket = new();
    private readonly string _profile;
    private int _sent;

    private Chrome(Process process, string profile) => (_process, _profile) = (process, profile);

    public static async Task<Chrome> Start(params string[] more)
    {
        var profile = Directory.CreateTempSubdirectory("pennywise-chrome-").FullName;
        var start = new ProcessStartInfo(Find()) { RedirectStandardError = true };
        foreach (var argument in new[]
        {
            "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}", "--no-first-run",
            "--no-sandbox", "--disable-gpu", "--disable-dev-shm-usage", "about:blank",
        })
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var argument in more)
        {
            start.ArgumentList.Add(argument);
        }

        var chrome = new Chrome(Process.Start(start)!, profile);
        chrome._process.ErrorDataReceived += (_, _) => { };
        chrome._process.BeginErrorReadLine();
        var port = Path.Combine(profile, "DevToolsActivePort");
        await Until(() => Task.FromResult(File.Exists(port) && File.ReadAllLines(port).Length > 1));

        using var http = new HttpClient();
        var targets = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{File.ReadAllLines(port)[0]}/json/list"))!;
        var page = targets.AsArray().First(target => (string?)target!["type"] == "page")!;
        await chrome._socket.ConnectAsync(new Uri((string)page["webSocketDebuggerUrl"]!), CancellationToken.None);

        return chrome;
    }

    public async Task<JsonNode> Send(string method, object? parameters = null)
    {
        var id = ++_sent;
        var message = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters ?? new { } });
        using var timeout = new CancellationTokenSource(Patience);
        await _socket.SendAsync(message, WebSocketMessageType.Text, true, timeout.Token);

        var buffer = new byte[64 * 1024];
        while (true)
        {
            var received = new MemoryStream();
            WebSocketReceiveResult part;
            do
            {
                part = await _socket.ReceiveAsync(buffer, timeout.Token);
                received.Write(buffer, 0, part.Count);
            }
            while (!part.EndOfMessage);

            var answer = JsonNode.Parse(Encoding.UTF8.GetString(received.ToArray()))!;
            if ((int?)answer["id"] != id)
                continue;

            return answer["result"] ?? throw new InvalidOperationException($"{method}: {answer["error"]?.ToJsonString()}");
        }
    }

    public async Task<string> Evaluate(string script)
    {
        var result = await Send("Runtime.evaluate", new { expression = $"String({script})", returnByValue = true });

        return (string?)result["result"]?["value"] ?? "";
    }

    public Task WaitFor(string condition) => Until(async () => await Evaluate(condition) == "true");

    public async Task Drop(double x, double y, params string[] files)
    {
        await Drag(x, y, files, "dragEnter", "dragOver", "drop");
    }

    public async Task Drag(double x, double y, string[] files, params string[] types)
    {
        foreach (var type in types)
        {
            await Send("Input.dispatchDragEvent", new
            {
                type, x, y, data = new { items = Array.Empty<object>(), files, dragOperationsMask = 1 },
            });
        }
    }

    public async Task Choose(string selector, params string[] files)
    {
        var root = (int)(await Send("DOM.getDocument"))["root"]!["nodeId"]!;
        var node = (int)(await Send("DOM.querySelector", new { nodeId = root, selector }))["nodeId"]!;
        await Send("DOM.setFileInputFiles", new { nodeId = node, files });
    }

    public async ValueTask DisposeAsync()
    {
        _socket.Dispose();
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        _process.Dispose();
        try
        {
            Directory.Delete(_profile, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Find()
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        var installed = new[] { "google-chrome", "chromium", "chromium-browser" }
            .SelectMany(name => path.Select(folder => Path.Combine(folder, name)));
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "ms-playwright");
        var cached = Directory.Exists(cache)
            ? Directory.GetDirectories(cache, "chromium-*").OrderDescending()
                .SelectMany(folder => Directory.GetDirectories(folder, "chrome-linux*"))
                .Select(folder => Path.Combine(folder, "chrome"))
            : [];

        return new[] { Environment.GetEnvironmentVariable("CHROME_PATH") ?? "" }.Concat(installed).Concat(cached)
            .FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("This test needs Chrome or Chromium. Set CHROME_PATH to its program.");
    }

    private static async Task Until(Func<Task<bool>> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            if (watch.Elapsed > Patience)
                throw new TimeoutException($"The browser did not get there in {Patience.TotalSeconds} seconds.");

            await Task.Delay(50);
        }
    }
}
