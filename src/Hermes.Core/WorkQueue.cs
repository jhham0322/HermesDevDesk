using System.Security.Cryptography;
using System.Text.Json;
namespace Hermes.Core;
public sealed class WorkRequirement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public bool Planned { get; set; }
    public List<ProjectImage> PendingImages { get; set; } = [];
    public List<ProjectFileAttachment> PendingFiles { get; set; } = [];
    public List<ProjectSkill> PendingSkills { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPendingAttachments => PendingImages.Count + PendingFiles.Count + PendingSkills.Count > 0;

    internal void ClearAttachments()
    {
        PendingImages.Clear();
        PendingFiles.Clear();
        PendingSkills.Clear();
    }
}
public sealed class WorkArtifact
{
    public string Path { get; set; } = "";
    public string Contains { get; set; } = "";
}
public sealed class QueuedWork
{
    public string Id { get; set; } = "";
    public string RequestId { get; set; } = "initial";
    public string Title { get; set; } = "";
    public string Acceptance { get; set; } = "";
    public string Kind { get; set; } = "artifact";
    public string ExpectedOutput { get; set; } = "";
    public List<string> DependsOn { get; set; } = [];
    public List<WorkArtifact> Artifacts { get; set; } = [];
    public int Priority { get; set; }
    public string State { get; set; } = "pending";
    public long EvidenceStart { get; set; }
    public long EvidenceId { get; set; }
    public DateTime? Started { get; set; }
    public int TranscriptStart { get; set; }
    public string Verification { get; set; } = "";
    public string ArtifactDigest { get; set; } = "";
    public bool Terminal => State is "verified" or "cancelled" or "superseded";
}
public sealed class OperationReceipt
{
    public string Key { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string MethodDigest { get; set; } = "";
    public string State { get; set; } = "started";
    public string Result { get; set; } = "";
    public bool ResultReceived { get; set; }
    public int? ExitCode { get; set; }
    public bool RecordingPending { get; set; }
    public string RecordingError { get; set; } = "";
    public OperationResolution? Resolution { get; set; }
    public bool NeedsReview => State is "started" or "unknown" || RecordingPending;
    public override string ToString() => $"[{State}{(RecordingPending ? " / 저장 확인 필요" : "")}] {Key} · 항목 {ItemId}";
}
public sealed record OperationResolution(string PreviousState, string PreviousResult, DateTime At, string Source);
public enum RequirementChange { Append, CancelPending, ReplacePending }
public static class WorkQueue
{
    internal static bool AllVerified(TaskProcess process) => !process.NeedsPlan && process.Items.Count > 0 &&
        process.Requirements.All(r => r.Planned && !r.HasPendingAttachments) && process.Items.All(i => i.Terminal) &&
        process.Items.Any(i => i.State == "verified") && !process.Operations.Any(o => o.NeedsReview);
    internal static bool HasMoreDeliverables(TaskProcess process, QueuedWork current) =>
        process.Items.Any(item => item.Id != current.Id && !item.Terminal);
    internal static string IntermediateAnswerHint(QueuedWork item) =>
        $"More deliverables remain. Send the observed result in an assistant progress message, then call hermes_task verify_item with itemId={item.Id}, verification (10+ chars), startNext=true. Wait for the next item before executing it.";
    public static QueuedWork? Next(TaskProcess process) => process.Items.Where(i => i.State is "pending" or "running")
        .Where(i => i.DependsOn.All(d => process.Items.Single(x => x.Id == d).State == "verified"))
        .OrderBy(i => i.State == "running" ? 0 : 1).ThenBy(i => i.Priority).ThenBy(i => process.Items.IndexOf(i)).FirstOrDefault();
    public static void Validate(IReadOnlyList<QueuedWork> items)
    {
        var byId = new Dictionary<string, QueuedWork>(StringComparer.Ordinal);
        var unfinishedOutputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var label = string.IsNullOrWhiteSpace(item.Id) ? item.Title : item.Id;
            if (string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 80)
                throw new HermesException($"작업 항목 '{label}': id는 1~80자여야 합니다.");
            if (!byId.TryAdd(item.Id, item))
                throw new HermesException($"작업 항목 '{item.Id}': id가 중복되었습니다.");
            if (string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 1000)
                throw new HermesException($"작업 항목 '{item.Id}': title은 1~1000자여야 합니다.");
            if (string.IsNullOrWhiteSpace(item.Acceptance) || item.Acceptance.Length > 4000)
                throw new HermesException($"작업 항목 '{item.Id}': acceptance에 완료 조건을 입력하세요.");
            if (item.Kind is not ("artifact" or "evidence" or "answer"))
                throw new HermesException($"작업 항목 '{item.Id}': kind는 artifact, evidence, answer 중 하나여야 합니다.");
            if (item.Kind == "artifact" && (item.Artifacts.Count == 0 || item.Artifacts.Any(a => string.IsNullOrWhiteSpace(a.Path))))
                throw new HermesException($"작업 항목 '{item.Id}': artifact에는 artifacts에 산출물 path가 필요합니다.");
            if (item.Kind == "artifact" && !item.Terminal)
            {
                foreach (var artifact in item.Artifacts)
                {
                    var path = artifact.Path.Replace('\\', '/');
                    var normalized = string.Join('/', path.Split('/').Where(segment => segment.Length > 0 && segment != "."));
                    if (normalized.Length == 0 || path.EndsWith('/'))
                        throw new HermesException($"작업 항목 '{item.Id}': 폴더 대신 실제 결과 파일 하나를 산출물로 지정하세요.");
                    if (unfinishedOutputs.TryGetValue(normalized, out var earlier) && earlier != item.Id)
                        throw new HermesException($"작업 항목 '{earlier}'와 '{item.Id}'가 같은 결과 파일을 사용합니다. 완료 조건을 한 항목으로 합치세요.");
                    unfinishedOutputs[normalized] = item.Id;
                }
            }
            if (item.Kind == "evidence" && string.IsNullOrWhiteSpace(item.ExpectedOutput))
                throw new HermesException($"작업 항목 '{item.Id}': evidence에는 실제 검증 출력에서 확인할 expectedOutput이 필요합니다.");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        void Visit(QueuedWork item)
        {
            if (visited.Contains(item.Id)) return;
            if (!visiting.Add(item.Id))
                throw new HermesException($"작업 항목 '{item.Id}': dependsOn에 순환이 있습니다.");
            foreach (var dependency in item.DependsOn)
            {
                if (!byId.TryGetValue(dependency, out var previous))
                    throw new HermesException($"작업 항목 '{item.Id}': dependsOn의 '{dependency}' 항목을 찾을 수 없습니다.");
                if (previous.State is "cancelled" or "superseded" && !item.Terminal)
                    throw new HermesException($"작업 항목 '{item.Id}': dependsOn의 '{dependency}' 항목이 취소되었거나 대체되었습니다.");
                Visit(previous);
            }
            visiting.Remove(item.Id);
            visited.Add(item.Id);
        }
        foreach (var item in items) Visit(item);
    }
    public static string CheckArtifacts(string root, QueuedWork item)
    {
        var facts = new List<string>();
        foreach (var check in item.Artifacts)
        {
            var path = Safety.Resolve(root, check.Path);
            if (!File.Exists(path)) throw new HermesException("완료 산출물이 없습니다: " + check.Path);
            if (check.Contains.Length > 0 && (new FileInfo(path).Length > 10000000 || !File.ReadAllText(path).Contains(check.Contains, StringComparison.Ordinal))) throw new HermesException("산출물 완료 조건이 충족되지 않았습니다: " + check.Path);
            using var input = File.OpenRead(path); facts.Add(check.Path + ":" + Convert.ToHexString(SHA256.HashData(input)));
        }
        return ExecutionBudget.Digest(facts);
    }
    public static string Summary(TaskProcess p, int offset = 0)
    {
        var next = Next(p);
        // Summary is also persisted as Checkpoint. Never embed a previous snapshot into the new one.
        return JsonSerializer.Serialize(new { offset, itemCount = p.Items.Count, requestCount = p.Requirements.Count,
            goal = Excerpt(p.Goal, 4000), next = next == null ? null : NextState(next),
            completed = p.Items.Where(i => i.State == "verified").Skip(offset).Take(30).Select(VerifiedEvidence),
            remaining = p.Items.Where(i => !i.Terminal).Skip(offset).Take(30).Select(i => new { i.Id, i.Title, i.State, i.DependsOn }),
            requests = p.Requirements.Skip(offset).Take(20).Select(r => new { r.Id, r.Planned, text = Excerpt(r.Text, 800) }),
            operations = p.Operations.Skip(Math.Max(0, p.Operations.Count - 12)).Select(OperationReference),
            blocked = new { p.BlockKind, p.BudgetReason }, checkpointRef = p.Id });
    }

