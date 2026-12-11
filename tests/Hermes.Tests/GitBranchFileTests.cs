using Hermes.Core;

internal static class GitBranchFileTests
{
    internal static async Task Run(string directory, Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "source")).FullName;
        var remote = Directory.CreateDirectory(Path.Combine(directory, "bare")).FullName;
        async Task<string> Git(string cwd, params string[] args)
        {
            var r = await GitRunner.Run(cwd, args);
            if (r.Exit != 0) throw new Exception(r.Error);
            return r.Output.Trim();
        }
        await GitWorkbench.Initialize(root);
        await GitWorkbench.SetAuthor(root, "Hermes Fixture", "fixture@example.invalid");
        await Git(remote, "init", "--bare", "--initial-branch=main");
        const string path = "한글 파일 [1].bin";
        var localPath = Path.Combine(root, path);
        byte[] original = [0, 1, 255, 127, 10];
        File.WriteAllBytes(localPath, original);
        File.WriteAllText(Path.Combine(root, "other.txt"), "unchanged");
        await Git(root, "add", ".");
        await Git(root, "commit", "-m", "first");
        var first = await Git(root, "rev-parse", "HEAD");
        await Git(root, "branch", "unchanged");
        File.WriteAllBytes(localPath, [9, 7, 8]);
        await Git(root, "commit", "-am", "second");
        var second = await Git(root, "rev-parse", "HEAD");
        await GitWorkbench.ConfigureRemote(root, "origin", remote);
        await Git(root, "push", "origin", "main", "unchanged");
        var branchPath = await GitBranchFiles.ResolveRemote(root, "origin");
        check((await GitBranchFiles.Branches(root, branchPath)).Order().SequenceEqual(new[] { "main", "unchanged" }), "remote branches listed");
        var list = await GitBranchFiles.List(branchPath, "main");
        check(list.Head == second && list.Files.Any(f => f.Path == path), "branch file list preserves unicode and wildcard syntax");
        var history = await GitBranchFiles.History(branchPath, "main", path);
        check(history.Present && history.Versions.Single().Commit == first, "history lists previous differing version");
        File.WriteAllText(localPath, "local unsaved content");
        File.WriteAllText(Path.Combine(root, "other.txt"), "other staged change");
        await Git(root, "add", "--", "other.txt");
        var priorStatus = await Git(root, "status", "--porcelain");
        var id = await GitBranchFiles.Change(root, "origin", branchPath, "main", second, path, null);
        check(await Git(remote, "rev-parse", "main^") == second && await Git(remote, "rev-parse", "main") == id, "remove adds a direct child commit");
        check((await GitBranchFiles.List(branchPath, "main")).Files.All(f => f.Path != path), "file removed only in selected branch");
        check(await Git(remote, "rev-parse", "unchanged") == first, "other branch is unaffected");
        var deletedHistory = await GitBranchFiles.History(branchPath, "main", path);
        check(!deletedHistory.Present && deletedHistory.Versions.Any(v => v.Commit == first), "deleted path remains recoverable from history");
        var blocked = false;
        try { await GitBranchFiles.Change(root, "origin", branchPath, "main", second, path, first); }
        catch (HermesException) { blocked = true; }
        check(blocked && await Git(remote, "rev-parse", "main") == id, "stale expected head blocked");
        blocked = false;
        try { await GitBranchFiles.Change(root, "origin", branchPath, "main", id, path, new string('f', 40)); }
        catch (HermesException) { blocked = true; }
        check(blocked && await Git(remote, "rev-parse", "main") == id, "non-ancestor restore rejected");
        var restored = await GitBranchFiles.Change(root, "origin", branchPath, "main", id, path, first);
        var restoredFile = (await GitBranchFiles.List(branchPath, "main")).Files.Single(f => f.Path == path);
        var originalFile = (await GitBranchFiles.List(branchPath, "unchanged")).Files.Single(f => f.Path == path);
        check(restoredFile == originalFile && await Git(remote, "rev-parse", "main^") == id, "restore preserves the exact binary blob and adds history");
        check(await Git(remote, "diff", "--name-only", id, restored) != "" && await Git(remote, "show", "main:other.txt") == "unchanged", "unrelated remote file preserved");
        check(File.ReadAllText(localPath) == "local unsaved content" && await Git(root, "status", "--porcelain") == priorStatus && await Git(root, "rev-parse", "HEAD") == second, "worktree, index, and local branch are untouched");
        blocked = false;
        try { await GitBranchFiles.Change(root, "origin", branchPath, "main", restored, path, first); }
        catch (HermesException) { blocked = true; }
        check(blocked && await Git(remote, "rev-parse", "main") == restored, "same-content restore cannot create empty commit");
    }
}
