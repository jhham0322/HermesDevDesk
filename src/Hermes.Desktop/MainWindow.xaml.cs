using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;
using Microsoft.Win32;

namespace Hermes.Desktop;
public partial class MainWindow : Window
{
    private readonly DeskController desk;
    private readonly LocalCommandSession terminal;
    private readonly List<ProjectImage> pendingImages = [];
    private readonly List<ProjectFileAttachment> pendingFiles = [];
    private readonly List<ProjectSkill> pendingSkills = [];
    private readonly System.Windows.Threading.DispatcherTimer draftTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private string fileDirectory = "";
    private bool refreshing;
    private bool selectingConversation;
    private readonly Dictionary<(string ProjectId, bool Archived), string> lastChatByProject = [];
    private bool closing, shutdownComplete;
    private bool savedChanges;
    private bool connectingCompany;
    private ProjectEntry? CurrentProject => Projects.SelectedItem as ProjectEntry;
    private WorkItem? SelectedTask => Tasks.SelectedItem as WorkItem;
    private WorkItem? CurrentTask => SelectedTask is { } task && task.ProjectId == CurrentProject?.Id ? task : null;
    private ServerRequest? CurrentApproval => (ApprovalList.SelectedItem as ApprovalDisplay)?.Request;
    private sealed record ApprovalDisplay(ServerRequest Request) { public override string ToString() => Request.Method.Replace("item/", "") + "\n" + Request.Params.Text("threadId")[..Math.Min(8, Request.Params.Text("threadId").Length)]; }
    public MainWindow(string data)
    {
        InitializeComponent(); Title = "Hermes DevDesk " + AppVersion.Current; AppVersionLabel.Text = "Hermes " + AppVersion.Current; InitializeMaximizeBounds(); InitializeWindowFrame();
        desk = new(data, a => Dispatcher.BeginInvoke(a)); desk.Changed += Refresh; desk.StreamChanged += QueueRefresh; desk.TranscriptStreamChanged += QueueTranscriptRefresh;
        ShowProgressSummaries.IsChecked = desk.State.Desktop.ShowProgressSummaries;
        PersistentWork.IsChecked = desk.State.Desktop.PersistentWorkDefault;
        InitializeWindowPersistence();
        InitializeShell();
        InitializeAttachments();
        InitializeOfficeAddins();
        terminal = new(Path.Combine(data, "terminal-home")); terminal.Output += text => Dispatcher.BeginInvoke(() => { CommandOutput.AppendText(text); if (CommandOutput.Text.Length > 300000) CommandOutput.Text = CommandOutput.Text[^200000..]; CommandOutput.ScrollToEnd(); });
        UsageStart.SelectedDate = DateTime.UtcNow.Date.AddDays(-6); UsageEnd.SelectedDate = DateTime.UtcNow.Date;
        desk.Diagnostic += s => { Logs.AppendText(s + "\n"); if (Logs.Text.Length > 200_000) Logs.Text = Logs.Text[^100_000..]; Logs.ScrollToEnd(); };
        Refresh(); RefreshFiles(); Closing += Window_Closing;
        Loaded += async (_, _) =>
        {
            if (!desk.State.Provider.IsChatGptPlanOAuth && desk.State.LastChatGptPlanAccountId == null) return;
            await Guard(RefreshChatGptComposerAsync, "chatgpt-model-list", showDialog: false);
        };
        draftTimer.Tick += (_, _) => ProcessDrafts(); draftTimer.Start(); ProcessDrafts();
    }
    private void Refresh() => RefreshForConversation(null);

