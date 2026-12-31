using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pennywise.Demo;

public sealed record Measured(string Path, int Status, int Width, int ScrollWidth, int Height, IReadOnlyList<string> Texts)
{
    public bool ScrollsSideways => ScrollWidth > Width;
}

public sealed class Browser : IAsyncDisposable
{
    private const string Measure = """
        (() => {
          const texts = [];
          const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
          for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            const text = node.textContent.replace(/\s+/g, ' ').trim();
            const parent = node.parentElement;
            if (text && !parent.closest('script, style, template, option, noscript')
                && parent.checkVisibility({ visibilityProperty: true, contentVisibilityAuto: true }))
              texts.push(text);
          }
          const page = document.documentElement;
          return {
            path: location.pathname + location.search,
            status: performance.getEntriesByType('navigation')[0].responseStatus,
            scrollWidth: page.scrollWidth,
            height: page.scrollHeight,
            texts
          };
        })()
        """;

    private readonly Process _process;
    private readonly DirectoryInfo _profile;
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _timeout = new();
    private readonly List<string> _events = [];
    private string? _session;
    private int _last;

    private Browser(Process process, DirectoryInfo profile) => (_process, _profile) = (process, profile);

    public TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(120);

    public static string Executable()
    {
        var chosen = Environment.GetEnvironmentVariable("PENNYWISE_CHROMIUM");
        if (!string.IsNullOrWhiteSpace(chosen))
            return chosen;

        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        var installed = new[] { "chromium", "chromium-browser", "google-chrome" }
            .SelectMany(name => folders.Select(folder => Path.Combine(folder, name)))
            .FirstOrDefault(File.Exists);
        if (installed is not null)
            return installed;

        var playwright = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "ms-playwright");
        return (Directory.Exists(playwright)
                ? Directory.GetDirectories(playwright, "chromium-*")
                    .OrderDescending(StringComparer.Ordinal)
                    .SelectMany(folder => Directory.GetDirectories(folder, "chrome-linux*"))
                    .Select(folder => Path.Combine(folder, "chrome"))
                    .FirstOrDefault(File.Exists)
                : null)
            ?? throw new InvalidOperationException(
                "There is no Chromium on this computer. Install it, or set PENNYWISE_CHROMIUM to its path.");
    }

    public static async Task<Browser> Start()
    {
        var profile = Directory.CreateTempSubdirectory("pennywise-chromium-");
        var start = new ProcessStartInfo(Executable()) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in new[]
        {
            "--headless=new", "--no-sandbox", "--disable-gpu", "--hide-scrollbars", "--no-first-run",
            "--remote-debugging-port=0", $"--user-data-dir={profile.FullName}", "about:blank",
        })
            start.ArgumentList.Add(argument);

        var browser = new Browser(Process.Start(start)!, profile);
        try
        {
            await browser.Connect();
            return browser;
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
    }

    public async Task Open(string url)
    {
        _events.Clear();
        await Send("Page.navigate", new JsonObject { ["url"] = url });
        await Loaded();
    }

    public async Task Navigate(string expression)
    {
        _events.Clear();
        await Evaluate(expression);
        await Loaded();
    }

    public async Task Press(string key, int code, string? text = null, bool navigates = false)
    {
        _events.Clear();
        var down = new JsonObject
        {
            ["type"] = text is null ? "rawKeyDown" : "keyDown", ["key"] = key, ["windowsVirtualKeyCode"] = code,
        };
        if (text is not null)
            down["text"] = text;
        await Send("Input.dispatchKeyEvent", down);
        await Send("Input.dispatchKeyEvent",
            new JsonObject { ["type"] = "keyUp", ["key"] = key, ["windowsVirtualKeyCode"] = code });
        if (navigates)
            await Loaded();
    }

    public Task ScriptOff() => Send("Emulation.setScriptExecutionDisabled", new JsonObject { ["value"] = true });

    public async Task SignIn(string address)
    {
        await Open($"{address}/aanmelden");
        _events.Clear();
        await Evaluate("document.querySelector('button[name=nep]').click()");
        await Loaded();
    }

    public async Task Look(int width, bool dark)
    {
        await Send("Emulation.setDeviceMetricsOverride", new JsonObject
        {
            ["width"] = width,
            ["height"] = 800,
            ["deviceScaleFactor"] = 1,
            ["mobile"] = false,
        });
        await Send("Emulation.setEmulatedMedia", new JsonObject
        {
            ["features"] = new JsonArray(new JsonObject
            {
                ["name"] = "prefers-color-scheme",
                ["value"] = dark ? "dark" : "light",
            }),
        });
    }

    public async Task<Measured> Read(int width)
    {
        var found = await Evaluate(Measure);
        return new Measured(found["path"]!.GetValue<string>(), found["status"]!.GetValue<int>(), width,
            found["scrollWidth"]!.GetValue<int>(), found["height"]!.GetValue<int>(),
            found["texts"]!.AsArray().Select(text => text!.GetValue<string>()).ToList());
    }

    public async Task<byte[]> Picture(Measured page)
    {
        var result = await Send("Page.captureScreenshot", new JsonObject
        {
            ["captureBeyondViewport"] = true,
            ["clip"] = new JsonObject
            {
                ["x"] = 0,
                ["y"] = 0,
                ["width"] = Math.Max(page.Width, page.ScrollWidth),
                ["height"] = page.Height,
                ["scale"] = 1,
            },
        });
        return Convert.FromBase64String(result["data"]!.GetValue<string>());
    }

    public async ValueTask DisposeAsync()
    {
        _socket.Dispose();
        _timeout.Dispose();
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        _process.Dispose();
        try
        {
            _profile.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task Connect()
    {
        _timeout.CancelAfter(Patience);
        const string Listening = "DevTools listening on ";
        var output = new StringBuilder();
        string? address = null;
        while (address is null && await _process.StandardError.ReadLineAsync(_timeout.Token) is { } line)
        {
            output.AppendLine(line);
            if (line.StartsWith(Listening, StringComparison.Ordinal))
                address = line[Listening.Length..];
        }

        if (address is null)
            throw new InvalidOperationException($"Chromium did not start:\n{output}");

        _ = _process.StandardError.ReadToEndAsync();
        _ = _process.StandardOutput.ReadToEndAsync();
        await _socket.ConnectAsync(new Uri(address), _timeout.Token);
        var target = await Send("Target.createTarget", new JsonObject { ["url"] = "about:blank" });
        var attached = await Send("Target.attachToTarget",
            new JsonObject { ["targetId"] = target["targetId"]!.GetValue<string>(), ["flatten"] = true });
        _session = attached["sessionId"]!.GetValue<string>();
        await Send("Page.enable", []);
    }

    public async Task<JsonNode> Evaluate(string expression)
    {
        var result = await Send("Runtime.evaluate",
            new JsonObject { ["expression"] = expression, ["returnByValue"] = true });
        if (result["exceptionDetails"] is { } failed)
            throw new InvalidOperationException($"The page script failed: {failed.ToJsonString()}");

        return result["result"]!["value"] ?? new JsonObject();
    }

    private async Task Loaded()
    {
        while (!_events.Contains("Page.loadEventFired"))
            Note(await Receive());
    }

    private async Task<JsonNode> Send(string method, JsonObject parameters)
    {
        _timeout.CancelAfter(Patience);
        var id = ++_last;
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters };
        if (_session is not null && !method.StartsWith("Target.", StringComparison.Ordinal))
            message["sessionId"] = _session;
        await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, _timeout.Token);

        while (true)
        {
            var received = await Receive();
            if (received["id"]?.GetValue<int>() != id)
            {
                Note(received);
                continue;
            }

            return received["error"] is { } error
                ? throw new InvalidOperationException($"{method} failed: {error.ToJsonString()}")
                : received["result"]!;
        }
    }

    private void Note(JsonNode received)
    {
        if (received["method"]?.GetValue<string>() is { } name)
            _events.Add(name);
    }

    private async Task<JsonNode> Receive()
    {
        using var message = new MemoryStream();
        var buffer = new byte[64 * 1024];
        WebSocketReceiveResult part;
        do
        {
            part = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _timeout.Token);
            message.Write(buffer, 0, part.Count);
        }
        while (!part.EndOfMessage);

        return JsonNode.Parse(message.ToArray())!;
    }
}
