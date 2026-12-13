using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private ReleaseUpdater? releaseUpdater;
    private ReleaseUpdater.Offer? releaseOffer;
    private ReleaseUpdater.StagedUpdate? releasedInstaller;
    private CancellationTokenSource? releaseUpdateCancellation;
    private DispatcherTimer? releaseUpdateCheck;
    private bool updateBusy, updateAfterExit;
    private string updateStatus = "아직 확인하지 않았습니다.";
    private Version InstalledRelease => new(Version.Parse(AppVersion.Current).ToString(3));
    private string UpdateCache => Path.Combine(desk.DataDirectory, "release-updates");
    private string UpdateOptIn => Path.Combine(UpdateCache, "auto-install-opt-in-v1");

    internal void EnableReleaseUpdates()
    {
        if (releaseUpdater != null) return;
        releaseUpdater = new();
        releaseUpdateCancellation = new();
        releaseUpdateCheck = new() { Interval = TimeSpan.FromHours(6) };
        releaseUpdateCheck.Tick += async (_, _) => await CheckReleaseUpdateAsync(true);
        releaseUpdateCheck.Start();
        Closed += (_, _) =>
        {
            releaseUpdateCheck.Stop();
            releaseUpdateCancellation.Cancel();
            releaseUpdater.Dispose();
        };
        _ = CheckReleaseUpdateAsync(true);
    }

    private bool AutoInstallOptedIn()
    {
        if (releaseUpdater?.HasPublisherPin != true) return false;
        Safety.RejectReparseAncestors(UpdateCache);
        if (!File.Exists(UpdateOptIn)) return false;
        Safety.RejectReparseAncestors(UpdateOptIn);
        return new FileInfo(UpdateOptIn).Length == 1 && File.ReadAllText(UpdateOptIn) == "1";
    }

    private void SaveAutoInstallOptIn(bool enabled)
    {
        if (releaseUpdater?.HasPublisherPin != true) throw new IOException("신뢰할 게시자 키가 등록되기 전에는 자동 설치를 켤 수 없습니다.");
        Safety.RejectReparseAncestors(UpdateCache); Directory.CreateDirectory(UpdateCache); Safety.RejectReparseAncestors(UpdateCache);
        if (File.Exists(UpdateOptIn)) Safety.RejectReparseAncestors(UpdateOptIn);
        if (enabled) File.WriteAllText(UpdateOptIn, "1");
        else File.Delete(UpdateOptIn);
    }

    private async Task CheckReleaseUpdateAsync(bool background)
    {
        if (releaseUpdater == null || releaseUpdateCancellation == null || updateBusy || closing) return;
        updateBusy = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(releaseUpdateCancellation.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            releaseOffer = await releaseUpdater.CheckAsync(InstalledRelease,timeout.Token);
            if (closing) return;
            RefreshUpdateRail();
            UpdateMenu.Header = releaseOffer == null ? "업데이트 확인" : $"업데이트 · {releaseOffer.Version}";
            updateStatus = releaseOffer == null ? "사용 가능한 새 안정 버전이 없습니다."
                : releaseUpdater.HasPublisherPin && releaseOffer.SignedAssetsPublished
                    ? $"{releaseOffer.Version} 버전이 있습니다."
                    : $"{releaseOffer.Version} 버전은 공식 페이지에서 확인할 수 있습니다. 신뢰할 게시자 서명이 없어 자동 다운로드·설치는 하지 않습니다.";
            if (releaseOffer is { SignedAssetsPublished: true } offer && releaseUpdater.HasPublisherPin &&
                !(releasedInstaller?.Version == offer.Version) && (background || AutoInstallOptedIn()))
            {
                updateStatus = "서명 확인 후 백그라운드 다운로드 중…";
                releasedInstaller = await releaseUpdater.DownloadVerifiedAsync(offer, InstalledRelease, UpdateCache,timeout.Token);
                updateStatus = "서명과 설치 파일을 확인해 준비했습니다. 자동 설치를 켜면 작업 없이 정상 종료할 때 적용됩니다.";
            }
        }
        catch (OperationCanceledException) when (releaseUpdateCancellation.IsCancellationRequested) { }
        catch (Exception ex) { updateStatus = ConnectionErrors.Describe(ex); }
        finally { updateBusy = false; }
    }

    private void RefreshUpdateRail()
    {
        var available = releaseOffer is { } offer && offer.Version > InstalledRelease;
        UpdateRailButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        var description = available ? $"업데이트 {releaseOffer!.Version}" : "업데이트";
        UpdateRailButton.ToolTip = description;
        System.Windows.Automation.AutomationProperties.SetName(UpdateRailButton, description);
    }

    internal void RunUpdateRailCheck(string data)
    {
        void Check(bool expected)
        {
            RefreshUpdateRail();
            if (UpdateRailButton.IsVisible != expected) throw new InvalidOperationException("Update rail visibility mismatch.");
        }
        Check(false);
        releaseOffer = new(InstalledRelease, "fixture", true);
        Check(false);
        var newer = new Version(InstalledRelease.Major, InstalledRelease.Minor, InstalledRelease.Build + 1);
        releaseOffer = new(newer, "fixture", true);
        Check(true);
        UpdateLayout();
        if (UpdateRailButton.TranslatePoint(new Point(), this).Y >= SettingsRailButton.TranslatePoint(new Point(), this).Y)
            throw new InvalidOperationException("Update button must appear above Settings.");
        if (!System.Windows.Automation.AutomationProperties.GetName(UpdateRailButton).EndsWith(newer.ToString(), StringComparison.Ordinal))
            throw new InvalidOperationException("New version is missing from the accessible button label.");
        releaseOffer = null;
        Check(false);
        File.WriteAllText(Path.Combine(data, "update-rail-pass.txt"), "Hidden without offer; hidden at current version; visible above Settings with version when newer; hidden when cleared.");
    }

    private async void ReleaseUpdates_Click(object sender, RoutedEventArgs e)
    {
        EnableReleaseUpdates();
        if (!updateBusy) await CheckReleaseUpdateAsync(false);
        if (closing) return;
        var modal = new Window { Owner=this, Title="Hermes DevDesk 업데이트", SizeToContent=SizeToContent.Height, Width=550,
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var content = new StackPanel { Margin=new Thickness(20) }; modal.Content=content;
        var description=new TextBlock { Text=updateStatus, TextWrapping=TextWrapping.Wrap };
        content.Children.Add(description);
        var opt=new CheckBox { Content="작업이 없을 때 정상 종료하면 검증된 새 버전을 자동 설치",
            Margin=new Thickness(0,15,0,8), IsEnabled=releaseUpdater?.HasPublisherPin==true };
        try { opt.IsChecked=AutoInstallOptedIn(); } catch(IOException ex) { description.Text=ConnectionErrors.Describe(ex); }
        opt.Click+=(_,_)=>{try { SaveAutoInstallOptIn(opt.IsChecked==true); }catch(IOException ex){description.Text=ConnectionErrors.Describe(ex);opt.IsChecked=false;}};
        content.Children.Add(opt);
        var open=new Button { Content="공식 릴리스 페이지 열기", IsEnabled=releaseOffer!=null };
        open.Click+=(_,_)=>{ if (releaseOffer is { } offer) Process.Start(new ProcessStartInfo(ReleaseUpdater.ReleasePage(offer.Version).AbsoluteUri){UseShellExecute=true}); };
        content.Children.Add(open);
        var retry=new Button {Content="업데이트 다시 확인", Margin=new Thickness(0,5,0,0)};
        retry.Click+=async (_,_)=>{retry.IsEnabled=false;try{await CheckReleaseUpdateAsync(true);description.Text=updateStatus;open.IsEnabled=releaseOffer!=null;}finally{retry.IsEnabled=true;}};
        content.Children.Add(retry);
        modal.ShowDialog();
    }

    private bool PrepareUpdateOnNormalExit()
    {
        if (releaseUpdater?.HasPublisherPin != true || connectingCompany || terminal.Running ||
            desk.State.Processes.Any(p=>p.Active) || desk.State.Tasks.Any(DeskController.IsRunning) ||
            desk.Approvals.Count != 0 || releasedInstaller is not { } ready || ready.Version != releaseOffer?.Version ||
            ready.Version <= InstalledRelease) return false;
        try
        {
            var install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","HermesDevDesk","App","HermesDevDesk.exe");
            return ReleaseUpdater.EligibleForAutomaticInstall(releaseUpdater.HasPublisherPin, AutoInstallOptedIn(), true,
                string.Equals(Environment.ProcessPath, install, StringComparison.OrdinalIgnoreCase), InstalledRelease, releaseOffer?.Version, ready.Version);
        }
        catch (IOException) { return false; }
    }

    private async Task LaunchVerifiedUpdateOnExitAsync()
    {
        if (!updateAfterExit || releasedInstaller is not { } staged || releaseUpdater?.HasPublisherPin != true) return;
        try
        {
            var local = Path.GetFullPath(staged.Path);
            if (Path.GetDirectoryName(local) != Path.GetFullPath(UpdateCache)) return;
            Safety.RejectReparseAncestors(local);
            // Hold a read lock through the launch so the verified executable cannot
            // be replaced between the digest check and the loader's file open.
            using var file=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (file.Length!=staged.Bytes || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(staged.Sha256))) return;
            var start=new ProcessStartInfo(local) { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=UpdateCache };
            start.ArgumentList.Add("/apply-update-v1");
            var parent = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var prior = InstalledRelease.ToString(3);
            start.ArgumentList.Add(parent);
            start.ArgumentList.Add(prior);
            var ready=local+".update-ready";
            var consent=local+".update-continue";
            if (File.Exists(ready) || File.Exists(consent)) return;
            using var process=Process.Start(start);
            if (process == null) return;
            var deadline=Stopwatch.StartNew();
            while (!File.Exists(ready) && !process.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(25);
            Safety.RejectReparseAncestors(ready);
            if (!File.Exists(ready) || process.HasExited || new FileInfo(ready).Length > 64 ||
                File.ReadAllText(ready) != parent+"/"+prior) return;
            Safety.RejectReparseAncestors(consent);
            var consentPart=consent+".part";
            Safety.RejectReparseAncestors(consentPart);
            using (var marker=new StreamWriter(new FileStream(consentPart,FileMode.CreateNew)))
                marker.Write(parent+"/"+prior);
            File.Move(consentPart,consent);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { AppLog.Write(ex,"apply-verified-release"); }
    }
}
