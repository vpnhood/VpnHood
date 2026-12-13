using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VpnHood.AppUi.SmokeTest;

// Edge, which comes with Windows, headless in a profile folder of its own, with one page open and read through its
// DevTools socket (Runtime.evaluate), so a test needs no browser download and no package. Its processes are a job's of
// their own (JobProcess), so none of them outlives it, its helpers included, and no other Edge is touched.
internal sealed class HeadlessEdge : IAsyncDisposable
{
    // how long its processes have to end once the job ends them, a busy machine's too
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(10);
    private readonly JobProcess _jobProcess;
    private readonly int _processId; // for the close's words, which a closed process no longer tells
    private readonly string _profileFolder;
    private readonly ClientWebSocket _socket = new();
    private int _lastId;
    private bool _disposed;

    // where this run's headless Edges keep their profiles: the run's own name, so a look for them finds no other run's
    internal static string RunProfilePrefix { get; } =
        Path.Combine(Path.GetTempPath(), $"VpnHood.UiSmokeTest.Edge.{Guid.CreateVersion7():N}.");

    private HeadlessEdge(JobProcess jobProcess, string profileFolder)
    {
        _jobProcess = jobProcess;
        _processId = jobProcess.Process.Id;
        _profileFolder = profileFolder;
    }

    public static string? FindExecutable()
    {
        return new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            }
            .Select(x => Path.Combine(x, @"Microsoft\Edge\Application\msedge.exe"))
            .FirstOrDefault(File.Exists);
    }

    public static async Task<HeadlessEdge> StartAsync(string executablePath, Uri pageUrl, CancellationToken cancellationToken)
    {
        var profileFolder = RunProfilePrefix + Guid.CreateVersion7().ToString("N");

        // --do-not-de-elevate: started elevated, Edge starts its browser again, de-elevated and outside this
        // process's tree and job, and exits, so the end of the job would leave the browser running
        var jobProcess = JobProcess.Start(executablePath, [
            "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profileFolder}", "--no-first-run",
            "--no-default-browser-check", "--do-not-de-elevate", "--enable-unsafe-swiftshader", pageUrl.ToString()
        ]);

        var edge = new HeadlessEdge(jobProcess, profileFolder);
        try {
            await edge.ConnectAsync(cancellationToken);
            return edge;
        }
        catch {
            await edge.DisposeAsync();
            throw;
        }
    }

    // Edge writes the port it chose into the profile, and the page's own socket is in its list of targets
    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var portFile = Path.Combine(_profileFolder, "DevToolsActivePort");
        while (!File.Exists(portFile) || new FileInfo(portFile).Length == 0)
            await Task.Delay(200, cancellationToken);

        var portLines = await File.ReadAllLinesAsync(portFile, cancellationToken);
        using var httpClient = new HttpClient();
        while (true) {
            var targetsJson = await httpClient.GetStringAsync($"http://127.0.0.1:{portLines[0]}/json/list", cancellationToken);
            using var targets = JsonDocument.Parse(targetsJson);
            var page = targets.RootElement.EnumerateArray().FirstOrDefault(x => x.GetProperty("type").GetString() == "page");
            if (page.ValueKind == JsonValueKind.Object) {
                var socketUrl = page.GetProperty("webSocketDebuggerUrl").GetString()
                                ?? throw new InvalidOperationException("Edge names no DevTools socket for the page.");

                await _socket.ConnectAsync(new Uri(socketUrl), cancellationToken);
                return;
            }

            await Task.Delay(200, cancellationToken);
        }
    }

    public async Task<JsonElement> EvaluateAsync(string expression, CancellationToken cancellationToken)
    {
        var id = ++_lastId;
        var request = JsonSerializer.SerializeToUtf8Bytes(new {
            id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true }
        });

        await _socket.SendAsync(request, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

        // no domain is enabled, so nothing else comes in, but a reply is matched by its id all the same
        while (true) {
            using var reply = await ReceiveAsync(cancellationToken);
            if (!reply.RootElement.TryGetProperty("id", out var replyId) || replyId.GetInt32() != id)
                continue;

            var result = reply.RootElement.GetProperty("result");
            if (result.TryGetProperty("exceptionDetails", out var exception))
                throw new InvalidOperationException($"The page threw on '{expression}': {exception}");

            return result.GetProperty("result").GetProperty("value").Clone();
        }
    }

    private async Task<JsonDocument> ReceiveAsync(CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true) {
            var received = await _socket.ReceiveAsync(buffer, cancellationToken);
            if (received.MessageType == WebSocketMessageType.Close)
                throw new InvalidOperationException("Edge closed its DevTools socket.");

            message.Write(buffer, 0, received.Count);
            if (received.EndOfMessage)
                break;
        }

        message.Position = 0;
        return await JsonDocument.ParseAsync(message, cancellationToken: cancellationToken);
    }

    // Ends every process of its job, its helpers too, waits for their end, then tries to remove its profile, which a
    // virus scanner may still hold a moment; a failure is told, never thrown. Its owner is the start where the start
    // fails or is canceled, else the start's caller; a second call does nothing
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _socket.Dispose();
        try {
            if (!await _jobProcess.TerminateAll(EndTimeout))
                Console.WriteLine($"Edge (pid {_processId}) or a helper of its may still be running.");
        }
        catch (Exception ex) {
            Console.WriteLine($"Edge (pid {_processId}) may still be running: {ex.Message}");
        }

        _jobProcess.Dispose();

        try {
            if (Directory.Exists(_profileFolder))
                Directory.Delete(_profileFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Console.WriteLine($"Edge's profile folder is left behind: {_profileFolder}. {ex.Message}");
        }
    }
}
