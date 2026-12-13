using System.IO;
using System.Reflection;
using Hermes.Core;

namespace Hermes.Desktop;
public partial class MainWindow
{
    internal void RunConversationModelPinChecks(string data)
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new IOException(name); checks.Add(name); }
        var root = Path.Combine(data, "owned-project");
        Directory.CreateDirectory(root);
        var project = desk.Register(root);
        var local = new ModelConnection { Alias = "Qwen4_5080", Settings = new() { Deployment = "fixture-local", Endpoint = "http://localhost:8080", Authentication = ProviderAuth.None } };
        desk.State.ModelConnections.Add(local);
        desk.State.Provider = new() { Mode = ConnectionMode.ExistingChatGptCli, OAuthAccountId = "fixture-account", Deployment = "fixture-gpt" };
        var setCatalog = typeof(DeskController).GetMethod("SetChatGptPlanCatalog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        setCatalog.Invoke(desk, new object[] { new[] { new ChatGptModel("fixture-gpt", "Official GPT", new[] { "low", "high" }), new ChatGptModel("other-gpt", "Other GPT") } });
        var official = desk.NewTask(project, "GPT chat");
        var custom = desk.NewTask(project, "Qwen chat");
        var activeProvider = desk.State.Provider;
        SelectTask(official);
        Model.SelectedItem = "Other GPT"; Model.SelectedItem = "Official GPT"; Effort.SelectedItem = "low";
        Check(official.ComposerModel == new ConversationModelPin("chatgpt", "fixture-account", "fixture-gpt") && official.ComposerEffort == "low", "official pin saves account, exact slug and effort");
        SelectTask(custom);
        var localChoice = desk.RegisteredModelChoice(local);
        Model.SelectedItem = localChoice;
        Check(custom.ComposerModel == new ConversationModelPin("registered", local.Id, "fixture-local"), "registered pin saves exact connection id and deployment");
        SelectTask(official);
        Check(Equals(Model.SelectedItem, "Official GPT") && Equals(Effort.SelectedItem, "low"), "official chat restores picker and effort");
        SelectTask(custom);
        Check(Equals(Model.SelectedItem, localChoice) && ReferenceEquals(activeProvider, desk.State.Provider), "switching tabs does not change active provider");
        official.Status = "실행 중"; desk.Save();
        Check(!CanSubmit() && ReferenceEquals(activeProvider, desk.State.Provider), "different provider blocked while another chat runs, without mutation");
        official.Status = "완료"; desk.Save();
        Check(CanSubmit(), "bound local chat send re-enabled when current provider is idle");
        var reload = desk.Store.Load();
        Check(reload.Tasks.Single(t => t.Id == custom.Id).ComposerModel == custom.ComposerModel &&
            reload.Tasks.Single(t => t.Id == official.Id).ComposerEffort == "low", "persisted pins and effort reload from disk");
        desk.State.ModelConnections.Remove(local); desk.Save();
        Check(Model.SelectedItem == null && !CanSubmit() && custom.ComposerModel != null, "missing registered binding never falls back or silently clears pin");
        SelectTask(official);
        desk.State.Provider.OAuthAccountId = "different-account"; desk.Save();
        Check(Model.SelectedItem == null && !CanSubmit(), "different signed-in GPT account never receives pinned request");
        File.WriteAllLines(Path.Combine(data, "conversation-model-pin.txt"), checks);
    }
}
