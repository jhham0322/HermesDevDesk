using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hermes.Desktop;
public partial class App : Application
{
    private bool reportingError;
    private Mutex? installedAppUpdateGate;
    private bool appOwnsUpdateGate;

    private bool ClaimInstalledAppUpdateGate()
    {
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","HermesDevDesk","App");
        if(!string.Equals(Environment.ProcessPath,Path.Combine(root,"HermesDevDesk.exe"),StringComparison.OrdinalIgnoreCase))return true;
        var lockId=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant()))).ToLowerInvariant();
        // Use the same lock order as the installer. A second launch cannot
        // slip between the old app releasing its gate and the installer acquiring it.
        using var handoff = new Mutex(false,@"Local\HermesDevDesk.UpdateV1."+lockId+".Handoff");
        if (!TryOwnGate(handoff)) return false;
        try
        {
            installedAppUpdateGate=new(false,@"Local\HermesDevDesk.UpdateV1."+lockId);
            return appOwnsUpdateGate=TryOwnGate(installedAppUpdateGate);
        }
        finally { handoff.ReleaseMutex(); }
    }
    private static bool TryOwnGate(Mutex gate)
    {
        try { return gate.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        if(appOwnsUpdateGate)installedAppUpdateGate?.ReleaseMutex();
        installedAppUpdateGate?.Dispose();
        base.OnExit(e);
    }
    internal Exception? ExpectedUiTestException { get; set; }
    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Hermes.Core.AppLog.Write(e.ExceptionObject as Exception ?? new Exception("Unhandled runtime exception"), "runtime-unhandled");
        TaskScheduler.UnobservedTaskException += (_, e) => { Hermes.Core.AppLog.Write(e.Exception, "unobserved-task"); e.SetObserved(); };
        DispatcherUnhandledException += (_, e) =>
        {
            var path = Hermes.Core.AppLog.Write(e.Exception, "dispatcher-unhandled"); e.Handled = true;
            if (ReferenceEquals(e.Exception, ExpectedUiTestException)) { ExpectedUiTestException = null; return; }
            if (e.Exception is OutOfMemoryException or AccessViolationException) { Shutdown(1); return; }
            if (reportingError) return;
            reportingError = true;
            try { MessageBox.Show("작업 중 오류가 발생했습니다. 앱은 계속 사용할 수 있습니다.\n\n" + Hermes.Core.ConnectionErrors.Describe(e.Exception) + "\n\n오류 로그: " + path, "Hermes DevDesk 오류"); }
            finally { reportingError = false; }
        };
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(e.Args.Length==0&&!ClaimInstalledAppUpdateGate()) {MessageBox.Show("Hermes가 이미 실행 중이거나 업데이트 중입니다.","Hermes DevDesk");Shutdown(0);return;}
        try
        {
            var dataIndex = Array.IndexOf(e.Args, "--data-dir");
            var data = dataIndex >= 0 && e.Args.Length > dataIndex + 1 ? e.Args[dataIndex + 1] : Hermes.Core.AppProfiles.Resolve(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HermesDevDesk"));
            // A synthetic desktop run must not read the user's shared Office data.
            if (e.Args.Contains("--isolated-fixture"))
            {
                if (dataIndex < 0 || dataIndex + 1 >= e.Args.Length || !Path.IsPathFullyQualified(data))
                    throw new InvalidOperationException("An isolated fixture requires an explicit absolute --data-dir.");
                OfficeAddinMonitor.FixtureRoot = Path.Combine(Path.GetFullPath(data), "fixture-office");
            }
            Hermes.Core.AppLog.Configure(data);
            var window = new MainWindow(data); MainWindow = window;
#if HERMES_LOCAL_QA
            if (e.Args.Contains("--owned-local-send") && OfficeAddinMonitor.FixtureRoot != null)
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunOwnedLocalSend(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "wpf-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else
#endif
            if (e.Args.Contains("--compact-resume-ui") && OfficeAddinMonitor.FixtureRoot != null)
            {
                window.Show(); window.Dispatcher.BeginInvoke(async () =>
                {
                    try { window.CheckCompactResumeUi(data, e.Args.Contains("--reopen")); await window.ShutdownController(); Shutdown(0); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data,"compact-ui-error.txt"),ex.ToString()); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else
            if (e.Args.Contains("--compact-header-smoke") && OfficeAddinMonitor.FixtureRoot != null)
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.CheckCompactHeader(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "compact-header-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--api-journey-smoke") && OfficeAddinMonitor.FixtureRoot != null)
            {
                window.Show(); window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        var journey = new ApiJourneyWindow { Owner = window };
                        journey.Show();
                        try { journey.VerifyFixture(Path.Combine(data, "api-journey-wpf-pass.txt")); } finally { journey.Close(); }
                        await window.ShutdownController(); Shutdown(0);
                    }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data, "api-journey-wpf-error.txt"), ex.GetType().Name + ": " + ex.Message); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else if (e.Args.Contains("--offline-api-inspection-smoke") && OfficeAddinMonitor.FixtureRoot != null)
            {
                window.Show(); window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        var inspector = new OfflineApiInspectionWindow { Owner = window };
                        inspector.Show();
                        try { inspector.VerifyFixture(Path.Combine(data, "offline-api-wpf-pass.txt")); } finally { inspector.Close(); }
                        await window.ShutdownController(); Shutdown(0);
                    }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data, "offline-api-wpf-error.txt"), ex.GetType().Name + ": " + ex.Message); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else if (e.Args.Contains("--ui-response-benchmark"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunUiResponseBenchmark(data); await window.ShutdownController(); Shutdown(0); } catch(Exception ex) { File.WriteAllText(Path.Combine(data,"ui-response-error.txt"),ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--chatgpt-plan-ui-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunChatGptPlanUiChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "chatgpt-plan-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--response-recovery-ui-smoke") || e.Args.Contains("--response-recovery-ui-restart"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunResponseRecoveryUiChecks(data, e.Args[e.Args.ToList().IndexOf("--fixture-exe") + 1], e.Args.Contains("--response-recovery-ui-restart")); File.AppendAllText(Path.Combine(data, "response-recovery-stages.txt"), DateTimeOffset.UtcNow.ToString("o") + " checks-complete" + Environment.NewLine); await window.ShutdownController(); File.AppendAllText(Path.Combine(data, "response-recovery-stages.txt"), DateTimeOffset.UtcNow.ToString("o") + " shutdown-complete" + Environment.NewLine); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "response-recovery-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--persistent-mode-ui-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { window.RunPersistentModeUiSmoke(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "persistent-mode-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--continuation-ui-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunContinuationUiChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "continuation-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--clean-diagnostics-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { window.RunCleanDiagnosticsSmoke(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data,"clean-diagnostics-error.txt"),ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--tool-card-visibility-smoke") || e.Args.Contains("--tool-card-restart-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunToolCardVisibilityChecks(data, e.Args.Contains("--tool-card-restart-smoke")); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "tool-card-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--project-chat-isolation-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunProjectChatIsolationChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "project-chat-isolation-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--first-send-project-ui-smoke") && OfficeAddinMonitor.FixtureRoot != null)
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunFirstSendProjectChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "first-send-project-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--local-project-git-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunLocalProjectGitUiChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "local-project-git-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--git-branch-files-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await GitBranchFilesWindow.RunUiChecks(window, data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "git-branch-files-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--inline-chat-image-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { window.RunInlineChatImageChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "inline-chat-image-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--conversation-model-pin-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { window.RunConversationModelPinChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "conversation-model-pin-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--history-navigation-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunHistoryNavigationChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "history-navigation-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--conversation-title-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunConversationTitleChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "conversation-title-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--command-input-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunCommandInputChecks(data, e.Args[e.Args.ToList().IndexOf("--fixture-exe") + 1], e.Args.Contains("--keep-review-open")); if (!e.Args.Contains("--keep-review-open")) { await window.ShutdownController(); Shutdown(0); } } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "command-input-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--process-panel-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunProcessPanelChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "process-panel-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--local-browser-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunLocalBrowserChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "local-browser-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--learning-panel-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunLearningPanelChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "learning-panel-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--browser-cancellation-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunBrowserCancellationChecks(data); File.AppendAllText(Path.Combine(data, "browser-cancellation-stage.txt"), "controller-shutdown-start" + Environment.NewLine); await window.ShutdownController(); File.AppendAllText(Path.Combine(data, "browser-cancellation-stage.txt"), "controller-shutdown-complete" + Environment.NewLine); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "browser-cancellation-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--browser-experience-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunBrowserExperienceChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "browser-experience-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--command-details-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunCommandDetailChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "command-details-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--execution-ui-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunExecutionUiChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "execution-ui-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--progress-restart-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunProgressRestartChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "progress-restart-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--progress-visibility-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunProgressVisibilityChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "progress-visibility-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--conversation-performance-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunConversationPerformanceChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "conversation-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--window-state-report"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await Task.Delay(300); window.WriteWindowPlacementReport(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { Hermes.Core.AppLog.Write(ex, "window-report"); Shutdown(1); } }); }
            else if (e.Args.Contains("--window-state-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunWindowPersistenceChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "window-state-error.txt"), ex.ToString()); Shutdown(1); } }); }
            else if (e.Args.Contains("--relay-send-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunRelaySendChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "relay-send-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--simple-settings-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunSimpleSettingsChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "simple-settings-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--provider-settings-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunProviderSettingsChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "provider-settings-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--window-frame-smoke"))
            { window.Show(); window.Dispatcher.BeginInvoke(async () => { try { await window.RunWindowFrameChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "window-frame-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } }); }
            else if (e.Args.Contains("--maximize-smoke"))
            { window.Show();window.Dispatcher.BeginInvoke(async()=>{try{await window.RunMaximizeChecks(data);await window.ShutdownController();Shutdown(0);}catch{await window.ShutdownController();Shutdown(1);}}); }
            else if (e.Args.Contains("--image-api-smoke"))
            {
                window.Show();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try { await OpenAiImageApiWindow.RunSmokeAsync(data, window); await window.ShutdownController(); Shutdown(0); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data,"image-api-smoke-error.txt"),ex.ToString()); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else if (e.Args.Contains("--http-settings-smoke"))
            {
                window.Show();window.Dispatcher.BeginInvoke(async()=>
                { try { var settings=new SettingsWindow(window.HttpTestController);settings.Show();await settings.RunHttpSettingsChecks(data);settings.Close();await window.ShutdownController();Shutdown(0); } catch(Exception ex) { File.WriteAllText(Path.Combine(data,"http-settings-error.txt"),ex.GetType().Name);await window.ShutdownController();Shutdown(1); } });
            }
            else if (e.Args.Contains("--update-rail-smoke"))
            {
                window.Show();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try { window.RunUpdateRailCheck(data); await window.ShutdownController(); Shutdown(0); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data, "update-rail-error.txt"), ex.Message); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else if (e.Args.Contains("--oneclick-update-smoke"))
            {
                window.Show();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try { await window.RunOneClickUpdateSmoke(data); await window.ShutdownController(); Shutdown(0); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data, "oneclick-update-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else if (e.Args.Contains("--dot-entry-smoke"))
            {
                window.Show();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try { window.RunDotEntryCheck(data); await window.ShutdownController(); Shutdown(0); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data, "dot-entry-error.txt"), ex.GetType().Name); await window.ShutdownController(); Shutdown(1); }
                });
            }
            else if (e.Args.Contains("--computer-panel-smoke"))
            {
                window.Show(); window.Dispatcher.BeginInvoke(async () =>
                { try { await window.RunComputerPanelChecks(data); await window.ShutdownController(); Shutdown(0); } catch (Exception ex) { File.WriteAllText(Path.Combine(data, "computer-panel-error.txt"), ex.ToString()); await window.ShutdownController(); Shutdown(1); } });
            }
            else if (e.Args.Contains("--ui-smoke"))
            {
                window.Width = 1280; window.Height = 1392;
                window.Show();
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        var checks = await window.RunProgrammaticUiChecks(data);
                        window.UpdateLayout();
                        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var stream = File.Create(Path.Combine(data, "ui-smoke.png")); encoder.Save(stream);
                        File.WriteAllText(Path.Combine(data, "ui-smoke.txt"), "WPF window loaded on .NET 10.\n" + checks);
                        await window.ShutdownController(); Shutdown(0);
                    }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(data, "ui-smoke-error.txt"), ex.ToString()); Shutdown(1); }
                });
            }
            else { window.Show(); if(e.Args.Length==0) window.EnableReleaseUpdates(); }
        }
        catch (Exception ex) { var path = Hermes.Core.AppLog.Write(ex, "startup"); MessageBox.Show(Hermes.Core.ConnectionErrors.Describe(ex) + "\n\n오류 로그: " + path, "Hermes DevDesk 시작 실패"); Shutdown(1); }
    }
}
