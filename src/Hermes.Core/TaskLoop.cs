using System.Text.Json;

namespace Hermes.Core;

public sealed partial class DeskController
{
    private readonly Dictionary<string, CancellationTokenSource> loopWaits = [];
    private const string LegacyLoopInstructions = " Continue the authorized whole objective using this existing thread tool contract. Internal tool call counts are unlimited. Preserve every added user requirement and do not stop merely after a partial answer. Report complete only with concrete verification and successful evidenceId for tool work, or a real external blocker; never replay completed or uncertain effects. User stop, approval, provider limits and repeated failures remain binding.";
    private const string LoopInstructions = " If the host already saved an initial item, use it. Otherwise call hermes_task plan before execution. Plan deliverables, not internal steps. When reading input before creating an output, describe both steps to the user but plan ONE artifact item; read and write under that item. Intermediate answer items require a visible message before verify_item. For a bug fix, put reproduce, edit, test in ONE item with the final passing check. An expected initial failure cannot count as success or be verified. For a read-only lookup with unknown output use one answer item, perform the requested read, then report its actual result directly without verify_item. Never guess an expectedOutput. Use artifact with artifacts:[{path}] for a local file, or evidence with expectedOutput set to literal text from the verification tool output. Acceptance may be short but must state the check. For dependsOn, use exact IDs from the same plan or saved plan, never the item itself. Plan starts the first eligible item automatically. Run the smallest check once and send verify_item with startNext=true to start the next item in the same call. Use start_item only when no item is already running. Never poll status; use next from plan or verify_item. Use only project-relative artifact paths. For evidence cite the successful evidenceId from this item, with verification of 10+ characters. For the last answer item, deliver a final answer and let the host mark it complete. The host closes the work automatically after all planned items are checked and the turn succeeds. Preserve verified items and plan each added request by its requestId. Use stable operationId values and never replay uncertain effects. Stop only for a real external blocker, using blocked with its specific reason. Keep progress concise.";
    private static readonly object[] LoopTools = [new
    {
        type = "function", name = "hermes_task", description = "Manage a persistent verified work queue. Plan outcomes only. For repair make ONE item for reproduce + fix + passing test, never a separate failed-test item. Each item needs an id, title, short acceptance, and kind. artifact requires artifacts with paths; evidence requires a KNOWN literal expectedOutput. For read then write plan only the resulting artifact; the read command is a prerequisite, not an answer item. For read-only investigation of UNKNOWN content plan kind=answer, read once, then give the final answer directly; never invent evidence or plan bookkeeping tasks. dependsOn refers to exact item IDs. Correct an invalid field as indicated by the host and resubmit the plan. requestId defaults to initial; cover every pending request. start_item selects the next eligible item; verify_item requires itemId and verification (10+ chars). For evidence use an actual successful evidenceId since item start. Avoid status polling; explicit offset=0 refreshes a prior response. Completed items cannot be rerun. status/read_request retrieve saved requirements. complete is accepted only after every requirement/item is verified. blocked is only for a real external blocker, never an internal stage boundary or remaining work.",
        inputSchema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{"action":{"type":"string","enum":["complete","blocked","plan","start_item","verify_item","status","read_request"]},"verification":{"type":"string","minLength":10,"maxLength":4000,"description":"Required for verify_item. Report the actual observed result, not a planned check."},"evidenceId":{"type":"integer"},"itemId":{"type":"string"},"startNext":{"type":"boolean"},"requestId":{"type":"string"},"offset":{"type":"integer","minimum":0},"blockerType":{"type":"string","enum":["credential","approval","provider_limit","external_dependency","user_decision"]},"items":{"type":"array","minItems":1,"maxItems":200,"items":{"type":"object","properties":{"id":{"type":"string"},"requestId":{"type":"string"},"title":{"type":"string"},"acceptance":{"type":"string","minLength":1,"maxLength":4000,"description":"Short observable completion condition."},"kind":{"type":"string","enum":["artifact","evidence","answer"]},"expectedOutput":{"type":"string","description":"Required for evidence items. Literal text to match in successful tool output."},"dependsOn":{"type":"array","description":"Exact IDs of prerequisites in this or the saved plan.","items":{"type":"string"}},"priority":{"type":"integer"},"artifacts":{"type":"array","description":"Required for artifact items; declare the paths to verify.","items":{"type":"object","properties":{"path":{"type":"string","description":"Project-relative output file only; no absolute paths or parent escapes."},"contains":{"type":"string"}},"required":["path"],"additionalProperties":false}}},"required":["id","title","acceptance","kind"],"additionalProperties":false}}},"required":["action"],"additionalProperties":false}""")
    }];
    public static bool IsPlainConversation(string prompt) => System.Text.RegularExpressions.Regex.IsMatch(prompt.Trim(),
        @"^(?:안녕(?:하세요|하십니까)?|안녕하세요\s*반가워요|반가워(?:요|습니다)?|고마워(?:요)?|감사합니다|(?:넌|너는|당신은|네가)\s*누구(?:야|냐|예요|세요|인가요|입니까)?|(?:무슨|어떤)\s*모델(?:이야|이냐|인가요|이에요|인가|입니까)|(?:네|너의|당신의)\s*(?:이름|모델(?:명)?)\s*(?:이|은|는)?\s*(?:뭐야|뭐예요|뭔가요|뭐지)|hello|hi|hey|thanks|thank you|who are you|what model are you)[.!?。！？]*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static bool IsQuickAnswer(string prompt)
    {
        var text = prompt.Trim();
        if (text.Length is 0 or > 240 || text.Contains('\n') || text.Contains('\r')) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(text,
            @"^(?:(?:첨부한 이미지와 파일을 확인하고 내용을 설명해 주세요\.)|(?:[^.?;]+(?:의미|뜻|차이|내용|역할|동작|사용법)(?:을|를|이|가|은|는)?\s*(?:간단히\s*)?(?:설명해\s*줘|설명해\s*주세요|알려\s*줘|알려\s*주세요|뭐야)[.?]?)|(?:What (?:is|does) [^;!?]{1,160}\?))$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            && !System.Text.RegularExpressions.Regex.IsMatch(text, @"수정|삭제|설치|배포|작성|생성|테스트|그리고|후에|\band\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static void StartQuickAnswer(WorkItem task, TaskProcess process)
    {
        process.Requirements[0].Planned = true;
        process.NeedsPlan = false;
        process.Items.Add(new QueuedWork
        {
            Id = "quick-answer", Title = "요청에 답변", Kind = "answer",
            Acceptance = "요청한 내용을 최종 답변으로 전달", State = "running",
            Started = DateTime.UtcNow, TranscriptStart = task.Transcript.Count
        });
    }

    public IReadOnlyList<TaskProcess> Processes => State.Processes.OrderByDescending(p => p.Started).ToList();
    private TaskProcess? ActiveProcess(WorkItem task) => State.Processes.LastOrDefault(p => p.TaskId == task.Id && p.Active);
    internal TaskProcess BeginProcess(WorkItem task, string goal, bool requirePlan = false)
    {
        if (ActiveProcess(task) != null) throw new HermesException("이 작업에는 이미 실행 중인 프로세스가 있습니다.");
        State.Desktop.ExecutionBudget.Validate();
        var process = new TaskProcess { TaskId = task.Id, ThreadId = task.ThreadId ?? "", Goal = ExecutionMemory.Clean(goal, 100000), Budget = State.Desktop.ExecutionBudget.Copy(), ContinuationEnabled = true, Requirements = [new WorkRequirement { Id = "initial", Text = ExecutionMemory.Clean(goal, 100000) }], RequirePlan = requirePlan, NeedsPlan = requirePlan || task.ThreadLearningVersion != 1 && System.Text.RegularExpressions.Regex.Matches(goal, @"(?m)^\s*(?:[-*]|[A-Z][.)]|\d+[.)])\s+\S", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100)).Count >= 2 };
        process.LastProgressDigest = ProgressDigest(task); process.StageProgressDigest = process.LastProgressDigest;
        task.Transcript.Add(TranscriptPresentation.Host("분석", $"단계 실행 시작 · {process.Budget.MaxRounds}라운드 / {process.Budget.MaxMinutes}분 · 도구 호출 횟수 상한 없음. 정상 진척이 있으면 내부 단계를 자동으로 이어가며 사용자 지정 정지와 외부 제한은 유지합니다."));
        State.Processes.Add(process); return process;
    }
    private void EndProcess(WorkItem task, string state, string detail)
    {
        if (loopWaits.Remove(task.Id, out var wait)) { wait.Cancel(); wait.Dispose(); }
        if (ActiveProcess(task) is not { } process) return;
        process.State = state; process.Detail = ExecutionMemory.Clean(detail, 4000); process.Updated = DateTime.UtcNow;
    }
    private async Task InterruptStoppedTurnAsync(WorkItem task, string turnId)
    {
        try { if (Engine != null) await Engine.RequestAsync("turn/interrupt", new { threadId = task.ThreadId, turnId }); }
        catch (Exception ex) { AppLog.Write(ex, "loop-stop-late-turn"); }
    }
    public async Task StopProcessAsync(string id)
    {
        var process = State.Processes.SingleOrDefault(p => p.Id == id) ?? throw new HermesException("프로세스를 찾을 수 없습니다.");
        if (process.DailyQuotaResumeAt != null || (process.DailyQuotaClaimedAt != null && !process.Active)) { CancelDailyQuotaResume(id); return; }
        if (!process.Active) return;
        var task = State.Tasks.SingleOrDefault(t => t.Id == process.TaskId);
        if (task == null) { process.State = "종료됨"; Save(); return; }
        process.UserStopped = true;
        await StopAsync(task);
    }
    internal string DecideProcess(WorkItem task, JsonElement args, string turnId)
    {
        var process = ActiveProcess(task) ?? throw new HermesException("활성 완료 루프가 없습니다.");
        var action = args.Text("action");
        if (process.BlockKind == "project_boundary") throw new DispatchRejection("project_boundary", "cwd/inputFiles", "report_blocker_no_retry", process.Detail);
        if (action is not ("plan" or "start_item" or "verify_item" or "status" or "read_request" or "complete" or "blocked"))
            throw new DispatchRejection("invalid_action", "action", process.NeedsPlan ? "plan" : "follow_next", "지원하는 작업 동작을 지정하세요.");
        // The final answer is the deliverable, not a separately verifiable check. Convert
        // a premature completion request into a request for actual text, never a receipt.
        if ((action is "complete" or "verify_item") && turnId.Length > 0 && task.TurnId == turnId &&
            process.RequirePlan && !process.NeedsPlan && !process.UserStopped && process.Decision == null &&
            process.BlockKind.Length == 0 && !Approvals.Any(a => a.Params.Text("threadId") == task.ThreadId) &&
            process.Requirements.All(r => r.Planned && !r.HasPendingAttachments) &&
            process.Items.Where(i => !i.Terminal).ToArray() is [{ Kind: "answer", State: "running" } answer] &&
            (args.Text("itemId") == answer.Id || action == "complete" && args.Property("itemId") == null) &&
            !process.Operations.Any(o => o.NeedsReview) &&
            process.Operations.LastOrDefault(o => o.ItemId == answer.Id) is { State: "completed", ResultReceived: true, ExitCode: 0 } &&
            !task.Transcript.Any(e => e.Kind == "에이전트" && e.Stage == "완료" && e.TurnId == turnId && e.At >= answer.Started))
        {
            company?.SetFinalReplyOnly(task.Id, true);
            return JsonSerializer.Serialize(new { state = "answer_pending", verified = false, itemId = answer.Id,
                nextAction = "deliver_final_answer", hint = "The final answer has not been delivered. Report the observed result and any unresolved limitations now, without another tool call." });
        }
        if (action is "plan" or "start_item" or "verify_item" or "status" or "read_request") return ManageWorkQueue(task, process, args);
        var verification = ExecutionMemory.Clean(args.Text("verification"), 4000);
        if (action is not ("complete" or "blocked") || verification.Length < 10) throw new DispatchRejection("verification_required", "verification", "correct_input", "완료 검증 결과 또는 외부 차단 원인을 10자 이상 입력하세요.");
        if (action == "blocked")
        {
            var reason = args.Text("blockerType");
            if (System.Text.RegularExpressions.Regex.IsMatch(verification, "(internal|stage|내부|단계).*(budget|limit|예산|횟수)", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)) && !System.Text.RegularExpressions.Regex.IsMatch(verification, "provider|quota|billing|공급자|과금|인증", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))) throw new HermesException("내부 단계·도구 횟수는 외부 차단 사유가 아닙니다. 저장된 다음 미완료 항목을 계속하세요.");
            if (reason.Length == 0 && !System.Text.RegularExpressions.Regex.IsMatch(verification, "credential|authentication|login|approval|permission|unavailable|quota|rate.limit|user.decision|자격|인증|로그인|승인|권한|사용자.*입력|외부.*불가", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))) throw new HermesException("미완료 작업이나 내부 단계 경계는 외부 차단이 아닙니다. 남은 항목을 계속하세요.");
            process.BlockKind = reason.Length == 0 ? "external_dependency" : reason;
        }
        if (action == "complete")
        {
            if (process.NeedsPlan || process.Requirements.Any(r => !r.Planned && r.Id != "initial") || process.Items.Any(i => !i.Terminal) || process.Operations.Any(o => o.NeedsReview)) throw new HermesException("미완료·미계획 요구 또는 결과 미확인 실행이 남아 있습니다. 다음 작업을 이어가세요.");
            if (process.Items.Count > 0)
            {
                if (process.Requirements.Any(r => !r.Planned)) throw new HermesException("모든 원문 요구를 작업 항목에 연결하세요.");
                process.Decision = action; process.DecisionTurnId = turnId; process.Detail = verification; Save(); return "모든 작업 항목의 기록·검증 근거를 확인했습니다. 최종 결과를 전달하세요.";
            }

            var attempts = Memory.Recent(MemoryScope(task), task.Id).Where(e => e.Id > task.ProcessEvidenceStart && e.Tool is not ("workflow.report" or "provider" or "memory")).ToList();
            var proof = args.Property("evidenceId");
            if (attempts.Count > 0 && (proof is not { ValueKind: JsonValueKind.Number } || !proof.Value.TryGetInt64(out var id) || !attempts.Any(e => e.Id == id && e.Succeeded)))
                throw new HermesException("이번 프로세스에서 성공한 실제 도구 실행 evidenceId와 목표 검증 결과가 필요합니다. 실패 근거나 이전 실행 근거는 사용할 수 없습니다.");
            if (proof is { ValueKind: JsonValueKind.Number } && (!proof.Value.TryGetInt64(out var cited) || !attempts.Any(e => e.Id == cited && e.Succeeded)))
                throw new HermesException("현재 프로세스의 성공 실행 근거가 아닙니다.");
        }
        process.Decision = action; process.DecisionTurnId = turnId; process.Detail = verification; process.Updated = DateTime.UtcNow; Save();
        return "호스트에 " + (action == "complete" ? "완료 검증 보고" : "외부 차단 사유") + "를 등록했습니다. 사용자에게 결과를 설명하세요.";
    }
    private void FinishLoopTurn(WorkItem task, JsonElement turn, bool delayed = false)
    {
        if (ActiveProcess(task) is not { } process) return;
        var status = turn.Text("status");
        if (process.LastCompletedTurnId == turn.Text("id") || !process.CompletedTurnIds.Add(turn.Text("id"))) return;
        process.LastCompletedTurnId = turn.Text("id");
        process.DailyQuotaClaimedAt = null;
        if (process.UserStopped || process.State == "종료 중" || status == "interrupted" && !process.PersistentUntilVerified) { EndProcess(task, "종료됨", "사용자 또는 엔진이 실행을 중단했습니다."); task.Status = "중단됨"; return; }
        if (process.BlockKind == "project_boundary" && !process.Operations.Any(o => o.NeedsReview) && !Approvals.Any(a => a.Params.Text("threadId") == task.ThreadId))
        {
            process.Decision = null;
            task.Transcript.Add(TranscriptPresentation.Host("입력 필요", process.Detail, turn.Text("id")));
            EndProcess(task, "프로젝트 경로 확인 필요", process.Detail);
            task.Status = "프로젝트 경로 확인 필요";
            Save();
            return;
        }
        if (delayed && (status != "completed" || process.BlockKind.Length > 0))
        {
            EndProcess(task, "실행 결과 확인 필요", "늦게 도착한 결과에 실패나 차단 조건이 있습니다. 작업을 자동으로 재시도하지 않습니다.");
            task.Status = "실행 결과 확인 필요";
            SaveCheckpoint(process);
            return;
        }
        if (TryScheduleDailyQuotaResume(task, process, turn, DateTimeOffset.UtcNow)) return;
        var external = ExternalStopReason(turn);
        if (external.Length > 0) { process.BlockKind = "provider_limit_or_denial"; process.Checkpoint = WorkQueue.Summary(process); EndProcess(task, "외부 제한 확인 필요", external); task.Status = "외부 제한 확인 필요"; task.Transcript.Add(TranscriptPresentation.Host("입력 필요", external + "\n상태를 보존했습니다. 공급자 한도·인증·권한 문제가 해결된 뒤 명시적으로 재개하세요.")); Save(); return; }
        if (process.BlockKind == "permission_denied") { EndProcess(task, "승인 거절", "사용자가 거절한 동작은 자동 재시도하지 않습니다."); task.Status = "승인 거절"; Save(); return; }
        if (Approvals.Any(a => a.Params.Text("threadId") == task.ThreadId) || process.BlockKind == "approval") { process.State = "승인 대기"; task.Status = "승인 대기"; Save(); return; }
        if (process.Operations.Any(o => o.NeedsReview)) { process.BlockKind = "uncertain_operation"; EndProcess(task, "실행 결과 확인 필요", "완료 여부를 확인하지 못한 실행이 있어 중복 실행을 막았습니다."); task.Status = "실행 결과 확인 필요"; Save(); return; }

        if (process.State == "종료 중") { EndProcess(task, "종료됨", "사용자가 프로세스를 종료했습니다."); task.Status = "중단됨"; return; }
        if (status == "interrupted")
        {
            if (CanSafelyRecover(process) && process.ConsecutiveFailures == 0)
            { process.ConsecutiveFailures++; process.Decision = null; process.Detail = RecoveryInstruction; ScheduleContinuation(task, process); Save(); return; }
            EndProcess(task, "연결 복구 필요", "중단이 반복되었습니다. 완료 처리하지 않고 저장된 지점을 보존했습니다.");
            task.Status = "연결 복구 필요"; SaveCheckpoint(process); return;
        }
        if (process.BlockKind == "response_context_limit" ||
            turn.Property("error") is { ValueKind: JsonValueKind.Object } overflow && ProviderErrors.IsContextLimitMessage(overflow.GetRawText()))
        {
            process.Decision = null;
            process.BlockKind = "response_context_limit";
            process.Checkpoint = WorkQueue.Summary(process);
            EndProcess(task, "대화 길이 한도", ProviderErrors.ContextLimitStatus);
            task.Status = "대화 길이 한도";
            if (!task.Transcript.Any(e => e.TurnId == turn.Text("id") && ProviderErrors.IsContextLimitMessage(e.Text)))
                task.Transcript.Add(TranscriptPresentation.Host("입력 필요", "[MODEL_CONTEXT_LIMIT] " + ProviderErrors.ContextLimitStatus, turn.Text("id")));
            Save();
            contextPressure.Remove(task.Id);
            QueueCompactRestart(task, process);
            return;
        }
        if (process.BlockKind == "response_output_limit")
        {
            process.Decision = null;
            var partial = task.Transcript.LastOrDefault(e => e.TurnId == turn.Text("id") &&
                e.Kind is "에이전트" or "에이전트 스트림" && !string.IsNullOrWhiteSpace(e.Text))?.Text;
            if (partial != null) process.OutputContinuationTail = partial[^Math.Min(partial.Length, 2000)..];
            if (process.OutputLimitContinuations < 2)
            {
                process.OutputLimitContinuations++;
                process.ConsecutiveFailures = 0;
                process.BlockKind = "";
                ScheduleContinuation(task, process);
                return;
            }
            process.Detail = ProviderErrors.OutputLimitStatus;
            task.Transcript.Add(TranscriptPresentation.Host("입력 필요", process.Detail, turn.Text("id")));
        }
        if (process.BlockKind.StartsWith("response_", StringComparison.Ordinal))
        { process.Decision = null; process.Checkpoint = WorkQueue.Summary(process); EndProcess(task, "응답 미완료 · 재개 필요", process.Detail); task.Status = "응답 미완료 · 재개 필요"; Save(); return; }
        process.OutputLimitContinuations = 0;
        process.OutputContinuationTail = "";
        if (status == "completed" && process.RequirePlan &&
            process.Items.FirstOrDefault(i => i.State == "running") is { Kind: "answer" } answer &&
            task.Transcript.LastOrDefault(e => e.Kind == "에이전트" && e.Stage == "완료" &&
                e.TurnId == turn.Text("id") && e.At >= answer.Started && !string.IsNullOrWhiteSpace(e.Text)) is { } delivered)
        {
            RecordItemCompletion(process, answer, "최종 답변 전달");
            answer.ArtifactDigest = ExecutionBudget.Digest([delivered.Text]);
        }
        if (status == "completed" && WorkQueue.AllVerified(process))
        {
            process.Decision = "complete"; process.DecisionTurnId = turn.Text("id");
            process.Detail = $"계획한 항목 {process.Items.Count(i => i.State == "verified")}개 완료";
        }
        if (status == "completed" && process.DecisionTurnId == turn.Text("id") && process.Decision != null)
        {
            var complete = process.Decision == "complete";
            if (complete && (process.Requirements.Any(r => r.HasPendingAttachments) || process.Items.Any(i => !i.Terminal) || process.Requirements.Any(r => !r.Planned && r.Id != "initial"))) { process.Decision = null; }
            else
            {
            task.Transcript.Add(TranscriptPresentation.Host(complete ? "검증" : "입력 필요", complete ? (process.Items.Count > 0 ? "작업 항목의 선언된 산출물·출력·전달 조건을 확인했습니다. 원문 요구와 검증 기록을 보존합니다.\n" : "모델 완료 보고와 실행 근거 연결을 확인했습니다. 목표 달성 자체는 모델 보고이며 앱의 독립 검증은 아닙니다.\n") + process.Detail : process.Detail, turn.Text("id")));
            EndProcess(task, complete ? "완료" : "사용자 확인 필요", process.Detail);
            task.Status = complete ? "완료" : "사용자 확인 필요";
            if (process.RequirePlan) SaveCheckpoint(process);
            return;
            }
        }
        if (delayed)
        {
            EndProcess(task, "실행 결과 확인 필요", "실행은 끝났지만 계획의 완료 근거가 부족합니다. 자동 재실행하지 않습니다.");
            task.Status = "실행 결과 확인 필요";
            SaveCheckpoint(process);
            return;
        }
        if (process.Items.Any(i => !i.Terminal) && WorkQueue.Next(process) == null && process.Requirements.All(r => r.Planned))
        { process.BlockKind = "dependency"; EndProcess(task, "의존관계 확인 필요", "취소·미완료 선행 항목 때문에 다음 항목을 실행할 수 없습니다. 요구 변경과 의존관계를 확인하세요."); task.Status = "의존관계 확인 필요"; Save(); return; }
        var digest = ProgressDigest(task);
        process.StagnantRounds = digest == process.LastProgressDigest && !process.Requirements.Any(r => r.HasPendingAttachments)
            ? process.StagnantRounds + 1 : 0;
        process.LastProgressDigest = digest;
        if (TryAlternateRecovery(task, process, status)) return;
        if (status == "failed" && IsTransientTurnFailure(turn) && CanSafelyRecover(process) &&
            process.ConsecutiveFailures < 3 && !Approvals.Any(a => a.Params.Text("threadId") == task.ThreadId))
        {
            process.ConsecutiveFailures++;
            process.Decision = null;
            process.Detail = RecoveryInstruction;
            process.StageStarted = DateTime.UtcNow; process.StageRoundOffset = process.Round - 1;
            process.StagnantRounds = 0; process.BudgetReason = "";
            ScheduleContinuation(task, process);
            Save();
            return;
        }
        if (PauseAtBoundary(task, process)) return;
        if (status == "completed" && process.RequirePlan && !process.NeedsPlan &&
            process.Items.Any(i => !i.Terminal) && process.Requirements.All(r => r.Planned && !r.HasPendingAttachments) &&
            !process.Operations.Any(o => o.NeedsReview || !process.Items.Any(i => i.Id == o.ItemId && i.State == "verified")) &&
            process.Items.Count(i => i.State == "verified") > process.LastAutoCompactionVerified &&
            (contextPressure.TryGetValue(task.Id, out var pressure) && NearContextLimit(pressure.Used, pressure.Window)))
        {
            process.Decision = null;
            process.Checkpoint = WorkQueue.Summary(process);
            EndProcess(task, "재개 대기", "대화 길이 한도에 가까워져 남은 작업으로 문맥을 줄입니다.");
            task.Status = "재개 대기";
            Save();
            QueueCompactRestart(task, process);
            return;
        }
        task.Transcript.Add(TranscriptPresentation.Host("중간보고", $"완료한 일: {process.ToolCalls}회 도구 시작, {task.ChangedFiles.Count}개 파일 변경 관측.\n남은 일: 완료 검증 보고 미접수.\n다음 행동: 미완료 범위만 이어서 실행. 라운드 {process.Round}/{process.Budget.MaxRounds}", turn.Text("id")));
        process.Decision = null;
        process.ConsecutiveFailures = status == "completed" ? 0 : process.ConsecutiveFailures + 1;
        if (process.ConsecutiveFailures >= 3)
        {
            EndProcess(task, "연결 복구 필요", "엔진 요청이 3회 연속 실패했습니다. 인증·서버·모델 연결을 확인한 후 다시 실행하세요."); task.Status = "연결 복구 필요"; return;
        }
        ScheduleContinuation(task, process);
    }

    private void ScheduleContinuation(WorkItem task, TaskProcess process)
    {
        process.State = "다음 실행 대기"; process.Updated = DateTime.UtcNow;
        task.Status = "계속 실행 대기";
        if (loopWaits.Remove(task.Id, out var previous)) { previous.Cancel(); previous.Dispose(); }
        var cancellation = new CancellationTokenSource(); loopWaits[task.Id] = cancellation;
        _ = QueueLoopAsync(task, process, Engine, cancellation.Token);
    }
    private async Task QueueLoopAsync(WorkItem task, TaskProcess process, AppServerClient? engine, CancellationToken ct)
    {
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (process.ConsecutiveFailures > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, process.ConsecutiveFailures * 3)), ct);
            else await Task.Yield();
            process.AutomaticWaitMs += clock.ElapsedMilliseconds;
            dispatch(() => { if (!ct.IsCancellationRequested) _ = ContinueLoopAsync(task, process, engine); });
        }
        catch (OperationCanceledException) { }
    }
    private async Task ContinueLoopAsync(WorkItem task, TaskProcess process, AppServerClient? engine)
    {

        if (disposed || engine == null || engine != Engine || ActiveProcess(task) != process || process.State != "다음 실행 대기") return;
        if (process.Detail != RecoveryInstruction && PauseAtBoundary(task, process)) return;
        if (loopWaits.Remove(task.Id, out var wait)) wait.Dispose();
        if (CanSafelyRecover(process) && !engine.Connected && TryRecoverCheckpointConnection(task, process, engine, State.CodexPath, Project(task).Root)) return;
        var transportAttempted = false;
        try
        {
            CheckOAuthSession();
            if (!SubscriptionReady || task.ProviderFingerprint != connectedFingerprint || connectedFingerprint != State.Provider.Fingerprint || task.ThreadId == null)
                throw new HermesException("연결 상태가 바뀌었습니다. 같은 모델에 다시 연결한 뒤 실행하세요.");
            task.ActiveRequestId = ""; task.ResponseModel = "";
            process.State = "실행 중"; process.Round++; process.Updated = DateTime.UtcNow; task.Status = "시작 중";
            var root = Safety.ProjectRoot(Project(task).Root);
            var automatic = !task.IsReview;
            var policy = new { type = "dangerFullAccess" };
            var prompt = process.PersistentUntilVerified && task.ThreadLearningVersion != 1 && task.ThreadMcpEnabled == true
                ? "Continue the authorized work in this thread. Keep the TODO to a few deliverable checks. Use hermes_task status/read_request for exact saved requirements and plan details if needed; a preview is not a requirement. Verify every requirement before completing. Never replay verified or uncertain actions, switch providers, or bypass approvals. For a recoverable error inspect the evidence, try a different safe method, and continue other authorized items. Preserve any real blocker. " +
                    WorkQueue.ShortContinuation(process, process.Detail == RecoveryInstruction ? RecoveryInstruction : "") +
                    (process.OutputLimitContinuations > 0 ? "\nContinue after the last delivered passage without repeating it." : "")
                : "Continue the original authorized objective. Do the remaining work and verify its outcome; do not merely repeat a status message. " + (task.ThreadLearningVersion == 1 ? LegacyLoopInstructions : LoopInstructions) + "\nOriginal objective and saved checkpoint:\n" + (task.ThreadLearningVersion == 1 ? string.Join("\n\nAdditional authorized request:\n", process.Requirements.Select(r => r.Text)) : WorkQueue.ContinuationSummary(process)) + (process.OutputLimitContinuations > 0 || process.OutputContinuationTail.Length > 0
                ? "\nThe previous output reached its token limit. Continue only from the saved point in a short section. Do not restate delivered text or repeat completed operations. Last delivered excerpt: " + JsonSerializer.Serialize(process.OutputContinuationTail)
                : "\n" + Memory.Context(MemoryScope(task), WorkQueue.Next(process)?.Title ?? process.Goal));
            if (process.Detail == RecoveryInstruction) process.Detail = "";
            task.Transcript.Add(new("자동 계속", $"{process.Round}회차 · 미완료 작업을 이어서 수행합니다.", DateTime.UtcNow)); Save();
            var input = new List<object> { new { type = "text", text = prompt } };
            var drmSkill = DocumentSkill.Find(root, []);
            if (!process.PersistentUntilVerified || drmSkill != null) input.Add(new { type = "text", text = DocumentSkill.Instructions(drmSkill) });
            var queued = process.Requirements.Where(r => r.HasPendingAttachments).ToArray();
            var skills = queued.SelectMany(r => ProjectSkills.Validate(root, r.PendingSkills)).Distinct().ToList();
            if (drmSkill != null && process.Requirements.Any(r => (!r.Planned || r.HasPendingAttachments) &&
                DocumentSkill.IsDocumentRequest(r.Text, r.PendingFiles)) && skills.All(s => !s.Name.Equals(drmSkill.Name, StringComparison.OrdinalIgnoreCase)) &&
                skills.Count < 3 && skills.Sum(s => s.Bytes) + drmSkill.Bytes <= 128000)
                skills.Add(drmSkill);
            input.AddRange(skills.Select(skill => (object)new { type = "skill", name = skill.Name, path = ProjectSkills.Resolve(root, skill.RelativePath) }));
            var sentImages = new List<ProjectImage>();
            var sentFiles = new List<ProjectFileAttachment>();
            foreach (var requirement in queued)
            {
                input.Add(new { type = "text", text = $"Request {requirement.Id} and its attachments: {requirement.Text}" });
                if (requirement.PendingFiles.Count > 0)
                    input.Add(new { type = "text", text = FileAttachments.ModelContext(root, requirement.PendingFiles) });
                var images = ImageAttachments.Validate(root, requirement.PendingImages);
                AddImageInput(input, root, images);
                sentImages.AddRange(images);
                sentFiles.AddRange(requirement.PendingFiles);
            }
            transportAttempted = true;
            var result = await engine.RequestAsync("turn/start", new { threadId = task.ThreadId, cwd = root, model = EngineModel(task.Model), effort = task.ReasoningEffort.Length == 0 ? null : task.ReasoningEffort, summary = "auto", approvalPolicy = automatic ? "never" : "on-request", approvalsReviewer = "user", sandboxPolicy = policy, input });
            RecordAttachments(task, sentImages, sentFiles, skills);
            foreach (var requirement in queued) requirement.ClearAttachments();
            if (ActiveProcess(task) != process || process.State == "종료 중")
            {
                var admitted = result.GetProperty("turn").Text("id");
                if (process.UserStopped && !process.CompletedTurnIds.Contains(admitted))
                    await InterruptStoppedTurnAsync(task, admitted);
                Save(); return;
            }
            if (task.Status is "시작 중" or "실행 중") { task.TurnId = result.GetProperty("turn").Text("id"); company?.SetTurn(task.Id, task.TurnId); task.Status = "실행 중"; }
            Save();
        }
        catch (Exception ex)
        {
            if (ActiveProcess(task) != process) return;
            if (TryScheduleDailyQuotaRpc(task, process, ex, DateTimeOffset.UtcNow)) return;
            if (process.PersistentUntilVerified && transportAttempted)
            {
                process.BlockKind = "uncertain_turn_admission";
                if (task.TurnId != null) { SetUnconfirmed(task, process.UserStopped); _ = QueryTerminalAsync(task); }
                else
                {
                    EndProcess(task, "실행 결과 확인 필요", "요청 접수 여부가 확인되지 않아 중복 실행하지 않았습니다. " + ConnectionErrors.Describe(ex));
                    task.Status = "실행 결과 확인 필요";
                    SaveCheckpoint(process);
                }
                return;
            }
            EndProcess(task, "연결 복구 필요", ConnectionErrors.Describe(ex)); task.Status = "연결 복구 필요";
            task.Transcript.Add(new("자동 실행 오류", ConnectionErrors.Describe(ex), DateTime.UtcNow)); Save();
        }
    }
}
