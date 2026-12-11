using System.IO;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;

namespace Hermes.Desktop;

public sealed partial class GitBranchFilesWindow
{
    internal static async Task RunUiChecks(MainWindow owner, string data)
    {
        var root = Directory.CreateDirectory(Path.Combine(data, "git-ui-source")).FullName;
        var remote = Directory.CreateDirectory(Path.Combine(data, "git-ui-bare")).FullName;
        async Task Git(string cwd, params string[] args)
        {
            var r = await GitRunner.Run(cwd, args);
            if (r.Exit != 0) throw new InvalidOperationException(r.Error);
        }
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        var entry = owner.FindName("OpenGitBranchFilesButton") as Button;
        Check(entry?.Content as string == "원격 브랜치 파일", "The Files toolbar entry is missing");
        await GitWorkbench.Initialize(root);
        await GitWorkbench.SetAuthor(root, "Hermes UI Fixture", "ui@example.invalid");
        await Git(remote, "init", "--bare", "--initial-branch=main");
        var path = Path.Combine(root, "fixture.txt");
        File.WriteAllText(path, "first");
        await Git(root, "add", "fixture.txt");
        await Git(root, "commit", "-m", "first");
        File.WriteAllText(path, "second");
        await Git(root, "commit", "-am", "second");
        await GitWorkbench.ConfigureRemote(root, "origin", remote);
        await Git(root, "push", "origin", "main");

        var w = new GitBranchFilesWindow(root) { Owner = owner };
        async Task WaitUntil(Func<bool> actual, string stage)
        {
            for (var i = 0; i < 600; i++)
            {
                if (actual()) return;
                await Task.Delay(25);
            }
            throw new InvalidOperationException(stage + ": " + w.status.Text);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            w.Show();
            await WaitUntil(() => w.openBranches.IsEnabled && w.remotes.SelectedItem as string == "origin", "remote controls");
            Check(!w.remove.IsEnabled && !w.restore.IsEnabled, "Unsafe initial action");
            Click(w.openBranches);
            await WaitUntil(() => w.openFiles.IsEnabled && w.branches.SelectedItem as string == "main", "branch selector");
            Click(w.openFiles);
            await WaitUntil(() => !w.busy && w.fileList.Items.Count == 1, "remote file list");
            w.filter.Text = "not matched";
            Check(w.fileList.Items.Count == 0, "Filtering did not hide unmatched file");
            w.filter.Clear();
            w.fileList.SelectedIndex = 0;
            Check(w.pathBox.Text == "fixture.txt" && w.remove.IsEnabled && !w.restore.IsEnabled, "Selected file action");
            Click(w.openHistory);
            await WaitUntil(() => !w.busy && w.versions.Items.Count == 1, "remote version list");
            w.versions.SelectedIndex = 0;
            Check(w.restore.IsEnabled, "Restore button not enabled for a version");
            w.pathBox.Text = "different.txt";
            Check(!w.restore.IsEnabled && !w.remove.IsEnabled, "Stale selection must not be reusable");
            File.WriteAllText(Path.Combine(data, "git-branch-files-ui.txt"), "PASS: Files entry, remote, branch, file search, history, action enablement, stale UI state.");
        }
        finally { w.Close(); }
    }
}
