using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Hermes.Core;

namespace Hermes.Desktop;

public sealed partial class GitBranchFilesWindow : Window
{
    private readonly string root;
    private readonly ComboBox remotes = new() { MinWidth = 100 };
    private readonly ComboBox branches = new() { MinWidth = 180, MaxWidth = 320 };
    private readonly TextBox filter = new() { ToolTip = "현재 브랜치 파일 목록에서 경로 검색" };
    private readonly ListBox fileList = new() { DisplayMemberPath = nameof(GitBranchFile.Path) };
    private readonly TextBox pathBox = new() { ToolTip = "이미 제거된 파일은 저장소 상대 경로를 직접 입력하세요." };
    private readonly ComboBox versions = new() { DisplayMemberPath = nameof(GitFileVersion.Label), MinWidth = 165 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 32 };
    private readonly Button openBranches = new() { Content = "브랜치 조회" };
    private readonly Button openFiles = new() { Content = "파일 목록 불러오기" };
    private readonly Button openHistory = new() { Content = "파일 이력 조회" };
    private readonly Button remove = new() { Content = "브랜치에서 제거" };
    private readonly Button restore = new() { Content = "선택 버전으로 복원" };
    private readonly DockPanel panel = new() { Margin = new Thickness(16) };
    private string? address, head, historyPath;
    private ICollectionView? filtered;
    private bool busy;

    public GitBranchFilesWindow(string root)
    {
        this.root = root;
        Title = "원격 브랜치 파일 목록"; Width = 800; Height = 640; MinWidth = 660; MinHeight = 470;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = panel;
        WrapPanel Line(params UIElement[] items)
        {
            var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var item in items)
            {
                if (item is FrameworkElement e) e.Margin = new Thickness(0, 0, 8, 0);
                line.Children.Add(item);
            }
            return line;
        }
        TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        void Dock(UIElement el, System.Windows.Controls.Dock side) { DockPanel.SetDock(el, side); panel.Children.Add(el); }

