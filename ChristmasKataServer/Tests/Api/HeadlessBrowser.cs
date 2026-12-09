using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Tests.Api;

/// <summary>
/// Drives an installed Chrome or Edge over the DevTools protocol, so the page scripts run for real.
/// Confirm dialogs are accepted and their text kept in <see cref="Dialogs"/>.
/// </summary>
public sealed class HeadlessBrowser : IAsyncDisposable
{
    private static readonly string[] Candidates =
    [
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        "/usr/bin/google-chrome",
        "/usr/bin/chromium",
        "/usr/bin/chromium-browser",
        "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
    ];

    private readonly Process _process;
    private readonly string _profile;
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private Task _reader = Task.CompletedTask;
    private int _nextId;

    private HeadlessBrowser(Process process, string profile)
    {
        _process = process;
        _profile = profile;
    }

    public ConcurrentQueue<string> Dialogs { get; } = new();

    /// <summary>The browser to run, or null when none is installed.</summary>
    public static string? Find() =>
        Environment.GetEnvironmentVariable("CHROME_PATH") is { Length: > 0 } configured && File.Exists(configured)
            ? configured
            : Candidates.FirstOrDefault(File.Exists);

    public static async Task<HeadlessBrowser> Start(string executable)
    {
        var profile = Path.Combine(Path.GetTempPath(), "hth-browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[]
                 {
                     "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}",
                     "--no-first-run", "--no-default-browser-check", "--disable-gpu", "about:blank",
                 })
            start.ArgumentList.Add(argument);

        var browser = new HeadlessBrowser(Process.Start(start)!, profile);
        try
        {
            await browser.Connect();
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
        return browser;
    }

    private async Task Connect()
    {
        var portFile = Path.Combine(_profile, "DevToolsActivePort");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!File.Exists(portFile))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The browser did not open a debugging port");
            await Task.Delay(100);
        }
        var port = (await ReadShared(portFile)).Split('\n')[0].Trim();

        using var http = new HttpClient();
        var targets = await http.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{port}/json/list");
        var page = targets.EnumerateArray().First(t => t.GetProperty("type").GetString() == "page");
        await _socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), _closing.Token);
        _reader = Task.Run(Read);
        await Send("Page.enable");
        await Send("Runtime.enable");
    }

    private static async Task<string> ReadShared(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private async Task Read()
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, _closing.Token);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var json = JsonDocument.Parse(message.ToArray()).RootElement;
                if (json.TryGetProperty("id", out var id))
                {
                    if (_pending.TryRemove(id.GetInt32(), out var waiting)) waiting.TrySetResult(json);
                }
                else if (json.GetProperty("method").GetString() == "Page.javascriptDialogOpening")
                {
                    Dialogs.Enqueue(json.GetProperty("params").GetProperty("message").GetString()!);
                    _ = Send("Page.handleJavaScriptDialog", new { accept = true });
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException)
        {
        }
        finally
        {
            foreach (var waiting in _pending.Values) waiting.TrySetCanceled();
        }
    }

    private async Task<JsonElement> Send(string method, object? parameters = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var waiting = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiting;
        var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, method, @params = parameters ?? new { } }));
        await _sending.WaitAsync(_closing.Token);
        try
        {
            await _socket.SendAsync(payload, WebSocketMessageType.Text, true, _closing.Token);
        }
        finally
        {
            _sending.Release();
        }
        var reply = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (reply.TryGetProperty("error", out var error)) throw new InvalidOperationException($"{method}: {error}");
        return reply.GetProperty("result");
    }

    public async Task Open(string url)
    {
        await Send("Page.navigate", new { url });
        await Until("document.readyState === 'complete'");
    }

    /// <summary>Runs a JavaScript expression in the page and returns its value.</summary>
    public async Task<JsonElement> Run(string expression)
    {
        var result = await Send("Runtime.evaluate", new { expression, awaitPromise = true, returnByValue = true });
        if (result.TryGetProperty("exceptionDetails", out var thrown))
            throw new InvalidOperationException($"Script failed: {expression}\n{thrown}");
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    public async Task<string> Text(string selector) =>
        (await Run($"document.querySelector({JsonSerializer.Serialize(selector)})?.textContent ?? ''")).GetString()!;

    /// <summary>Waits for a JavaScript condition, and says what the page showed if it never comes true.</summary>
    public async Task Until(string condition, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            try
            {
                if ((await Run($"Boolean({condition})")).GetBoolean()) return;
            }
            catch (InvalidOperationException) when (DateTime.UtcNow < deadline)
            {
                // The page is mid-navigation: try again.
            }
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(
                    $"Never true: {condition}\nPage text: {(await Run("document.body?.innerText ?? ''")).GetString()}");
            await Task.Delay(100);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }
        catch (InvalidOperationException)
        {
        }
        await _reader;
        _socket.Dispose();
        _process.Dispose();
        try
        {
            Directory.Delete(_profile, recursive: true);
        }
        catch (IOException)
        {
            // The browser can hold its profile for a moment after exit; a temp folder left behind is harmless.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
