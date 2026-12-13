using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Hermes.Core;

namespace Hermes.Desktop;
public partial class MainWindow
{
    // Collapsing hides optional settings only. Never hide active controls, work
    // state, pending approvals, attached items, or the selected model.
    private bool composerCollapsed = true;

    private void ComposerToggle_Click(object sender, RoutedEventArgs e)
    {
        composerCollapsed = !composerCollapsed;
        var details = composerCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ComposerExecutionOptions.Visibility = ProviderHint.Visibility = details;
        if (composerCollapsed) RequirementMode.SelectedIndex = 0;
        Prompt.MaxHeight = composerCollapsed ? 116 : 154;
        string label = composerCollapsed ? "추가 옵션" : "옵션 접기";
        ComposerToggle.Content = label;
        AutomationProperties.SetName(ComposerToggle, label);
        UpdateShellState();
    }

    private void SearchHistory_Click(object sender, RoutedEventArgs e)
    {
        var show = !HistorySearchBar.IsVisible;
        HistorySearchBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SearchHistory.Content = show ? "검색 닫기" : "기록 검색";
        if (show) HistoryQuery.Focus();
        else { HistoryQuery.Clear(); Prompt.Focus(); }
    }

    private void UpdateComposerStatus(int approvals)
    {
        var task = CurrentTask;
        var state = approvals > 0 ? "승인 대기" : task?.Status ?? "대기";
        var pending = task != null && state == "실행 중"
            ? desk.State.Processes.LastOrDefault(p => p.TaskId == task.Id && p.Active)?.Items.Count(i => i.State == "pending") ?? 0
            : 0;
        var label = state switch
        {
            "대기" => "입력 대기",
            "계속 실행 대기" => "다음 작업 대기",
            "실행 중" when pending > 0 => $"실행 중 · 대기 {pending}건",
            "완료" => "작업 완료",
            "실패" => "작업 실패",
            _ => state
        };
        if (TaskStatus.Text == label) return;
        TaskStatus.Text = label;
        TaskStatus.ToolTip = label;
        AutomationProperties.SetName(TaskStatus, label);
        var dark = desk.State.Desktop.DarkTheme;
        StatusDot.Fill = state switch
        {
            "실행 중" or "시작 중" => dark ? Brushes.LightSkyBlue : Brushes.RoyalBlue,
            "완료" => dark ? Brushes.LightGreen : Brushes.SeaGreen,
            "실패" or "대화 길이 한도" or "연결 실패" or "승인 거절" => dark ? Brushes.Salmon : Brushes.Firebrick,
            "종료 확인 필요" or "완료 확인 필요" or "승인 대기" or "계속 실행 대기" or "예산 검토 필요" => dark ? Brushes.Gold : Brushes.DarkGoldenrod,
            _ => Brush("Muted")
        };
    }
}
