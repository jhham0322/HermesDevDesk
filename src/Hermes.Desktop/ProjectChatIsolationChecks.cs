using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal async Task RunProjectChatIsolationChecks(string data)
    {
        void Check(bool ok, string check) { if (!ok) throw new IOException("Project isolation: " + check); }
        string Shown() => string.Join("\\n", MessageStack.Children.OfType<Border>()
            .Select(b => b.Child).OfType<StackPanel>().SelectMany(p => p.Children.Cast<UIElement>())
            .OfType<StackPanel>().SelectMany(p => p.Children.Cast<UIElement>()).OfType<RichTextBox>()
            .Select(box => new TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text));
        async Task Until(Func<bool> condition, string description)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            while (!condition())
            {
                try { await Task.Delay(40, cts.Token); }
                catch (OperationCanceledException) { throw new IOException("Timed out: " + description + " / " + FooterErrorText.Text); }
            }
        }

        var rootA = Path.Combine(data, "project-a"); Directory.CreateDirectory(rootA);
        var rootB = Path.Combine(data, "project-b"); Directory.CreateDirectory(rootB);
        var a = desk.Register(rootA); var b = desk.Register(rootB);
        var a1 = desk.NewTask(a, "Project isolation chat");
        var b1 = desk.NewTask(b, "Project isolation chat");
        var bOther = desk.NewTask(b, "Project isolation chat newest");
        const string promptA = "What is FIXTURE_ALPHA?";
        const string promptB = "What is FIXTURE_BRAVO?";
        const string resultA = "ISOLATED_ALPHA_RESULT";
        const string resultB = "ISOLATED_BRAVO_RESULT";
        var arrivedA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivedB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int badRequests = 0;
        await using var server = new LoopbackHttp(async (request, stream, ct) =>
        {
            if (request.Path != "/v1/responses") { await LoopbackHttp.Reply(stream, 404, "application/json", "{}", ct); return; }
            var body = System.Text.Encoding.UTF8.GetString(request.Body);
            var isA = body.Contains("FIXTURE_ALPHA", StringComparison.Ordinal);
            var isB = body.Contains("FIXTURE_BRAVO", StringComparison.Ordinal);
            if (isA == isB)
            {
                Interlocked.Increment(ref badRequests);
                await LoopbackHttp.Reply(stream, 400, "application/json", "{}", ct); return;
            }
            (isA ? arrivedA : arrivedB).TrySetResult();
            await (isA ? releaseA : releaseB).Task.WaitAsync(ct);
            var response = new JsonObject
            {
                ["id"] = isA ? "resp_alpha" : "resp_bravo", ["object"] = "response",
                ["model"] = "gpt-6-luna", ["status"] = "completed", ["created_at"] = 1,
                ["output"] = new JsonArray(new JsonObject {
                    ["id"] = "msg_same_item_id", ["type"] = "message", ["role"] = "assistant",
                    ["status"] = "completed", ["phase"] = "final_answer",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = isA ? resultA : resultB, ["annotations"] = new JsonArray() })
                })
            };
            await LoopbackHttp.Reply(stream, 200, "application/json", response.ToJsonString(), ct);
        });
        try
        {
            SelectTask(a1);
            openChats.Remove(bOther.Id);
            var navCount = navigation.Count;
            SelectTask(b1);
            Check(navigation.Count == navCount + 1 && navigation[^1] == b1.Id && !openChats.Contains(bOther.Id),
                "cross-project navigation opened an unrelated chat");
            Projects.SelectedItem = a; Projects.SelectedItem = b;
            Check(CurrentTask == b1 && CurrentProject == b, "return to project must restore the same chat");
            SelectTask(a1);

            desk.Configure(new() { Endpoint = server.BaseUri.AbsoluteUri.TrimEnd('/') + "/v1/responses", Deployment = "gpt-6-luna", Protocol = ProviderProtocol.GatewayAuto }, "SYNTHETIC_PROJECT_ISOLATION");
            desk.RememberModel("gpt-6-luna"); Refresh();
            Prompt.Text = promptA;
            StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => arrivedA.Task.IsCompleted, "project A request");
            SelectTask(b1);
            Prompt.Text = promptB;
            StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => arrivedB.Task.IsCompleted, "project B request while A is running");
            SelectTask(a1);
            Prompt.Text = "unsent draft remains in A";
            releaseB.TrySetResult();
            await Until(() => b1.Transcript.Any(t => t.Text == resultB) && b1.Status == "완료", "project B response");
            Check(CurrentTask == a1 && CurrentProject == a && !Shown().Contains(resultB) &&
                Prompt.Text == "unsent draft remains in A", "background B completion changed the active project/chat/draft");
            SelectTask(b1);
            Check(Shown().Contains(resultB) && !Shown().Contains(resultA) && Prompt.Text.Length == 0,
                "B UI does not show only its own response");
            releaseA.TrySetResult();
            await Until(() => a1.Transcript.Any(t => t.Text == resultA) && a1.Status == "완료", "project A response");
            Check(CurrentTask == b1 && CurrentProject == b && !Shown().Contains(resultA), "A completed into B");
            SelectTask(a1);
            Check(Shown().Contains(resultA) && !Shown().Contains(resultB) &&
                Prompt.Text == "unsent draft remains in A", "A transcript or draft contaminated");
            Check(a1.ThreadId != null && b1.ThreadId != null && a1.ThreadId != b1.ThreadId &&
                bOther.Transcript.Count == 0 && badRequests == 0, "thread identity or payload separation");
            desk.Save();
            File.WriteAllText(Path.Combine(data, "project-chat-isolation-report.json"),
                JsonSerializer.Serialize(new { passed = true, twoProjects = true, equalTitles = true, concurrentRequests = true,
                    reverseCompletionWhileViewingOtherChat = true, independentTranscripts = true, separateDrafts = true,
                    noPhantomNavigation = true, actualOfficialEngine = true, realExternalProviderRequests = false }));
        }
        finally { releaseA.TrySetResult(); releaseB.TrySetResult(); }
    }
}
