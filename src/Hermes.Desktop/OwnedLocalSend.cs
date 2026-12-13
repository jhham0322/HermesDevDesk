#if HERMES_LOCAL_QA
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Hermes.Core;

namespace Hermes.Desktop;
public partial class MainWindow
{
    internal async Task RunOwnedLocalSend(string data)
    {
        if (OfficeAddinMonitor.FixtureRoot == null || desk.State.Tasks.Count != 0 || desk.State.Projects.Count != 0)
            throw new InvalidOperationException("Only an empty isolated profile may run this fixture.");
        var root = Path.Combine(data, "synthetic-project");
        Directory.CreateDirectory(root);
        var project = desk.Register(root);
        project.LocalMcpEnabled = project.BrowserEnabled = project.ComputerEnabled = false;
        Projects.SelectedItem = project;
        const string model = "Qwen4_5080";
        var engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HermesDevDesk", "App", "engine", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe");
        if (!File.Exists(engine)) throw new IOException("Expected trusted installed engine missing.");
        desk.State.CodexPath = engine;
        desk.Configure(new(){Endpoint="http://127.0.0.1:8080/v1/chat/completions", Deployment=model, Protocol=ProviderProtocol.GatewayChatCompletions, Authentication=ProviderAuth.None, UseAdvancedSettings=true, MaxOutputTokens=256},null);
        desk.RememberModel(model);
        ContinueUntilComplete.IsChecked=false;
        Writable.IsChecked=false;
        Refresh();
        Prompt.Text="Reply exactly: LOCAL_WPF_5080";
        if (!StartButton.IsEnabled || desk.DeploymentForChoice(Model.SelectedItem as string ?? "")!=model || ContinueUntilComplete.IsChecked!=false) throw new IOException("Unexpected model or UI state");
        var sw = Stopwatch.StartNew();
        StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        while(sw.Elapsed.TotalSeconds<22 && !desk.State.Tasks.Any(t=>t.Status=="완료")) await Task.Delay(50);
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var reply = ConversationEntries().FirstOrDefault(e=>e.Kind=="에이전트" && e.Text.Contains("LOCAL_WPF_5080"));
        var usage=desk.State.Usage.Where(u=>u.Source=="company-api-response").ToList();
        var approved=desk.State.Tasks.SingleOrDefault()?.Status=="완료" && reply!=null && desk.Processes.Count==0 && usage.Count==1 && usage[0].AdvertisedTools==0 && usage[0].Deployment==model;
        File.WriteAllText(Path.Combine(data,"wpf.json"),JsonSerializer.Serialize(new{approved,status=desk.State.Tasks.SingleOrDefault()?.Status,answer=reply?.Text,elapsed=sw.ElapsedMilliseconds,usage,processes=desk.Processes.Count}));
        if(!approved) throw new IOException("Expected a single local, visible ordinary reply without tools.");
    }
}
#endif
