using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Hermes.Core;

namespace Hermes.Desktop;
public partial class MainWindow
{
    internal async Task RunRelaySendChecks(string data)
    {
        int probes = 0, generations = 0, models = 0, unexpectedRoutes = 0; var guideRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool imageSent = false, fileSent = false, drmSkillSent = false, followupFileSent = false;
        bool oneTurnLocalSent = false, workToolsOffered = false;
        const string localModel = "qn4_5080";
        await using var server = new LoopbackHttp(async (request, stream, ct) =>
        {
            if (request.Path.EndsWith("/models")) models++;
            if (request.Path is not ("/v1/responses" or "/v1/chat/completions")) { unexpectedRoutes++; await LoopbackHttp.Reply(stream, 404, "application/json", "{}", ct); return; }
            using var body = JsonDocument.Parse(request.Body);
            var modelReceived = body.RootElement.Text("model");
            if (request.Path == "/v1/chat/completions")
            {
                var wire = JsonSerializer.Serialize(body.RootElement, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                oneTurnLocalSent = modelReceived == localModel && !request.Headers.ContainsKey("Authorization") &&
                    wire.Contains("일반적인 질문", StringComparison.Ordinal) &&
                    !body.RootElement.TryGetProperty("tools", out _);
                generations++;
                await LoopbackHttp.Reply(stream, 200, "application/json", JsonSerializer.Serialize(new { id = "local-owned", model = localModel,
                    choices = new[] { new { message = new { role = "assistant", content = "OWNED_LOCAL_SINGLE_TURN_OK" }, finish_reason = "stop" } } }), ct);
                return;
            }
            if (modelReceived != "gpt-6-luna") throw new IOException("Wrong relay model");
            bool probe = body.RootElement.Property("max_output_tokens")?.GetInt32() == 1;
            if (!probe && body.RootElement.Property("tools") is { ValueKind: JsonValueKind.Array } declared)
                workToolsOffered |= declared.GetRawText().Contains("hermes_task") && declared.GetRawText().Contains("hermes_command");
            if (probe) probes++; else { generations++; imageSent |= body.RootElement.GetRawText().Contains("data:image/png;base64,"); fileSent |= body.RootElement.GetRawText().Contains("UI_SEND_FILE_087"); followupFileSent |= generations == 2 && body.RootElement.GetRawText().Contains("UI_SEND_FILE_087"); drmSkillSent |= body.RootElement.GetRawText().Contains("HERMES_TEST_AUTHORIZED_DRM"); }
            if (!probe && generations == 2) await guideRelease.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            JsonObject Message(string text) => new() { ["id"] = "msg_owned_" + (probes + generations), ["type"] = "message", ["role"] = "assistant", ["status"] = "completed", ["phase"] = "final_answer", ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = text, ["annotations"] = new JsonArray() }) };
            var response = new JsonObject { ["id"] = "resp_owned_" + (probes + generations), ["object"] = "response", ["model"] = modelReceived, ["status"] = "completed", ["created_at"] = 1,
                ["output"] = new JsonArray(probe ? Message("OK") : Message("OWNED_RELAY_SEND_OK")) };
            await LoopbackHttp.Reply(stream, 200, "application/json", response.ToJsonString(), ct);
        });
        var root = Path.Combine(data, "owned-project"); Directory.CreateDirectory(root);
        var project = await desk.RegisterWithGitAsync(root); Projects.SelectedItem = project;
        var ownedEngine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HermesDevDesk", "App", "engine", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe");
        desk.State.CodexPath = File.Exists(ownedEngine) ? ownedEngine : AppServerClient.FindInstalledCodex() ?? throw new IOException("Official engine unavailable for the owned fixture.");
        desk.Configure(new() { Endpoint = server.BaseUri.AbsoluteUri.TrimEnd('/') + "/v1/responses", Deployment = "gpt-6-luna", Protocol = ProviderProtocol.GatewayAuto }, "SYNTHETIC_RELAY_SEND_ONLY");
        desk.RememberModel("gpt-6-luna"); Refresh();
        if (CurrentTask != null || desk.HasPendingModel || !StartButton.IsEnabled) throw new IOException("New conversation send remains disabled");
        if (ProviderHint.Text != "회사 API · 선택한 모델로 전송") throw new IOException("Unexpected company connection hint");
        UpdateShellState(); if (!StartButton.IsEnabled) throw new IOException("Shell overwrote send readiness");
        var drmDirectory = Path.Combine(root, ".agents", "skills", "drm");
        Directory.CreateDirectory(drmDirectory);
        File.WriteAllText(Path.Combine(drmDirectory, "SKILL.md"), "---\nname: drm\ndescription: Synthetic authorized document workflow\n---\nHERMES_TEST_AUTHORIZED_DRM\n");
        var officeFile = Path.Combine(data, "사내 보고서.docx");
        File.WriteAllText(officeFile, "Synthetic document path routing only.");
        var attachmentFile = Path.Combine(data, "선택 파일.txt"); File.WriteAllText(attachmentFile, "UI_SEND_FILE_087");
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
        var originalClipboard = readClipboard;
        try
        {
            var capture = new DataObject(); capture.SetData(DataFormats.Bitmap, bitmap); readClipboard = () => capture;
            System.Windows.Input.ApplicationCommands.Paste.Execute(null, Prompt);
            AddAttachmentPaths([attachmentFile, officeFile]); Prompt.Clear();
            if (pendingImages.Count != 1 || pendingFiles.Count != 2) throw new IOException("Attachment-only UI draft was lost");
        }
        finally { readClipboard = originalClipboard; }
        if (ContinueUntilComplete.IsChecked != false) throw new IOException("Work mode is not opt-in");
        ContinueUntilComplete.IsChecked = true;
        var originalAttachmentDraft = CurrentTask ?? throw new IOException("Attachments did not create a synchronous local draft.");
        var delayedSetup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredSetup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (OfficeAddinMonitor.FixtureRoot == null) throw new IOException("This relay test must use an isolated profile.");
        firstSendFixtureBackupDelay = async selected =>
        {
            if (selected != project) throw new IOException("Wrong project prepared for original attachments.");
            enteredSetup.TrySetResult();
            await delayedSetup.Task;
        };
        try
        {
            StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await enteredSetup.Task.WaitAsync(TimeSpan.FromSeconds(15));
            StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(60);
            if (generations != 0 || probes != 0 || models != 0 || CurrentTask != originalAttachmentDraft ||
                pendingImages.Count != 1 || pendingFiles.Count != 2 || StartButton.IsEnabled)
                throw new IOException("Delayed attachment Send lost/broadcast its draft or dispatched before setup.");
        }
        finally { firstSendFixtureBackupDelay = null; delayedSetup.TrySetResult(); }
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until && !desk.State.Tasks.Any(t => t.Status == "완료" && t.Transcript.Any(x => x.Text.Contains("OWNED_RELAY_SEND_OK"))))
            await Task.Delay(100);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (!workToolsOffered || !imageSent || !fileSent || !drmSkillSent || pendingImages.Count != 0 || pendingFiles.Count != 0 || generations != 1 || probes != 0 || models != 0 || unexpectedRoutes != 0 || !desk.State.Tasks.Any(t => t.Status == "완료") || !desk.Processes.Any(p => p.Items is [{ Id: "quick-answer", State: "verified" }])) throw new IOException("Relay send did not complete: " + desk.AccountStatus + " / " + Footer.Text + " / " + FooterErrorText.Text + $" route={generations}/{probes}/{models}/{unexpectedRoutes} flags={workToolsOffered}/{imageSent}/{fileSent}/{drmSkillSent} creating/sending={creatingProjectTask}/{sendingFromComposer}");
        if (CurrentTask != originalAttachmentDraft || CurrentTask.ProjectId != project.Id || desk.State.Tasks.Count != 1 || generations != 1)
            throw new IOException("Attachment-only Send selected or dispatched a duplicate task.");
        File.WriteAllText(Path.Combine(data, "first-attachment-send-pass.json"), JsonSerializer.Serialize(new
        {
            waitedForSetup = true, sameDraft = true, correctWorkspace = true, oneLocalWireCall = generations == 1,
            noDispatchDuringSetup = true, imageAndFileMarker = imageSent && fileSent, server = "synthetic loopback", paidCalls = 0
        }));
        await ConnectSelectedEngineAsync();
        if (generations != 1 || probes != 0 || models != 0 || unexpectedRoutes != 0 || !desk.SubscriptionReady)
            throw new IOException("Engine connect triggered a provider request");
        Prompt.Text = "첨부파일 내용을 설명해줘";
        const string expectedDraft = "첨부파일 내용을 설명해줘";
        UpdateLayout();
        var compactHeight = ChatComposer.ActualHeight;
        void Toggle() { ComposerToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); UpdateLayout(); }
        void Check(bool pass, string message) { if (!pass) throw new IOException(message); }
        Check(Prompt.IsVisible && StartButton.IsVisible && StartButton.IsEnabled && ComposerToggle.IsVisible &&
            TaskStatus.IsVisible && TaskStatus.Text == "작업 완료" && !HistorySearchBar.IsVisible && !Attachments.IsVisible &&
            Model.IsVisible && Effort.IsVisible && ContinueUntilComplete.IsVisible && !StopButton.IsVisible &&
            !ComposerExecutionOptions.IsVisible && !ProviderHint.IsVisible && Prompt.Text == expectedDraft,
            "Compact composer layout or draft continuity failed");
        Toggle();
        Check(ChatComposer.ActualHeight > compactHeight && TaskStatus.IsVisible && Model.IsVisible && Effort.IsVisible &&
            ComposerExecutionOptions.IsVisible && ProviderHint.IsVisible && Prompt.Text == expectedDraft,
            "Expanded composer controls or draft failed to restore");
        Toggle();
        // Stop is already visible during admission. A local response can arrive
        // before WPF has rendered turn/started. Observe the actual ordered states
        // of this follow-up; a stale completed task must never satisfy the gate.
        var previous = desk.Processes.Single();
        string? observedTurn = null, observedProcess = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var trace = new List<object>();
        bool started = false, running = false, finished = false, sampled = false;
        string prior = "";
        void Observe()
        {
            var state = CurrentTask?.Status ?? "";
            int sent = Volatile.Read(ref generations);
            bool controls = TaskStatus.IsVisible && Prompt.IsVisible && StartButton.IsVisible;
            bool original = CurrentTask == originalAttachmentDraft;
            var current = desk.State.Processes.LastOrDefault(p => p.TaskId == originalAttachmentDraft.Id);
            bool fresh = current != null && current.Id != previous.Id;
            bool released = guideRelease.Task.IsCompleted;
            string? turn = CurrentTask?.TurnId;
            bool received = observedTurn != null && current?.CompletedTurnIds.Contains(observedTurn) == true;
            var key = $"{state}|{TaskStatus.Text}|{sent}|{controls}|{StopButton.IsVisible}|{original}|{fresh}|{released}|{turn}|{received}|{current?.State}";
            if (key == prior) return;
            prior = key;
            trace.Add(new { elapsedMs = clock.ElapsedMilliseconds, state, label = TaskStatus.Text, sent,
                controls, stop = StopButton.IsVisible, original, fresh, released, received });
            if (!fresh || current == null || !original || !controls) return;
            if (!started && !released && sent == 1 && state == "시작 중" && TaskStatus.Text == state && StopButton.IsVisible)
            {
                observedProcess = current.Id;
                started = true;
            }
            if (!started || current.Id != observedProcess || sent != 2 || current.ThreadId == previous.ThreadId ||
                current.ThreadId != originalAttachmentDraft.ThreadId) return;
            if (!running && !released && current.Active && turn is { Length: > 0 } &&
                state == "실행 중" && TaskStatus.Text.StartsWith("실행 중") && StopButton.IsVisible)
            {
                running = true;
                observedTurn = turn;
            }
            finished |= running && released && received && turn == null && current.State == "완료" &&
                state == "완료" && TaskStatus.Text == "작업 완료" && !StopButton.IsVisible;
        }
        desk.Changed += Observe;
        try
        {
            StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            try
            {
                var runningDeadline = DateTime.UtcNow.AddSeconds(12);
                while (DateTime.UtcNow < runningDeadline)
                {
                    Observe();
                    if (!sampled && Volatile.Read(ref generations) >= 2 && StopButton.IsVisible)
                    {
                        sampled = true;
                        trace.Add(new { elapsedMs = clock.ElapsedMilliseconds, sample = "initial wire and stop", label = TaskStatus.Text });
                    }
                    if (running || generations > 2) break;
                    await Task.Delay(50);
                }
            }
            finally { guideRelease.TrySetResult(); }
            until = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < until && !finished)
            {
                Observe();
                if (finished || generations > 2) break;
                await Task.Delay(50);
            }
        }
        finally
        {
            desk.Changed -= Observe;
            File.WriteAllText(Path.Combine(data, "relay-states.json"), JsonSerializer.Serialize(new { started, running, finished, trace }));
        }
        Check(started && running && finished && sampled && CurrentTask == originalAttachmentDraft && generations == 2,
            "Compact starting, running, or completed status missing; inspect relay-states.json");
        if (!followupFileSent || generations != 2 || probes != 0 || StopButton.IsVisible || TaskStatus.Text != "작업 완료") throw new IOException("Follow-up did not receive same-chat attachment content");
        var candidate = desk.SaveModelConnection(new() { Endpoint = server.BaseUri.AbsoluteUri.TrimEnd('/') + "/v1",
            Deployment = localModel, Protocol = ProviderProtocol.GatewayChatCompletions, Authentication = ProviderAuth.None, UseAdvancedSettings = true }, null, alias: "QN 4 · 5080");
        desk.Configure(new() { Mode = ConnectionMode.ExistingChatGptCli, OAuthAccountId = "synthetic-stale-account",
            Endpoint = "", Deployment = "unused-cloud-model" });
        var failed = CurrentTask ?? throw new IOException("Expected an existing chat");
        failed.Status = "승인 대기"; Refresh();
        Model.SelectedItem = desk.RegisteredModelChoice(candidate);
        Check(!StartButton.IsEnabled, "Must not send a registered-model selection to the prior active provider");
        failed.Status = "실패";
        // Re-render status like turn/completed and select the registered model from the visible composer.
        Refresh(); Model.SelectedItem = desk.RegisteredModelChoice(candidate);
        Check(StartButton.IsEnabled, "Registered no-auth model selection must be sendable after a prior failure");
        ContinueUntilComplete.IsChecked = false; Refresh();
        Check(ContinueUntilComplete.IsEnabled && ContinueUntilComplete.IsChecked == false, "Refresh must preserve the optional direct-send mode");
        // Keep work mode off; check the real outbound body for a normal non-identity question.
        Toggle(); // Expanded composer
        var priorProcesses = desk.Processes.Count;
        var priorTranscript = failed.Transcript.Count;
        Prompt.Text = "일반적인 질문: 컴퓨터의 메모리와 저장소는 어떻게 달라요?";
        StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        until = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < until && (generations < 3 || failed.Status != "완료")) await Task.Delay(50);
        Check(oneTurnLocalSent && generations == 3 && failed.Status == "완료" && desk.State.Provider.Deployment == localModel &&
            desk.Processes.Count == priorProcesses && failed.Transcript.Any(e => e.Text == "OWNED_LOCAL_SINGLE_TURN_OK"), "Registered model must answer once without auth, planning or the old cloud provider");
        Check(!failed.Transcript.Skip(priorTranscript).Any(TranscriptPresentation.IsInternalStageNotice) &&
            !ConversationEntries().Any(TranscriptPresentation.IsInternalStageNotice) && failed.Transcript.Any(TranscriptPresentation.IsInternalStageNotice),
            "Direct chat adds no stage text; ordinary view hides previous internal stage text but preserves the full record");
        var error = new TranscriptEntry("오류", "합성 공급자 오류", DateTime.UtcNow);
        failed.Transcript.Add(error);
        Check(ConversationEntries().Contains(error), "Default view retains model/provider errors");
        // An opted-in local source follows only its chat, not the current global engine or other chats.
        var autoModel = desk.SaveModelConnection(new() { Endpoint = server.BaseUri.AbsoluteUri.TrimEnd('/') + "/v1",
            Deployment = "owned-binding:latest", Protocol = ProviderProtocol.GatewayChatCompletions, Authentication = ProviderAuth.None },
            null, alias: "Owned startup binding", launcher: new OllamaLaunchProfile(Path.Combine(data, "missing-ollama.exe"), new string('0', 64), null), changeLauncher: true);
        desk.Configure(new() { Mode = ConnectionMode.ExistingChatGptCli, OAuthAccountId = "synthetic-stale-account",
            Endpoint = "", Deployment = "unused-cloud-model" });
        Refresh();
        SelectTask(failed);
        var selectedBinding = desk.RegisteredModelChoice(autoModel);
        Model.SelectedItem = selectedBinding;
        Check(failed.PreferredLocalConnectionId == autoModel.Id, "Explicit local startup profile should be saved per chat");
        var sibling = desk.NewTask(project, "No startup binding");
        SelectTask(sibling);
        Model.SelectedItem = DeskController.ChatGptCatalogPending;
        modelDrafts.Clear();
        SelectTask(failed);
        Check((Model.SelectedItem as string) == selectedBinding && sibling.PreferredLocalConnectionId == null && generations == 3 && models == 0,
            "Reopening an assigned chat should restore its local choice without requesting a model or starting Ollama");
        Model.SelectedItem = DeskController.ChatGptCatalogPending;
        Check(failed.PreferredLocalConnectionId == autoModel.Id && failed.ComposerModel?.SourceId == autoModel.Id,
            "A catalog refresh action is not a new model and does not erase the per-chat selection");
        Model.SelectedItem = desk.State.ModelConnections.Where(c => c.Id != autoModel.Id).Select(desk.RegisteredModelChoice).First();
        Check(failed.PreferredLocalConnectionId == null, "Choosing a different model must remove the local startup assignment");
        File.WriteAllText(Path.Combine(data, "relay-send-report.json"), JsonSerializer.Serialize(new { passed = true, exactModel = "gpt-6-luna", probes, generations, models, unexpectedRoutes, noExistingTask = true, missingUsageSupported = true, actualOfficialEngine = true, imageSent, fileSent, drmSkillSent, followupFileSent, attachmentOnlySend = true, compactComposerLayoutAndSend = true, programmaticWpfButton = true, engineConnectSentNoRequests = true, realCompanyRequests = false, registeredModelAfterFailure = oneTurnLocalSent, plainChatOneTurn = true, plainChatWireHasNoTools = oneTurnLocalSent, workToolsOffered, stageNoiseHidden = true, perChatOllamaBinding = true }));
    }
}
