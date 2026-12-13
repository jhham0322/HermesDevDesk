using System.IO;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;
using Microsoft.Win32;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private Task<ProjectEntry> RegisterLocalProject(string root) =>
        desk.RegisterWithGitAsync(root, _ => MessageBox.Show(this,
            "이 폴더에 기존 파일이 있습니다. 이 PC에서만 쓰는 빈 Git 저장소를 만드시겠어요? 현재 파일은 추가하거나 커밋하지 않습니다.",
            "로컬 Git 만들기", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);

    private async Task<string> SyncLocalBackup(ProjectEntry project)
    {
        if (desk.State.LocalGitBackupRoot is not string selected) return "";
        try
        {
            var folder = LocalProjectGit.EnsureProjectBackupFolder(project.Root, selected);
            if ((await LocalProjectGit.Inspect(project.Root)).State != LocalGitState.Repository)
                return " · 로컬 백업 위치 준비: " + folder;
            var versions = await LocalProjectGit.History(project.Root);
            if (versions.Count == 0) return " · 로컬 백업 위치 준비: 첫 체크포인트부터 백업합니다.";
            await LocalProjectGit.BackupCommitHistory(project.Root, folder, versions[0].Commit);
            return " · 현재 커밋 로컬 백업 확인";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or TimeoutException)
        { return " · 로컬 백업 미완료: " + Safety.Redact(ex.Message); }
    }
    private async void LocalGitBackupRoot_Click(object sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var picker = new OpenFolderDialog { Title = "모든 프로젝트용 공통 로컬 백업 폴더를 한 번 선택" };
        if (desk.State.LocalGitBackupRoot is string saved && Directory.Exists(saved)) picker.InitialDirectory = saved;
        if (picker.ShowDialog(this) == true && MessageBox.Show(this,
            "이 위치에 프로젝트를 열거나 체크포인트를 만들 때 현재 커밋과 그 이력을 자동으로 백업합니다. 미커밋 파일은 복사하지 않으며 서버로 보내지 않습니다.",
            "공통 로컬 백업 사용", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            var destination = LocalProjectGit.ValidateBackupRoot(picker.FolderName, desk.State.Projects.Select(project => project.Root));
            desk.State.LocalGitBackupRoot = destination; desk.Save();
            Footer.Text = "이 PC의 공통 백업 폴더를 저장했습니다." + (CurrentProject is { } project ? await SyncLocalBackup(project) : "");
        }

    });

    private async void LocalGitHistory_Click(object sender, RoutedEventArgs e) => await Guard(() =>
    {
        var project = CurrentProject ?? throw new Hermes.Core.HermesException("프로젝트를 선택하세요.");
        var window = new LocalGitHistoryWindow(project.Root, () => desk.State.LocalGitBackupRoot, () => SyncLocalBackup(project), () =>
            !desk.State.Tasks.Any(t => t.ProjectId == project.Id && DeskController.IsRunning(t))) { Owner = this };
        window.ShowDialog();
        return Task.CompletedTask;
    });
}

