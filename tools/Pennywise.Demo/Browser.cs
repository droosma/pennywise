using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pennywise.Data;

namespace Pennywise.Demo;

public sealed record Measured(string Path, int Status, int Width, int ScrollWidth, int Height, IReadOnlyList<string> Texts)
{
    public bool ScrollsSideways => ScrollWidth > Width;
}

public sealed class Browser : IAsyncDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(120);

    private const string Listening = "DevTools listening on ";

    private const string Mouse =
        "--blink-settings=primaryHoverType=2,availableHoverTypes=2,primaryPointerType=4,availablePointerTypes=4";

    private const int OutputKept = 50;

    private const int LongestTemporaryPath = 62;

    private const string EndsWithItsParent = """
        exec 3<&0
        "$@" </dev/null 3<&- &
        browser=$!
        { cat <&3 >/dev/null; kill -KILL "$browser"; } >/dev/null 2>&1 &
        watcher=$!
        exec 3<&-
        wait "$browser"
        status=$?
        kill "$watcher" 2>/dev/null
        exit "$status"
        """;

    private readonly Process _process;
    private readonly string _profile;
    private readonly Queue<string> _output = new();
    private readonly TaskCompletionSource<Uri> _address = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Browser(Process process, string profile) => (_process, _profile) = (process, profile);

    private static string Installed()
    {
        var chosen = Environment.GetEnvironmentVariable("PENNYWISE_CHROMIUM")
            ?? Environment.GetEnvironmentVariable("CHROME_PATH");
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

    public static async Task<Browser> Start(string? executable = null)
    {
        executable ??= Installed();
        var profile = TemporaryFolders.Create("pennywise-chromium");
        var start = Command(executable);
        var temporary = Path.GetDirectoryName(profile)!;
        if (temporary.Length <= LongestTemporaryPath)
            start.Environment["TMPDIR"] = temporary;
        foreach (var argument in new[]
        {
            "--headless=new", "--no-sandbox", "--disable-gpu", "--disable-dev-shm-usage", "--hide-scrollbars",
            "--no-first-run", Mouse, "--remote-debugging-port=0", $"--user-data-dir={profile}", "about:blank",
        })
            start.ArgumentList.Add(argument);

        var browser = new Browser(Process.Start(start)!, profile);
        try
        {
            await browser.Listen();
            return browser;
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
    }

    private static ProcessStartInfo Command(string executable)
    {
        var windows = OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(windows ? executable : "/bin/sh")
        {
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = !windows,
        };
        if (!windows)
        {
            foreach (var argument in new[] { "-c", EndsWithItsParent, "sh", executable })
                start.ArgumentList.Add(argument);
        }

        return start;
    }

    public async Task<Tab> NewTab() => await Tab.Open(await _address.Task);

    public async ValueTask DisposeAsync()
    {
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        if (_process.StartInfo.RedirectStandardInput)
            _process.StandardInput.Close();
        _process.Dispose();
        TemporaryFolders.Remove(_profile);
    }

    private async Task Listen()
    {
        var closed = Task.WhenAll(Read(_process.StandardError), Read(_process.StandardOutput));
        var ended = _process.WaitForExitAsync();
        var first = await Task.WhenAny(_address.Task, ended, Task.Delay(Patience));
        if (first == ended)
            await Task.WhenAny(_address.Task, closed, Task.Delay(TimeSpan.FromSeconds(2)));
        if (_address.Task.IsCompleted)
            return;

        var why = first == ended
            ? $"it ended with exit code {_process.ExitCode}"
            : $"it gave no address in {Patience.TotalSeconds} seconds";
        string output;
        lock (_output)
            output = string.Join('\n', _output);
        throw new InvalidOperationException($"Chromium did not start, {why}:\n{output}");
    }

    private async Task Read(StreamReader stream)
    {
        try
        {
            while (await stream.ReadLineAsync() is { } line)
            {
                lock (_output)
                {
                    _output.Enqueue(line);
                    if (_output.Count > OutputKept)
                        _output.Dequeue();
                }

                if (line.StartsWith(Listening, StringComparison.Ordinal))
                    _address.TrySetResult(new Uri(line[Listening.Length..]));
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
    }
}

public sealed class Tab : IAsyncDisposable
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

    private readonly ClientWebSocket _socket = new();
    private readonly List<string> _events = [];
    private string? _context;
    private string? _session;
    private int _last;

    private Tab()
    {
    }

    public TimeSpan Patience { get; set; } = Browser.Patience;

    internal static async Task<Tab> Open(Uri browser)
    {
        var tab = new Tab();
        try
        {
            await tab.Connect(browser);
            return tab;
        }
        catch
        {
            await tab.DisposeAsync();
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

    public async Task<string> Text(string script)
    {
        var result = await Send("Runtime.evaluate",
            new JsonObject { ["expression"] = $"String({script})", ["returnByValue"] = true });

        return result["result"]?["value"]?.GetValue<string>() ?? "";
    }

    public async Task WaitFor(string condition)
    {
        var watch = Stopwatch.StartNew();
        while (await Text(condition) != "true")
        {
            if (watch.Elapsed > Patience)
                throw new TimeoutException($"The page did not get there in {Patience.TotalSeconds} seconds: {condition}");

            await Task.Delay(50);
        }
    }

    public Task Drop(double x, double y, params string[] files) => Drag(x, y, files, "dragEnter", "dragOver", "drop");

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
        var root = (await Send("DOM.getDocument"))["root"]!["nodeId"]!.GetValue<int>();
        var node = (await Send("DOM.querySelector", new { nodeId = root, selector }))["nodeId"]!.GetValue<int>();
        await Send("DOM.setFileInputFiles", new { nodeId = node, files });
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_context is not null && _socket.State == WebSocketState.Open)
                await Send("Target.disposeBrowserContext", new { browserContextId = _context });
        }
        catch (Exception exception) when (exception is TimeoutException or WebSocketException)
        {
        }

        _socket.Dispose();
    }

    private async Task Connect(Uri browser)
    {
        using (var timeout = new CancellationTokenSource(Patience))
            await _socket.ConnectAsync(browser, timeout.Token);
        var context = await Send("Target.createBrowserContext", new { disposeOnDetach = true });
        _context = context["browserContextId"]!.GetValue<string>();
        var target = await Send("Target.createTarget", new { url = "about:blank", browserContextId = _context });
        var attached = await Send("Target.attachToTarget",
            new { targetId = target["targetId"]!.GetValue<string>(), flatten = true });
        _session = attached["sessionId"]!.GetValue<string>();
        await Send("Page.enable");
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
        using var timeout = new CancellationTokenSource(Patience);
        try
        {
            while (!_events.Contains("Page.loadEventFired"))
                Note(await Receive(timeout.Token));
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"The page did not load in {Patience.TotalSeconds} seconds.");
        }
    }

    public async Task<JsonNode> Send(string method, object? parameters = null)
    {
        using var timeout = new CancellationTokenSource(Patience);
        var id = ++_last;
        var message = new JsonObject
        {
            ["id"] = id,
            ["method"] = method,
            ["params"] = JsonSerializer.SerializeToNode(parameters ?? new { }),
        };
        if (_session is not null && !method.StartsWith("Target.", StringComparison.Ordinal))
            message["sessionId"] = _session;

        try
        {
            await _socket.SendAsync(
                Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, timeout.Token);

            while (true)
            {
                var received = await Receive(timeout.Token);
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
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"The browser did not answer {method} in {Patience.TotalSeconds} seconds.");
        }
    }

    private void Note(JsonNode received)
    {
        if (received["method"]?.GetValue<string>() is { } name)
            _events.Add(name);
    }

    private async Task<JsonNode> Receive(CancellationToken cancel)
    {
        using var message = new MemoryStream();
        var buffer = new byte[64 * 1024];
        WebSocketReceiveResult part;
        do
        {
            part = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancel);
            message.Write(buffer, 0, part.Count);
        }
        while (!part.EndOfMessage);

        return JsonNode.Parse(message.ToArray())!;
    }
}