    private static string Excerpt(string text, int limit) => text.Length <= limit ? text : text[..limit] + " [excerpt; full text kept in local history]";
    private static object NextState(QueuedWork item) => new { item.Id, item.Title, item.State, item.Kind, item.Acceptance, item.ExpectedOutput, item.DependsOn, item.Artifacts };
    private static object VerifiedEvidence(QueuedWork item) => new { item.Id, item.EvidenceId, verification = Excerpt(item.Verification, 600), item.ArtifactDigest };
    private static object OperationReference(OperationReceipt operation) =>
        new { operation.Key, operation.ItemId, operation.State, operation.MethodDigest, operation.ExitCode, operation.ResultReceived, operation.RecordingPending };

    internal static string ShortContinuation(TaskProcess process, string recovery)
    {
        var next = Next(process);
        var pending = process.Requirements.Where(r => !r.Planned).ToArray();
        var result = JsonSerializer.Serialize(new
        {
            next = next == null ? null : new { next.Id, title = Excerpt(next.Title, 100), acceptance = Excerpt(next.Acceptance, 240) },
            todo = process.Items.Where(i => !i.Terminal && i != next).Take(2)
                .Select(i => new { i.Id, title = Excerpt(i.Title, 80) }),
            remaining = process.Items.Count(i => !i.Terminal),
            verified = process.Items.Count(i => i.State == "verified"),
            pending = pending.Length,
            requestIds = pending.Take(3).Select(r => r.Id),
            recovery
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return result;
    }

    internal static string ContinuationSummary(TaskProcess process)
    {
        var next = Next(process);
        var latest = process.Requirements.LastOrDefault();
        // Exact pending user directions are not replaced by an inferred summary. Existing trusted
        // instructions are supplied separately by the engine; a checkpoint is not permission.
        return JsonSerializer.Serialize(new
        {
            recordType = "work_checkpoint_v2", checkpointRef = process.Id,
            originalObjective = latest?.Text == process.Goal ? null : process.Goal,
            latestUserRequest = latest == null ? null : new { latest.Id, latest.Text },
            pendingUserRequests = process.Requirements.Where(r => !r.Planned && r != latest).Select(r => new { r.Id, r.Text }),
            plannedRequestRefs = process.Requirements.Where(r => r.Planned && r != latest).Select(r => r.Id),
            verifiedEvidence = process.Items.Where(i => i.State == "verified").TakeLast(30).Select(VerifiedEvidence),
            verifiedItemRefs = process.Items.Where(i => i.State == "verified").Select(i => i.Id),
            operationReceipts = process.Operations.Where(o => o.NeedsReview).Concat(process.Operations.Where(o => !o.NeedsReview).TakeLast(12)).Select(OperationReference),
            blockers = new { process.BlockKind, process.BudgetReason, state = process.State },
            nextAction = next == null ? null : NextState(next),
            remaining = process.Items.Where(i => !i.Terminal).Select(i => new { i.Id, i.State, i.DependsOn })
        });
    }
}
public sealed partial class DeskController
{
    internal string QueueRequirement(WorkItem task, string text, RequirementChange change = RequirementChange.Append, IReadOnlyList<ProjectImage>? images = null, IReadOnlyList<ProjectFileAttachment>? files = null, IReadOnlyList<ProjectSkill>? skills = null)
    {
        var p = ActiveProcess(task) ?? State.Processes.LastOrDefault(x => x.TaskId == task.Id && x.ContinuationEnabled && x.State != "완료") ?? throw new HermesException("이어갈 작업이 없습니다.");
        if (!Enum.IsDefined(change)) throw new HermesException("요구 변경 모드를 확인하세요.");
        text = ExecutionMemory.Clean(text, 100000); if (text.Length == 0) throw new HermesException("요구 내용을 입력하세요.");
        company?.SetFinalReplyOnly(task.Id, false);
        if (change != RequirementChange.Append)
            foreach (var item in p.Items.Where(i => !i.Terminal)) item.State = change == RequirementChange.CancelPending ? "cancelled" : "superseded";
        p.Decision = null; p.DecisionTurnId = ""; p.StagnantRounds = 0;
        if (change != RequirementChange.Append) foreach (var r in p.Requirements) { r.Planned = true; r.ClearAttachments(); }
        if (change == RequirementChange.CancelPending) { p.NeedsPlan = false; p.Checkpoint = "사용자가 미완료 항목을 취소했습니다. 완료된 산출물은 보존합니다."; SaveCheckpoint(p); return "cancelled"; }
        var requirement = new WorkRequirement { Text = text, Planned = task.ThreadLearningVersion == 1, PendingImages = images?.ToList() ?? [], PendingFiles = files?.ToList() ?? [], PendingSkills = skills?.ToList() ?? [] }; p.Requirements.Add(requirement); p.NeedsPlan = task.ThreadLearningVersion != 1; p.Updated = DateTime.UtcNow; SaveCheckpoint(p); return requirement.Id;
    }
    private static string QueueReply(TaskProcess p, string? turnId, int offset, bool compact)
    {
        var summary = WorkQueue.Summary(p, offset);
        var digest = ExecutionBudget.Digest([turnId ?? "", summary]);
        if (compact && digest == p.LastQueueReplyDigest)
        {
            p.CompactStatusReplies++;
            var next = WorkQueue.Next(p);
            return JsonSerializer.Serialize(new
            {
                state = "unchanged", itemId = next?.Id, itemState = next?.State,
                hint = WorkQueue.AllVerified(p) ? "All planned checks passed. Deliver the final answer now." :
                    "Do not poll; use the previous queue. Explicit offset=0 returns the full first page."
            });
        }
        p.LastQueueReplyDigest = digest;
        return summary;
    }
    private string ManageWorkQueue(WorkItem task, TaskProcess p, JsonElement args)
    {
        var action = args.Text("action");
        if (action == "status")
        {
            p.StatusRequests++;
            var offset = 0;
            var explicitOffset = args.Property("offset");
            if (explicitOffset is { } page && (page.ValueKind != JsonValueKind.Number || !page.TryGetInt32(out offset) || offset < 0))
                throw new DispatchRejection("status_offset", "offset", "correct_input", "offset은 0 이상의 정수입니다.");
            return QueueReply(p, task.TurnId, offset, compact: explicitOffset == null);
        }
        if (action == "read_request")
        {
            var r = p.Requirements.SingleOrDefault(r => r.Id == args.Text("requestId")) ??
                throw new DispatchRejection("unknown_requirement", "requestId", "use_saved_request_id", "요구 ID를 확인하세요.");
            var offset = 0;
            if (args.Property("offset") is { } page && (page.ValueKind != JsonValueKind.Number || !page.TryGetInt32(out offset) || offset < 0))
                throw new DispatchRejection("request_offset", "offset", "correct_input", "offset은 0 이상의 정수입니다.");
            offset = Math.Min(offset, r.Text.Length);
            return r.Text.Substring(offset, Math.Min(8000, r.Text.Length - offset));
        }
        if (action == "plan")
        {
            if (p.RequirePlan && WorkQueue.AllVerified(p))
                throw new DispatchRejection("already_verified", "items", "final_answer", "저장된 요구의 검증이 모두 끝났습니다. 반복 계획 대신 결과를 전달하세요.");
            if (args.Property("items") is not { ValueKind: JsonValueKind.Array } plan || plan.GetArrayLength() is < 1 or > 200)
                throw new DispatchRejection("plan_items", "items", "correct_plan", "plan의 items에 1~200개 작업 항목을 입력하세요.");
            List<QueuedWork> incoming;
            try { incoming = plan.Deserialize<List<QueuedWork>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!; }
            catch (JsonException ex) { throw new DispatchRejection("plan_format", "items", "correct_plan", $"작업 계획 JSON 형식을 확인하세요. 오류 위치: {ex.Path}"); }
            if (incoming.Any(item => item == null))
                throw new HermesException("plan의 items에는 빈 항목을 넣을 수 없습니다.");
            var candidate = JsonSerializer.Deserialize<List<QueuedWork>>(JsonSerializer.Serialize(p.Items))!;
            var incomingIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in incoming)
            {
                item.Id = ExecutionMemory.Clean(item.Id ?? "", 80).Trim(); item.Title = ExecutionMemory.Clean(item.Title ?? "", 1000); item.Acceptance = ExecutionMemory.Clean(item.Acceptance ?? "", 4000); item.ExpectedOutput = ExecutionMemory.Clean(item.ExpectedOutput ?? "", 4000);
                if (!incomingIds.Add(item.Id))
                    throw new HermesException($"작업 항목 '{item.Id}': 현재 계획 요청에서 id가 중복되었습니다.");
                item.RequestId = ExecutionMemory.Clean(item.RequestId ?? "initial", 80).Trim();
                item.Kind = (item.Kind ?? "").Trim().ToLowerInvariant();
                item.DependsOn = (item.DependsOn ?? []).Select(id => ExecutionMemory.Clean(id ?? "", 80).Trim()).Distinct(StringComparer.Ordinal).ToList();
                item.Artifacts ??= [];
                if (item.Artifacts.Any(artifact => artifact == null))
                    throw new HermesException($"작업 항목 '{item.Id}': artifacts에는 빈 항목을 넣을 수 없습니다.");
                foreach (var artifact in item.Artifacts) { artifact.Path = ExecutionMemory.Clean(artifact.Path ?? "", 1000); artifact.Contains = ExecutionMemory.Clean(artifact.Contains ?? "", 4000); }
                if (!p.Requirements.Any(r => r.Id == item.RequestId)) throw new DispatchRejection("request_id", "items.requestId", "use_request_id", "원문 요구 ID를 확인하세요. For the original request omit requestId or use initial.");
                var existing = candidate.SingleOrDefault(i => i.Id == item.Id);
                if (existing != null) { if (existing.RequestId != item.RequestId || existing.Title != item.Title || existing.Acceptance != item.Acceptance || existing.Kind != item.Kind || existing.ExpectedOutput != item.ExpectedOutput || JsonSerializer.Serialize(existing.Artifacts) != JsonSerializer.Serialize(item.Artifacts) || !existing.DependsOn.SequenceEqual(item.DependsOn)) throw new DispatchRejection("immutable_item", "items.id", "follow_next", "기존 작업의 완료 조건을 덮어쓸 수 없습니다. 임의로 대체 작업을 추가하지 마세요."); if (!existing.Terminal) existing.Priority = item.Priority; }
                else { item.State = "pending"; item.EvidenceId = item.EvidenceStart = 0; item.Started = null; item.TranscriptStart = 0; item.Verification = item.ArtifactDigest = ""; candidate.Add(item); }
            }
            try { WorkQueue.Validate(candidate); }
            catch (HermesException ex) { throw new DispatchRejection("invalid_plan", "items", "correct_plan", ex.Message); }
            // Reject a bad output path before saving an uneditable plan. Keep the
            // verification-time Resolve as well: the filesystem can change.
            foreach (var item in incoming.Where(i => i.Kind == "artifact"))
            foreach (var file in item.Artifacts)
            {
                try { Safety.Resolve(Project(task).Root, file.Path); }
                catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
                {
                    throw new DispatchRejection("artifact_path", "items.artifacts.path", "use_project_relative_path",
                        $"항목 '{item.Id}': 프로젝트 안의 상대 파일 경로가 필요합니다. " + ex.Message);
                }
            }
            p.Items = candidate;
            foreach (var request in p.Requirements.Where(r => candidate.Any(i => i.RequestId == r.Id && i.State != "superseded"))) request.Planned = true;
            p.NeedsPlan = p.Requirements.Any(r => !r.Planned); p.Decision = null;
            if (p.RequirePlan && !p.NeedsPlan && WorkQueue.Next(p) is { } first) StartQueueItem(task, p, first);
            SaveCheckpoint(p);
            company?.SetPlanOnly(task.Id, p.NeedsPlan);
            return QueueReply(p, task.TurnId, 0, compact: false);
        }
        var selected = p.Items.SingleOrDefault(i => i.Id == args.Text("itemId"));
        if (selected == null)
        {
            var nextItem = WorkQueue.Next(p);
            var hint = nextItem == null ? "작업 항목 ID를 확인하세요." :
                nextItem is { State: "running", Kind: "answer" } && WorkQueue.HasMoreDeliverables(p,nextItem)
                    ? WorkQueue.IntermediateAnswerHint(nextItem)
                    : $"Use itemId={nextItem.Id} ({nextItem.State}). No status lookup needed.";
            throw new DispatchRejection("unknown_item", "itemId", "use_saved_item_id", hint);
        }
        if (selected.State == "verified") return "이미 검증 완료된 항목입니다. 부작용을 다시 실행하지 마세요. " + selected.Verification +
            (WorkQueue.AllVerified(p) ? "\nAll planned checks passed. Deliver the final answer now." : "");
        if (selected.Terminal) throw new HermesException("취소·대체된 항목은 실행할 수 없습니다.");
        if (selected.State == "pending" && action is "start_item" or "verify_item")
        {
            var waitingOn = selected.DependsOn.Where(id => !p.Items.Any(item => item.Id == id && item.State == "verified")).ToArray();
            if (waitingOn.Length != 0)
                return $"작업 대기: {string.Join(", ", waitingOn)} 먼저 완료해야 {selected.Id} 항목을 실행하거나 검증할 수 있습니다. 상태는 변경하지 않았습니다.";
        }
        if (action == "start_item")
        {
            if (WorkQueue.Next(p)?.Id != selected.Id) throw new DispatchRejection("queue_order", "itemId", "follow_next", "현재 실행 가능한 우선 항목·의존관계를 확인하세요.");
            if (selected.State != "running")
            {
                StartQueueItem(task, p, selected);
                SaveCheckpoint(p);
            }
            return "항목 실행 중. 완료 조건: " + selected.Acceptance;
        }
        if (action != "verify_item" || selected.State != "running") throw new DispatchRejection("not_running", "itemId", "follow_next", "진행 중인 항목의 실제 검증만 완료 처리할 수 있습니다.");
        var verification = ExecutionMemory.Clean(args.Text("verification"), 4000); if (verification.Length < 10) throw new DispatchRejection("verification_required", "verification", "correct_input", "관측한 검증 근거를 10자 이상 입력하세요.");
        if (selected.Kind == "answer")
        {
            var delivered = selected.Started is { } started
                ? task.Transcript.LastOrDefault(e => e.At >= started && e.Kind == "에이전트" && !string.IsNullOrWhiteSpace(e.Text))?.Text
                : task.Transcript.Skip(selected.TranscriptStart).LastOrDefault(e => e.Kind == "에이전트" && e.Text.Length >= 10)?.Text;
            if (delivered == null && WorkQueue.HasMoreDeliverables(p,selected))
                throw new DispatchRejection("answer_required", "action", "deliver_progress_then_verify", WorkQueue.IntermediateAnswerHint(selected));
            if (delivered == null) throw new DispatchRejection("answer_required", "action", "deliver_answer", "실제 전달된 답변이 없습니다. For a final answer item send the requested answer directly, not verify_item.");
            selected.ArtifactDigest = ExecutionBudget.Digest([delivered]);
        }
        else if (p.RequirePlan && selected.Kind == "artifact")
        {
            selected.ArtifactDigest = WorkQueue.CheckArtifacts(Project(task).Root, selected);
        }
        else
        {
            var id = args.Property("evidenceId") is { ValueKind: JsonValueKind.Number } supplied && supplied.TryGetInt64(out var value) ? value : 0;
            var proof = Memory.Recent(MemoryScope(task), task.Id).SingleOrDefault(e => e.Id == id && e.Id > selected.EvidenceStart && e.Succeeded && e.Tool is not ("workflow.report" or "provider" or "memory"));
            if (proof == null) throw new DispatchRejection("invalid_evidence", "evidenceId", "cite_current_success", "항목 시작 후 성공한 실제 검증 evidenceId가 필요합니다.");
            if (selected.Kind == "evidence" && !Memory.OutcomeContains(MemoryScope(task), task.Id, proof.Id, selected.ExpectedOutput)) throw new DispatchRejection("output_mismatch", "evidenceId", "compare_expected_output", "실행 출력이 항목의 완료 조건과 일치하지 않습니다. Expected literal: " + ExecutionMemory.Clean(selected.ExpectedOutput, 120) + ". Do not invent extra tasks or repeat an identical command; report any unresolvable mismatch.");
            if (selected.Kind == "artifact") selected.ArtifactDigest = WorkQueue.CheckArtifacts(Project(task).Root, selected);
            selected.EvidenceId = id;
        }
        RecordItemCompletion(p, selected, verification);
        var next = WorkQueue.Next(p);
        var startNext = !p.NeedsPlan && next != null && args.Property("startNext") is { ValueKind: JsonValueKind.True };
        if (startNext) StartQueueItem(task, p, next!);
        SaveCheckpoint(p);
        if (WorkQueue.AllVerified(p))
        {
            if (p.RequirePlan && !p.UserStopped && p.BlockKind.Length == 0) company?.SetFinalReplyOnly(task.Id, true);
            return "완료: " + selected.Id + ". 모든 계획 항목이 검증되었습니다. Do not run more tools, status or verification. Deliver the final answer now.";
        }
        return "완료: " + selected.Id + (startNext
            ? "\n다음 항목 실행 시작: " + JsonSerializer.Serialize(next)
            : next == null ? ". 다음: 최종 결과 전달" : $". 다음: {next.Id}. Call start_item with itemId={next.Id} before continuing.");
    }

    private void StartQueueItem(WorkItem task, TaskProcess process, QueuedWork item)
    {
        if (item.State == "running") return;
        item.Started = DateTime.UtcNow;
        item.State = "running";
        item.TranscriptStart = task.Transcript.Count;
        if (item.Kind == "evidence" || !process.RequirePlan)
            item.EvidenceStart = Memory.Recent(MemoryScope(task), task.Id).Select(e => e.Id).DefaultIfEmpty().Max();
    }

    private static void RecordItemCompletion(TaskProcess process, QueuedWork item, string verification)
    {
        item.State = "verified";
        item.Verification = verification;
        process.Decision = null;
        process.Checkpoint = "완료: " + item.Id;
    }
}
