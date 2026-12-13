using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Hermes.Core;

internal static class DispatchFeedbackTests
{
    internal static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var rpc = new AppServerClient();
        await rpc.ConnectAsync(Environment.ProcessPath!,root,Path.Combine(root,"empty-home"));
        await using var desk = new DeskController(Path.Combine(root,"state"));
        typeof(DeskController).GetProperty("Engine")!.SetValue(desk,rpc);
        var task = desk.NewTask(desk.Register(root),"Synthetic tool dispatch");
        task.ThreadId="dispatch"; task.TurnId="turn"; task.Status="실행 중"; task.ThreadLearningVersion=2;
        var p = desk.BeginProcess(task,"Read, edit and test the owned example",true);
        var execute = typeof(DeskController).GetMethod("RunLearnedCommand",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var n = 0; var rejected=0;
        void Check(bool ok,string label) { if(!ok) throw new IOException(label); Console.WriteLine("PASS: "+label); }
        async Task<string> Call(object arguments, string? code=null, string tool="hermes_task")
        {
            var input = JsonSerializer.SerializeToElement(arguments);
            try
            {
                var text = tool=="hermes_task" ? desk.DecideProcess(task,input,task.TurnId!)
                    : await (Task<string>)execute.Invoke(desk,[task,rpc,input,"event-"+(++n),task.TurnId])!;
                Check(code==null,"successful "+tool+"; no rejection expected, got: "+(code??"none"));
                return text;
            }
            catch (DispatchRejection ex) when(code!=null)
            {
                var text=ex.Reply(p);
                Check(JsonSerializer.Deserialize<JsonElement>(text).Text("code")==code,code+" rejected before execution");
                rejected++;
                return text;
            }
        }
        Task<string> Command(string operation, string? code=null, string? key=null, int timeoutMs=90000) =>
            Call(new{command="SYNTHETIC_FIXTURE:"+operation,purpose="owned "+operation,operationId=key??operation,timeoutMs},code,"hermes_command");
        static long Evidence(string result) => long.Parse(result.Split(';')[0].Split('=')[1]);
        object Verify(string itemId,long evidenceId) => new{action="verify_item",itemId,evidenceId,verification="Checked the observed output",startNext=true};
        const string failedTest = "python -B -m unittest -q test_arithmetic";
        const string failureText = "AssertionError: -1 != 5\nFAILED (failures=1)";
        const string mutation = "Set-Content -LiteralPath 'arithmetic.py' -Encoding utf8 -Value 'return a+b'";
        var source = Path.Combine(root,"arithmetic.py");
        File.WriteAllText(source,"return a-b");
        var guard = TestRecheck.Failed(failedTest, failedTest, 1, failureText)!;
        Check(guard != null && TestRecheck.Failed(failedTest, failedTest, 124, failureText)==null &&
            TestRecheck.Failed(failedTest, failedTest, 1, "Permission denied\n"+failureText)==null &&
            TestRecheck.Failed(failedTest+"; other",failedTest,1,failureText)==null,"timeout, permission and unrelated commands retain guard");
        var before = guard!.BeforeWrite(root,root,mutation);
        Check(before!=null && guard.BeforeWrite(root,root,mutation.Replace("arithmetic","other"))==null &&
            guard.AfterWrite(root,root,before,true)==null,"unrelated and unchanged writes do not clear recheck guard");
        File.WriteAllText(source,"return a+b");
        var changed = guard.AfterWrite(root,root,before,true);
        Check(changed?.CanRetest(root,root,failedTest)==true && !changed.CanRetest(root,root,"unrelated") &&
            guard.AfterWrite(root,root,before,false)==null,"only a successful measured revision enables the same assertion test");
        File.WriteAllText(source,"return a-b");
        Check(!changed!.CanRetest(root,root,failedTest),"reverted content invalidates the fresh verification");
        var clock = Stopwatch.StartNew();
        await Command("read","plan_required");
        await Call(new{action="plan",items=new[]{new{id="read",title="read",kind="evidence",acceptance="Output"}}},"invalid_plan");
        await Call(new{action="plan",items=new[]{new{id="edit",title="edit",kind="artifact",acceptance="File",artifacts=new[]{new{path=Path.Combine(root,"Program.cs")}}}}},"artifact_path");
        Check(p.Items.Count==0 && p.Operations.Count==0,"invalid plans do not mutate the queue");
        var plan = new{action="plan",items=new object[]{
            new{id="read",title="Read",kind="evidence",acceptance="Original source",expectedOutput="FIXTURE_RESULT"},
            new{id="edit",title="Edit",kind="artifact",acceptance="Updated source",artifacts=new[]{new{path="Program.cs",contains="PASS_42"}},dependsOn=new[]{"read"}},
            new{id="test",title="Test",kind="evidence",acceptance="Built app result",expectedOutput="FIXTURE_RESULT",dependsOn=new[]{"edit"}}
        }};
        var page = await Call(plan);
        var shortPage = await Call(new{action="status"});
        Check(shortPage.Contains("unchanged") && shortPage.Length<page.Length && await Call(new{action="status",offset=0})==page,"duplicate status compacted, explicit refresh preserved");
        Check((await Call(new{action="start_item",itemId="test"})).StartsWith("작업 대기") && p.Items.Last().State=="pending","dependency waits are not execution failures");
        await Command("read","timeout_range",timeoutMs:999);
        await Call(Verify("read",0),"invalid_evidence");
        var read = await Command("read");
        Check(read.Contains("FIXTURE_RESULT") && (await Command("read")).Contains(read.Split('\n')[0]),"read and duplicate receipt");
        await Command("edit","operation_conflict","read");
        await Call(Verify("read",Evidence(read)));
        var edit = await Command("edit");
        File.WriteAllText(Path.Combine(root,"Program.cs"), "PASS_42");
        await Call(Verify("edit",Evidence(edit)));
        var failure = await Call(new{command="FIXTURE_NONZERO",purpose="owned failing check",operationId="fail"},null,"hermes_command");
        Check(failure.Contains("exit=7") && task.Transcript.Any(t=>t.Kind=="명령 결과" && t.Stage=="에러원인"),"nonzero engine reply remains actionable");
        await Call(Verify("test",Evidence(failure)),"invalid_evidence");
        await Call(Verify("test",Evidence(read)),"invalid_evidence");
        var test = await Command("test");
        Check(test.Contains("FIXTURE_RESULT") && test.Contains("exit=0"),"loopback test evidence accepted");
        var passed = clock.ElapsedMilliseconds;
        var final = await Call(Verify("test",Evidence(test)));
        Check(final.Contains("final answer") && WorkQueue.AllVerified(p),"proof closes queue without another check");
        var proof = clock.ElapsedMilliseconds;
        Check((await Call(Verify("test",Evidence(test)))).Contains("final answer"),"duplicate verify reuses terminal result");
        await Command("test","already_verified");
        await Call(plan,"already_verified");
        var observed = (await rpc.RequestAsync("fixture/stats",new{})).GetProperty("commands").GetInt32();
        Check(observed==4 && p.CommandDispatches==observed && p.ToolCalls==observed && p.CommandCacheHits==1 && rejected==10,"request, rejection, cache and actual command counters agree");
        var finish = typeof(DeskController).GetMethod("FinishLoopTurn",BindingFlags.NonPublic|BindingFlags.Instance)!;
        finish.Invoke(desk,[task,JsonSerializer.SerializeToElement(new{id="turn",status="completed"})]);
        Check(task.Status=="완료" && !p.Active,"terminal turn ends without continuation");
        var postPass = clock.ElapsedMilliseconds - passed;
        task.TurnId="lookup"; task.Status="실행 중";
        var lookup = desk.BeginProcess(task,"Read the owned example",true);
        await Call(new{action="plan",items=new[]{new{id="lookup",kind="answer",title="Read known file",acceptance="Report actual content"}}});
        await Call(new{action="read_request",requestId="initial",offset="oops"},"request_offset");
        await Call(new{action="typo"},"invalid_action");
        await Call(new{command="SYNTHETIC_FIXTURE:read",purpose="owned read",cwd=false},"invalid_argument_type","hermes_command");
        await Call(new{action="complete"},"verification_required");
        Check(lookup.CommandDispatches==0,"malformed arguments and missing execution do not advance an answer");
        await Command("read");
        var request = await Call(new{action="complete"});
        Check(request.Contains("answer_pending") && lookup.Items.Single().State=="running" && lookup.Decision==null &&
            !WorkQueue.AllVerified(lookup),"an answer intent is not verification");
        lookup.BlockKind="approval";
        await Call(new{action="complete"},"verification_required");
        lookup.BlockKind="";
        task.Transcript.Add(new TranscriptEntry("에이전트","Read result delivered from local file",DateTime.UtcNow) { Stage="완료",TurnId="lookup" });
        finish.Invoke(desk,[task,JsonSerializer.SerializeToElement(new{id="lookup",status="completed"})]);
        Check(task.Status=="완료" && !lookup.Active && WorkQueue.AllVerified(lookup) && lookup.CommandDispatches==1,
            "final text required and sufficient for answer after a single read");
        task.TurnId="handover"; task.Status="실행 중";
        var handover = desk.BeginProcess(task,"Report one result then check the next",true);
        await Call(new{action="plan",items=new object[]{
            new{id="details",title="Report input",kind="answer",acceptance="Deliver actual result"},
            new{id="next",title="Check output",kind="evidence",expectedOutput="FIXTURE_RESULT",acceptance="Observed output",dependsOn=new[]{"details"}}
        }});
        var details = await Command("read");
        Check(details.Contains("itemId=details") && details.Contains("startNext=true") && !details.Contains("deliver the final answer"),
            "intermediate answer carries handoff instructions, not a terminal hint");
        var needsDelivery = await Call(Verify("details",Evidence(details)),"answer_required");
        Check(needsDelivery.Contains("deliver_progress_then_verify") && handover.Items.Last().State=="pending",
            "intermediate answer still requires a delivered message");
        task.Transcript.Add(new TranscriptEntry("에이전트","Observed input: FIXTURE_RESULT",DateTime.UtcNow) { Stage="중간보고",TurnId="handover" });
        await Call(Verify("details",Evidence(details)));
        Check(handover.Items.First().State=="verified" && handover.Items.Last().State=="running","only after delivery, advance to subsequent check");
        var nextCheck = await Command("next");
        await Call(Verify("next",Evidence(nextCheck)));
        finish.Invoke(desk,[task,JsonSerializer.SerializeToElement(new{id="handover",status="completed"})]);
        Check(task.Status=="완료" && !handover.Active && WorkQueue.AllVerified(handover) && handover.CommandDispatches==2,
            "multi-deliverable flow closes without any extra dispatch");
        task.TurnId="boundary"; task.Status="실행 중";
        var invalid = desk.BeginProcess(task,"Confirm invalid input is blocked",true);
        await Call(new{action="plan",items=new[]{new{id="guard",kind="answer",title="Check path",acceptance="Report blocker"}}});
        await Call(new{command="SYNTHETIC_FIXTURE:read",purpose="test preflight",inputFiles=new[]{"../synthetic-not-probed.txt"}},
            "project_boundary","hermes_command");
        await Command("read","project_boundary");
        await Call(new{action="verify_item",itemId="guard",verification="Claimed invalid proof"},"project_boundary");
        task.Transcript.Add(new TranscriptEntry("에이전트","Path rejected, nothing ran.",DateTime.UtcNow) { Stage="완료",TurnId="boundary" });
        finish.Invoke(desk,[task,JsonSerializer.SerializeToElement(new{id="boundary",status="completed"})]);
        Check(invalid.CommandDispatches==0 && invalid.Operations.Count==0 && !invalid.Active && invalid.BlockKind=="project_boundary" &&
            invalid.Items.Single().State!="verified" && !WorkQueue.AllVerified(invalid) && invalid.Decision==null &&
            task.Status=="프로젝트 경로 확인 필요", "project boundary cannot be dropped, retried, or converted to successful evidence");
        Console.WriteLine(JsonSerializer.Serialize(new{elapsedMs=clock.ElapsedMilliseconds,passedMs=passed,proofMs=proof,postPassMs=postPass,lookupDispatches=lookup.CommandDispatches,handoverDispatches=handover.CommandDispatches,
            p.CommandDispatches,p.CommandCacheHits,p.StatusRequests,p.CompactStatusReplies,rejected,observed,nonzero=1}));
    }
}