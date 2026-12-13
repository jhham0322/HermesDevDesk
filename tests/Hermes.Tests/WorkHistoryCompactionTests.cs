using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hermes.Core;

internal static class WorkHistoryCompactionTests
{
    internal static async Task Run(string root, Action<bool,string> check)
    {
        var prior = new WorkRequirement { Id="r1", Text="Earlier project requirement", Planned=true };
        var latest = new WorkRequirement { Id="r2", Text=new string('한',1800)+" 최신 정확한 요구와 작업 금지 조건", Planned=false };
        var p = new TaskProcess { Goal="Original scope remains exact", Requirements = [prior, latest], BlockKind="review", BudgetReason="Check a pending approval" };
        p.Items.Add(new(){Id="verified-item",State="verified",Verification="Checked exact package digest",EvidenceId=17,ArtifactDigest="ABC"});
        p.Items.Add(new(){Id="next-item",State="pending",DependsOn=["verified-item"],Acceptance="Verify next result"});
        p.Operations.Add(new(){Key="real-receipt",ItemId="verified-item",State="completed",Result=new string('Q',40000),ResultReceived=true,ExitCode=0});
        p.Operations.Add(new(){Key="unknown-unresolved",State="unknown",Result="DO_NOT_TREAT_AS_SUCCESS"});
        var snapshot = WorkQueue.Summary(p);
        p.Checkpoint = snapshot;
        for (var i=0;i<12;i++) p.Checkpoint=WorkQueue.Summary(p);
        check(p.Checkpoint==snapshot && !snapshot.Contains(new string('Q',100)), "twelve new checkpoints do not grow recursively or copy raw operation result");
        var compact=JsonNode.Parse(WorkQueue.ContinuationSummary(p))!.AsObject();
        check(compact["latestUserRequest"]!["Text"]!.GetValue<string>()==latest.Text && compact["originalObjective"]!.GetValue<string>()==p.Goal,"latest exact user request and original objective remain distinct");
        check(compact["verifiedEvidence"]![0]!["EvidenceId"]!.GetValue<int>()==17 && compact["nextAction"]!["Id"]!.GetValue<string>()=="next-item" &&
            compact["blockers"]!["BlockKind"]!.GetValue<string>()=="review" &&
            compact["operationReceipts"]!.AsArray().Any(o=>o!["Key"]!.GetValue<string>()=="unknown-unresolved" && o["State"]!.GetValue<string>()=="unknown"),
            "evidence reference, blockers, unknown receipt and next item remain separate and exact");

        var history=new JsonArray();
        JsonNode Message(string role,string content)=>JsonSerializer.SerializeToNode(new{type="message",role,content=new[]{new{type=role=="assistant"?"output_text":"input_text",text=content}}})!;
        history.Add(Message("developer","TRUSTED POLICY NEVER GRANT EXTRA PERMISSIONS"));
        history.Add(Message("user","OLDER EXACT USER CONSTRAINT"));
        void AddTool(string id,string tool,string action,string output)
        {
            history.Add(JsonSerializer.SerializeToNode(new { type="function_call", name=tool, call_id=id, arguments=JsonSerializer.Serialize(new { action }) }));
            history.Add(JsonSerializer.SerializeToNode(new { type="function_call_output", call_id=id, output }));
        }
        var verbose = string.Concat(Enumerable.Repeat("Previously observed synthetic diagnostic tool report on a long project. ",200));
        for(var i=0;i<20;i++) AddTool("status-"+i,"hermes_task","status",verbose);
        AddTool("cmd-unchanged","hermes_command","execute",verbose);
        AddTool("approval-keep","hermes_task","confirm","EXPLICIT APPROVAL NOT RECORDED");
        history.Add(Message("user","LATEST EXACT USER REQUEST DO NOT EXECUTE WHILE WAITING"));
        AddTool("status-current","hermes_task","status",verbose);
        var request=new JsonObject { ["input"]=history,["model"]="fixture",["instructions"]="SYSTEM INSTRUCTIONS STAY EXACT",["tools"]=JsonNode.Parse("""[{"type":"function","name":"hermes_task","parameters":{"properties":{"action":{"enum":["plan","status","start_item","verify_item","read_request","blocked"]}}}},{"type":"function","name":"hermes_command","parameters":{}}]""") };
        var before=request.ToJsonString();
        var reduced=WorkHistoryCompaction.DeduplicateReadOnlyHistory(request);
        var after=reduced.ToJsonString();
        check(Encoding.UTF8.GetByteCount(after)*3<Encoding.UTF8.GetByteCount(before) && request.ToJsonString()==before,"realistic old repeating tool logs reduced over two-thirds without altering source");
        var rows=reduced["input"]!.AsArray();
        string Result(string id)=>rows.First(x=>x!["type"]?.GetValue<string>()=="function_call_output" && x["call_id"]?.GetValue<string>()==id)!["output"]!.GetValue<string>();
        check(rows.Count==history.Count && Result("status-0").Contains("status-19") && Result("status-19")==verbose && Result("status-current")==verbose,
            "old results reference one exact retained raw result; latest result, tool role and IDs preserved");
        check(Result("cmd-unchanged")==verbose && Result("approval-keep")=="EXPLICIT APPROVAL NOT RECORDED" &&
            reduced["instructions"]!.GetValue<string>()=="SYSTEM INSTRUCTIONS STAY EXACT" &&
            after.Contains("TRUSTED POLICY NEVER GRANT EXTRA PERMISSIONS") && after.Contains("OLDER EXACT USER CONSTRAINT") &&
            after.Contains("LATEST EXACT USER REQUEST DO NOT EXECUTE WHILE WAITING"), "side effects, approval evidence, roles, instructions and request text unchanged");
        check(WorkHistoryCompaction.DeduplicateReadOnlyHistory(reduced).ToJsonString()==after,"wire compaction is idempotent");

        string? wire=null;
        await using var local=new LoopbackHttp(async (incoming,stream,ct)=>{
            wire=Encoding.UTF8.GetString(incoming.Body);
            var response=incoming.Path.EndsWith("/chat/completions")
                ? """{"id":"fixture","model":"fixture","choices":[{"index":0,"message":{"role":"assistant","content":"MOCK_CHAT_RESPONSE"},"finish_reason":"stop"}]}"""
                : """{"id":"fixture","status":"completed","model":"fixture","output":[]}""";
            await LoopbackHttp.Reply(stream,200,"application/json",response,ct);
        });
        await using var bridge=new CompanyBridge(new(){Endpoint=local.BaseUri.AbsoluteUri+"v1/responses",Deployment="fixture",Protocol=ProviderProtocol.GatewayResponses,Authentication=ProviderAuth.None},new ProtectedKeyStore(Path.Combine(root,"keys")),true);
        using var client=new HttpClient();
        async Task<string> SendAs(string name,bool work,bool textOnly,CompanyBridge? selected=null,bool terminal=false, bool planning=false)
        {
            selected ??= bridge;
            selected.BeginTask(name,"fixture",textOnly,work);
            if (terminal) selected.SetFinalReplyOnly(name,true);
            if (planning) selected.SetPlanOnly(name,true);
            using var http=new HttpRequestMessage(HttpMethod.Post,selected.TaskBaseUri(name).AbsoluteUri.TrimEnd('/')+"/responses")
                {Content=new StringContent(before,Encoding.UTF8,"application/json")};
            http.Headers.Authorization=new AuthenticationHeaderValue("Bearer",selected.Capability);
            using var response=await client.SendAsync(http);
            response.EnsureSuccessStatusCode();
            return wire!;
        }
        var workWire=await SendAs("work",true,false);
        check(workWire.Contains("identical earlier read-only tool result folded") && workWire.Contains("LATEST EXACT USER REQUEST") && Encoding.UTF8.GetByteCount(workWire)*3<Encoding.UTF8.GetByteCount(before),"real work-mode relay sends the compact capped-by-content payload upstream");
        var normalWire=await SendAs("plain",true,true);
        check(!normalWire.Contains("identical earlier read-only tool result folded") && JsonNode.Parse(normalWire)!["tools"]==null,"ordinary chat stays tool-off and does not enable work compaction");
        await using var chatAdapter=new CompanyBridge(new(){Endpoint=local.BaseUri.AbsoluteUri+"v1",Deployment="fixture",Protocol=ProviderProtocol.GatewayChatCompletions,Authentication=ProviderAuth.None},new ProtectedKeyStore(Path.Combine(root,"chat-keys")),true);
        var translated=await SendAs("chat-adapter",true,false,chatAdapter);
        var planner=JsonNode.Parse(await SendAs("planner",true,false,chatAdapter,planning:true))!;
        check(planner["tools"]!.AsArray().Count==1 && planner["tools"]![0]!["function"]!["name"]!.GetValue<string>()=="hermes_task",
            "unplanned structured chat exposes only the queue before execution");
        check(planner["tools"]![0]!["function"]!["parameters"]!["properties"]!["action"]!["enum"]!.ToJsonString()=="[\"plan\",\"read_request\",\"blocked\"]" &&
            JsonNode.Parse(translated)!["tools"]![0]!["function"]!["parameters"]!["properties"]!["action"]!["enum"]!.AsArray().Count==6,
            "before plan, no stale polling or verify action offered; other turns retain catalog");
        var terminal=JsonNode.Parse(await SendAs("terminal",true,false,chatAdapter,true))!;
        var restored=JsonNode.Parse(await SendAs("terminal",true,false,chatAdapter))!;
        check(terminal["tools"]==null && terminal["messages"]!.ToJsonString()==JsonNode.Parse(translated)!["messages"]!.ToJsonString() &&
            restored["tools"]!.AsArray().Count==2,"terminal reply omits tool schemas, preserves history, new request restores tools");
        var messages=JsonNode.Parse(translated)!["messages"]!.AsArray();
        check(messages.Any(m=>m!["role"]!.GetValue<string>()=="tool" && m["tool_call_id"]!.GetValue<string>()=="status-0" &&
                m["content"]!.GetValue<string>().Contains("status-19")) &&
            messages.Any(m=>m!["role"]!.GetValue<string>()=="tool" && m["tool_call_id"]!.GetValue<string>()=="status-current" &&
                m["content"]!.GetValue<string>()==verbose) && translated.Contains("LATEST EXACT USER REQUEST"),
            "Basalt-like Chat Completions adapter preserves paired tool roles, exact latest output and user request");
        Console.WriteLine($"Wire bytes (UTF-8 proxy, not tokenizer): {Encoding.UTF8.GetByteCount(before)} -> {Encoding.UTF8.GetByteCount(workWire)}");
    }
}
