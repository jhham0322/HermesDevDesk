using System.Windows;
using System.Windows.Automation;

namespace Hermes.Desktop;
public partial class MainWindow
{
    private bool composerCollapsed;

    private void ComposerToggle_Click(object sender, RoutedEventArgs e)
    {
        composerCollapsed = !composerCollapsed;
        var details = composerCollapsed ? Visibility.Collapsed : Visibility.Visible;
        foreach (var control in new FrameworkElement[] { ComposerReviewOptions, ComposerApprovalOptions, TaskStatus,
            HistorySearchBar, ComposerAttachmentOptions, ComposerSendOptions, ComposerExecutionOptions, ProviderHint })
            control.Visibility = details;
        ComposerFrame.Padding = composerCollapsed ? new Thickness(8, 2, 8, 2) : new Thickness(12);
        Prompt.MinHeight = composerCollapsed ? 38 : 65;
        string label = composerCollapsed ? "입력창 펼치기" : "입력창 접기";
        ComposerToggle.Content = label;
        AutomationProperties.SetName(ComposerToggle, label);
        UpdateShellState();
    }
}
