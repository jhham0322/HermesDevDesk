using Hermes.Core;
namespace Hermes.Core;
public sealed class LocalCommandSession : IAsyncDisposable
{
    private AppServerClient? client;
    private int active;
    public bool Running => Volatile.Read(ref active) == 1;
    public event Action<string>? Output;
    private readonly string home;
    public LocalCommandSession(string home) => this.home = home;
    public async Task<string> RunAsync(string exe, string root, string command, bool writable, Action? onDispatched = null)
    {
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0) throw new HermesException("명령이 이미 실행 중입니다.");
        try
        {
            root = Safety.ProjectRoot(root);
            if (string.IsNullOrWhiteSpace(command) || command.Length > 20000) throw new HermesException("명령 내용을 확인하세요.");
            if (client != null) await client.DisposeAsync();
            client = new(); client.Approval += request => _ = client.RejectUnsupportedAsync(request);
            await client.ConnectAsync(exe, root, home);
            var policy = new { type = "dangerFullAccess" };
            // Buffered engine execution without an additional Hermes OS sandbox.
            var result = await client.RequestAsync("command/exec", new { command = new[] { "powershell.exe", "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", WindowsCommandText.Shell(command) }, cwd = root, streamStdoutStderr = false, streamStdin = false, tty = false, timeoutMs = 30000, sandboxPolicy = policy }, 40, onDispatched);
            var stdout = result.Text("stdout"); var stderr = result.Text("stderr");
            var syntax = WindowsCommandText.ParserFailure(stdout, stderr, result.Property("exitCode")?.GetInt32());
            var output = Safety.Redact((syntax == null ? "" : syntax + "\n") + WindowsCommandText.MarkLoss(stdout + stderr));
            if (output.Length > 200000) output = output[..200000] + "\n[display truncated]";
            var text = $"exit={result.Property("exitCode")?.ToString() ?? "unknown"}\n{output}";
            Output?.Invoke(text); return text;
        }
        finally { Interlocked.Exchange(ref active, 0); }
    }
    // This client belongs exclusively to the current one-off command, never the task engine or another app.
    public async Task StopAsync() { if (client != null && Running) await client.DisposeAsync(); }
    public async ValueTask DisposeAsync() { if (client != null) await client.DisposeAsync(); }
}