    private void RefreshForConversation(WorkItem? requestedTask)
    {
        if (refreshing || selectingConversation) return; refreshing = true;
        try
        {
            var project = CurrentProject; var task = requestedTask ?? CurrentTask; var approval = CurrentApproval;
            if (!Projects.Items.Cast<ProjectEntry>().SequenceEqual(desk.State.Projects))
                Projects.ItemsSource = desk.State.Projects.ToList();
            Projects.SelectedItem = project ?? desk.State.Projects.FirstOrDefault();
            var projectTasks = desk.Search(Search.Text, SearchAll.IsChecked == true ? null : CurrentProject?.Id, ArchivedOnly.IsChecked == true);
            var projectId = CurrentProject?.Id;
            var remembered = projectId == null ? null : lastChatByProject.GetValueOrDefault((projectId, ArchivedOnly.IsChecked == true));
            if (!Tasks.Items.Cast<WorkItem>().SequenceEqual(projectTasks))
                Tasks.ItemsSource = projectTasks;
            Tasks.SelectedItem = projectTasks.Contains(task!) && task?.ProjectId == projectId ? task
                : projectTasks.FirstOrDefault(t => t.ProjectId == projectId && t.Id == remembered)
                ?? projectTasks.FirstOrDefault(t => t.ProjectId == projectId);
            ApprovalList.ItemsSource = desk.Approvals.Select(r => new ApprovalDisplay(r)).ToList();
            ApprovalList.SelectedItem = ApprovalList.Items.Cast<ApprovalDisplay>().FirstOrDefault(d => d.Request == approval) ?? ApprovalList.Items.Cast<ApprovalDisplay>().FirstOrDefault();
            Connection.Text = desk.AccountStatus;
            ChatGptLoginButton.Content = desk.State.Provider.IsChatGptPlanOAuth || desk.State.Provider.UseHermesChatGpt ? "ChatGPT 계정" : "ChatGPT 로그인";
            var visibleModels = desk.DisplayModels.Count > 0 ? desk.DisplayModels.ToList() : new List<string> { desk.State.Provider.Mode != ConnectionMode.CompanyApi ? "ChatGPT 모델 연결 대기" : "모델명을 입력하세요" };
            var activeConnection = desk.ActiveModelConnection;
            var activeChanged = displayedConnectionId != activeConnection?.Id;
            displayedConnectionId = activeConnection?.Id;
            var oauthMode = desk.State.Provider.IsChatGptPlanOAuth;
            var oauthAccount = desk.State.Provider.OAuthAccountId;
            var accountChanged = displayedChatGptAccountId != oauthAccount;
            displayedChatGptAccountId = oauthAccount;
            var activeChoice = activeConnection == null ? null : desk.DisplayModels.Contains(desk.RegisteredModelChoice(activeConnection)) ? desk.RegisteredModelChoice(activeConnection) : desk.ModelChoice(activeConnection.Id, activeConnection.Settings.Deployment);
            var selected = desk.HasPendingModel ? desk.State.PendingModel : accountChanged && oauthMode
                ? desk.DefaultChatGptModelChoice : activeChanged && activeChoice != null ? activeChoice : Model.SelectedItem as string;
            if (!Model.Items.Cast<string>().SequenceEqual(visibleModels)) Model.ItemsSource = visibleModels;
            var preferred = oauthMode ? desk.DefaultChatGptModelChoice ?? DeskController.ChatGptCatalogPending : activeChoice;
            Model.SelectedItem = visibleModels.Contains(selected!) && !(selected == DeskController.ChatGptCatalogPending && preferred != selected)
                ? selected : visibleModels.Contains(preferred!) ? preferred : visibleModels.FirstOrDefault();
            UpdateEffortChoices();
            Model.ToolTip = desk.HasPendingModel ? "입력한 모델 · URL/키를 저장하고 연결하세요" : "설정한 모델 · " + desk.AccountStatus;
            ProviderHint.Text = desk.State.Provider.IsChatGptPlanOAuth ? "ChatGPT plan OAuth · " + desk.AccountStatus : desk.State.Provider.Mode == ConnectionMode.CompanyApi ? "회사 API · 선택한 모델로 전송" : "ChatGPT CLI · 구독 사용량 사용";
            StartButton.IsEnabled = CanSubmit();
            RenderTask();
            RenderSidebar(); UpdateShellState();
            if (InspectorTabs.SelectedItem == processTab) RefreshProcesses();
        }
        finally { refreshing = false; }
    }
    private void RenderTask()
    {
        if (CurrentTask is { } selected && Search.Text.Length == 0)
            lastChatByProject[(selected.ProjectId, selected.Archived)] = selected.Id;
        UpdateConversationTitle();
        RootLabel.Text = CurrentProject?.Name ?? "";
        RootLabel.ToolTip = CurrentProject is { } labelProject ? labelProject.Name + Environment.NewLine + labelProject.Root : null;
        RootLabel.Visibility = CurrentProject == null ? Visibility.Collapsed : Visibility.Visible;

        TaskDetails.Text = CurrentTask == null ? "선택한 작업 없음" : Review.Detail(desk.State, CurrentTask);
        Writable.IsEnabled = CurrentTask == null || !DeskController.IsRunning(CurrentTask);
        ContinueUntilComplete.IsEnabled = CurrentTask == null || !DeskController.IsRunning(CurrentTask);
        PersistentWork.IsEnabled = ContinueUntilComplete.IsEnabled;
        RequirementMode.IsEnabled = CurrentTask?.Status is "실행 중" or "계속 실행 대기";
        if (!RequirementMode.IsEnabled) RequirementMode.SelectedIndex = 0;
        Writable.IsChecked = CurrentTask?.IsReview != true;
        SwitchDraft();
        if (CurrentTask?.ComposerModel is { } pin)
        {
            var pinnedChoice = desk.ResolveConversationModelPin(pin);
            var wasSwitching = switchingDraft;
            switchingDraft = true;
            try
            {
                Model.SelectedItem = pinnedChoice;
                UpdateEffortChoices();
            }
            finally { switchingDraft = wasSwitching; }
            if (pinnedChoice == null) Model.ToolTip = "이 채팅에 지정한 모델을 사용할 수 없습니다. 목록을 확인하거나 다른 모델을 직접 선택하세요.";
        }
        StartButton.IsEnabled = CanSubmit();
        RenderConversation(); RenderChatTabs(); ShowChatBrowser(); UpdateShellState();
    }
    private void Writable_Click(object sender, RoutedEventArgs e)
    { if (CurrentTask is { } task) { Writable.IsChecked = true; task.WritablePreference = true; desk.Save(); } }
    private bool PendingModelSwitchWhileRunning()
    {
        var choice = Model.SelectedItem as string ?? "";
        if (!desk.State.Tasks.Any(DeskController.IsRunning)) return false;
        if (desk.IsChatGptPickerAction(choice) || desk.IsConversationProviderSwitch(choice)) return true;
        var registered = desk.FindRegisteredModelChoice(choice) ??
            (desk.State.Provider.Mode == ConnectionMode.CompanyApi ? desk.FindModelChoice(choice) : null);
        if (registered != null && desk.ActiveModelConnection?.Id != registered.Id) return true;
        return CurrentTask is { Model.Length: > 0 } task && DeskController.IsRunning(task) &&
            choice.Length > 0 && task.Model != desk.DeploymentForChoice(choice);
    }
    private bool CanSubmit() => !closing && !connectingCompany && !creatingProjectTask && !sendingFromComposer && !PendingModelSwitchWhileRunning() &&
        (CurrentTask == null || (!CurrentTask.Archived && !DeskController.NeedsTerminalCheck(CurrentTask))) &&
        (CurrentTask?.ComposerModel is not { } pin || Model.SelectedItem is string selected && (desk.IsChatGptPickerAction(selected) || desk.ResolveConversationModelPin(pin) == selected)) &&
        (CurrentTask == null || !DeskController.IsRunning(CurrentTask) || CurrentTask.Status is "실행 중" or "계속 실행 대기");
    private async Task Guard(Func<Task> action, string operation = "ui-action", bool showDialog = true)
    {
        try { await action(); }
        catch (OperationReviewRequiredException ex)
        {
            Footer.Text = ex.Message;
            Logs.AppendText($"[{DateTime.Now:HH:mm:ss}] 실행 기록 확인 필요: {Safety.Redact(ex.Message)}\n");
            if (showDialog && desk.State.Processes.Any(p => p.Id == ex.ProcessId)) ShowOperationReview(ex.ProcessId);
        }
        catch (Exception ex)
        {
            var path = AppLog.Write(ex, operation); var message = ConnectionErrors.Describe(ex);
            Footer.Text = "작업 중 오류가 발생했습니다.";
            FooterError.IsExpanded = false;
            FooterErrorText.Text = message + "\n\n로그: " + path;
            FooterError.Visibility = Visibility.Visible;
            Logs.AppendText($"[{DateTime.Now:HH:mm:ss}] {operation}: {message}\n로그: {path}\n");

        }
    }
    private void OpenLogs_Click(object sender, RoutedEventArgs e) => _ = Guard(() =>
    {
        Directory.CreateDirectory(AppLog.DirectoryPath);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppLog.DirectoryPath) { UseShellExecute = true }); return Task.CompletedTask;
    });
    private void AddClipboardImage(System.Windows.Media.Imaging.BitmapSource image)
    {
        if (image.PixelWidth is < 1 or > 8192 || image.PixelHeight is < 1 or > 8192 || (long)image.PixelWidth * image.PixelHeight > 16_000_000) throw new Hermes.Core.HermesException("클립보드 이미지가 너무 큽니다. 최대 16MP, 한 변 8192px입니다.");
        var directory = Path.Combine(desk.DataDirectory, "paste-images"); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
        try { var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image)); using (var stream = File.Create(path)) encoder.Save(stream); AddImage(path); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    private void ChatGptPlan_Click(object sender, RoutedEventArgs e)
    {
        new ChatGptPlanWindow(desk, cwd: CurrentProject?.Root ?? desk.DataDirectory) { Owner = this }.ShowDialog();
        Refresh();
    }
    private void Settings_Click(object sender, RoutedEventArgs e) { var window = new SettingsWindow(desk) { Owner = this }; window.ShowDialog(); Refresh(); }
    private void Schedule_Click(object sender, RoutedEventArgs e) { if (CurrentProject is { } project) new ScheduleWindow(desk, project) { Owner = this }.ShowDialog(); }
    private void ProcessDrafts()
    {
        var created = desk.CreateDueDrafts(DateTimeOffset.UtcNow);
        if (created.Count > 0) { Footer.Text = $"예약 작업 초안 {created.Count}개 생성 · 모델 자동 호출 없음"; Refresh(); }
    }
    private void Skills_Click(object sender, RoutedEventArgs e) => _ = Guard(() =>
    {
        var project = CurrentProject ?? throw new Hermes.Core.HermesException("프로젝트 선택 필요"); var cli = (File.Exists(desk.State.CodexPath) ? desk.State.CodexPath : null) ?? AppServerClient.FindInstalledCodex() ?? throw new Hermes.Core.HermesException("공식 CLI 필요");
        var window = new SkillsWindow(project.Root, cli, Path.Combine(desk.DataDirectory, "skill-inspection", project.Id)) { Owner = this };
        if (window.ShowDialog() == true) { pendingSkills.Clear(); pendingSkills.AddRange(window.Selected); SkillHint.Text = string.Join(", ", pendingSkills.Select(s => s.Name)); }
        return Task.CompletedTask;
    });
    private void SkillClear_Click(object sender, RoutedEventArgs e) { pendingSkills.Clear(); SkillHint.Text = "선택 스킬 없음"; }
    private async void Archive_Click(object sender, RoutedEventArgs e) => await Guard(async () => { await ArchiveCurrentAsync(true, true); });
    private async void Restore_Click(object sender, RoutedEventArgs e) => await Guard(async () => { await ArchiveCurrentAsync(false, true); });
    private async Task ArchiveCurrentAsync(bool archived, bool confirm)
    {
        var task = CurrentTask ?? throw new Hermes.Core.HermesException("대화를 선택하세요.");
        if (confirm && MessageBox.Show(this, archived ? "선택 대화를 보관할까요? 대화·파일·사용량은 보존합니다." : "선택 대화를 복원할까요?", "대화 보관/복원", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await desk.SetArchivedAsync(task, archived); ArchivedOnly.IsChecked = archived; Refresh(); Tasks.SelectedItem = task;
    }
    private void Mcp_Click(object sender, RoutedEventArgs e) => _ = Guard(() =>
    {
        var project = CurrentProject ?? throw new Hermes.Core.HermesException("프로젝트를 선택하세요.");
        var cli = (File.Exists(desk.State.CodexPath) ? desk.State.CodexPath : null) ?? AppServerClient.FindInstalledCodex() ?? throw new Hermes.Core.HermesException("공식 CLI 필요");
        new McpWindow(desk, project, cli) { Owner = this }.ShowDialog(); return Task.CompletedTask;
    });
    private async void Fork_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var source = CurrentTask ?? throw new Hermes.Core.HermesException("시작된 작업을 선택하세요.");
        var fork = await desk.ForkAsync(source);
        if (CurrentTask == source) SelectTask(fork);
    });
    private async void AiReview_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var project = CurrentProject ?? throw new Hermes.Core.HermesException("Git 프로젝트를 선택하세요.");
        if (MessageBox.Show(this, "현재 Git 프로젝트의 커밋하지 않은 변경을 선택한 provider로 검토합니다. 모델 사용량이 발생할 수 있습니다. 읽기 전용 새 검토 작업을 시작할까요?", "AI 변경 검토", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        var source = CurrentTask;
        var task = await desk.StartReviewAsync(project, desk.DeploymentForChoice(Model.SelectedItem as string ?? ""));
        if (CurrentProject?.Id == project.Id && (CurrentTask == source || CurrentTask == task)) SelectTask(task);
    });
    private void ImageAdd_Click(object sender, RoutedEventArgs e) => ChooseAttachments(true);
    private void FileAdd_Click(object sender, RoutedEventArgs e) => ChooseAttachments(false);
    private void AddImage(string file)
    {
        EnsureAttachmentTask();
        var project = CurrentProject ?? throw new Hermes.Core.HermesException("프로젝트를 선택하세요.");
        if (pendingImages.Count >= 4) throw new Hermes.Core.HermesException("이미지는 최대 4개까지 첨부할 수 있습니다.");
        var image = ImageAttachments.Import(project.Root, file);
        var path = Safety.Resolve(project.Root, image.RelativePath);
        var imported = !string.Equals(Path.GetFullPath(file), path, StringComparison.OrdinalIgnoreCase);
        try
        {
            using (var stream = File.OpenRead(path))
            {
                var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0 || decoder.Frames[0].PixelWidth != image.Width || decoder.Frames[0].PixelHeight != image.Height) throw new Hermes.Core.HermesException("이미지 디코드/해상도 오류");
            }
            var selected = ImageAttachments.Validate(project.Root, pendingImages.Append(image));
            pendingImages.Clear(); pendingImages.AddRange(selected); RefreshAttachments();
            RefreshAttachments();
        }
        catch { if (imported && File.Exists(path)) File.Delete(path); throw; }
    }
    private void ImageClear_Click(object sender, RoutedEventArgs e) { pendingImages.Clear(); pendingFiles.Clear(); RefreshAttachments(); }

    private List<UsageEntry> SelectedUsage()
    {
        var start = new DateTimeOffset(DateTime.SpecifyKind((UsageStart.SelectedDate ?? DateTime.UtcNow.Date).Date, DateTimeKind.Utc));
        var end = new DateTimeOffset(DateTime.SpecifyKind((UsageEnd.SelectedDate ?? DateTime.UtcNow.Date).Date.AddDays(1), DateTimeKind.Utc));
        if (end <= start) throw new Hermes.Core.HermesException("날짜 구간을 확인하세요.");
        return UsageLedger.Select(desk.State, start, end, UsageTaskOnly.IsChecked == true ? CurrentTask?.Id : null, string.IsNullOrWhiteSpace(UsageModel.Text) ? null : UsageModel.Text.Trim());
    }
    private void Usage_Click(object sender, RoutedEventArgs e) => _ = Guard(() => { UsageView.Text = UsageLedger.Summary(SelectedUsage()); return Task.CompletedTask; });
    private void UsageExport_Click(object sender, RoutedEventArgs e) => _ = Guard(() =>
    {
        var dialog = new SaveFileDialog { FileName = "Hermes-observed-usage.json", Filter = "JSON|*.json" }; if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, Safety.Redact(JsonSerializer.Serialize(SelectedUsage(), new JsonSerializerOptions { WriteIndented = true }))); return Task.CompletedTask;
    });
    private bool commandSubmitting;
    private long commandInputRevision;
    private void CommandText_Changed(object sender, TextChangedEventArgs e) => commandInputRevision++;
    private async void CommandRun_Click(object sender, RoutedEventArgs e) => await Guard(() => RunCommandInputAsync());
    private async Task RunCommandInputAsync(Func<string, string, bool>? confirm = null)
    {
        if (commandSubmitting || terminal.Running) return;
        commandSubmitting = true; CommandRunButton.IsEnabled = false;
        try
        {
            var project = CurrentProject ?? throw new HermesException("프로젝트를 선택하세요.");
            var command = CommandText.Text; var revision = commandInputRevision;
            if (string.IsNullOrWhiteSpace(command) || command.Length > 20000) throw new HermesException("실행할 명령을 확인하세요.");
            if (!(confirm ?? ConfirmCommand)(project.Root, command)) return;
            var exe = (File.Exists(desk.State.CodexPath) ? desk.State.CodexPath : null) ?? AppServerClient.FindInstalledCodex() ?? throw new HermesException("공식 codex.exe를 선택하세요.");
            await ExecuteCommandInputAsync(exe, project.Root, command, revision);
        }
        finally { commandSubmitting = false; CommandRunButton.IsEnabled = true; }
    }
    private bool ConfirmCommand(string root, string command) => MessageBox.Show(this, $"경로: {root}\n정책: Hermes 추가 샌드박스 없음\n\n{Safety.Redact(command)}\n\n이 명령을 현재 Windows 계정 권한으로 실행할까요?", "명령 실행 확인", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    private async Task ExecuteCommandInputAsync(string exe, string root, string command, long revision)
    {
        bool dispatched = false;
        try
        {
            await terminal.RunAsync(exe, root, command, true, () =>
            {
                dispatched = true;
                if (commandInputRevision == revision && CommandText.Text == command) CommandText.Clear();
                CommandOutput.Clear(); CommandOutput.AppendText("전송한 명령 (자동 재실행하지 않음)\n" + Safety.Redact(command) + "\n\n");
            });
        }
        catch
        {
            if (dispatched) CommandOutput.AppendText("\n명령 전송 후 중단 또는 오류가 발생했습니다. 실제 실행 결과를 확인한 뒤 다시 실행하세요. 새로 작성한 입력은 보존했습니다.\n");
            throw;
        }
    }
    private async void CommandStop_Click(object sender, RoutedEventArgs e) => await Guard(() => terminal.StopAsync());
    private bool registeringProject, creatingProjectTask, sendingFromComposer;
    private Func<string?>? firstSendFixtureFolder;
    private Func<ProjectEntry, Task>? firstSendFixtureBackupDelay;
    private async void Register_Click(object sender, RoutedEventArgs e) => await Guard(RegisterProjectAsync);

    private async Task RegisterProjectAsync()
    {
        if (registeringProject) return;
        string? folder;
        if (OfficeAddinMonitor.FixtureRoot != null && firstSendFixtureFolder != null)
            folder = firstSendFixtureFolder();
        else
        {
            var dialog = new OpenFolderDialog { Title = "프로젝트 폴더 선택 · 이 PC에서만 사용" };
            folder = dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        }
        if (folder == null) return;
        registeringProject = true;
        try
        {
            Footer.Text = "프로젝트 폴더와 로컬 Git 확인 중…";
            var project = await RegisterLocalProject(folder);
            var git = await LocalProjectGit.Inspect(project.Root);
            var backupStatus = await SyncLocalBackup(project);
            Projects.SelectedItem = project;
            fileDirectory = "";
            Refresh();
            RefreshFiles();
            Footer.Text = "프로젝트 등록 · " + (git.State == LocalGitState.ExistingFolder ? "로컬 Git 없이 열었습니다." : git.Detail) + backupStatus;
        }
        finally { registeringProject = false; }
    }
    private async void NewTask_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (sendingFromComposer || creatingProjectTask) return;
        await CreateProjectTaskAsync();
    });

    private async Task<WorkItem?> CreateProjectTaskAsync()
    {
        if (creatingProjectTask) return null;
        if (CurrentProject is not { } selected) { Footer.Text = "프로젝트를 먼저 등록하세요."; return null; }
        creatingProjectTask = true; StartButton.IsEnabled = CanSubmit();
        try
        {
            // Old registrations without Git are offered setup once on deliberate use.
            await RegisterLocalProject(selected.Root);
            if (OfficeAddinMonitor.FixtureRoot != null && firstSendFixtureBackupDelay != null)
                await firstSendFixtureBackupDelay(selected);
            var backupStatus = await SyncLocalBackup(selected);
            if (closing || CurrentProject != selected) return null;
            selected.BrowserEnabled = true;
            var task = ShowNewProjectDraft(selected);
            if (backupStatus.Length > 0) Footer.Text = selected.Name + backupStatus;
            return task;
        }
        finally { creatingProjectTask = false; StartButton.IsEnabled = CanSubmit(); }
    }
    private WorkItem ShowNewProjectDraft(ProjectEntry project)
    {
        ArchivedOnly.IsChecked = false; Search.Clear();
        var task = desk.NewTask(project, "작업 " + DateTime.Now.ToString("MM-dd HH:mm"));
        SelectTask(task); return task;
    }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (desk != null && !refreshing) Refresh(); }
    private void SearchScope_Changed(object sender, RoutedEventArgs e) { if (desk != null && !refreshing) Refresh(); }
    private async void IsolatedTask_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var project = CurrentProject ?? throw new Hermes.Core.HermesException("원본 Git 프로젝트를 선택하세요.");
        var picker = new OpenFolderDialog { Title = "등록 프로젝트와 겹치지 않는 빈 worktree 보관 폴더 선택" };
        if (picker.ShowDialog(this) != true) return;
        var result = await desk.NewIsolatedTaskAsync(project, picker.FolderName, "격리 작업 " + DateTime.Now.ToString("MM-dd HH:mm"));
        Search.Clear(); Projects.SelectedItem = result.Project; Refresh(); Tasks.SelectedItem = result.Task; RenderTask(); RefreshFiles();
        Footer.Text = "새 worktree 등록됨 · 원본 미커밋 변경은 복사하지 않음 · 자동 삭제 없음";
    });
    private async void Project_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || selectingConversation || desk == null) return;
        ResetProjectViews(); Refresh(); RefreshFiles();
        if (CurrentProject is { } selected && desk.State.LocalGitBackupRoot != null && !registeringProject)
        {
            var backupStatus = await SyncLocalBackup(selected);
            if (CurrentProject == selected && backupStatus.Length > 0) Footer.Text = selected.Name + backupStatus;
        }
    }
    private void ResetProjectViews()
    { fileDirectory = ""; FilePreview.Clear(); ChangedFiles.ItemsSource = null; Diff.Clear(); }
    private void Task_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || selectingConversation || desk == null) return;
        if (SelectedTask is { } task && task.ProjectId != CurrentProject?.Id) { SelectTask(task, clearSearch: false); return; }
        RenderTask(); ChangedFiles.ItemsSource = null; Diff.Clear();
        ReviewStatus.Text = "작업이 바뀌었습니다. 변경 목록을 조회하세요."; StartButton.IsEnabled = CanSubmit();
    }
    private void ChooseCli_Click(object sender, RoutedEventArgs e)
    { var dialog = new OpenFileDialog { Filter = "Codex executable|codex.exe", Title = "공식 codex.exe 선택" }; if (dialog.ShowDialog(this) == true) { desk.State.CodexPath = dialog.FileName; desk.Save(); Footer.Text = "CLI 경로 저장됨. 엔진 연결을 누르세요."; } }
    private async void Connect_Click(object sender, RoutedEventArgs e) => await Guard(ConnectSelectedEngineAsync);
    private async Task ConnectSelectedEngineAsync()
    {
        if (desk.State.Tasks.Any(DeskController.IsRunning)) throw new Hermes.Core.HermesException("실행 중인 작업을 먼저 중단하세요.");
        if (Model.SelectedItem is string choice)
        {
            if (choice == DeskController.ChatGptCatalogPending) { await RefreshChatGptComposerAsync(); return; }
            if (choice == DeskController.ChatGptAccountChoice) { ChatGptPlan_Click(this, new RoutedEventArgs()); return; }
            desk.SelectModelForNewRequest(choice);
        }
        var exe = (File.Exists(desk.State.CodexPath) ? desk.State.CodexPath : null) ?? AppServerClient.FindInstalledCodex() ?? throw new Hermes.Core.HermesException("공식 Codex CLI를 설치하고 codex.exe를 선택하세요. 자동 설치/로그인은 수행하지 않습니다.");
        await desk.ConnectAsync(exe, CurrentProject?.Root ?? throw new Hermes.Core.HermesException("엔진 연결 전에 프로젝트를 등록/선택하세요."));
        Refresh();
    }
    private string? displayedConnectionId;
    private string? displayedChatGptAccountId;
    private async Task RefreshChatGptComposerAsync()
    {
        Footer.Text = "ChatGPT 계정의 모델 목록을 확인하는 중…";
        await desk.RefreshChatGptPlanCatalogAsync();
        Refresh();
        Footer.Text = desk.DefaultChatGptModelChoice == null ? "이 계정에서 사용할 수 있는 ChatGPT 모델이 없습니다. ChatGPT 계정을 확인하세요."
            : $"ChatGPT 모델 {desk.OfficialPickerCount}개 · 등록한 모델은 별도 표시됩니다.";
    }

    private async void Start_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (!CanSubmit()) return;
        sendingFromComposer = true; StartButton.IsEnabled = CanSubmit();
        try { await SubmitComposerDraftAsync(); }
        finally { sendingFromComposer = false; StartButton.IsEnabled = CanSubmit(); }
    });

    private void PersistentWork_Click(object sender, RoutedEventArgs e)
    {
        desk.State.Desktop.PersistentWorkDefault = PersistentWork.IsChecked == true;
        desk.Save();
    }

    private async Task SubmitComposerDraftAsync()
    {
        if (string.IsNullOrWhiteSpace(Prompt.Text)) { if (pendingImages.Count + pendingFiles.Count == 0) { Footer.Text = "질문을 입력하세요."; Prompt.Focus(); return; } Prompt.Text = "첨부한 이미지와 파일을 확인하고 내용을 설명해 주세요."; }
        if (CurrentProject == null) { Footer.Text = "질문을 실행할 프로젝트 폴더를 선택하세요."; await RegisterProjectAsync(); if (CurrentProject == null) return; }
        var choice = Model.SelectedItem as string ?? "";
        var chosenModel = desk.DeploymentForChoice(choice);
        var steering = CurrentTask?.Status is "실행 중" or "계속 실행 대기";
        if (!steering)
        {
            if (choice == DeskController.ChatGptCatalogPending) { await RefreshChatGptComposerAsync(); return; }
            if (choice == DeskController.ChatGptAccountChoice) { ChatGptPlan_Click(this, new RoutedEventArgs()); return; }
            if (desk.SelectModelForNewRequest(choice)) chosenModel = desk.State.Provider.Deployment;
        }
        if (desk.HasPendingModel || (!desk.SubscriptionReady && !desk.CanConnectCompany && desk.State.Provider.Mode == ConnectionMode.CompanyApi))
        {
            Footer.Text = "서버 URL, API 키, 모델명을 저장하세요.";
            Settings_Click(this, new RoutedEventArgs());
            choice = Model.SelectedItem as string ?? desk.State.Provider.Deployment;
            chosenModel = desk.SelectModelForNewRequest(choice) ? desk.State.Provider.Deployment : desk.DeploymentForChoice(choice);
            if (desk.HasPendingModel || (!desk.SubscriptionReady && !desk.CanConnectCompany)) return;
        }
        var prompt = Prompt.Text; var task = CurrentTask;
        var hasAttachments = pendingImages.Count + pendingFiles.Count + pendingSkills.Count > 0;
        var persistent = PersistentWork.IsChecked == true && (hasAttachments || !DeskController.IsPlainConversation(prompt));
        var usePlan = persistent || ContinueUntilComplete.IsChecked == true && !(!hasAttachments && DeskController.IsPlainConversation(prompt));
        var textOnly = !hasAttachments && !usePlan;
        var project = CurrentProject!;
        var images = pendingImages.ToList();
        var files = pendingFiles.ToList();
        var skills = pendingSkills.ToList();
        var writable = Writable.IsChecked == true;
        var effort = Effort.SelectedIndex > 0 ? Effort.SelectedItem as string : null;
        var requirementChange = (composerCollapsed ? 0 : RequirementMode.SelectedIndex) switch
        { 1 => RequirementChange.CancelPending, 2 => RequirementChange.ReplacePending, _ => RequirementChange.Append };
        if (task == null)
        {
            task = await CreateProjectTaskAsync();
            if (task == null || task.ProjectId != project.Id) return;
        }
        else if (task.ThreadId == null && !task.Transcript.Any(entry => entry.Kind == "사용자"))
        {
            // Attaching files creates only a local draft. Complete setup at first actual Send.
            await RegisterLocalProject(project.Root);
            if (OfficeAddinMonitor.FixtureRoot != null && firstSendFixtureBackupDelay != null)
                await firstSendFixtureBackupDelay(project);
            var backupStatus = await SyncLocalBackup(project);
            if (closing || CurrentProject != project || CurrentTask != task) return;
            if (backupStatus.Length > 0) Footer.Text = project.Name + backupStatus;
        }
        if ((!desk.SubscriptionReady && (desk.CanConnectCompany || desk.State.Provider.UseHermesChatGpt)) || (!steering && desk.ChatGptPlanNeedsConnection))
        {
            connectingCompany = true; Refresh();
            try
            {
                var configured = desk.State.CodexPath;
                var exe = configured != null && File.Exists(configured) ? configured : AppServerClient.FindInstalledCodex() ?? throw new Hermes.Core.HermesException("동봉한 엔진을 찾지 못했습니다. 설치 폴더의 engine을 확인하세요.");
                if (desk.ActiveModelConnection?.LocalLauncher != null) Footer.Text = "선택한 로컬 모델의 Ollama 준비 상태를 확인하는 중입니다…";
                await desk.ConnectAsync(exe, project.Root, prepareLocalModel: !steering);
                if (desk.State.Provider.UseHermesChatGpt && !desk.SubscriptionReady)
                    throw new Hermes.Core.HermesException("상단 ChatGPT 로그인에서 계정에 로그인하세요.");
            }
            finally { connectingCompany = false; Refresh(); }
        }
        if (!steering && desk.State.Provider.IsChatGptPlanOAuth && !desk.Models.Contains(chosenModel))
        {
            Refresh();
            throw new Hermes.Core.HermesException("선택한 모델을 이 ChatGPT 계정에서 사용할 수 없습니다. 목록을 다시 확인해 모델을 선택하세요.");
        }
        if (!steering && desk.State.Provider.Mode != ConnectionMode.CompanyApi && !desk.Models.Contains(chosenModel))
            chosenModel = desk.Models.FirstOrDefault() ?? throw new Hermes.Core.HermesException("ChatGPT 계정에서 사용할 수 있는 모델이 없습니다.");
        if (task.Status is "실행 중" or "계속 실행 대기")
        {
            await desk.SteerAsync(task, prompt, requirementChange, images, files, skills);
            if (images.Count + files.Count + skills.Count > 0 && CurrentTask == task)
                Footer.Text = "첨부를 저장했습니다. 다음 실행 단계에서 전달합니다.";
            if (CurrentTask == task) RequirementMode.SelectedIndex = 0;
            CompleteSubmittedDraft(task, prompt, images, files, skills);
            return;
        }
        SetInitialConversationTitle(task, prompt);
        var waitingForLocal = desk.ActiveModelConnection?.LocalLauncher != null;
        if (waitingForLocal) { connectingCompany = true; Refresh(); Footer.Text = "선택한 로컬 모델의 Ollama 준비 상태를 확인하는 중입니다…"; }
        try { await desk.StartAsync(task, prompt, chosenModel, writable, images, skills: skills, effort: effort, files: files, continueUntilComplete: usePlan, requirePlan: usePlan, textOnly: textOnly, persistentUntilVerified: persistent); }
        finally { if (waitingForLocal) { connectingCompany = false; Refresh(); } }
        CompleteSubmittedDraft(task, prompt, images, files, skills);
    }

    private void CompleteSubmittedDraft(WorkItem owner, string text, List<ProjectImage> images, List<ProjectFileAttachment> files, List<ProjectSkill> skills)
    {
        if (CurrentTask == owner)
        {
            if (Prompt.Text == text) Prompt.Clear();
            pendingImages.RemoveAll(images.Contains);
            pendingFiles.RemoveAll(files.Contains);
            pendingSkills.RemoveAll(skills.Contains);
            RefreshAttachments();
            SkillHint.Text = string.Join(", ", pendingSkills.Select(skill => skill.Name));
        }
        else
        {
            if (desk.State.Desktop.Drafts.GetValueOrDefault(owner.Id) == Safety.Redact(text))
                desk.State.Desktop.Drafts[owner.Id] = "";
            imageDrafts.GetValueOrDefault(owner.Id)?.RemoveAll(images.Contains);
            fileDrafts.GetValueOrDefault(owner.Id)?.RemoveAll(files.Contains);
            skillDrafts.GetValueOrDefault(owner.Id)?.RemoveAll(skills.Contains);
        }
    }
    private async void Recheck_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (CurrentTask is not { } task || !DeskController.NeedsTerminalCheck(task)) return;
        RecheckButton.IsEnabled = false;
        try
        {
            await desk.QueryTerminalAsync(task);
            await System.Windows.Threading.Dispatcher.Yield();
            if (CurrentTask == task && DeskController.NeedsTerminalCheck(task))
                TaskStatus.ToolTip = "아직 종료가 확인되지 않았습니다. 기존 연결과 결과를 확인하세요. 재실행하지 않았습니다.";
        }
        finally { RecheckButton.IsEnabled = true; }
    });
    private async void Stop_Click(object sender, RoutedEventArgs e) => await Guard(async () => { if (CurrentTask != null) await desk.StopAsync(CurrentTask); });
    private void RefreshFiles(bool clearPreview = true)
    {
        if (clearPreview) FilePreview.Clear();
        try { Files.ItemsSource = CurrentProject == null ? null : WorkspaceFiles.List(CurrentProject.Root, fileDirectory); FileDirectory.Text = "/" + fileDirectory; }
        catch (Exception ex) { Footer.Text = ConnectionErrors.Describe(ex); }
    }
    private void FilesRefresh_Click(object sender, RoutedEventArgs e) => RefreshFiles();
    private void FilesUp_Click(object sender, RoutedEventArgs e) { fileDirectory = Path.GetDirectoryName(fileDirectory) ?? ""; RefreshFiles(); }
    private void File_Open(object sender, System.Windows.Input.MouseButtonEventArgs e)
    { _ = Guard(() => { if (CurrentProject != null && Files.SelectedItem is FileEntry entry) { if (entry.Directory) { fileDirectory = entry.Relative; RefreshFiles(); } else FilePreview.Text = WorkspaceFiles.Read(CurrentProject.Root, entry.Relative); } return Task.CompletedTask; }); }
    private async void GitDiff_Click(object sender, RoutedEventArgs e) => await Guard(RefreshGitChanges);
    private async Task RefreshGitChanges()
    {
        var project = CurrentProject; if (project == null) return;
        Diff.Clear(); FilePreview.Clear(); ReviewStatus.Text = "Git 변경 조회 중…";
        try
        {
            var changes = await Review.ChangesAsync(project.Root);
            if (CurrentProject?.Id != project.Id) return;
            savedChanges = false; ChangedFiles.ItemsSource = changes; ReviewStatus.Text = $"현재 Git 변경 {changes.Count}개 · 비밀/링크 경로 제외";
            if (changes.Count > 0) ChangedFiles.SelectedIndex = 0; else Diff.Text = "변경 없음";
        }
        catch (Exception ex) { if (CurrentProject?.Id == project.Id) { ChangedFiles.ItemsSource = null; ReviewStatus.Text = ConnectionErrors.Describe(ex); } throw; }
    }
    private void TurnDiff_Click(object sender, RoutedEventArgs e)
    { savedChanges = true; ChangedFiles.ItemsSource = CurrentTask?.ChangedFiles.ToList(); ReviewStatus.Text = "저장된 엔진 변경 · 현재 파일 상태와 다를 수 있음"; Diff.Text = CurrentTask?.Diff ?? ""; }
    private async void Change_Selected(object sender, SelectionChangedEventArgs e) => await Guard(async () =>
    {
        if (ChangedFiles.SelectedItem is not ChangedFile change || CurrentProject is not { } project) return;
        var diff = savedChanges ? change.SavedDiff ?? "저장된 diff 없음" : await Review.FileDiffAsync(project.Root, change);
        if (CurrentProject?.Id == project.Id && Equals(ChangedFiles.SelectedItem, change)) Diff.Text = diff;
    });
    private void ChangeOpen_Click(object sender, RoutedEventArgs e) => _ = Guard(() =>
    {
        FilePreview.Clear();
        if (ChangedFiles.SelectedItem is ChangedFile change && CurrentProject is { } project)
        {
            var path = Safety.Resolve(project.Root, change.Path);
            if (!File.Exists(path)) { FilePreview.Text = "현재 파일이 없습니다 (삭제/이름 변경). diff에서 검토하세요."; }
            else { try { FilePreview.Text = WorkspaceFiles.Read(project.Root, change.Path); } catch (Exception ex) when (ex is IOException or DecoderFallbackException) { FilePreview.Text = ConnectionErrors.Describe(ex); } }
            fileDirectory = Path.GetDirectoryName(change.Path) ?? ""; RefreshFiles(false); InspectorTabs.SelectedIndex = 0;
        }
        return Task.CompletedTask;
    });
    private void Approval_Selected(object sender, SelectionChangedEventArgs e)
    {
        EscalationConsent.IsChecked = false;
        ApprovalDetail.Text = CurrentApproval is { } request ? Safety.Redact(request.Method + "\n\n" + JsonSerializer.Serialize(request.Params, new JsonSerializerOptions { WriteIndented = true })) + "\n\n변경 내용: diff 탭/대화의 파일 변경 항목을 검토하세요." : "대기 요청 없음";
    }
    private async void Accept_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var request = CurrentApproval ?? throw new Hermes.Core.HermesException("대기 요청이 없습니다.");
        Dictionary<string, object>? answers = null;
        if (request.Method == "item/tool/requestUserInput")
        {
            answers = new();
            foreach (var q in request.Params.GetProperty("questions").EnumerateArray())
            {
                var dialog = new AnswerWindow(q) { Owner = this }; if (dialog.ShowDialog() != true) return;
                answers[q.Text("id")] = new { answers = new[] { dialog.Answer } };
            }
        }
        await desk.AnswerAsync(request, true, answers, EscalationConsent.IsChecked == true);
    });
    private async void Decline_Click(object sender, RoutedEventArgs e) => await Guard(async () => { if (CurrentApproval != null) await desk.AnswerAsync(CurrentApproval, false); });
    public async Task ShutdownController() { SaveWindowGeometry(); windowSaveTimer.Stop(); DisposeBrowsers(); draftTimer.Stop(); await terminal.DisposeAsync(); await desk.DisposeAsync(); }
    public async Task<string> RunProgrammaticUiChecks(string data)
    {
        var root = Path.Combine(data, "ui-project"); var other = Path.Combine(data, "ui-other");
        if (Directory.Exists(root) || Directory.Exists(other)) throw new Hermes.Core.HermesException("UI 검사에는 새 데이터 경로가 필요합니다.");
        Directory.CreateDirectory(root); Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(root, "review.txt"), "initial\n");
        var project = desk.Register(root); var project2 = desk.Register(other);
        var task = desk.NewTask(project, "Alpha UI fixture"); task.Transcript.Add(new("UI 검사", "fixture-needle", DateTime.UtcNow));
        desk.NewTask(project2, "Alpha second fixture"); desk.Save(); Projects.SelectedItem = project; Tasks.SelectedItem = task;
        int checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Hermes.Core.HermesException("UI check failed: " + label); checks++; }
        Search.Text = "fixture-needle"; Check(Tasks.Items.Count == 1 && CurrentTask == task, "conversation search control");
        SearchAll.IsChecked = true; Search.Text = "Alpha"; Check(Tasks.Items.Count == 2, "all-project search control");
        Tasks.SelectedItem = task; Check(CurrentProject == project && TaskDetails.Text.Contains(root), "search result execution root");
        Search.Clear();
        foreach (var args in new[] { new[] { "init" }, new[] { "add", "review.txt" }, new[] { "-c", "user.name=Hermes UI Test", "-c", "user.email=hermes@example.invalid", "commit", "-m", "isolated UI fixture" } })
        { var result = await GitRunner.Run(root, args); if (result.Exit != 0) throw new Hermes.Core.HermesException(result.Error); }
        File.WriteAllText(Path.Combine(root, "review.txt"), "initial\nupdated\n"); await RefreshGitChanges();
        Check(ChangedFiles.Items.Count == 1, "changed-file list control");
        var until = DateTime.UtcNow.AddSeconds(5); while (!Diff.Text.Contains("+updated") && DateTime.UtcNow < until) await Task.Delay(25);
        Check(Diff.Text.Contains("+updated"), "selected actual Git diff rendering");
        ChangeOpen_Click(this, new RoutedEventArgs()); Check(FilePreview.Text.Contains("updated"), "changed file open handler");
        File.WriteAllText(Path.Combine(root, "review.txt"), "initial\n"); await RefreshGitChanges();
        Check(ChangedFiles.Items.Count == 0 && Diff.Text == "변경 없음" && FilePreview.Text.Length == 0, "refresh removes stale content");
        File.Move(Path.Combine(root, "review.txt"), Path.Combine(root, "preserved-renamed.txt")); await RefreshGitChanges();
        ChangedFiles.SelectedItem = ChangedFiles.Items.Cast<ChangedFile>().First(f => f.Path == "review.txt");
        ChangeOpen_Click(this, new RoutedEventArgs()); Check(FilePreview.Text.Contains("현재 파일이 없습니다"), "deleted file handled without stale preview");
        Projects.SelectedItem = project2; Check(CurrentProject == project2 && CurrentTask?.ProjectId == project2.Id && FilePreview.Text.Length == 0 && ChangedFiles.Items.Count == 0, "project switch keeps task root aligned and clears review");
        Search.Text = "no-matches"; await CreateProjectTaskAsync(); Check(Search.Text.Length == 0 && CurrentTask?.ProjectId == project2.Id, "new task remains visible after empty search result");
        var settings = new SettingsWindow(desk); settings.Show(); checks += settings.RunProgrammaticChecks(); settings.Close();
        desk.State.Usage.Add(new() { Id = "ui-usage", TaskId = CurrentTask!.Id, At = DateTimeOffset.UtcNow, Model = "fixture-model", Deployment = "fixture-model", Requests = 1, Tokens = new(10, 5, 2, 1, 15), Status = "completed" });
        UsageModel.Text = "fixture-model"; UsageTaskOnly.IsChecked = true; Usage_Click(this, new RoutedEventArgs());
        Check(UsageView.Text.Contains("fixture-model") && SelectedUsage().Count == 1, "usage filter and render");
        UsageModel.Text = "missing-model"; Check(SelectedUsage().Count == 0, "empty usage model filter");
        Projects.SelectedItem = project;
        var png = Path.Combine(root, "ui-image.png");
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC"));
        AddImage(png); Check(Attachments.Items.Count == 1 && pendingImages.Single().Width == 1, "image selection/decode/list controls");
        ImageClear_Click(this, new RoutedEventArgs()); Check(Attachments.Items.Count == 0, "image clear control");
        var cli = AppServerClient.FindInstalledCodex() ?? throw new Hermes.Core.HermesException("MCP UI smoke requires bundled official CLI");
        var mcp = new McpWindow(desk, project, cli) { Owner = this }; mcp.Show();
        checks += await mcp.RunProgrammaticChecks(); mcp.Close();
        var skillFolder = Path.Combine(root, ".agents", "skills", "ui-skill"); Directory.CreateDirectory(skillFolder);
        File.WriteAllText(Path.Combine(skillFolder, "SKILL.md"), "---\nname: ui-skill\ndescription: UI local skill fixture\n---\nUI_SKILL_FIXTURE\n");
        var skillWindow = new SkillsWindow(root, cli, Path.Combine(data, "skill-ui-inspection")) { Owner = this }; skillWindow.Show(); checks += skillWindow.RunProgrammaticSelectionChecks(); pendingSkills.AddRange(skillWindow.Selected); skillWindow.Close();
        SkillHint.Text = pendingSkills.Single().Name; Check(SkillHint.Text == "ui-skill", "selected skill summary"); SkillClear_Click(this, new RoutedEventArgs()); Check(pendingSkills.Count == 0, "skill clear control");
        Tasks.SelectedItem = task; await ArchiveCurrentAsync(true, false); Check(ArchivedOnly.IsChecked == true && task.Archived && Tasks.Items.Count == 1, "archive control/filter");
        await ArchiveCurrentAsync(false, false); Check(ArchivedOnly.IsChecked == false && !task.Archived, "restore control/filter");
        var reminder = desk.ScheduleDraft(project, "UI reminder fixture", "manual-only", DateTimeOffset.UtcNow.AddHours(1)); var dueTasks = desk.CreateDueDrafts(reminder.DueAtUtc);
        Check(dueTasks.Count == 1 && dueTasks.Single().Status == "예약 초안", "scheduled draft notification data");
        Check(desk.CreateDueDrafts(reminder.DueAtUtc).Count == 0, "scheduled draft duplicate protection");
        checks += await RunShellChecks();
        return $"PASS: {checks} programmatic WPF control/event checks; isolated fixtures. Not native mouse/keyboard automation.\n";
    }
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        // The pinned WPF WebView2 wrapper closes its containing Window before our
        // Core WindowCloseRequested handler runs. Cancel only that synchronous
        // wrapper call; BrowserPanel handles the request by closing the source tab.
        if (new System.Diagnostics.StackTrace().GetFrames().Any(frame => frame.GetMethod() is { Name: "CoreWebView2_WindowCloseRequested", DeclaringType.Namespace: "Microsoft.Web.WebView2.Wpf" })) { e.Cancel = true; return; }
        if (closing) { e.Cancel = !shutdownComplete; return; }
        if (desk.State.Tasks.Any(DeskController.IsRunning) && MessageBox.Show(this, "Hermes의 실행 작업을 중단하고 종료할까요?", "종료", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        updateAfterExit = !oneClickCommitted && PrepareUpdateOnNormalExit();
        e.Cancel = true; SaveWindowGeometry(); windowSaveTimer.Stop(); closing = true; draftTimer.Stop();
        foreach (var task in desk.State.Tasks.Where(DeskController.IsRunning).ToList()) { try { await desk.StopAsync(task); } catch (IOException) { } }
        StopComputer(); draftSaveTimer.Stop(); DisposeBrowsers();
        await terminal.DisposeAsync(); await desk.DisposeAsync(); desk.Save(); if (updateAfterExit) await LaunchVerifiedUpdateAsync(restart: false, canCommit: () => true); shutdownComplete = true; _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
public sealed class AnswerWindow : Window
{
    public string Answer { get; private set; } = "";
    public AnswerWindow(JsonElement q)
    {
        Style = Application.Current.TryFindResource(typeof(Window)) as Style;
        Title = q.Text("header"); Width = 520; Height = 370; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(20) }; Content = panel;
        panel.Children.Add(new TextBlock { Text = q.Text("question"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var options = new ComboBox { Margin = new Thickness(0, 0, 0, 12) };
        if (q.Property("options") is { ValueKind: JsonValueKind.Array } list) foreach (var opt in list.EnumerateArray()) options.Items.Add(opt.Text("label"));
        if (options.Items.Count > 0) panel.Children.Add(options);
        var input = new TextBox { MinHeight = 60, TextWrapping = TextWrapping.Wrap }; var secret = new PasswordBox { Height = 40 };
        var isSecret = q.Property("isSecret") is { ValueKind: JsonValueKind.True }; panel.Children.Add(isSecret ? secret : input);
        var send = new Button { Content = "답변 전송", Margin = new Thickness(0, 16, 0, 0) }; panel.Children.Add(send);
        send.Click += (_, _) => { Answer = isSecret ? secret.Password : string.IsNullOrWhiteSpace(input.Text) ? options.SelectedItem as string ?? "" : input.Text; if (Answer.Length > 0) DialogResult = true; };
    }
}
