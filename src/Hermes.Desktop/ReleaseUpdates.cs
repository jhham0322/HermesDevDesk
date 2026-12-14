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
    private bool updateBusy, updateAfterExit, oneClickStarting, oneClickCommitted;
    private Version? oneClickVersion;
    private Version? fileLockFailedVersion;
    private string? fileLockOwnerHint;
    private (Func<Func<bool>, Task<bool>> Handoff, Action Close)? oneClickSmoke;
    private bool CanRequestOneClick => InstalledApp || oneClickSmoke != null;
    private readonly DispatcherTimer oneClickTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string InstallExecutable => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "HermesDevDesk", "App", "HermesDevDesk.exe");
    private bool InstalledApp => string.Equals(Environment.ProcessPath, InstallExecutable, StringComparison.OrdinalIgnoreCase);
    private bool HasUpdateBusyWork => connectingCompany || commandSubmitting || terminal.Running || computerGate.CurrentCount == 0 ||
        browserRequests.Count != 0 || desk.State.Processes.Any(p => p.Active) ||
        desk.State.Tasks.Any(t => DeskController.IsRunning(t) || DeskController.NeedsTerminalCheck(t)) || desk.Approvals.Count != 0 ||
        OwnedWindows.OfType<Window>().Any(window => window.IsVisible);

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
        oneClickTimer.Tick += async (_, _) => await TryStartOneClickUpdateAsync();
        Closed += (_, _) =>
        {
            releaseUpdateCheck.Stop(); oneClickTimer.Stop();
            releaseUpdateCancellation.Cancel();
            releaseUpdater.Dispose();
        };
        _ = CheckReleaseUpdateAsync(true);
        var receiptTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var samplesLeft = 30;
        receiptTimer.Tick += (_, _) =>
        {
            if (releaseOffer is { } offer && fileLockFailedVersion != offer.Version && HasRecentFileLockFailure(offer))
            {
                fileLockFailedVersion = offer.Version;
                if (!updateBusy) Footer.Text = updateStatus = FileLockRetryTip;
                RefreshUpdateRail();
            }
            if (--samplesLeft == 0) receiptTimer.Stop();
        };
        Closed += (_, _) => receiptTimer.Stop();
        receiptTimer.Start();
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
            fileLockFailedVersion = releaseOffer is { } locked && HasRecentFileLockFailure(locked) ? locked.Version : null;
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
        finally { updateBusy = false; RefreshUpdateRail(); }
    }

    private const string FileLockRetryTip = "설치 파일은 준비됐지만 사용 중인 앱 파일을 교체하지 못했습니다. 파일을 사용 중인 프로그램을 정상 종료한 뒤 다시 시도하세요.";
    private bool HasRecentFileLockFailure(ReleaseUpdater.Offer offer)
    {
        try
        {
            Safety.RejectReparseAncestors(UpdateCache);
            if (!Directory.Exists(UpdateCache)) return false;
            var result = new DirectoryInfo(UpdateCache).EnumerateFiles("*-" + offer.AssetName + ".result.txt")
                .Where(f => Guid.TryParseExact(f.Name.Split('-')[0], "N", out _))
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (result is null || result.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7) || result.Length > 4096) return false;
            Safety.RejectReparseAncestors(result.FullName);
            using var stream = new FileStream(result.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 4096) return false;
            using var reader = new StreamReader(stream);
            var line = reader.ReadLine() ?? "";
            var known = System.Text.RegularExpressions.Regex.Match(line,
                @"\AFAIL UPDATE_FILE_IN_USE ([a-zA-Z0-9_. -]{1,120} \((?:[a-zA-Z0-9_. ?-]{1,64} PID [0-9]{1,10})(?:, [a-zA-Z0-9_. ?-]{1,64} PID [0-9]{1,10}){0,3}\)) — ");
            fileLockOwnerHint = known.Success ? known.Groups[1].Value : null;
            return line.StartsWith("FAIL UPDATE_FILE_IN_USE ", StringComparison.Ordinal) ||
                (line.StartsWith("FAIL ", StringComparison.Ordinal) &&
                    (line.Contains("다른 프로세스에서 사용", StringComparison.Ordinal) ||
                     line.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void RefreshUpdateRail()
    {
        var available = releaseOffer is { } offer && offer.Version > InstalledRelease;
        UpdateRailButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        var description = available ? $"업데이트 {releaseOffer!.Version}" : "업데이트";
        var signed = releaseUpdater?.HasPublisherPin == true && releaseOffer?.SignedAssetsPublished == true;
        UpdateRailButton.IsEnabled = !oneClickStarting && !oneClickCommitted && (oneClickVersion != null || signed && CanRequestOneClick);
        UpdateRailButton.Content = oneClickCommitted ? "설치 준비 완료" : oneClickStarting ? "설치 준비 중" : oneClickVersion == null ? "업데이트"
            : updateBusy || releasedInstaller?.Version != oneClickVersion ? "받는 중 · 취소" : "작업 대기 · 취소";
        UpdateRailButton.ToolTip = !available ? description :
            !signed ? $"{description}: 서명된 설치본이 없습니다." :
            !CanRequestOneClick ? $"{description}: 정식 설치 앱에서만 원클릭 업데이트할 수 있습니다." :
            oneClickVersion == null ? description :
            $"{description}. {updateStatus} 버튼을 다시 누르면 예약을 취소합니다.";
        if (available && fileLockFailedVersion == releaseOffer?.Version && oneClickVersion == null)
        {
            UpdateRailButton.Content = "설치 다시 시도";
            UpdateRailButton.ToolTip = FileLockRetryTip + (fileLockOwnerHint == null ? "" : " 파일과 프로세스: " + fileLockOwnerHint);
        }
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
        if (!Directory.Exists(UpdateCache)) Directory.CreateDirectory(UpdateCache);
        var latest = releaseOffer;
        var marker = Path.Combine(UpdateCache, Guid.NewGuid().ToString("N") + "-" + latest!.AssetName + ".result.txt");
        File.WriteAllText(marker, "FAIL UPDATE_FILE_IN_USE Hermes.Core.dll (KnownFixture PID 731) — existing remains");
        fileLockFailedVersion = HasRecentFileLockFailure(latest) ? latest.Version : null;
        RefreshUpdateRail();
        if (!Equals(UpdateRailButton.Content, "설치 다시 시도") || !(UpdateRailButton.ToolTip as string ?? "").Contains("KnownFixture PID 731"))
            throw new InvalidOperationException("File lock failure did not show the safe retry or known owner.");
        File.Delete(marker);
        fileLockFailedVersion = null;
        releaseOffer = null;
        Check(false);
        File.WriteAllText(Path.Combine(data, "update-rail-pass.txt"), "Hidden without offer; hidden at current version; visible above Settings with version when newer; hidden when cleared.");
    }

    private async void OneClickUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (closing || oneClickStarting || oneClickCommitted) return;
        if (oneClickVersion != null)
        {
            ReleaseOneClickRequest("자동 설치 예약을 취소했습니다.");
            return;
        }
        if (!CanRequestOneClick || releaseUpdater?.HasPublisherPin != true || releaseOffer is not { SignedAssetsPublished: true } offer) return;
        oneClickVersion = offer.Version;
        fileLockFailedVersion = null;
        Footer.Text = updateStatus = $"업데이트 {offer.Version}: 서명 확인·다운로드 준비 중입니다.";
        if (oneClickSmoke == null) oneClickTimer.Start();
        RefreshUpdateRail();
        await TryStartOneClickUpdateAsync();
    }

    private void ReleaseOneClickRequest(string reason)
    {
        oneClickVersion = null;
        oneClickTimer.Stop();
        Footer.Text = updateStatus = reason;
        RefreshUpdateRail();
    }

    private async Task TryStartOneClickUpdateAsync()
    {
        if (closing || oneClickStarting || oneClickCommitted || updateBusy || oneClickVersion is not { } intended) return;
        if (releaseUpdater?.HasPublisherPin != true || releaseOffer is not { SignedAssetsPublished: true } offer || offer.Version != intended)
        {
            ReleaseOneClickRequest("업데이트가 바뀌었습니다. 원하시면 새 버전으로 다시 요청하세요.");
            return;
        }
        if (releasedInstaller?.Version != intended)
        {
            updateBusy = true;
            try
            {
                Footer.Text = updateStatus = $"업데이트 {intended} 서명 확인 및 다운로드 중입니다.";
                RefreshUpdateRail();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(releaseUpdateCancellation!.Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(10));
                releasedInstaller = await releaseUpdater.DownloadVerifiedAsync(offer, InstalledRelease, UpdateCache, timeout.Token);
            }
            catch (Exception ex)
            {
                if (oneClickVersion == intended && !closing)
                    ReleaseOneClickRequest("업데이트를 준비하지 못했습니다. " + ConnectionErrors.Describe(ex));
                return;
            }
            finally { updateBusy = false; RefreshUpdateRail(); }
        }
        if (closing || oneClickVersion != intended) return;
        if (HasUpdateBusyWork)
        {
            var waiting = $"업데이트 {intended}: 작업이 끝나면 설치하고 다시 시작합니다. 버튼을 누르면 취소할 수 있습니다.";
            if (updateStatus != waiting) Footer.Text = updateStatus = waiting;
            RefreshUpdateRail();
            return;
        }
        oneClickStarting = true;
        Footer.Text = updateStatus = $"업데이트 {intended} 설치를 준비합니다.";
        RefreshUpdateRail();
        try
        {
            bool CanCommit() => !closing && oneClickVersion == intended && releaseOffer?.Version == intended && !HasUpdateBusyWork;
            var ready = oneClickSmoke is { } fixture ? await fixture.Handoff(CanCommit)
                : await LaunchVerifiedUpdateAsync(restart: true, canCommit: CanCommit);
            if (!ready)
            {
                // A failed handoff must never close the running app. A fresh click downloads a new staged file.
                releasedInstaller = null;
                if (!closing && HasUpdateBusyWork && oneClickVersion == intended)
                {
                    Footer.Text = updateStatus = "새 작업이 시작되어 설치를 미뤘습니다.";
                    return;
                }
                ReleaseOneClickRequest("업데이트 설치를 시작하지 못했습니다. 앱은 계속 사용할 수 있습니다.");
                return;
            }
            oneClickCommitted = true;
            oneClickTimer.Stop();
            if (oneClickSmoke is { } smoke) smoke.Close();
            else Close();
        }
        finally { oneClickStarting = false; if (!closing) RefreshUpdateRail(); }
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
        var installNow=new Button { Content="설치 시작", IsEnabled=CanRequestOneClick && releaseUpdater?.HasPublisherPin==true && releaseOffer?.SignedAssetsPublished==true, Margin=new Thickness(0,5,0,0) };
        installNow.Click+=(_,_)=>{
            modal.Close();
            if(oneClickVersion==null)OneClickUpdate_Click(this,new RoutedEventArgs());
        };
        content.Children.Add(installNow);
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
        if (releaseUpdater?.HasPublisherPin != true || HasUpdateBusyWork || oneClickStarting ||
            releasedInstaller is not { } ready || ready.Version != releaseOffer?.Version ||
            ready.Version <= InstalledRelease) return false;
        try
        {
            return ReleaseUpdater.EligibleForAutomaticInstall(releaseUpdater.HasPublisherPin, AutoInstallOptedIn(), true,
                InstalledApp, InstalledRelease, releaseOffer?.Version, ready.Version);
        }
        catch (IOException) { return false; }
    }

    private async Task<bool> LaunchVerifiedUpdateAsync(bool restart, Func<bool> canCommit)
    {
        if (!InstalledApp || releasedInstaller is not { } staged || releaseUpdater?.HasPublisherPin != true) return false;
        try
        {
            var local = Path.GetFullPath(staged.Path);
            if (Path.GetDirectoryName(local) != Path.GetFullPath(UpdateCache)) return false;
            Safety.RejectReparseAncestors(local);
            // Hold a read lock through the launch so the verified executable cannot
            // be replaced between the digest check and the loader's file open.
            using var file=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (file.Length!=staged.Bytes || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(staged.Sha256))) return false;
            var start=new ProcessStartInfo(local) { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=UpdateCache };
            start.ArgumentList.Add("/apply-update-v1");
            var parent = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var prior = InstalledRelease.ToString(3);
            start.ArgumentList.Add(parent);
            start.ArgumentList.Add(prior);
            if (restart) start.ArgumentList.Add("--restart");
            var ready=local+".update-ready";
            var consent=local+".update-continue";
            if (File.Exists(ready) || File.Exists(consent)) return false;
            using var process=Process.Start(start);
            if (process == null) return false;
            var deadline=Stopwatch.StartNew();
            while (!File.Exists(ready) && !process.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(25);
            Safety.RejectReparseAncestors(ready);
            if (!File.Exists(ready) || process.HasExited || new FileInfo(ready).Length > 64 ||
                File.ReadAllText(ready) != parent+"/"+prior) return false;
            if (!canCommit()) return false;
            Safety.RejectReparseAncestors(consent);
            var consentPart=consent+".part";
            Safety.RejectReparseAncestors(consentPart);
            using (var marker=new StreamWriter(new FileStream(consentPart,FileMode.CreateNew)))
                marker.Write(parent+"/"+prior);
            File.Move(consentPart,consent);
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { AppLog.Write(ex,"apply-verified-release"); return false; }
    }
}
