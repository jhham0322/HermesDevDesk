using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal async Task RunFirstSendProjectChecks(string data)
    {
        if (OfficeAddinMonitor.FixtureRoot == null || desk.State.Projects.Count != 0 || desk.State.Tasks.Count != 0)
            throw new IOException("First Send fixture needs a new isolated profile.");
        const string model = "qwen4_first_send_fixture";
        const string prompt = "안녕하세요. HERMES_FIRST_SEND_EXACT_DRAFT";
        const string result = "HERMES_FIRST_SEND_EXACT_REPLY";
        int sentCount = 0, pickCount = 0, setupCount = 0, unexpected = 0;
        bool exactWire = false;
        var checks = new List<string>();
        void Check(bool value, string note) { if (!value) throw new IOException(note); checks.Add(note); }
        async Task WaitUntil(Func<bool> done, string reason)
        {
            var timeout = DateTime.UtcNow.AddSeconds(18);
            while (!done() && DateTime.UtcNow < timeout) await Task.Delay(35);
            Check(done(), reason);
        }
        await using var server = new LoopbackHttp(async (request, stream, ct) =>
        {
            if (!request.Path.EndsWith("/chat/completions", StringComparison.Ordinal))
            { Interlocked.Increment(ref unexpected); await LoopbackHttp.Reply(stream, 404, "text/plain", "unexpected", ct); return; }
            using var parsed = JsonDocument.Parse(request.Body);
            var wire = parsed.RootElement;
            exactWire = wire.Text("model") == model && wire.GetProperty("messages").EnumerateArray()
                .Any(message => message.Text("role") == "user" &&
                    JsonSerializer.Serialize(message.GetProperty("content"), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Contains(prompt));
            Interlocked.Increment(ref sentCount);
            await LoopbackHttp.Reply(stream, 200, "application/json", JsonSerializer.Serialize(new { id = "owned-first-send", model,
                choices = new[] { new { message = new { role = "assistant", content = result }, finish_reason = "stop" } } }), ct);
        });
        var engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HermesDevDesk", "App",
            "engine", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe");
        if (!File.Exists(engine)) throw new IOException("Installed official CLI expected but missing.");
        desk.State.CodexPath = engine;
        desk.Configure(new() { Endpoint = server.BaseUri.AbsoluteUri.TrimEnd('/') + "/v1/chat/completions",
            Protocol = ProviderProtocol.GatewayChatCompletions, Authentication = ProviderAuth.None, UseAdvancedSettings = true,
            Deployment = model, MaxOutputTokens = 256 }, null);
        desk.RememberModel(model); ContinueUntilComplete.IsChecked = false; Refresh();
        firstSendFixtureFolder = () => { pickCount++; return null; };
        Prompt.Text = prompt;
        StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntil(() => pickCount == 1 && !sendingFromComposer, "Cancelled folder chooser returns to composer");
        Check(desk.State.Tasks.Count == 0 && sentCount == 0 && Prompt.Text == prompt, "Cancelled folder chooser preserves exact draft without dispatch");
        var root = Directory.CreateDirectory(Path.Combine(data, "owned-project")).FullName;
        var backup = Directory.CreateDirectory(Path.Combine(data, "owned-backups")).FullName;
        desk.State.LocalGitBackupRoot = backup;
        var project = desk.Register(root); project.LocalMcpEnabled = project.BrowserEnabled = project.ComputerEnabled = false;
        Refresh(); Projects.SelectedItem = project;
        Check(CurrentTask == null, "Selected a project but no current chat before first Send");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        firstSendFixtureBackupDelay = p => { setupCount++; if (p != project) throw new IOException("Wrong project on setup"); return gate.Task; };
        Prompt.Text = prompt;
        StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            await WaitUntil(() => setupCount == 1, "First Send awaited deliberately delayed local Git/backup setup");
            StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Check(creatingProjectTask && sendingFromComposer && CurrentTask == null && sentCount == 0 && !StartButton.IsEnabled,
                "Duplicate Send does not create a task or dispatch during backup wait");
        }
        finally { gate.TrySetResult(); }
        await WaitUntil(() => !sendingFromComposer && desk.State.Tasks.Count == 1 && CurrentTask?.Status == "완료",
            "One suspended first Send completed normally");
        Check(exactWire && sentCount == 1 && unexpected == 0 && pickCount == 1 &&
            CurrentTask!.ProjectId == project.Id && desk.State.Projects.Single().Root == root &&
            CurrentTask.Transcript.Count(entry => entry.Kind == "사용자" && entry.Text == prompt) == 1 &&
            CurrentTask.Transcript.Any(entry => entry.Kind == "에이전트" && entry.Text.Contains(result)) &&
            StartButton.IsEnabled,
            "One exact prompt was sent in the selected workspace and Ready returned");
        firstSendFixtureBackupDelay = null;
        NewTask_Click(this, new RoutedEventArgs());
        await WaitUntil(() => CurrentTask?.ProjectId == project.Id && desk.State.Tasks.Count == 2 && !creatingProjectTask,
            "New Task handler creates and selects a second chat in the same workspace");
        Check(sentCount == 1 && pickCount == 1, "New Task triggered no model call or second folder picker");
        File.WriteAllText(Path.Combine(data, "first-send-project-pass.json"), JsonSerializer.Serialize(new { checks,
            modelDispatches=sentCount, folderPickerInvocations=pickCount, synthetic=true, paidCalls=0, approvalDialogUsed=false },
            new JsonSerializerOptions { WriteIndented = true }));
        firstSendFixtureFolder = null;
    }
}
