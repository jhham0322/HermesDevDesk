using Hermes.Core;

internal static class LocalProjectGitTests
{
    internal static async Task Run(string directory, Action<bool,string> check)
    {
        string Make(string name) { var path = Path.GetFullPath(Path.Combine(directory, name)); Directory.CreateDirectory(path); return path; }
        var empty = Make("empty");
        var existing = Make("existing");
        var declined = Make("declined");
        var own = Make("qa-state");
        var outside = Make("local-backups");
        var collision = Make("other-source/same");
        var original = Make("source/same");
        File.WriteAllText(Path.Combine(existing,"present.txt"), "preexisting");
        File.WriteAllText(Path.Combine(existing,".env"), "synthetic");
        File.WriteAllText(Path.Combine(declined,"present.txt"),"declined");
        var exec = GitRunner.Executable;
        GitRunner.Executable = "git-file-that-does-not-exist-Hermes-QA";
        try { check((await LocalProjectGit.Inspect(empty)).State == LocalGitState.Unavailable, "Git unavailable reported cleanly"); }
        finally { GitRunner.Executable = exec; }
        int asked = 0;
        await using (var desk = new DeskController(own, action => action(), true))
        {
            await desk.RegisterWithGitAsync(empty,_=>throw new Exception("Unexpected empty prompt"));
            check(Directory.Exists(Path.Combine(empty,".git")) && (await GitRunner.Run(empty,"rev-parse","--verify","HEAD")).Exit != 0 &&
                (await GitRunner.Run(empty,"remote")).Output.Length == 0, "empty folder initialized locally, no auto commit or remote");
            await desk.RegisterWithGitAsync(declined, _=>{asked++; return false;});
            check(!Directory.Exists(Path.Combine(declined,".git")), "declining local init still registers without writing repository");
            await desk.RegisterWithGitAsync(existing,_=>true);
            check((await GitRunner.Run(existing,"ls-files","-z")).Output.Length == 0 &&
                (await GitRunner.Run(existing,"rev-parse","--verify","HEAD")).Exit != 0 &&
                File.ReadAllText(Path.Combine(existing,".env"))=="synthetic", "accepted existing folder never stages preexisting files or secrets");
        }
        await using (var reopened = new DeskController(own, action => action(), true))
        {
            await reopened.RegisterWithGitAsync(declined, _=>{asked++; return true;});
            check(asked==1 && !Directory.Exists(Path.Combine(declined,".git")), "declined prompt stays dismissed after saved profile reopened");
        }
        await GitWorkbench.Initialize(original);
        await GitWorkbench.SetAuthor(original,"Synthetic QA","synthetic@example.invalid");
        var nested=Make("source/same/nested");
        check((await LocalProjectGit.Inspect(nested)).State == LocalGitState.ParentRepository && !Directory.Exists(Path.Combine(nested,".git")),
            "parent Git detected without initializing nested Git");
        File.WriteAllText(Path.Combine(original,"restore.txt"),"first\n");
        File.WriteAllText(Path.Combine(original,"unrelated.txt"),"saved\n");
        await GitWorkbench.CommitSelected(original,"first",["restore.txt","unrelated.txt"]);
        var first = (await LocalProjectGit.History(original)).Single();
        File.WriteAllText(Path.Combine(original,"restore.txt"),"second\n");
        await GitWorkbench.CommitSelected(original,"second",["restore.txt"]);
        var second = (await LocalProjectGit.History(original))[0];
        File.WriteAllText(Path.Combine(original,"unrelated.txt"),"unsaved\n");
        await GitWorkbench.Stage(original,"unrelated.txt",true);
        var compare = await LocalProjectGit.Compare(original,first.Commit,second.Commit);
        check(compare.RestoreCandidates.SequenceEqual(["restore.txt"]) && compare.Patch.Contains("-first") && compare.Patch.Contains("+second"), "read-only local revision patch");
        var preview = await LocalProjectGit.PreviewRestore(original, first.Commit,"restore.txt");
        check(File.ReadAllText(Path.Combine(original,"restore.txt"))=="second\n", "restore preview and cancel leave file untouched");
        File.WriteAllText(Path.Combine(original,"restore.txt"),"working edit\n");
        bool rejected=false; try { await LocalProjectGit.RestoreFile(original,preview); } catch (IOException) {rejected=true;}
        check(rejected && File.ReadAllText(Path.Combine(original,"restore.txt"))=="working edit\n", "stale restore blocks dirty data loss");
        File.WriteAllText(Path.Combine(original,"restore.txt"),"second\n");
        var restored = await LocalProjectGit.RestoreFile(original, await LocalProjectGit.PreviewRestore(original,first.Commit,"restore.txt"));
        check(File.ReadAllText(restored)=="second\n" && File.ReadAllText(Path.Combine(original,"restore.txt"))=="first\n", "one tracked file restored and exact atomic recovery bytes kept");
        check(File.ReadAllText(Path.Combine(original,"unrelated.txt"))=="unsaved\n" &&
             (await GitRunner.Run(original,"diff","--cached","--name-only")).Output.Trim()=="unrelated.txt" &&
             (await LocalProjectGit.History(original))[0].Commit == second.Commit, "restore preserves other staged changes and commit pointer");
        File.WriteAllText(Path.Combine(original,"uncommitted.txt"),"excluded\n");
        var a=LocalProjectGit.EnsureProjectBackupFolder(original,outside);
        var b=LocalProjectGit.EnsureProjectBackupFolder(collision,outside);
        check(a!=b && Directory.Exists(a) && Directory.Exists(b) && a==LocalProjectGit.EnsureProjectBackupFolder(original,outside), "same names get stable disjoint local backup folders");
        var bundle = await LocalProjectGit.BackupCommitHistory(original,a,second.Commit);
        var recover = Make("recover");
        // Windows production backup already uses RunLocal (process-only long paths).
        // Independently clone the actual bundle with the same path-length support.
        var cloned = await GitRunner.Run(recover,"-c","core.longpaths=true","clone","--no-checkout","--",bundle,Path.Combine(recover,"recovered"));
        var repo = Path.Combine(recover,"recovered");
        check(cloned.Exit==0 && (await GitRunner.Run(repo,"show",second.Commit+":restore.txt")).Output=="second\n" &&
            !(await GitRunner.Run(repo,"ls-tree","-r","--name-only",second.Commit)).Output.Contains("uncommitted.txt"), "local bundle independently recovers committed content and excludes uncommitted files");
        if (OperatingSystem.IsWindows())
        {
            var deep = Make("deep-" + new string('d',Math.Clamp(220 - Path.GetFullPath(directory).Length,28,220)));
            var folder = LocalProjectGit.EnsureProjectBackupFolder(original,deep);
            var longBundle = await LocalProjectGit.BackupCommitHistory(original,folder,second.Commit);
            var same = await LocalProjectGit.BackupCommitHistory(original,folder,second.Commit);
            var clone = Path.Combine(recover,"deep-recovery");
            var restoredBundle = await GitRunner.Run(recover,"-c","core.longpaths=true","clone","--no-checkout","--",longBundle,clone);
            check(longBundle.Length > 260 && same == longBundle && restoredBundle.Exit == 0 &&
                  (await GitRunner.Run(clone,"show",second.Commit+":restore.txt")).Output == "second\n" &&
                  !(await GitRunner.Run(clone,"ls-tree","-r","--name-only",second.Commit)).Output.Contains("uncommitted.txt"),
                  $"Windows local bundle {longBundle.Length} chars: create, reverify, independent restore and uncommitted exclusion");
        }
        rejected=false; try { LocalProjectGit.ValidateBackupRoot(original,[original]); } catch (IOException) {rejected=true;}
        check(rejected, "backup root overlapping source is rejected");
        File.WriteAllText(Path.Combine(b,".hermes-backup-owner"),new string('0',64));
        rejected=false; try { LocalProjectGit.EnsureProjectBackupFolder(collision,outside); } catch (IOException) {rejected=true;}
        check(rejected, "mismatched backup owner refuses to reuse existing folder");
    }
}
