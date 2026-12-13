using System.Reflection;
using System.Text.Json;
using Hermes.Core;

internal static class AssertionRevisionTests
{
    // Opt-in with a trusted local app server. Only fixed commands against new synthetic files.
    internal static async Task Run(string root,string engine)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root,"arithmetic.py"),"def add(a,b): return a-b\n");
        File.WriteAllText(Path.Combine(root,"test_arithmetic.py"),"import unittest\nfrom arithmetic import add\nclass Arithmetic(unittest.TestCase):\n    def test_add(self): self.assertEqual(add(2,3),5)\n");
        await using var rpc = new AppServerClient();
        await rpc.ConnectAsync(engine,root,Path.Combine(root,"empty-home"));
        await using var desk = new DeskController(Path.Combine(root,"state"));
        var t=desk.NewTask(desk.Register(root),"Assertion test revision");
        t.Status="실행 중"; t.ThreadId="revision-test"; t.TurnId="turn";
        var p=desk.BeginProcess(t,"Fix synthetic arithmetic and pass unittest",true);
        desk.DecideProcess(t,JsonSerializer.SerializeToElement(new{action="plan",items=new[]{
            new{id="repair",title="Repair",kind="evidence",expectedOutput="OK",acceptance="unittest passes"}}}),t.TurnId);
        var run = typeof(DeskController).GetMethod("RunLearnedCommand",BindingFlags.NonPublic|BindingFlags.Instance)!;
        int serial=0;
        async Task<string> Send(string cmd,string identifier)
        {
            var input=JsonSerializer.SerializeToElement(new{command=cmd,operationId=identifier,purpose="Synthetic assertion verification"});
            return await (Task<string>)run.Invoke(desk,[t,rpc,input,"evt-"+(++serial),t.TurnId])!;
        }
        void Check(bool ok,string message) { if(!ok) throw new IOException(message);Console.WriteLine("PASS: "+message); }
        const string verify="python -B -m unittest -q test_arithmetic";
        var first=await Send(verify,"");
        var second=await Send(verify,"diagnostic");
        Check(first.Contains("exit=1") && second.Contains("exit=1") && second.Contains("AssertionError"),"two real assertion failures");
        var rejected=false;
        try { await Send(verify,"third"); }
        catch (DispatchRejection ex) { rejected=ex.Reply(p).Contains("unchanged_failure"); }
        Check(rejected && p.CommandDispatches==2,"third unchanged failure stopped before execution");
        var write = await Send("Set-Content -LiteralPath 'arithmetic.py' -Encoding utf8 -Value 'def add(a,b): return a+b'","edit");
        Check(write.Contains("exit=0") && p.PendingRecheck?.NewDigest!=null,"actual source file changed after successful write");
        var old=await Send(verify,"diagnostic");
        Check(old.Contains("exit=1") && p.CommandDispatches==3,"old explicit ID returns its original receipt without executing");
        var fresh = await Send(verify,"");
        Check(fresh.Contains("exit=0") && fresh.Contains("OK") && p.CommandDispatches==4,"implicit test issued again once for changed input");
        var proof=long.Parse(fresh.Split(';')[0].Split('=')[1]);
        desk.DecideProcess(t,JsonSerializer.SerializeToElement(new{action="verify_item",itemId="repair",verification="Observed a passing real unittest",evidenceId=proof}),t.TurnId);
        Check(WorkQueue.AllVerified(p) && p.Items[0].EvidenceId==proof,"only fresh post-fix evidence accepted");
        try {await Send(verify,"post-pass");}
        catch (DispatchRejection ex) when(ex.Reply(p).Contains("already_verified")) { Check(p.CommandDispatches==4,"no post-pass repeat dispatch");return; }
        throw new IOException("Post-proof replay unexpected");
    }
}