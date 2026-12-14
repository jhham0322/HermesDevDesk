using System.Collections.Concurrent;
using System.Text.Json;
using Hermes.Core;

internal static class CompactRestartTests
{
    internal static async Task Run(string root, string exe, bool contextOverflow = false, bool automatic = false, bool proactive = false)
    {
        const string original = "SCOPE_FIXTURE: write FIRST_OK to first.txt once, then SECOND_OK to second.txt once.";
        const string model = "resume-model";
        const string oldLog = "HISTORICAL_OUTPUT_MUST_NOT_REPLAY";
        string first = Path.Combine(root, "first.txt"), second = Path.Combine(root, "second.txt");
        int requests = 0, checkpointBytes = 0;
        string resumeInput = "", firstProof = "";
        static void Check(bool success, string label)
        {
            if (!success) throw new IOException(label);
            Console.WriteLine("PASS: " + label);
        }
        static object Item(string id, string marker, params string[] deps) => new
        {
            id, title = "Create " + id, kind = "artifact", acceptance = "Contains " + marker,
            dependsOn = deps, artifacts = new[] {new {path = id + ".txt", contains = marker}}
        };
        static object Write(string id, string marker) => new
        {
            purpose = "Write exactly one fixture line to " + id,
            operationId = "write-" + id,
            command = $"Add-Content -LiteralPath './{id}.txt' -Value '{marker}'; Write-Output '{(id == "first" ? oldLog : marker)}'"
        };
        await using var server = new LoopbackHttp(async (request, stream, ct) =>
        {
            int n = Interlocked.Increment(ref requests);
            using var document = JsonDocument.Parse(request.Body);
            var body = document.RootElement;
            if (n == 5)
            {
                resumeInput = string.Join("\n", body.GetProperty("messages").EnumerateArray().Select(x => x.Text("content")));
                checkpointBytes = System.Text.Encoding.UTF8.GetByteCount(resumeInput);
            }
            object? args = n switch
            {
                1 => new {action="plan",items=new[] {Item("first","FIRST_OK"),Item("second","SECOND_OK","first")}},
                2 => Write("first","FIRST_OK"),
                3 => new {action="verify_item",itemId="first",verification="The first fixture actually contains FIRST_OK."},
                5 => Write("second","SECOND_OK"),
                6 => new {action="verify_item",itemId="second",verification="The second fixture actually contains SECOND_OK."},
                _ => null
            };
            Console.WriteLine($"fixture {n}");
            object reply;
            if (args == null)
                reply = new { id="resume-"+n, model, choices=new[] {new {message=new {role="assistant",
                    content=n == 4 ? "First verified, second remains." : "Both outputs verified."}, finish_reason="stop"}}};
            else
            {
                var suffix = n is 2 or 5 ? "hermes_command" : "hermes_task";
                var name = body.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("function").Text("name"))
                    .Single(x => x.EndsWith(suffix,StringComparison.Ordinal));
                reply = new { id="resume-"+n, model, choices=new[] {new {message=new { role="assistant",
                    tool_calls=new[] {new {id="call-"+n,type="function",function=new {name,arguments=JsonSerializer.Serialize(args)}}}},
                    finish_reason="tool_calls"}}};
            }
            await LoopbackHttp.Reply(stream,200,"application/json",JsonSerializer.Serialize(reply),ct);
        });
        var dispatch = new ConcurrentQueue<Action>();
        async Task Until(DeskController desk, string state)
        {
            var deadline = DateTime.UtcNow.AddSeconds(50);
            while (DateTime.UtcNow < deadline)
            {
                if (desk.Processes.Single().State == state) return;
                if (!desk.Processes.Single().Active) break;
                if (dispatch.TryDequeue(out var job)) job(); else await Task.Delay(15);
            }
            var p = desk.Processes.Single();
            throw new IOException($"expected {state}, actual {p.State}, req {requests}, rejected {p.ValidationRejections}, commands {p.CommandDispatches}, items " +
                string.Join(",",p.Items.Select(i=>i.Id+":"+i.State)));
        }

