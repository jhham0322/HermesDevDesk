namespace Hermes.Core;

public enum LocalGitState { Repository, ParentRepository, EmptyFolder, ExistingFolder, Unavailable }
public sealed record LocalGitProbe(LocalGitState State, string Detail);
public sealed record LocalGitRevision(string Commit, string Date, string Subject)
{
    public override string ToString() => Commit[..12] + " · " + Date + " · " + Subject;
}
public sealed record LocalGitComparison(string Patch, IReadOnlyList<string> RestoreCandidates);
public sealed record LocalGitRestorePreview(string Head, string Source, string Path, string CurrentBlob, string SourceBlob, string Patch);
public static class LocalProjectGit
{
    private static readonly System.Text.RegularExpressions.Regex ObjectId = new(@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z");
    private static bool SamePath(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string Oid(string value) => ObjectId.IsMatch(value) ? value : throw new HermesException("Git 버전 식별자가 올바르지 않습니다.");
    private static async Task<string> Run(string root, params string[] args)
    {
        var result = await GitRunner.RunLocal(root, args);
        if (result.Exit != 0) throw new HermesException(result.Error);
        return result.Output;
    }

    public static async Task<LocalGitProbe> Inspect(string root)
    {
        root = Safety.ProjectRoot(root);
        try
        {
            var result = await GitRunner.RunLocal(root, "rev-parse", "--show-toplevel");
            if (result.Exit == 0)
            {
                var gitRoot = result.Output.Trim();
                if (!SamePath(root, gitRoot)) return new(LocalGitState.ParentRepository, "상위 Git 저장소가 있어 이 폴더에 새 저장소를 만들지 않았습니다.");
                await GitRunner.RepositoryRoot(root);
                return new(LocalGitState.Repository, "기존 로컬 Git을 그대로 사용합니다.");
            }
            // A failed probe need not mean there is no repository (e.g. ownership, bare repos, or damaged worktrees).
            for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            {
                var dotGit = Path.Combine(dir.FullName, ".git");
                if (Path.Exists(dotGit) || (File.Exists(Path.Combine(dir.FullName, "HEAD")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "objects")) && Directory.Exists(Path.Combine(dir.FullName, "refs"))))
                    return new(LocalGitState.Unavailable, "이 폴더 또는 상위 폴더에 Git 흔적이 있습니다. 원인을 확인하기 전에는 새 저장소를 만들지 않습니다.");
            }
            if (!result.Error.Contains("not a git repository", StringComparison.OrdinalIgnoreCase))
                return new(LocalGitState.Unavailable, "Git 상태를 확인하지 못했습니다. 저장소는 변경하지 않았습니다.");
            return Directory.EnumerateFileSystemEntries(root).Any() ? new(LocalGitState.ExistingFolder, "기존 파일이 있습니다.") :
                new(LocalGitState.EmptyFolder, "빈 폴더입니다.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        { return new(LocalGitState.Unavailable, "Git을 사용할 수 없거나 폴더 상태를 확인하지 못했습니다. 파일은 변경하지 않았습니다."); }
    }
    internal static async Task InitializeIfMissing(string root, bool allowExistingFolder)
    {
        var probe = await Inspect(root);
        if (probe.State == LocalGitState.Repository) return;
        if (probe.State != LocalGitState.EmptyFolder && !(allowExistingFolder && probe.State == LocalGitState.ExistingFolder))
            throw new HermesException(probe.Detail);
        await Run(root, "init", "--initial-branch=main", "--template=");
        await GitRunner.RepositoryRoot(root);
    }

    public static async Task<IReadOnlyList<LocalGitRevision>> History(string root)
    {
        await GitRunner.RepositoryRoot(root);
        var head = await GitRunner.RunLocal(root, "rev-parse", "--verify", "HEAD^{commit}");
        if (head.Exit != 0)
        {
            var unborn = await GitRunner.RunLocal(root, "symbolic-ref", "-q", "HEAD");
            if (unborn.Exit == 0 && unborn.Output.Trim().StartsWith("refs/heads/", StringComparison.Ordinal)) return [];
            throw new HermesException(head.Error);
        }
        var raw = await Run(root, "log", "--max-count=100", "--format=%H%x00%as%x00%s", Oid(head.Output.Trim()), "--");
        return raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0', 3))
            .Where(row => row.Length == 3 && ObjectId.IsMatch(row[0])).Select(row => new LocalGitRevision(row[0], row[1], Safety.Redact(row[2]))).ToArray();
    }

    public static async Task<LocalGitComparison> Compare(string root, string source, string destination)
    {
        await GitRunner.RepositoryRoot(root);
        Oid(source); Oid(destination);
        var raw = await Run(root, "diff", "--name-status", "--no-renames", "-z", source, destination, "--");
        var entries = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var paths = new List<string>(); var restore = new List<string>(); var hidden = 0;
        for (var i = 0; i + 1 < entries.Length; i += 2)
        {
            var path = entries[i + 1];
            try { Safety.Resolve(root, path); }
            catch (IOException) { hidden++; continue; }
            if (paths.Count >= 500) { hidden++; continue; }
            paths.Add(path);
            if (entries[i] == "M") restore.Add(path);
        }
        var patch = paths.Count == 0 ? "" : await Run(root, ["--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv",
            "--no-color", "--no-renames", source, destination, "--", ..paths]);
        if (hidden > 0) patch = "보호 경로 또는 비교 한도를 넘은 파일 " + hidden + "개는 표시하지 않았습니다.\n" + patch;
        return new(Safety.Redact(patch), restore);
    }

    public static string ValidateBackupRoot(string selected, IEnumerable<string> projectRoots)
    {
        if (!Path.IsPathFullyQualified(selected) || selected.StartsWith(@"\\", StringComparison.Ordinal))
            throw new HermesException("이 PC의 별도 백업 폴더를 선택하세요. 네트워크 경로는 지원하지 않습니다.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new HermesException("이 PC의 직접 연결된 드라이브를 선택하세요.");
        Safety.RejectReparseAncestors(full);
        if (!Directory.Exists(full) || projectRoots.Any(project => Safety.Within(project, full) || Safety.Within(full, project)))
            throw new HermesException("등록된 프로젝트와 겹치지 않는 별도 폴더를 선택하세요.");
        return full;
    }

    public static string EnsureProjectBackupFolder(string root, string globalRoot)
    {
        root = Safety.ProjectRoot(root);
        globalRoot = ValidateBackupRoot(globalRoot, [root]);
        var canonical = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
        var identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
        var name = Path.GetFileName(root);
        if (name.Length > 64) name = name[..64];
        var location = Path.Combine(globalRoot, name + "--" + identity[..16].ToLowerInvariant());
        var owner = Path.Combine(location, ".hermes-backup-owner");
        Safety.RejectReparseAncestors(owner);
        if (!Directory.Exists(location))
        {
            Directory.CreateDirectory(location);
            if (!Directory.EnumerateFileSystemEntries(location).Any())
            {
                try { using var stream = new FileStream(owner, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var bytes = System.Text.Encoding.ASCII.GetBytes(identity); stream.Write(bytes); stream.Flush(true); }
                catch (IOException) when (File.Exists(owner)) { }
            }
        }
        Safety.RejectReparseAncestors(owner);
        if (!File.Exists(owner) || new FileInfo(owner).Length != identity.Length || File.ReadAllText(owner) != identity)
            throw new HermesException("백업 폴더가 다른 작업과 겹치거나 소유 정보를 확인할 수 없습니다. 기존 자료는 그대로입니다.");
        return location;
    }

    public static async Task<string> BackupCommitHistory(string root, string destinationFolder, string approvedHead)
    {
        root = Safety.ProjectRoot(root);
        destinationFolder = ValidateBackupRoot(destinationFolder, [root]);
        if (!Path.IsPathFullyQualified(destinationFolder) || !Directory.Exists(destinationFolder) || destinationFolder.StartsWith(@"\\") ||
            Safety.Within(root, destinationFolder) || Safety.Within(destinationFolder, root))
            throw new HermesException("프로젝트와 겹치지 않는 이 PC의 별도 폴더를 선택하세요.");
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(destinationFolder)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new HermesException("네트워크 드라이브는 지원하지 않습니다.");
        Safety.RejectReparseAncestors(destinationFolder);
        await GitRunner.RepositoryRoot(root);
        Oid(approvedHead);
        if ((await Run(root, "rev-parse", "--verify", "HEAD^{commit}")).Trim() != approvedHead)
            throw new HermesException("승인 이후 현재 버전이 바뀌었습니다. 다시 확인하세요.");
        var token = Guid.NewGuid().ToString("N");
        var finalPath = Path.Combine(destinationFolder, "Hermes-" + approvedHead + ".bundle");
        var temporary = Path.Combine(destinationFolder, ".bundle-" + token[..12] + ".pending");
        // Only a temporary file is unique; identical committed HEADs reuse the proven stable snapshot.
        Safety.RejectReparseAncestors(finalPath);
        async Task VerifyBundle(string path)
        {
            var refs = (await Run(root, "bundle", "list-heads", path)).Trim();
            if (refs != approvedHead + " HEAD") throw new HermesException("백업의 버전이 일치하지 않습니다. 기존 파일은 덮어쓰지 않습니다.");
            await Run(root, "bundle", "verify", path);
        }
        if (File.Exists(finalPath)) { await VerifyBundle(finalPath); return finalPath; }
        if (Path.Exists(temporary) || Path.Exists(finalPath)) throw new HermesException("백업 대상 이름이 이미 있습니다.");
        try
        {
            // The bundle needs a named ref; refuse to publish a local backup if it moved during creation.
            var verifiedHead = (await Run(root, "rev-parse", "--verify", "HEAD^{commit}")).Trim();
            if (verifiedHead != approvedHead) throw new HermesException("승인 이후 현재 버전이 바뀌었습니다. 다시 확인하세요.");
            await Run(root, "bundle", "create", temporary, "HEAD");
            await VerifyBundle(temporary);
            Safety.RejectReparseAncestors(destinationFolder);
            try { File.Move(temporary, finalPath, overwrite: false); }
            catch (IOException) when (File.Exists(finalPath)) { Safety.RejectReparseAncestors(finalPath); await VerifyBundle(finalPath); }
            return finalPath;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static async Task<(string Mode, string Blob)> BlobAt(string root, string commit, string path)
    {
        var raw = await Run(root, "--literal-pathspecs", "ls-tree", "-z", Oid(commit), "--", path);
        var tab = raw.IndexOf('\t');
        if (tab < 0 || raw[(tab + 1)..] != path + "\0") throw new HermesException("두 버전에 모두 있는 일반 파일만 되돌릴 수 있습니다.");
        var parts = raw[..tab].Split(' ');
        if (parts.Length != 3 || parts[1] != "blob" || parts[0] is not ("100644" or "100755"))
            throw new HermesException("심볼릭 링크, 서브모듈, 폴더는 되돌리지 않습니다.");
        return (parts[0], Oid(parts[2]));
    }

    public static async Task<LocalGitRestorePreview> PreviewRestore(string root, string source, string path)
    {
        var target = Safety.Resolve(root, path);
        await GitRunner.RepositoryRoot(root);
        var head = Oid((await Run(root, "rev-parse", "--verify", "HEAD^{commit}")).Trim());
        if ((await GitRunner.RunLocal(root, "merge-base", "--is-ancestor", Oid(source), head)).Exit != 0)
            throw new HermesException("현재 로컬 브랜치 이력에 있는 버전을 선택하세요.");
        var current = await BlobAt(root, head, path);
        var proposed = await BlobAt(root, source, path);
        if (current.Mode != proposed.Mode || current.Blob == proposed.Blob) throw new HermesException("내용 변경이 없거나 파일 권한이 달라 복원할 수 없습니다.");
        // Read index bytes directly, never invoke clean/smudge filters to decide whether a file is dirty.
        var index = await Run(root, "--literal-pathspecs", "ls-files", "--stage", "-z", "--", path);
        if (index != $"{current.Mode} {current.Blob} 0\t{path}\0" || !File.Exists(target) ||
            (await Run(root, "hash-object", "--no-filters", "--", path)).Trim() != current.Blob)
            throw new HermesException("선택한 파일의 현재 변경을 보존합니다. 먼저 변경을 별도로 저장하거나, 바이트가 일치하는 파일을 선택하세요.");
        var diff = await Run(root, "--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv", "--no-color", head, source, "--", path);
        return new(head, source, path, current.Blob, proposed.Blob, Safety.Redact(diff));
    }

    public static async Task<string> RestoreFile(string root, LocalGitRestorePreview approved)
    {
        if (await PreviewRestore(root, approved.Source, approved.Path) != approved)
            throw new HermesException("미리보기 이후 상태가 바뀌었습니다. 다시 비교하세요.");
        var path = Safety.Resolve(root, approved.Path);
        var gitDir = Path.GetFullPath((await Run(root, "rev-parse", "--absolute-git-dir")).Trim());
        if (!SamePath(Path.GetPathRoot(path)!, Path.GetPathRoot(gitDir)!))
            throw new HermesException("복구본을 같은 드라이브에 남길 수 없는 worktree는 지원하지 않습니다.");
        var backups = Path.Combine(gitDir, "hermes-local-checkpoints");
        Safety.RejectReparseAncestors(backups);
        Directory.CreateDirectory(backups);
        var operation = Guid.NewGuid().ToString("N");
        var temp = Path.Combine(backups, operation + ".pending");
        var backup = Path.Combine(backups, operation + ".original");
        var bytes = await GitRunner.LocalBlob(root, approved.SourceBlob);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            if (await PreviewRestore(root, approved.Source, approved.Path) != approved)
                throw new HermesException("적용 직전 파일이 바뀌었습니다. 다시 비교하세요.");
            Safety.RejectReparseAncestors(backups);
            Safety.Resolve(root, approved.Path);
            // File.Replace is atomic and stores the original bytes in Git metadata, not in tracked project files.
            File.Replace(temp, path, backup);
            return backup;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
