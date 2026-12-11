using System.Text.RegularExpressions;

namespace Hermes.Core;

public sealed record GitBranchFile(string Path, string Mode, string Blob);
public sealed record GitFileVersion(string Commit, string Label);
public sealed record GitBranchFileHistory(string Head, bool Present, IReadOnlyList<GitFileVersion> Versions);
public sealed record GitBranchFileList(string Head, IReadOnlyList<GitBranchFile> Files);

public static class GitBranchFiles
{
    private static readonly Regex Oid = new(@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z", RegexOptions.CultureInvariant);
    public static async Task<IReadOnlyList<string>> Remotes(string root)
    {
        await GitRunner.RepositoryRoot(root);
        var output = await Git(root, "remote");
        return Lines(output).Where(name =>
        {
            try { GitWorkbench.RemoteName(name); return true; }
            catch (HermesException) { return false; }
        }).ToArray();
    }

    public static async Task<string> ResolveRemote(string root, string remote)
    {
        await GitRunner.RepositoryRoot(root);
        GitWorkbench.RemoteName(remote);
        var fetch = Lines(await Git(root, "remote", "get-url", "--all", remote));
        var push = Lines(await Git(root, "remote", "get-url", "--push", "--all", remote));
        if (fetch.Length != 1 || push.Length != 1 || fetch[0] != push[0])
            throw new HermesException("읽기와 쓰기에 동일한 단일 원격 주소를 설정하세요.");
        return GitWorkbench.RemoteUrl(fetch[0]);
    }

    public static async Task<IReadOnlyList<string>> Branches(string root, string address)
    {
        await GitRunner.RepositoryRoot(root);
        var refs = await Git(root, "ls-remote", "--heads", "--", GitWorkbench.RemoteUrl(address));
        return Lines(refs).Select(line => line.Split('\t', 2))
            .Where(pair => pair.Length == 2 && Oid.IsMatch(pair[0]) && pair[1].StartsWith("refs/heads/", StringComparison.Ordinal))
            .Select(pair => pair[1]["refs/heads/".Length..]).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static Task<GitBranchFileList> List(string address, string branch) => WithBranch(address, branch, async (repo, head) =>
        new GitBranchFileList(head, (await Tree(repo, head)).Where(f => Eligible(f.Path)).ToArray()));

    public static Task<GitBranchFileHistory> History(string address, string branch, string path)
    {
        CheckPath(path);
        return WithBranch(address, branch, (repo, head) => HistoryAt(repo, head, path));
    }

    private static async Task<GitBranchFileHistory> HistoryAt(string repo, string head, string path)
    {
        var current = (await Tree(repo, head, path)).SingleOrDefault();
        var commits = Lines(await Git(repo, "--literal-pathspecs", "log", "--max-count=60", "--format=%H%x09%ad", "--date=short", head, "--", path));
        var versions = new List<GitFileVersion>();
        var seen = new HashSet<(string Mode, string Blob)>();
        if (current != null) seen.Add((current.Mode, current.Blob));
        foreach (var line in commits)
        {
            var parts = line.Split('\t', 2);
            if (parts.Length != 2 || !Oid.IsMatch(parts[0])) continue;
            var file = (await Tree(repo, parts[0], path)).SingleOrDefault();
            if (file != null && seen.Add((file.Mode, file.Blob)))
                versions.Add(new(parts[0], parts[0][..12] + " · " + parts[1]));
        }
        return new(head, current != null, versions);
    }

    public static async Task<string> Change(string root, string remote, string address, string branch,
        string expectedHead, string path, string? restoreCommit)
    {
        CheckPath(path);
        CheckOid(expectedHead);
        if (restoreCommit != null) CheckOid(restoreCommit);
        if (await ResolveRemote(root, remote) != address)
            throw new HermesException("원격 주소가 바뀌었습니다. 목록을 다시 불러오세요.");
        var name = await Author(root, "user.name", "Hermes DevDesk");
        var email = await Author(root, "user.email", "hermes@localhost");
        return await WithBranch(address, branch, async (repo, head) =>
        {
            if (head != expectedHead)
                throw new HermesException("원격 브랜치가 바뀌었습니다. 새로고침 후 다시 확인하세요.");
            var current = (await Tree(repo, head, path)).SingleOrDefault();
            if (restoreCommit == null && current == null)
                throw new HermesException("선택한 브랜치에 제거할 일반 파일이 없습니다.");
            GitBranchFile? restore = null;
            if (restoreCommit != null)
            {
                var allowed = await GitRunner.Run(repo, "merge-base", "--is-ancestor", restoreCommit, head);
                if (allowed.Exit != 0) throw new HermesException("선택한 버전이 이 브랜치의 이력에 없습니다.");
                restore = (await Tree(repo, restoreCommit, path)).SingleOrDefault()
                    ?? throw new HermesException("그 버전에 복원할 일반 파일이 없습니다.");
            }

            await Git(repo, "read-tree", head);
            var record = restore == null ? $"0 {new string('0', head.Length)}\t{path}\0" : $"{restore.Mode} {restore.Blob}\t{path}\0";
            var update = await GitRunner.RunWithInput(repo, record, "update-index", "-z", "--index-info");
            if (update.Exit != 0) throw new HermesException(update.Error);
            var tree = (await Git(repo, "write-tree")).Trim();
            CheckOid(tree);
            var changed = (await Git(repo, "diff-tree", "--no-commit-id", "--no-renames", "-r", "-z", "--name-only", head, tree))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (changed.Length != 1 || changed[0] != path)
                throw new HermesException("변경이 없거나 다른 경로까지 영향을 받습니다. 원격을 변경하지 않았습니다.");

            var commit = (await Git(repo, "-c", "user.name=" + name, "-c", "user.email=" + email,
                "-c", "commit.gpgSign=false", "commit-tree", tree, "-p", head,
                "-m", restore == null ? "Remove file: " + path : "Restore file: " + path + " from " + restoreCommit![..12])).Trim();
            CheckOid(commit);
            // The new commit is a direct child of head. The exact lease is a compare-and-swap,
            // including when another user deletes or rewinds the branch; it cannot rewrite history here.
            var reference = "refs/heads/" + branch;
            await Git(repo, "-c", "push.followTags=false", "push", "--no-verify", "--recurse-submodules=no",
                $"--force-with-lease={reference}:{head}", "--", address, $"{commit}:{reference}");
            return commit;
        });
    }

    private static async Task<string> Author(string root, string field, string fallback)
    {
        var output = await GitRunner.Run(root, "config", "--get", field);
        var value = output.Output.Trim();
        return output.Exit == 0 && value.Length is > 0 and <= 254 && !value.Any(char.IsControl) ? value : fallback;
    }

    private static async Task<T> WithBranch<T>(string address, string branch, Func<string, string, Task<T>> body)
    {
        address = GitWorkbench.RemoteUrl(address);
        if (string.IsNullOrWhiteSpace(branch) || branch.Any(char.IsControl)) throw new HermesException("브랜치를 선택하세요.");
        var scratch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".hermes-git-scratch");
        Safety.RejectReparseAncestors(scratch);
        Directory.CreateDirectory(scratch);
        Safety.ProjectRoot(scratch);
        var repo = Path.Combine(scratch, Guid.NewGuid().ToString("N"));
        if (Directory.Exists(repo) || File.Exists(repo)) throw new HermesException("새 Git 작업 공간을 만들지 못했습니다.");
        Directory.CreateDirectory(repo);
        try
        {
            var reference = "refs/heads/" + branch;
            await Git(repo, "check-ref-format", reference);
            await Git(repo, "init", "--bare", "--template=", "--object-format=sha1");
            await Git(repo, "-c", "fetch.recurseSubmodules=false", "fetch", "--no-tags", "--no-recurse-submodules", "--", address, reference);
            var head = (await Git(repo, "rev-parse", "--verify", "FETCH_HEAD^{commit}")).Trim();
            CheckOid(head);
            return await body(repo, head);
        }
        finally
        {
            // Only a fresh temporary directory created here, never a worktree or user folder.
            try { Directory.Delete(repo, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<GitBranchFile[]> Tree(string repo, string rev, string? path = null)
    {
        CheckOid(rev);
        var output = await Git(repo, path == null ? ["ls-tree", "-r", "-z", rev] : ["--literal-pathspecs", "ls-tree", "-r", "-z", rev, "--", path]);
        var results = new List<GitBranchFile>();
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = entry.IndexOf('\t');
            if (split < 0) continue;
            var metadata = entry[..split].Split(' ');
            var name = entry[(split + 1)..];
            if (metadata.Length == 3 && metadata[0] is "100644" or "100755" && metadata[1] == "blob" && Oid.IsMatch(metadata[2])
                && (path == null || name == path))
                results.Add(new(name, metadata[0], metadata[2]));
        }
        return results.ToArray();
    }

    private static bool Eligible(string path) => path.Length is > 0 and <= 4096 && !path.Any(c => char.IsControl(c) || c is '\\' or ':' or '\uFFFD')
        && path.Split('/').All(part => part.Length > 0 && part is not "." and not ".." &&
            !part.Equals(".git", StringComparison.OrdinalIgnoreCase) && !Safety.IsSecret(part));
    private static void CheckPath(string path)
    {
        if (!Eligible(path)) throw new HermesException("저장소 기준의 일반 파일 경로를 입력하세요.");
    }
    private static void CheckOid(string value)
    {
        if (!Oid.IsMatch(value)) throw new HermesException("Git 버전 식별자가 올바르지 않습니다.");
    }
    private static string[] Lines(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    private static async Task<string> Git(string root, params string[] args)
    {
        var r = await GitRunner.Run(root, args);
        if (r.Exit != 0) throw new HermesException(r.Error.Length > 0 ? r.Error : "Git 작업을 완료하지 못했습니다.");
        return r.Output;
    }
}
