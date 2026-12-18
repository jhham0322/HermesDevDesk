using System.Collections.Concurrent;
using Hermes.Core;

internal static class PersistentReconnectTests
{
    internal static async Task Run(string root, string exe)
    {
        var projectDir = Path.Combine(root, "project"); Directory.CreateDirectory(projectDir);
        var queue = new ConcurrentQueue<Action>();
        await using var desk = new DeskController(Path.Combine(root, "isolated"), a => queue.Enqueue(a));
        desk.State.Provider = new() { Mode = ConnectionMode.ExistingChatGptCli, UseHermesChatGpt = true };
        var project = desk.Register(projectDir);
        await desk.ConnectAsync(exe, projectDir);
        var safe = desk.NewTask(project, "Known checkpoint");
        var unknown = desk.NewTask(project, "In-flight without admission receipt");
        var safeProcess = Init(safe, "safe", true);
        var unknownProcess = Init(unknown, "unknown", false);
        var engine = desk.Engine!;
        try { await engine.RequestAsync("fixture/disconnect", new { }, 3); } catch (IOException) { }
        var deadline = DateTime.UtcNow.AddSeconds(18);
        while (DateTime.UtcNow < deadline && safe.TurnId != "persistent-fixture-turn")
        {
            while (queue.TryDequeue(out var action)) action();
            await Task.Delay(25);
        }
        if (safe.TurnId != "persistent-fixture-turn" || ReferenceEquals(desk.Engine, engine) || safeProcess.Round != 2)
            throw new IOException("Safe checkpoint did not auto-reconnect and continue: " + safe.Status + " " + safeProcess.Detail);
        var stats = await desk.Engine!.RequestAsync("fixture/stats", new { });
        if (stats.GetProperty("commands").GetInt32() != 1 || !stats.Text("input").Contains("PERSISTENT_FIXTURE_safe") ||
            unknownProcess.Active || unknownProcess.BlockKind != "uncertain_turn_admission" || unknown.TurnId != null)
            throw new IOException("Unknown turn was not isolated or resumed request was duplicated.");
        Console.WriteLine("PASS actual pipe disconnect: reconnects once, resumes safe checkpoint; blocks uncertain admission.");

        TaskProcess Init(WorkItem task, string id, bool waiting)
        {
            task.ThreadId = "PERSISTENT_FIXTURE_" + id; task.Model = "fixture-model"; task.ProviderFingerprint = desk.State.Provider.Fingerprint;
            task.Status = waiting ? "계속 실행 대기" : "시작 중";
            var process = desk.BeginProcess(task, "Continue the saved reversible fixture");
            process.PersistentUntilVerified = true;
            if (waiting) process.State = "다음 실행 대기";
            return process;
        }
    }
}