        var data=Path.Combine(root,"state");
        string taskId, processId, thread;
        await using (var desk = new DeskController(data,dispatch.Enqueue,true))
        {
            desk.SaveModelConnection(new(){Endpoint=server.BaseUri.AbsoluteUri+"v1/chat/completions",Deployment=model,
                Protocol=ProviderProtocol.GatewayChatCompletions,UseAdvancedSettings=true},"SYNTHETIC_COMPACT_FIXTURE_TOKEN");
            var project=desk.Register(root);
            project.BrowserEnabled=project.ComputerEnabled=project.LocalMcpEnabled=false;
            await desk.ConnectAsync(exe,root);
            var task=desk.NewTask(project,"Restart graph");
            await desk.StartAsync(task,original,model,true,continueUntilComplete:true,requirePlan:true);
            await Until(desk,"다음 실행 대기");
            var p=desk.Processes.Single();
            Check(p.Items.Count==2 && p.Items[0].State=="verified" && p.Items[1].State=="pending" &&
                !File.Exists(second) && File.ReadAllLines(first).SequenceEqual(["FIRST_OK"]), "Only first actual write was verified before close");
            firstProof=p.Items[0].ArtifactDigest;
            taskId=task.Id;processId=p.Id;thread=task.ThreadId!;
            desk.State.Desktop.Drafts[task.Id]="draft-keep";
            task.Transcript.Add(new("긴 기록",oldLog+new string('X',85000),DateTime.UtcNow));
            desk.Save();
        }
        dispatch.Clear();
        await using (var desk=new DeskController(data,dispatch.Enqueue,true))
        {
            var p=desk.Processes.Single();
            var task=desk.State.Tasks.Single(t=>t.Id==taskId);
            if (contextOverflow) await desk.ConnectLocalEngineForCompactResumeAsync(task, exe);
            else await desk.ConnectAsync(exe,root);
            while (dispatch.TryDequeue(out var action)) action();
            Check(requests==4 && p.Id==processId && task.ThreadId==thread && (p.State=="재개 대기" || (contextOverflow && desk.HasCompactResume(task))) &&
                p.Items[0].ArtifactDigest==firstProof && desk.State.Desktop.Drafts[taskId]=="draft-keep",
                "StateStore reopen and reconnect retain task, proof and draft without automatic dispatch");
            Task Resume(bool work=true) => desk.StartAsync(task,"계속해",model,true,continueUntilComplete:work,requirePlan:work,textOnly:!work);
            async Task Reject(string expected, bool work=true)
            {
                try { await Resume(work); throw new IOException("unexpected admission "+expected); }
                catch(HermesException ex)
                {
                    Check(ex.Message.Contains(expected) && requests==4 && p.Id==processId && !p.Active &&
                        !File.Exists(second) && task.ThreadId==thread, "blocked before model call: "+expected);
                }
            }
            Check(desk.CompactResumeBlockReason(task) == null, "one-click preflight accepts the saved valid checkpoint");
            var expectedPath = p.Items[1].Artifacts[0].Path;
            p.Items[1].Artifacts[0].Path = "src/";
            Check(desk.CompactResumeBlockReason(task)?.Contains("작업표") == true &&
                p.Items[1].Artifacts[0].Path == "src/" && requests == 4,
                "legacy plan with directory is diagnosed read-only without a provider request");
            p.Items[1].Artifacts[0].Path = expectedPath;
            p.Operations.Add(new OperationReceipt { State="completed", ItemId=p.Items[1].Id });
            Check(desk.CompactResumeBlockReason(task)?.Contains("완료가 검증되지 않은") == true && requests == 4,
                "one-click preflight does not replay an unverified earlier operation");
            p.Operations.RemoveAt(p.Operations.Count-1);
            await Reject("작업 모드",false);
            task.ProviderFingerprint+="other";await Reject("프로젝트·모델");task.ProviderFingerprint=desk.State.Provider.Fingerprint;
            var connectionId=task.ModelConnectionId;
            task.ModelConnectionId=null;await Reject("프로젝트·모델");task.ModelConnectionId=connectionId;
            var project=desk.State.Projects.Single(x=>x.Id==task.ProjectId);
            project.BrowserEnabled=true;await Reject("프로젝트·모델");project.BrowserEnabled=false;
            var dupe=new TaskProcess {TaskId=taskId,RequirePlan=true,ContinuationEnabled=true,State="재개 대기"};
            desk.State.Processes.Add(dupe); await Reject("하나로");desk.State.Processes.Remove(dupe);
            p.BlockKind="approval";await Reject("승인");p.BlockKind="";
            p.PausedForBudget=true;await Reject("예산");
            p.PausedForBudget=false;
            var unknown=new OperationReceipt {State="unknown",ItemId="second"};
            p.Operations.Add(unknown);await Reject("다시 실행");p.Operations.Remove(unknown);
            File.WriteAllText(first,"FIRST_OK changed\n");await Reject("근거가 달라졌습니다");
            File.WriteAllLines(first,["FIRST_OK"]);
            if (automatic)
            {
                task.Status=p.State="실행 중"; task.TurnId="fixture-tail";
                if (proactive)
                {
                    desk.Handle(new("thread/tokenUsage/updated",JsonSerializer.SerializeToElement(new
                    {threadId=task.ThreadId,turnId=task.TurnId,tokenUsage=new{modelContextWindow=65536,last=new{totalTokens=55000}}})));
                }
                var terminal=JsonSerializer.SerializeToElement(new{threadId=task.ThreadId,turn=new
                {id=task.TurnId,status=proactive?"completed":"failed",error=proactive?null:new{message="request exceeds the context window"}}});
                desk.Handle(new("turn/completed",terminal));
                desk.Handle(new("turn/completed",terminal));
                Check(desk.HasCompactResume(task) && requests==4,"context pressure or exhaustion persisted before fresh admission");
                var deadline=DateTime.UtcNow.AddSeconds(10);
                while (!p.Active && DateTime.UtcNow < deadline)
                { if(dispatch.TryDequeue(out var action)) action(); else await Task.Delay(10); }
                Check(p.Active && p.LastAutoCompactionVerified==1,"same checkpoint claimed automatically once");
            }
            else if (contextOverflow)
            {
                p.BlockKind="response_context_limit"; p.State="대화 길이 한도"; task.Status=p.State; desk.Save();
                Check(desk.HasCompactResume(task), "existing overflow checkpoint exposes same-room resume");
                var older = new TaskProcess { TaskId=task.Id, ThreadId="stale-engine-thread", RequirePlan=true, ContinuationEnabled=true, State=p.State, BlockKind=p.BlockKind };
                desk.State.Processes.Insert(0,older);
                await desk.ResumeCompactAsync(task);
                desk.State.Processes.Remove(older); desk.Save();
            }
            else await Resume();
            await Until(desk,"완료");
            Check(!desk.HasCompactResume(task), "resume is hidden after verified completion");
            Check(requests==7 && task.ThreadId!=thread && p.ThreadId==task.ThreadId && p.Id==processId &&
                task.Status=="완료" && p.Requirements.Count==1 && p.Items.All(i=>i.State=="verified") &&
                p.Items[0].ArtifactDigest==firstProof && p.Items[1].ArtifactDigest==WorkQueue.CheckArtifacts(root,p.Items[1]) &&
                p.CommandDispatches==2 && p.Operations.Count==2 && File.ReadAllLines(first).SequenceEqual(["FIRST_OK"]) &&
                File.ReadAllLines(second).SequenceEqual(["SECOND_OK"]), "Same logical TODO, two proofs, one actual command per item, new model context");
            Check(resumeInput.Contains("work_checkpoint_v2") && resumeInput.Contains(original) && resumeInput.Contains(firstProof) &&
                resumeInput.Contains("nextAction") && resumeInput.Contains("second") &&
                !resumeInput.Contains(oldLog) && checkpointBytes<40000 && task.Transcript.Any(e=>e.Text.Contains(oldLog)),
                $"Actual resume input {checkpointBytes} B includes scope, first artifact proof, next TODO and no previous raw logs");
        }
        var final=new StateStore(data).Load();
        Check(final.Processes.Single().Id==processId && final.Processes.Single().State=="완료" &&
            final.Tasks.Single(t=>t.Id==taskId).Status=="완료", "Final host-proven completion persists on second restart");
    }
}
