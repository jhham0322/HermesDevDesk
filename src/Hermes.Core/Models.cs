using System.Text.Json;

namespace Hermes.Core;
public sealed class ProjectEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public bool LocalGitOfferHandled { get; set; }
    public string? ParentProjectId { get; set; }
    public string? WorktreeBranch { get; set; }
    public string? BaseCommit { get; set; }
    public bool LocalMcpEnabled { get; set; } = true;
    public bool FullPermissions { get; set; } = true;
    public bool BrowserEnabled { get; set; } = true;
    public bool ComputerEnabled { get; set; } = true;
    public override string ToString() => Name;
}
public sealed record ConversationModelPin(string Source, string SourceId, string Deployment);
public sealed class WorkItem
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreferredLocalConnectionId { get; set; }
    public string? ModelConnectionId { get; set; }
    public ConversationModelPin? ComposerModel { get; set; }
    public string? ComposerEffort { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string Title { get; set; } = "새 작업";
    public string? ThreadId { get; set; }
    public string? TurnId { get; set; }
    internal (string? TurnId, string ExactRequest, string Detail)? LastPowerShellParseFailure { get; set; }
    public string Status { get; set; } = "대기";
    public bool? LoopPreference { get; set; }
    public long ProcessEvidenceStart { get; set; }
    public DateTime Updated { get; set; } = DateTime.UtcNow;
    public bool? WritablePreference { get; set; }
    public bool Writable { get; set; }
    public bool? ThreadWritable { get; set; }
    public List<TranscriptEntry> Transcript { get; set; } = [];
    public int ThreadLearningVersion { get; set; }
    public string BrowserLastUrl { get; set; } = "";
    public string Diff { get; set; } = "";
    public List<ChangedFile> ChangedFiles { get; set; } = [];
    public string ProviderFingerprint { get; set; } = "";
    public string Model { get; set; } = "";
    public bool UsageBaselineKnown { get; set; }
    public bool? ThreadMcpEnabled { get; set; }
    public bool? ThreadBrowserEnabled { get; set; }
    public bool? ThreadComputerEnabled { get; set; }
    public bool IsReview { get; set; }
    public bool Archived { get; set; }
    public bool Pinned { get; set; }
    public string ReasoningEffort { get; set; } = "";
    public DateTimeOffset ActiveRequestAt { get; set; }
    public string ActiveRequestId { get; set; } = "";
    public string ResponseModel { get; set; } = "";
    public List<SkillRecord> Skills { get; set; } = [];
    public List<AttachmentRecord> Attachments { get; set; } = [];
    public List<FileAttachmentRecord> FileAttachments { get; set; } = [];
    public override string ToString() => $"{Title} · {Status}";
}
public sealed record TranscriptEntry(string Kind, string Text, DateTime At, string? ItemId = null)
{
    public string Origin { get; init; } = "";
    public string RequestedModel { get; init; } = "";
    public string ResponseModel { get; init; } = "";
    public string RequestId { get; init; } = "";
    public string TurnId { get; init; } = "";
    public string Stage { get; init; } = "";
}
public sealed class AppState
{
    public string? LocalGitBackupRoot { get; set; }
    public BrowserPreferences Browser { get; set; } = new();
    public string? ActiveModelConnectionId { get; set; }
    public string? LastChatGptPlanAccountId { get; set; }
    public bool ModelSelectedByQuota { get; set; }
    public List<ModelConnection> ModelConnections { get; set; } = [];
    public string PendingModel { get; set; } = "";
    public Dictionary<string, List<string>> SavedModels { get; set; } = [];
    public string? CodexPath { get; set; }
    public List<ProjectEntry> Projects { get; set; } = [];
    public List<WorkItem> Tasks { get; set; } = [];
    public List<TaskProcess> Processes { get; set; } = [];
    public ProviderSettings Provider { get; set; } = new();
    public List<ScheduledDraft> ScheduledDrafts { get; set; } = [];
    public List<UsageEntry> Usage { get; set; } = [];
    public Dictionary<string, TokenCounts> ThreadUsageSnapshots { get; set; } = [];
    public DesktopPreferences Desktop { get; set; } = new();
}
public sealed class DesktopPreferences
{
    public SavedWindowBounds? WindowBounds { get; set; }
    public bool WindowMaximized { get; set; }
    public bool ConversationDetailsConfigured { get; set; }
    public bool ShowProgressSummaries { get; set; }
    public bool ShowHermesToolMessages { get; set; }
    public int ChatTextSize { get; set; } = 20;
    public ExecutionBudget ExecutionBudget { get; set; } = new();
    public bool DarkTheme { get; set; }
    public bool SidebarVisible { get; set; } = true;
    public bool InspectorVisible { get; set; }
    public double InspectorWidth { get; set; } = 400;
    public int InspectorTabIndex { get; set; }
    public bool EnterToSend { get; set; } = true;
    public bool PersistentWorkDefault { get; set; }
    public string GitExecutable { get; set; } = "git";
    public Dictionary<string, string> Drafts { get; set; } = [];
}
public sealed class StateStore
{
    public int SaveCount { get; private set; }
    private readonly string path;
    // Internal snapshots are rewritten frequently. Keep the same data and escaping without pretty-print whitespace.
    private static readonly JsonSerializerOptions SnapshotOptions = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> PathLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object sync;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TranscriptEntry, SanitizedEntry> sanitizedEntries = new();
    private sealed class SanitizedEntry { internal long Revision = -1; internal TranscriptEntry? Value; }
    private TranscriptEntry SanitizeEntry(TranscriptEntry entry)
    {
        var revision = Safety.SecretRevision;
        var cached = sanitizedEntries.GetValue(entry, _ => new SanitizedEntry());
        if (cached.Revision != revision)
        {
            var text = Safety.Redact(entry.Text);
            cached.Value = text == entry.Text ? entry : entry with { Text = text };
            cached.Revision = revision;
        }
        return cached.Value!;
    }
    public StateStore(string directory)
    {
        Directory.CreateDirectory(directory); path = Path.GetFullPath(Path.Combine(directory, "state.json"));
        sync = PathLocks.GetOrAdd(path, _ => new object());
    }
    public AppState Load()
    {
        AppState state;
        lock (sync)
        {
            if (!File.Exists(path)) return new();
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            state = JsonSerializer.Deserialize<AppState>(input) ?? throw new HermesException("이력 파일 손상: 원본을 보존했습니다.");
        }
        // Earlier versions persisted a visible default; use the clean view until explicitly opted in.
        if (!state.Desktop.ConversationDetailsConfigured)
        {
            state.Desktop.ShowProgressSummaries = false;
            state.Desktop.ShowHermesToolMessages = false;
        }
        foreach (var model in state.ModelConnections)
            model.QuotaExhaustedUntil = DailyQuotaRecovery.MigrateResetTime(model.QuotaExhaustedUntil);
        foreach (var process in state.Processes.Where(p => p.BlockKind == "daily_token_quota" && p.DailyQuotaClaimedAt == null))
            process.DailyQuotaResumeAt = DailyQuotaRecovery.MigrateResetTime(process.DailyQuotaResumeAt);
        foreach (var entry in state.Usage.Where(e => e.Status == "started")) { entry.Status = "unknown-after-restart"; entry.Requests = null; entry.Note = "연결 종료 전 최종 usage를 받지 못함"; }
        // A crash between the final message/interrupt request and its terminal
        // acknowledgement must not turn into an automatic continuation.
        foreach (var task in state.Tasks.Where(DeskController.IsRunning))
        {
            if (task.ThreadId is { Length: > 0 } && task.TurnId is { Length: > 0 } &&
                (task.Status == "중단 중" || state.Processes.Any(p => p.TaskId == task.Id && p.ThreadId == task.ThreadId &&
                    p.ResumeIdentity.Length > 0 && (p.Active || p.State == "앱 종료로 중단됨")) ||
                    (task.Status == "실행 중" && task.Transcript.LastOrDefault() is
                    { Kind: "에이전트", Stage: "완료" } last && last.TurnId == task.TurnId)))
            {
                task.Status = task.Status == "중단 중" ? "종료 확인 필요" : "완료 확인 필요";
                if (state.Processes.LastOrDefault(p => p.TaskId == task.Id &&
                    (p.Active || p.State == "앱 종료로 중단됨" && p.ThreadId == task.ThreadId)) is { } prior)
                {
                    prior.State = task.Status;
                    prior.Detail = "이전 실행의 종료를 확인하지 못했습니다. 작업 상태와 실행 기록을 확인하세요.";
                    prior.UserStopped |= task.Status == "종료 확인 필요";
                }
                continue;
            }
            task.Status = "연결 끊김 · 재개 가능";
            task.TurnId = null;
        }
        foreach (var process in state.Processes.Where(p => p.Active)) { process.State = "앱 종료로 중단됨"; process.Detail = "앱이 다시 시작되었습니다. 작업을 확인한 뒤 다시 실행하세요."; }
        return state;
    }
    public void Save(AppState state)
    {
        lock (sync)
        {
        foreach (var id in state.Desktop.Drafts.Keys.ToList()) state.Desktop.Drafts[id] = Safety.Redact(state.Desktop.Drafts[id]);
        foreach (var draft in state.ScheduledDrafts) { draft.Title = Safety.Redact(draft.Title); draft.Prompt = Safety.Redact(draft.Prompt); }
        foreach (var task in state.Tasks)
        {
            task.Title = Safety.Redact(task.Title); task.Diff = Safety.Redact(task.Diff);
            var transcript = task.Transcript;
            List<TranscriptEntry>? sanitized = null;
            for (var index = 0; index < transcript.Count; index++)
            {
                var entry = SanitizeEntry(transcript[index]);
                if (!ReferenceEquals(entry, transcript[index])) (sanitized ??= new List<TranscriptEntry>(transcript))[index] = entry;
            }
            if (sanitized != null) task.Transcript = sanitized;
        }
        foreach (var process in state.Processes) { process.Goal = ExecutionMemory.Clean(process.Goal, 100000); process.Detail = ExecutionMemory.Clean(process.Detail, 4000); }
        CommitSnapshot(state);
        SaveCount++;
        }
    }
    private void CommitSnapshot(AppState state)
    {
        // Never overwrite an interrupted save or another StateStore instance's staging file.
        var suffix = "." + Guid.NewGuid().ToString("N") + ".pending";
        var pending = path + suffix;
        var backupPending = path + ".backup" + suffix;
        using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, state, SnapshotOptions);
            output.Flush(flushToDisk: true);
        }
        try
        {
            if (Directory.Exists(path)) throw new IOException("상태 파일 경로가 폴더입니다.");
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException("상태 파일이 읽기 전용입니다. 속성이나 접근 권한을 자동 변경하지 않았습니다.");
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    // Stage the backup too: a locked backup must not be truncated.
                    if (File.Exists(path)) { File.Copy(path, backupPending, true); File.Move(backupPending, path + ".backup", true); }
                    File.Move(pending, path, true); return;
                }
                catch (Exception ex) when (attempt < 3 && (ex is IOException or UnauthorizedAccessException) && (ex.HResult & 0xffff) is (5 or 32 or 33))
                { Thread.Sleep(40 << attempt); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep both the old state and the complete new snapshot for explicit recovery.
            throw new HermesException("상태 파일을 교체하지 못했습니다. 기존 원본을 보존했습니다. 읽기 전용·접근 권한·다른 프로그램의 파일 잠금을 확인하세요. 복구용 최신 스냅샷: " + pending, ex);
        }
    }
}
public static class Json
{
    public static string Text(this JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
    public static JsonElement? Property(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) ? p : null;
}