        Dock(new TextBlock { Text = "선택한 파일만 원격에 새 커밋으로 반영합니다. 로컬 파일, 스테이징, 기존 커밋은 바꾸지 않습니다.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9) }, System.Windows.Controls.Dock.Top);
        Dock(Line(Label("원격"), remotes, openBranches, Label("브랜치"), branches, openFiles), System.Windows.Controls.Dock.Top);
        Dock(status, System.Windows.Controls.Dock.Bottom);
        Dock(Line(openHistory, versions, restore, remove), System.Windows.Controls.Dock.Bottom);
        Dock(pathBox, System.Windows.Controls.Dock.Bottom);
        Dock(Label("파일 경로 · 이미 지운 파일은 여기에 직접 입력"), System.Windows.Controls.Dock.Bottom);
        Dock(filter, System.Windows.Controls.Dock.Top);
        panel.Children.Add(fileList);
        AutomationPropertiesNames();

        remotes.SelectionChanged += (_, _) => { address = null; branches.ItemsSource = null; ClearFiles(); };
        branches.SelectionChanged += (_, _) => ClearFiles();
        pathBox.TextChanged += (_, _) => { ClearHistory(); UpdateButtons(); };
        versions.SelectionChanged += (_, _) => UpdateButtons();
        fileList.SelectionChanged += (_, _) => { if (fileList.SelectedItem is GitBranchFile file) pathBox.Text = file.Path; UpdateButtons(); };
        filter.TextChanged += (_, _) => filtered?.Refresh();
        openBranches.Click += async (_, _) => await Run(async () =>
        {
            var remote = SelectedRemote();
            address = await GitBranchFiles.ResolveRemote(root, remote);
            branches.ItemsSource = await GitBranchFiles.Branches(root, address);
            var current = await GitRunner.Run(root, "branch", "--show-current");
            if (branches.Items.Contains(current.Output.Trim())) branches.SelectedItem = current.Output.Trim();
            else if (branches.Items.Count == 1) branches.SelectedIndex = 0;
            status.Text = $"{branches.Items.Count}개 브랜치. 대상 브랜치를 선택하고 파일 목록을 불러오세요.";
        });
        openFiles.Click += async (_, _) => await Run(async () => await LoadFiles());
        openHistory.Click += async (_, _) => await Run(async () =>
        {
            var path = pathBox.Text;
            ClearHistory();
            var snapshot = await GitBranchFiles.History(Address(), Branch(), path);
            if (snapshot.Head != head) { ClearFiles(); throw new HermesException("브랜치가 바뀌었습니다. 파일 목록부터 다시 불러오세요."); }
            historyPath = path;
            versions.ItemsSource = snapshot.Versions;
            status.Text = snapshot.Versions.Count > 0
                ? $"다른 내용의 이전 버전 {snapshot.Versions.Count}개 · 최근 변경 이력 최대 60개를 확인했습니다."
                : "다른 내용의 이전 버전을 찾지 못했습니다. 파일의 현재 경로를 확인하세요.";
        });
        remove.Click += async (_, _) => await ApplyChange(null);
        restore.Click += async (_, _) => { if (versions.SelectedItem is GitFileVersion version) await ApplyChange(version); };
        Loaded += async (_, _) => await Run(async () =>
        {
            remotes.ItemsSource = await GitBranchFiles.Remotes(root);
            if (remotes.Items.Contains("origin")) remotes.SelectedItem = "origin";
            else if (remotes.Items.Count == 1) remotes.SelectedIndex = 0;
            status.Text = remotes.Items.Count > 0 ? "원격을 선택하고 브랜치를 조회하세요." : "먼저 파일 메뉴에서 로컬 Git 및 원격 서버를 설정하세요.";
        });
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        UpdateButtons();
    }

    private void AutomationPropertiesNames()
    {
        System.Windows.Automation.AutomationProperties.SetName(remotes, "원격 저장소");
        System.Windows.Automation.AutomationProperties.SetName(branches, "원격 브랜치");
        System.Windows.Automation.AutomationProperties.SetName(filter, "파일 검색");
        System.Windows.Automation.AutomationProperties.SetName(pathBox, "파일의 저장소 상대 경로");
        System.Windows.Automation.AutomationProperties.SetName(versions, "이전 파일 버전");
    }

    private async Task ApplyChange(GitFileVersion? version)
    {
        if (busy || head == null) return;
        var remote = SelectedRemote();
        var branch = Branch();
        var endpoint = Address();
        var baseCommit = head;
        var path = pathBox.Text;
        var operation = version == null ? "브랜치에서 파일 제거" : "이전 버전으로 파일 복원";
        var detail = version == null ? "" : $"\n이전 버전: {version.Label}";
        if (MessageBox.Show(this, $"원격: {remote}\n주소: {endpoint}\n브랜치: {branch}\n파일: {path}{detail}\n\n이 파일만 새 커밋으로 반영합니다. 로컬 파일은 바뀌지 않습니다.",
            operation, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async () =>
        {
            var commit = await GitBranchFiles.Change(root, remote, endpoint, branch, baseCommit, path, version?.Commit);
            try { await LoadFiles(); status.Text = $"{operation} 완료 · 새 커밋 {commit[..12]}"; }
            catch (Exception ex)
            {
                ClearFiles();
                status.Text = $"{operation} 완료 · 새 커밋 {commit[..12]} · 목록 다시 불러오기 실패: {Safety.Redact(ex.Message)}";
            }
        });
    }

    private async Task LoadFiles()
    {
        var endpoint = Address();
        var branch = Branch();
        ClearFiles();
        var snapshot = await GitBranchFiles.List(endpoint, branch);
        head = snapshot.Head;
        var view = new ListCollectionView(snapshot.Files.ToList());
        view.Filter = objectValue => objectValue is GitBranchFile file && file.Path.Contains(filter.Text, StringComparison.OrdinalIgnoreCase);
        filtered = view;
        fileList.ItemsSource = view;
        status.Text = $"{branch} · {head[..12]} · 일반 파일 {snapshot.Files.Count:N0}개";
    }

    private string SelectedRemote() => remotes.SelectedItem as string ?? throw new HermesException("원격을 선택하세요.");
    private string Branch() => branches.SelectedItem as string ?? throw new HermesException("브랜치를 선택하세요.");
    private string Address() => address ?? throw new HermesException("먼저 브랜치를 조회하세요.");
    private void ClearHistory() { historyPath = null; versions.ItemsSource = null; }
    private void ClearFiles() { head = null; filtered = null; fileList.ItemsSource = null; ClearHistory(); UpdateButtons(); }

    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true; panel.IsEnabled = false; UpdateButtons(); status.Text = "Git 작업 중…";
        try { await action(); }
        catch (Exception ex) { status.Text = Safety.Redact(ex.Message); }
        finally { busy = false; panel.IsEnabled = true; UpdateButtons(); }
    }

    private void UpdateButtons()
    {
        openBranches.IsEnabled = !busy && remotes.SelectedItem != null;
        openFiles.IsEnabled = !busy && address != null && branches.SelectedItem != null;
        openHistory.IsEnabled = !busy && head != null && pathBox.Text.Length > 0;
        remove.IsEnabled = openHistory.IsEnabled && (fileList.SelectedItem as GitBranchFile)?.Path == pathBox.Text;
        restore.IsEnabled = openHistory.IsEnabled && historyPath == pathBox.Text && versions.SelectedItem is GitFileVersion;
    }
}

public partial class MainWindow
{
    private async void GitBranchFiles_Click(object sender, RoutedEventArgs e) => await Guard(() =>
    {
        var project = CurrentProject ?? throw new HermesException("프로젝트를 선택하세요.");
        new GitBranchFilesWindow(project.Root) { Owner = this }.ShowDialog();
        return Task.CompletedTask;
    }, "git-branch-files");
}
