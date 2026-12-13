using Hermes.Core;
using System.Text.Json;
internal static class TerminalChecks
{
    internal static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var rpc = new AppServerClient();
        await rpc.ConnectAsync(Environment.ProcessPath!,root,Path.Combine(root,"empty-home"));
        var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        await using var desk = new DeskController(Path.Combine(root,"state"), queue.Enqueue);
        async Task Pump(int milliseconds)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                while(queue.TryDequeue(out var callback)) callback();
                await Task.Delay(20);
            } while (sw.ElapsedMilliseconds < milliseconds);
        }
        static void Check(bool value, string label)
        {
            if (!value) throw new IOException(label);
            Console.WriteLine("PASS: " + label);
        }
        typeof(DeskController).GetProperty("Engine")!.SetValue(desk,rpc);
        var project = desk.Register(root);
        WorkItem Start(string id)
        {
            var t=desk.NewTask(project,id);
            t.ThreadId=id;t.Status="실행 중";t.TurnId="turn-"+id;
            desk.State.Desktop.Drafts[t.Id]="테스트 초안";
            return t;
        }
        void End(WorkItem t,string status) => desk.Handle(new("turn/completed", JsonSerializer.SerializeToElement(new{threadId=t.ThreadId,turn=new{id=t.TurnId,status}})));
        void Answer(WorkItem t) => desk.Handle(new("item/completed", JsonSerializer.SerializeToElement(new{threadId=t.ThreadId,turnId=t.TurnId,item=new{id="item",type="agentMessage",text="정상 응답",phase="final_answer"}})));
        var a=Start("interrupt");var p=desk.BeginProcess(a,"test",true);p.ThreadId=a.ThreadId!;
        p.Items.Add(new QueuedWork{Id="checked",State="verified",EvidenceId=27,ArtifactDigest="verified-fixture"});
        p.Items.Add(new QueuedWork{Id="next",State="pending"});
        p.Operations.Add(new OperationReceipt{Key="event/pending",ItemId="next",State="unknown"});
        await desk.StopAsync(a);await desk.StopAsync(a);
        var snapshotPath=Path.Combine(root,"reopen");
        var stoppedBeforeAck=desk.Store.Load();
        Check(stoppedBeforeAck.Tasks.Single(t=>t.Id==a.Id).Status=="종료 확인 필요" &&
            stoppedBeforeAck.Processes.Single(x=>x.Id==p.Id).UserStopped,
            "pre-deadline hard restart never replays an interrupt in flight");
        var b=Start("reply");Answer(b);
        desk.Save();
        var finalBeforeAck=desk.Store.Load();
        Check(finalBeforeAck.Tasks.Single(t=>t.Id==b.Id).Status=="완료 확인 필요", "restart with final text but no receipt is not success");
        var c=Start("normal");Answer(c);End(c,"completed");
        var d=Start("ack");var pd=desk.BeginProcess(d,"test",true);pd.ThreadId=d.ThreadId!;await desk.StopAsync(d);
        var e=Start("done");Answer(e);
        var f=Start("wrong");Answer(f);
        var g=Start("still-working");
        var h=Start("normal-interrupt");await desk.StopAsync(h);End(h,"interrupted");
        var i=Start("missing-proof");var pi=desk.BeginProcess(i,"test",true);pi.ThreadId=i.ThreadId!;Answer(i);
        var j=Start("failed-stop");await desk.StopAsync(j);
        Check(c.Status=="완료" && h.Status=="중단됨", "normal events settle immediately");
        await Pump(9400);
        Check(a.Status=="종료 확인 필요" && p.State==a.Status && !p.Active && !DeskController.IsRunning(a) &&
            p.UserStopped && a.TurnId=="turn-interrupt", "ACK alone does not confirm stop; no endless interrupt wait");
        Check(j.Status=="종료 확인 필요", "rejected interrupt remains unresolved, never marked stopped");
        Check(d.Status=="중단됨" && pd.State=="종료됨" && d.TurnId==null, "metadata-only interrupted turn reconciled");
        Check(b.Status=="실행 중" && g.Status=="실행 중", "normal response deadline independent of cancel");
        var saved=desk.Store.Load();
        new StateStore(snapshotPath).Save(saved);
        await using (var reopened=new DeskController(snapshotPath))
        {
            var prior=reopened.State.Processes.Single(x=>x.Id==p.Id);
            var chat=reopened.State.Tasks.Single(t=>t.Id==a.Id);
            Check(prior.Items[0] is {State:"verified",EvidenceId:27,ArtifactDigest:"verified-fixture"} &&
                prior.Items[1].State=="pending" && prior.Operations.Single().NeedsReview && !prior.Active &&
                chat.TurnId=="turn-interrupt" && reopened.State.Desktop.Drafts[chat.Id]=="테스트 초안",
                "independent reopen preserves verified evidence, pending stage, draft, unknown mutation");
            try { await reopened.ResumeSavedProcessAsync(prior.Id,true); throw new IOException("unknown execution replay"); }
            catch (HermesException ex) { Check(ex.Message.Contains("체크포인트"), "reopened checkpoint guarded"); }
        }
        Check(saved.Tasks.Single(t=>t.Id==a.Id).Status==a.Status && saved.Desktop.Drafts[a.Id]=="테스트 초안" &&
            saved.Processes.Single(x=>x.Id==p.Id).State==a.Status,"restart preserves draft and unresolved checkpoint");
        try { await desk.ResumeSavedProcessAsync(p.Id,true); throw new Exception("unexpected resume"); }
        catch (HermesException ex) { Check(ex.Message.Contains("체크포인트"), "uncertain stop cannot replay even after manual resume"); }
        desk.Handle(new("turn/completed",JsonSerializer.SerializeToElement(new{threadId=a.ThreadId,turn=new{id="other",status="completed"}})));
        Check(a.Status=="종료 확인 필요", "wrong turn cannot clear pending stop");
        End(a,"completed");
        Check(a.Status=="중단됨" && p.State=="종료됨" && !p.Active && a.TurnId==null,"late completion of stopped turn cannot become success");
        try { await desk.ResumeSavedProcessAsync(p.Id,true); throw new IOException("replayed unknown mutation"); }
        catch (OperationReviewRequiredException) { Check(p.Operations.Single().NeedsReview, "terminal receipt alone cannot bless an unknown mutation"); }
        await Pump(12100);
        Check(e.Status=="완료" && b.Status=="완료 확인 필요" && f.Status=="완료 확인 필요","matching completed metadata reconciles; unmatched does not");
        Check(i.Status=="실행 결과 확인 필요" && !pi.Active && pi.Round==1,"late transport completion is not business proof; no continuation");
        Check(c.Status=="완료" && g.Status=="실행 중" && h.Status=="중단됨","other ongoing and finished turns unchanged");
        End(b,"completed");
        Check(b.Status=="완료" && b.TurnId==null,"matching late final signal resolves displayed final answer");
        var stats=await rpc.RequestAsync("fixture/terminal-stats", new {});
        Check(stats.GetProperty("checks").GetInt32()==7 && stats.GetProperty("interrupts").GetInt32()==4,
            "one check per missing terminal event, no polling or duplicate stop calls");
    }
}
