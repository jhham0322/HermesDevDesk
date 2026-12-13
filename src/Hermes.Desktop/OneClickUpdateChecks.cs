using System.IO;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal async Task RunOneClickUpdateSmoke(string data)
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new IOException(name); checks.Add(name); }
        var handoffs = 0; var closes = 0;
        var permitHandoff = false;
        var pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var updater = new ReleaseUpdater();
        releaseUpdater = updater;
        oneClickSmoke = (async canCommit =>
        {
            ++handoffs;
            if (!permitHandoff) return false;
            await pause.Task;
            return canCommit();
        }, () => ++closes);
        var next = new Version(InstalledRelease.Major, InstalledRelease.Minor, InstalledRelease.Build + 1);
        releasedInstaller = new(next, Path.Combine(data, "never-launched.exe"), new string('0', 64), 1);
        releaseOffer = new(next, "fixture", false);
        RefreshUpdateRail();
        void Click() => UpdateRailButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(UpdateRailButton.IsVisible && !UpdateRailButton.IsEnabled, "unsigned offer disables one-click");
        Click();
        Check(oneClickVersion == null && handoffs == 0, "unsigned offer cannot request install, even via a synthetic click");

        releaseOffer = releaseOffer with { SignedAssetsPublished = true };
        RefreshUpdateRail();
        var root = Path.Combine(data, "owned-project"); Directory.CreateDirectory(root);
        var task = desk.NewTask(desk.Register(root), "busy isolated task");
        task.Status = "실행 중";
        Click();
        Check(oneClickVersion == next && handoffs == 0 && closes == 0 && DeskController.IsRunning(task), "busy task stays running; no handoff or close");
        Check(UpdateRailButton.Content.ToString()!.Contains("취소") && Footer.Text.Contains("작업이 끝나면"), "waiting status and cancel are visible");
        Click();
        task.Status = "완료";
        await TryStartOneClickUpdateAsync();
        Check(oneClickVersion == null && closes == 0 && handoffs == 0, "cancelling a deferred request prevents install after work completes");

        releasedInstaller = new(next, Path.Combine(data, "never-launched.exe"), new string('0', 64), 1);
        Click();
        Check(handoffs == 1 && closes == 0 && oneClickVersion == null, "failed handoff keeps the app open and clears pending state");

        releasedInstaller = new(next, Path.Combine(data, "never-launched.exe"), new string('0', 64), 1);
        permitHandoff = true;
        Click();
        Click();
        Check(handoffs == 2 && closes == 0 && oneClickStarting, "double-click launches at most one installer handshake");
        pause.SetResult();
        for (int i = 0; i < 100 && closes == 0; i++) await Task.Delay(10);
        Check(closes == 1 && oneClickCommitted, "successful handoff requests exactly one orderly close");
        Click();
        Check(handoffs == 2 && closes == 1, "committed update cannot launch again");
        File.WriteAllLines(Path.Combine(data, "oneclick-update-pass.txt"), checks);
    }
}
