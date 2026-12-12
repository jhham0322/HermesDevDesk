using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Hermes.Core;

internal static class LocalModelStartupTests
{
    private const string Model = "qwen4-uncensored:2bit";
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
    }

    internal static async Task Serve()
    {
        var data = Environment.GetEnvironmentVariable("OLLAMA_MODELS") ?? "";
        if (!File.Exists(Path.Combine(data, "owned-ollama-fixture"))) throw new IOException("Fixture marker required");
        if (Environment.GetEnvironmentVariable("OLLAMA_KEEP_ALIVE") != "2m" || Environment.GetEnvironmentVariable("OLLAMA_NO_CLOUD") != "1" ||
            Environment.GetEnvironmentVariable("OLLAMA_MAX_LOADED_MODELS") != "1" || Environment.GetEnvironmentVariable("OLLAMA_NUM_PARALLEL") != "1")
            throw new IOException("Unexpected fixture startup environment");
        if (Environment.GetEnvironmentVariable("GITHUB_PAT") != null || Environment.GetEnvironmentVariable("HERMES_FIXTURE_SECRET") != null)
            throw new IOException("Ambient credentials reached the launcher child.");
        var host = new Uri("http://" + Environment.GetEnvironmentVariable("OLLAMA_HOST"));
        if (host.Host != "127.0.0.1") throw new IOException("Fixture must be local only");
        File.AppendAllText(Path.Combine(data, "launches"), "1" + Environment.NewLine);
        var listener = new TcpListener(IPAddress.Loopback, host.Port);
        listener.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            while (!deadline.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(deadline.Token);
                using var stream = client.GetStream();
                var req = await LoopbackHttp.Read(stream, deadline.Token);
                if (req.Headers.ContainsKey("Authorization")) throw new IOException("No credential should reach the fixture");
                if (req.Path == "/fixture-stop") { await LoopbackHttp.Reply(stream, 200, "application/json", "{}", deadline.Token); break; }
                File.AppendAllText(Path.Combine(data, "requests"), req.Method + " " + req.Path + Environment.NewLine);
                var result = req.Path switch
                {
                    "/api/tags" => JsonSerializer.Serialize(new { models = new[] { new { name = Model } } }),
                    "/v1/models" => JsonSerializer.Serialize(new { data = new[] { new { id = Model } } }),
                    "/v1/chat/completions" => Chat(req),
                    _ => null
                };
                await LoopbackHttp.Reply(stream, result != null ? 200 : 404, "application/json", result ?? "{}", deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        finally { listener.Stop(); }
    }

    private static string Chat(LoopRequest req)
    {
        using var body = JsonDocument.Parse(req.Body);
        if (req.Method != "POST" || body.RootElement.Text("model") != Model) throw new IOException("Wrong model/wire route");
        return JsonSerializer.Serialize(new { id = "owned-qwen", model = Model,
            choices = new[] { new { message = new { role = "assistant", content = "OWNED_QWEN_TEST_REPLY" }, finish_reason = "stop" } } });
    }

    internal static async Task Run(string root, string engine)
    {
        Directory.CreateDirectory(root);
        var fixture = Path.Combine(root, "fixture"); Directory.CreateDirectory(fixture);
        var models = Path.Combine(fixture, "models"); Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "owned-ollama-fixture"), "");
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Environment.ProcessPath!)!))
            File.Copy(file, Path.Combine(fixture, Path.GetFileName(file)), false);
        var binary = Path.Combine(fixture, "ollama.exe");
        File.Copy(Environment.ProcessPath!, binary);
        var profile = OllamaLaunchProfile.Approve(binary, models);
        var port = FreePort();
        var settings = new ProviderSettings { Endpoint = $"http://127.0.0.1:{port}/v1", Deployment = Model,
            Protocol = ProviderProtocol.GatewayChatCompletions, Authentication = ProviderAuth.None, UseAdvancedSettings = true };
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var previousPat = Environment.GetEnvironmentVariable("GITHUB_PAT");
        var previousFixtureSecret = Environment.GetEnvironmentVariable("HERMES_FIXTURE_SECRET");
        Environment.SetEnvironmentVariable("GITHUB_PAT", "synthetic-never-forward");
        Environment.SetEnvironmentVariable("HERMES_FIXTURE_SECRET", "synthetic-never-forward");
        var dispatch = new ConcurrentQueue<Action>();
        await using var desk = new DeskController(Path.Combine(root, "desk"), dispatch.Enqueue);
        var projectPath = Path.Combine(root, "project"); Directory.CreateDirectory(projectPath);
        var project = desk.Register(projectPath); project.LocalMcpEnabled = project.BrowserEnabled = project.ComputerEnabled = false;
        try
        {
            var saved = desk.SaveModelConnection(settings, null, alias: "Qwen4_5080", launcher: profile, changeLauncher: true);
            if (File.Exists(Path.Combine(models, "launches")) || !desk.SelectModelForNewRequest("Qwen4_5080") ||
                File.Exists(Path.Combine(models, "launches"))) throw new IOException("Saving/selecting must not start a local process without sending.");
            await desk.ConnectAsync(engine, projectPath);
            if (File.Exists(Path.Combine(models, "launches"))) throw new IOException("Connecting the engine without submitting must not start Ollama.");
            var other = new LocalModelStartup();
            await Task.WhenAll(desk.ConnectAsync(engine, projectPath, prepareLocalModel: true), other.EnsureAsync(saved, CancellationToken.None));
            if (File.ReadAllLines(Path.Combine(models, "launches")).Length != 1) throw new IOException("Parallel cold starts spawned two processes.");
            var task = desk.NewTask(project, "Owned fixture");
            await desk.StartAsync(task, "Say the test marker", Model, false);
            var timeout = DateTime.UtcNow.AddSeconds(20);
            while (DeskController.IsRunning(task) && DateTime.UtcNow < timeout)
            {
                while (dispatch.TryDequeue(out var action)) action();
                await Task.Delay(20);
            }
            while (dispatch.TryDequeue(out var queued)) queued();
            var requests = File.ReadAllLines(Path.Combine(models, "requests"));
            if (!task.Transcript.Any(x => x.Text.Contains("OWNED_QWEN_TEST_REPLY")) || requests.Count(x => x == "POST /v1/chat/completions") != 1 ||
                requests[0] != "GET /api/tags" || requests[1] != "GET /v1/models" || File.ReadAllLines(Path.Combine(models, "launches")).Length != 1)
                throw new IOException("Expected exactly one registered Ollama chat after readiness, with no download or duplicate startup.");
            if (task.PreferredLocalConnectionId != saved.Id || desk.FirstAvailableConnection(DateTimeOffset.UtcNow) != null)
                throw new IOException("Explicit chat binding lost or opted-in local profile was offered to an unrelated automatic quota retry.");
            if (desk.ExportModelConnections().Contains("ollama.exe", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Local executable leaked into connection export.");
            Console.WriteLine("PASS installed-like child process: settings+alias, one cold start, reused by parallel connection, exact model readiness before one real Codex turn, no download or authentication.");
            var wrong = new ModelConnection { Settings = new() { Endpoint = settings.Endpoint, Deployment = "wrong:tag", Authentication = ProviderAuth.None }, LocalLauncher = profile };
            try { await other.EnsureAsync(wrong, CancellationToken.None); throw new IOException("Wrong model accepted"); }
            catch (HermesException e) when (e.Message.Contains("wrong:tag", StringComparison.Ordinal)) { }
            if (File.ReadAllLines(Path.Combine(models, "launches")).Length != 1) throw new IOException("Wrong model caused extra launch");
            Console.WriteLine("PASS reachable Ollama with wrong model fails, does not start a duplicate or send a message.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_PAT", previousPat);
            Environment.SetEnvironmentVariable("HERMES_FIXTURE_SECRET", previousFixtureSecret);
            try { await http.GetAsync($"http://127.0.0.1:{port}/fixture-stop"); } catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        }
        var offline = new ModelConnection { Settings = new() { Endpoint = $"http://127.0.0.1:{FreePort()}/v1", Deployment = Model, Authentication = ProviderAuth.None }, LocalLauncher = profile };
        int count = 0;
        var unavailable = new LocalModelStartup((_, _) => { count++; return null; }, TimeSpan.FromMilliseconds(650));
        try { await unavailable.EnsureAsync(offline, CancellationToken.None); throw new IOException("Impossible startup succeeded"); }
        catch (HermesException e) when (e.Message.Contains("127.0.0.1:", StringComparison.Ordinal)) { }
        if (count != 1) throw new IOException("Expected one startup attempt.");
        offline.Settings.Endpoint = "http://192.0.2.1:11434/v1";
        try { await unavailable.EnsureAsync(offline, CancellationToken.None); throw new IOException("Non-local startup accepted."); }
        catch (HermesException e) when (e.Message.Contains("Chat Completions", StringComparison.Ordinal)) { }
        if (count != 1) throw new IOException("Remote endpoint attempted to launch.");
        offline.Settings.Endpoint = $"http://127.0.0.1:{FreePort()}/v1";
        offline.LocalLauncher = profile with { Sha256 = new string('0', 64) };
        try { await new LocalModelStartup().EnsureAsync(offline, CancellationToken.None); throw new IOException("Unapproved image executed."); }
        catch (HermesException e) when (e.Message.Contains("ollama.exe", StringComparison.Ordinal)) { }
        if (File.ReadAllLines(Path.Combine(models, "launches")).Length != 1) throw new IOException("Checksum mismatch ran the previously approved app.");
        Console.WriteLine("PASS startup timeout / remote URL blocked / changed executable cannot launch / actionable failure.");
    }
}
