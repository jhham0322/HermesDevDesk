using System.IO;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal async Task RunLocalProjectGitUiChecks(string data)
    {
        var root = Directory.CreateDirectory(Path.Combine(data, "fixture-project")).FullName;
        var backup = Directory.CreateDirectory(Path.Combine(data, "fixture-backup")).FullName;
        await GitWorkbench.Initialize(root);
        await GitWorkbench.SetAuthor(root, "Hermes Fixture", "fixture@example.invalid");
        var file = Path.Combine(root, "file.txt");
        File.WriteAllText(file, "one\n"); await GitWorkbench.CommitSelected(root, "first", ["file.txt"]);
        File.WriteAllText(file, "two\n"); await GitWorkbench.CommitSelected(root, "second", ["file.txt"]);
        desk.State.LocalGitBackupRoot = backup;
        var empty = Directory.CreateDirectory(Path.Combine(data, "empty-project")).FullName;
        var registered = await RegisterLocalProject(empty);
        await SyncLocalBackup(registered);
        var emptyFolder = LocalProjectGit.EnsureProjectBackupFolder(empty, backup);
        if (!Directory.Exists(Path.Combine(empty, ".git")) || Directory.EnumerateFiles(emptyFolder, "*.bundle").Any())
            throw new InvalidOperationException("Initial registration should provision Git and backup folder without making a commit.");
        var opened = desk.Register(root);
        Refresh();
        Projects.SelectedItem = null;
        Projects.SelectedItem = opened; // Exercise the native SelectionChanged first-open entry point.
        var backupFolder = LocalProjectGit.EnsureProjectBackupFolder(root, backup);
        var timeout = DateTime.UtcNow.AddSeconds(12);
        while (Directory.GetFiles(backupFolder, "*.bundle").Length == 0 && DateTime.UtcNow < timeout) await Task.Delay(40);
        if (Directory.GetFiles(backupFolder, "*.bundle").Length != 1) throw new InvalidOperationException("SelectionChanged did not create a backup.");
        var reopened = await SyncLocalBackup(opened);
        if (!reopened.Contains("백업 확인", StringComparison.Ordinal) || Directory.GetFiles(backupFolder, "*.bundle").Length != 1)
            throw new InvalidOperationException("First project opening did not automatically save one stable verified bundle.");
        var window = new LocalGitHistoryWindow(root, () => backup, () => SyncLocalBackup(opened), () => true) { Owner = this };
        try
        {
            var verified = await window.VerifySelections(file);
            File.WriteAllText(Path.Combine(data, "local-project-git-ui.txt"), "WPF entry and revision controls verified: " + (verified + 2));
        }
        finally { window.Close(); }
    }
}