internal sealed class LocalGitHistoryWindow : Window
{
    private readonly string root;
    private readonly Func<string?> backupRoot;
    private readonly Func<Task<string>> afterCheckpoint;
    private readonly Func<bool> canRestore;
    private readonly ComboBox before = new() { MinWidth = 320 };
    private readonly ComboBox after = new() { MinWidth = 320 };
    private readonly ComboBox files = new() { MinWidth = 240 };
    private readonly Button restore = new() { Content = "선택 파일 되돌리기…", IsEnabled = false };
    private readonly Button backup = new() { Content = "설정된 폴더에 로컬 백업…", IsEnabled = false };
    private readonly TextBox patch = new() { IsReadOnly = true, FontFamily = new("Consolas"), FontSize = 12,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly StackPanel controls = new() { Margin = new Thickness(12) };
    private LocalGitRevision? head;
    private bool busy;
    internal LocalGitHistoryWindow(string root, Func<string?> backupRoot, Func<Task<string>> afterCheckpoint, Func<bool> canRestore)
    {
        this.root = root; this.backupRoot = backupRoot; this.afterCheckpoint = afterCheckpoint; this.canRestore = canRestore;
        Title = "로컬 버전 기록 · " + Path.GetFileName(root);
        Width = 820; Height = 650; MinWidth = 570; MinHeight = 440; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel(); Content = panel;
        DockPanel.SetDock(controls, Dock.Top); panel.Children.Add(controls);
        var footer = new TextBlock { Text = "이 PC에만 저장합니다. 되돌리기는 선택한 깨끗한 파일에만 적용되며, 다른 파일·스테이징·커밋은 그대로입니다.", TextWrapping = TextWrapping.Wrap };
        controls.Children.Add(footer);
        var selections = new WrapPanel();
        selections.Children.Add(new TextBlock { Text = "이전 버전", Margin = new Thickness(4, 8, 4, 4) });
        selections.Children.Add(before);
        selections.Children.Add(new TextBlock { Text = "비교할 버전", Margin = new Thickness(4, 8, 4, 4) });
        selections.Children.Add(after); controls.Children.Add(selections);
        var actions = new WrapPanel();
        var compare = new Button { Content = "버전 비교" };
        var checkpoint = new Button { Content = "체크포인트 만들기…" };
        var refresh = new Button { Content = "새로고침" };
        foreach (var button in new[] { compare, checkpoint, refresh, backup }) actions.Children.Add(button);
        controls.Children.Add(actions);
        var restoreRow = new WrapPanel();
        restoreRow.Children.Add(files); restoreRow.Children.Add(restore); controls.Children.Add(restoreRow);
        controls.Children.Add(status);
        patch.Margin = new Thickness(12, 0, 12, 12); panel.Children.Add(patch);
        before.SelectionChanged += (_, _) => ClearCompare(); after.SelectionChanged += (_, _) => ClearCompare();
        files.SelectionChanged += (_, _) => restore.IsEnabled = files.SelectedItem != null && after.SelectedItem as LocalGitRevision == head;
        compare.Click += async (_, _) => await Run(Compare);
        refresh.Click += async (_, _) => await Run(RefreshHistory);
        checkpoint.Click += async (_, _) => await Run(async () =>
        {
            var picker = new GitCommitWindow(root) { Owner = this }; picker.ShowDialog();
            await RefreshHistory();
            if (picker.Committed) status.Text = "체크포인트 저장" + await afterCheckpoint();
        });
        restore.Click += async (_, _) => await Run(Restore);
        backup.Click += async (_, _) => await Run(Backup);
        Loaded += async (_, _) => await Run(RefreshHistory);
    }
    private void ClearCompare() { files.ItemsSource = null; restore.IsEnabled = false; patch.Clear(); }
    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true; controls.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { status.Text = Safety.Redact(ex.Message); }
        finally { controls.IsEnabled = true; busy = false; }
    }
    private async Task RefreshHistory()
    {
        ClearCompare(); head = null; before.ItemsSource = after.ItemsSource = null; backup.IsEnabled = false;
        var git = await LocalProjectGit.Inspect(root);
        if (git.State != LocalGitState.Repository) { status.Text = git.Detail; return; }
        var history = await LocalProjectGit.History(root);
        head = history.FirstOrDefault();
        before.ItemsSource = after.ItemsSource = history;
        if (head == null) { status.Text = "아직 로컬 버전이 없습니다. 체크포인트 만들기에서 저장할 파일과 작성자를 직접 선택하세요."; return; }
        after.SelectedIndex = 0; before.SelectedIndex = history.Count > 1 ? 1 : 0;
        backup.IsEnabled = true;
        status.Text = history.Count > 1 ? "두 버전을 선택하고 비교하세요." : "비교하려면 체크포인트를 하나 더 만드세요. 지금 버전만 백업할 수도 있습니다.";
    }
    private async Task Compare()
    {
        ClearCompare();
        if (before.SelectedItem is not LocalGitRevision a || after.SelectedItem is not LocalGitRevision b || a == b)
        { status.Text = "서로 다른 두 로컬 버전을 선택하세요."; return; }
        var result = await LocalProjectGit.Compare(root, a.Commit, b.Commit);
        files.ItemsSource = b == head ? result.RestoreCandidates : [];
        patch.Text = result.Patch.Length == 0 ? "선택한 버전에 표시할 차이가 없습니다." : result.Patch;
        status.Text = b == head ? "이전 버전을 미리 보려면 파일을 선택하세요." : "비교만 표시합니다. 되돌리기는 오른쪽 버전이 현재 버전일 때만 가능합니다.";
    }
    private async Task Restore()
    {
        if (!canRestore()) throw new Hermes.Core.HermesException("이 프로젝트의 작업을 마친 뒤 다시 시도하세요.");
        if (before.SelectedItem is not LocalGitRevision a || after.SelectedItem is not LocalGitRevision b || files.SelectedItem is not string path) return;
        var preview = await LocalProjectGit.PreviewRestore(root, a.Commit, path);
        if (preview.Head != b.Commit) throw new Hermes.Core.HermesException("현재 버전이 바뀌었습니다. 새로고침하세요.");
        patch.Text = preview.Patch;
        var ok = MessageBox.Show(this, $"현재 버전 {b.Commit[..12]}에서 선택 파일만 {a.Commit[..12]}의 내용으로 되돌립니다. 원래 파일은 로컬 복구본으로 남깁니다. 커밋하거나 전송하지 않습니다.\n\n{path}",
            "선택 파일 로컬 복원", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!ok) { status.Text = "취소했습니다. 파일과 Git 기록은 바뀌지 않았습니다."; return; }
        if (!canRestore()) throw new Hermes.Core.HermesException("이 프로젝트의 작업을 마친 뒤 다시 시도하세요.");
        var checkpoint = await LocalProjectGit.RestoreFile(root, preview);
        restore.IsEnabled = false;
        status.Text = "선택 파일만 되돌렸습니다. 새 커밋은 만들지 않았습니다. 복구본: " + checkpoint;
    }
    internal async Task<int> VerifySelections(string fixture)
    {
        await RefreshHistory();
        if (head == null || before.Items.Count != 2 || after.SelectedIndex != 0 || !backup.IsEnabled)
            throw new InvalidOperationException("Revision controls did not populate.");
        await Compare();
        files.SelectedIndex = 0;
        if (!restore.IsEnabled || !patch.Text.Contains("+two", StringComparison.Ordinal) || !patch.Text.Contains("-one", StringComparison.Ordinal))
            throw new InvalidOperationException("Comparison did not show the tracked file or expected change.");
        await LocalProjectGit.PreviewRestore(root, ((LocalGitRevision)before.SelectedItem).Commit, (string)files.SelectedItem);
        if (File.ReadAllText(fixture) != "two\n") throw new InvalidOperationException("Preview mutated a fixture.");
        after.SelectedIndex = 1;
        if (restore.IsEnabled || files.Items.Count != 0) throw new InvalidOperationException("Changing comparison should invalidate restore selection.");
        return 4;
    }
    private async Task Backup()
    {
        if (head is not LocalGitRevision current) return;
        var global = backupRoot() ?? throw new Hermes.Core.HermesException("파일 → 이 PC의 백업 폴더 설정에서 공통 백업 위치를 한 번 지정하세요.");
        var folder = LocalProjectGit.EnsureProjectBackupFolder(root, global);
        if (MessageBox.Show(this, $"현재 로컬 커밋 {current.Commit[..12]}과 그 이력을 별도 파일에 저장합니다. 이미 커밋된 파일만 포함됩니다. 미커밋 파일이나 다른 브랜치는 복사하지 않고, 서버로 보내지 않습니다.\n\n{folder}",
            "로컬 백업 확인", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        { status.Text = "백업을 취소했습니다."; return; }
        status.Text = "로컬 백업 완료: " + await LocalProjectGit.BackupCommitHistory(root, folder, current.Commit);
    }
}
