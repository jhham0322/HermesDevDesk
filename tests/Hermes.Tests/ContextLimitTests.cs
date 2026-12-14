using System.Net;
using System.Reflection;
using System.Text.Json;
using Hermes.Core;

internal static class ContextLimitTests
{
    internal static async Task Run(string root, Action<bool,string> check)
    {
        check(DeskController.NearContextLimit(800,1000) && !DeskController.NearContextLimit(799,1000) && !DeskController.NearContextLimit(800,0), "automatic compaction requires real pressure and a known provider window");
        const string provider = "request exceeds the context window: prompt (69920 tokens) + max tokens (8192) exceeds the context (65536)";
        check(ProviderErrors.IsContextLimitMessage(provider) && !ProviderErrors.IsContextLimitMessage("network timeout"),"exact provider input-context failure is recognized, not generic failures");
        var port = new LoopbackHttp(async (request, stream, ct) =>
            await LoopbackHttp.Reply(stream, 400, "application/json", JsonSerializer.Serialize(new { error = new { message = provider } }), ct));
        await using var source = port;
        var data=Path.Combine(root,"owned"); Directory.CreateDirectory(data);
        await using var desk = new DeskController(Path.Combine(data,"state"));
        var task=desk.NewTask(desk.Register(data),"isolated context rejection"); task.ThreadId="fixture-thread"; task.TurnId="first-request";
        var process=desk.BeginProcess(task,"preserve evidence",true);
        process.Items.Add(new(){ Id="explore", State="running"});
        process.Items.Add(new(){ Id="verify-selftest", State="pending", DependsOn=["explore"] });
        var manage=typeof(DeskController).GetMethod("ManageWorkQueue",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var dependency=(string)manage.Invoke(desk,[task,process,JsonSerializer.SerializeToElement(new{action="verify_item",itemId="verify-selftest"})])!;
        check(dependency.StartsWith("작업 대기: explore")&&process.Items[0].State=="running"&&process.Items[1].State=="pending","dependent verification returns normal wait without advancing or bypassing required verification");
        await using var bridge=new CompanyBridge(new(){Endpoint=port.BaseUri.AbsoluteUri+"v1/responses",Deployment="fixture",Protocol=ProviderProtocol.GatewayResponses,Authentication=ProviderAuth.None},new ProtectedKeyStore(Path.Combine(root,"fixture-keys")),true);
        bridge.BeginTask(task.Id,"fixture"); bridge.SetTurn(task.Id,task.TurnId);
        UsageEntry? recorded=null;
        bridge.Usage+=entry=>{recorded=entry;};
        using var client=new HttpClient();
        using var request=new HttpRequestMessage(HttpMethod.Post,bridge.TaskBaseUri(task.Id).AbsoluteUri.TrimEnd('/')+"/responses"){Content=new StringContent("""{"model":"fixture","input":"mock"}""",System.Text.Encoding.UTF8,"application/json")};
        request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",bridge.Capability);
        using var response=await client.SendAsync(request);
        check((int)response.StatusCode==400&&recorded?.FailureKind=="response_context_limit"&&recorded.Requests==1,"loopback provider rejection forwarded once and flagged as context limit");
        desk.ObserveCompanyUsage(recorded!);
        var turn=JsonSerializer.SerializeToElement(new{threadId=task.ThreadId,turn=new{id=task.TurnId,status="failed",error=new{message=provider}}});
        desk.Handle(new("turn/completed",turn));
        check(!process.Active&&process.BlockKind=="response_context_limit"&&task.Status=="대화 길이 한도" && process.Decision==null && process.Items[0].State=="running","blocking context overflow does not enqueue another turn and preserves evidence");
        check(desk.Store.Load().Processes.Single().BlockKind=="response_context_limit","checkpoint saved with explicit context limit");
    }
}
