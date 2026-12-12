using Hermes.Core;

internal static class ProviderStartConfigTests
{
    internal static async Task Run(string root, string executable)
    {
        Directory.CreateDirectory(root);
        const string provider = "openai_chatgpt_plan";
        const string model = "gpt-6.3-astra";
        const string companyPath = "model_providers.hermes_company.base_url";
        await using var desk = new DeskController(Path.Combine(root, "desk"));
        desk.Configure(new ProviderSettings { Mode = ConnectionMode.ExistingChatGptCli, OAuthAccountId = "fixture-account", Endpoint = "", Deployment = model });
        await using var rpc = new AppServerClient();
        await rpc.ConnectAsync(executable, root, Path.Combine(root, "owned-engine"),
            chatGptPlan: new ChatGptLease("fixture-not-an-account-token", DateTimeOffset.UtcNow.AddHours(1), "fixture-account"));
        Dictionary<string, object> BaseConfig() => new() { ["mcp_servers"] = new Dictionary<string, object>(), ["web_search"] = "disabled", ["features.shell_tool"] = false, ["features.unified_exec"] = false };
        var old = BaseConfig();
        old[companyPath] = "http://127.0.0.1";
        try
        {
            await rpc.RequestAsync("thread/start", new { cwd = root, model, modelProvider = provider, approvalPolicy = "never", sandbox = "read-only", config = old });
            throw new IOException("Old 0.8.83 configuration unexpectedly succeeded.");
        }
        catch (EngineRpcException e) when (e.Message.Contains("model_providers.hermes_company: provider name must not be empty", StringComparison.Ordinal))
        {
            Console.WriteLine("PASS 0.8.83 exact configuration failure reproduced using actual bundled Codex.");
        }
        var repaired = desk.ThreadProviderConfig("owned-task", BaseConfig());
        if (repaired.ContainsKey(companyPath) || repaired.Count != 4) throw new IOException("OAuth request leaked a company overlay or lost safety settings.");
        var started = await rpc.RequestAsync("thread/start", new { cwd = root, model, modelProvider = provider, approvalPolicy = "never", sandbox = "read-only", config = repaired });
        if (started.Text("modelProvider") != provider || started.Text("model") != model || started.GetProperty("thread").Text("id").Length == 0)
            throw new IOException("Repaired engine startup did not keep the selected OAuth provider and requested model.");
        Console.WriteLine("PASS repaired OAuth thread/start preserves Astra and provider; no authenticated turn or API call executed.");

        await using var official = new AppServerClient();
        var officialRoot = Path.Combine(root, "official-empty-profile");
        await official.ConnectAsync(executable, root, officialRoot, officialChatGpt: true);
        var officialStart = await official.RequestAsync("thread/start", new { cwd = root, model, modelProvider = "openai", approvalPolicy = "never", sandbox = "read-only", config = repaired });
        if (officialStart.Text("modelProvider") != "openai" || officialStart.GetProperty("thread").Text("id").Length == 0)
            throw new IOException("Built-in OpenAI provider startup was not retained.");
        Console.WriteLine("PASS official Codex provider thread/start with empty isolated credential profile; no turn.");

        await using var company = new AppServerClient();
        var companyBase = new Uri("http://127.0.0.1:1/v1");
        await company.ConnectAsync(executable, root, Path.Combine(root, "owned-company"), companyBridge: companyBase,
            bridgeKey: "owned-fixture-key", deployment: "owned-fixture-model");
        var companyConfig = BaseConfig();
        companyConfig[companyPath] = "http://127.0.0.1:1/owned-task/v1";
        var companyStart = await company.RequestAsync("thread/start", new { cwd = root, model = "owned-fixture-model", modelProvider = "hermes_company", approvalPolicy = "never", sandbox = "read-only", config = companyConfig });
        if (companyStart.Text("modelProvider") != "hermes_company" || companyStart.GetProperty("thread").Text("id").Length == 0)
            throw new IOException("Company provider override no longer works with its configured name.");
        Console.WriteLine("PASS company config still accepts task-scoped loopback URL when its provider is declared; no turn.");
    }
}
