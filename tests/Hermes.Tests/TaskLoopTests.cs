using System.Text.Json;
using Hermes.Core;

internal static class TaskLoopTests
{
    internal static async Task Run(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var longStore = new StateStore(Path.Combine(root, "persistent-mode"));
        var state = new AppState();
        state.Desktop.PersistentWorkDefault = true;
        var shortBudget = new ExecutionBudget { MaxMinutes = 1, MaxRounds = 1, PauseAtStageLimit = true };
        var durable = new TaskProcess { ContinuationEnabled = true, PersistentUntilVerified = true, RequirePlan = true, Budget = shortBudget };
        state.Processes.Add(durable); longStore.Save(state);
        var restored = longStore.Load(); var work = restored.Processes.Single();
        check(restored.Desktop.PersistentWorkDefault && work.PersistentUntilVerified, "persistent mode survives desktop and job state reopening");
        var clock = DateTime.UtcNow;
        for (int hours = 0; hours <= 48; hours += 12)
        {
            work.StageStarted = clock.AddHours(hours).AddMinutes(-2);
            var reason = work.Budget.Reason(work, true, clock.AddHours(hours));
            check(DeskController.AllowsAutomaticStage(work, shortBudget, reason), $"persistent work permits ordinary stage rollover at hour {hours}");
        }
        work.PersistentUntilVerified = false;
        check(!DeskController.AllowsAutomaticStage(work, shortBudget, "단계 시간 예산 도달"), "ordinary mode still honors stage confirmation");
        work.PersistentUntilVerified = true; work.UserStopped = true;
        check(!DeskController.AllowsAutomaticStage(work, shortBudget, "단계 라운드 예산 도달"), "user Stop wins over persistent rollover");
        work.UserStopped = false; work.BlockKind = "permission_denied";
        check(!DeskController.AllowsAutomaticStage(work, shortBudget, "단계 라운드 예산 도달"), "external denial wins over persistent rollover");
        work.BlockKind = ""; work.StagnantRounds = work.Budget.MaxStagnantRounds;
        check(!DeskController.AllowsAutomaticStage(work, shortBudget, "단계 시간 예산 도달"), "persistent mode does not spin without progress");
        var compact = new TaskProcess { PersistentUntilVerified = true, ContinuationEnabled = true, RequirePlan = true, Goal = new string('가', 100000) };
        compact.Requirements.Add(new WorkRequirement { Id = "initial", Text = compact.Goal });
        for (var i = 0; i < 200; i++) compact.Items.Add(new QueuedWork {
            Id = "item-" + i, Title = new string('한', 1000), Kind = "evidence", Acceptance = new string('검', 4000),
            State = i < 100 ? "verified" : "pending", EvidenceId = i });
        var shortPrompt = WorkQueue.ShortContinuation(compact, "");
        using (var preview = JsonDocument.Parse(shortPrompt))
        {
            check(preview.RootElement.GetProperty("todo").GetArrayLength() == 2 &&
                preview.RootElement.GetProperty("remaining").GetInt32() == 100 &&
                shortPrompt.Length < 1000 && compact.Goal.Length == 100000 && compact.Items.Count == 200,
                "persistent TODO stays compact and preserves full requirements and queue");
        }
        check(DeskController.CanTryAlternate(compact), "first safe alternate recovery is available");
        compact.RecoveryAtVerifiedCount = 100;
        check(!DeskController.CanTryAlternate(compact), "no unbounded identical alternate recovery");
        compact.Items[100].State = "verified";
        check(DeskController.CanTryAlternate(compact), "new verified progress opens a later alternate");
        compact.Operations.Add(new OperationReceipt { Key = "unknown" });
        check(!DeskController.CanSafelyRecover(compact), "unknown side effect blocks automatic recovery");
        compact.Operations.Clear();
        foreach (var block in new[] { "approval", "permission_denied", "uncertain_turn_admission", "project_boundary" })
        {
            compact.BlockKind = block;
            check(!DeskController.CanSafelyRecover(compact), "automatic recovery respects " + block);
        }
        compact.BlockKind = ""; compact.UserStopped = true;
        check(!DeskController.CanSafelyRecover(compact), "automatic recovery respects user stop");
        compact.UserStopped = false;
        using (var fail = JsonDocument.Parse("""{"status":"failed","error":{"code":"service_unavailable"}}"""))
            check(DeskController.IsTransientTurnFailure(fail.RootElement), "terminal service unavailability qualifies as transient");
        using (var fail = JsonDocument.Parse("""{"status":"failed","error":{"message":"authentication required","code":"service_unavailable"}}"""))
            check(!DeskController.IsTransientTurnFailure(fail.RootElement), "authentication takes precedence over transient label");
        using (var fail = JsonDocument.Parse("""{"status":"failed","error":{"codexErrorInfo":{"httpConnectionFailed":{"httpStatusCode":429}}}}"""))
            check(!DeskController.IsTransientTurnFailure(fail.RootElement), "provider throttling is not a transient override");
        var concurrentStore = new StateStore(Path.Combine(root, "concurrent-save")); var concurrentState = new AppState();
        await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() => concurrentStore.Save(concurrentState))));
        check(concurrentStore.SaveCount == 30 && concurrentStore.Load().Tasks.Count == 0, "concurrent loop and engine saves preserve atomic state snapshot");
        await using var desk = new DeskController(Path.Combine(root, "data"));
        var project = desk.Register(root); var task = desk.NewTask(project, "loop fixture"); task.ThreadId = "loop-thread"; task.TurnId = "t1"; task.Status = "실행 중";
        var process = desk.BeginProcess(task, "실제 산출물을 검증할 때까지 작업한다.");
        var first = desk.Memory.Record(ExecutionMemory.Scope(root), task.Id, "one", "dependency repair", "command", "broken", false, "Error: dependency missing 123");
        var second = desk.Memory.Record(ExecutionMemory.Scope(root), task.Id, "two", "dependency repair", "command", "broken", false, "Error: dependency missing 456");
        check(desk.Memory.RecoveryContext(ExecutionMemory.Scope(root), task.Id, first).Contains("자동 개선 전환"), "two recorded failures automatically retrieve alternatives");
        check(desk.Memory.Errors(ExecutionMemory.Scope(root), "dependency").Single().Occurrences == 2, "error registry normalizes repeated numeric error details");
        bool rejected = false;
        using (var invalid = JsonDocument.Parse("""{"action":"complete","verification":"결과가 완료되었다고 주장하지만 근거는 없다."}"""))
            try { desk.DecideProcess(task, invalid.RootElement, "t1"); } catch (IOException) { rejected = true; }
        check(rejected, "loop completion rejects missing successful execution evidence");
        var proof = desk.Memory.Record(ExecutionMemory.Scope(root), task.Id, "fixed", "dependency repair", "command", "changed-method", true, "verified output");
        var recovery = desk.Memory.Recoveries(ExecutionMemory.Scope(root)).Single();
        check(recovery.EvidenceId == proof.Id && recovery.ErrorKey == second.ErrorKey, "changed successful method is linked to original error");
        desk.Memory.Improve(ExecutionMemory.Scope(root), recovery.MethodId, proof.Id, "의존성 경로를 확인하고 변경한 방법을 실행한 뒤 결과를 검증한다.");
        desk.Memory.UpdateRecovery(ExecutionMemory.Scope(root), recovery.Id, "오류 원인과 변경된 해결 방법을 검증 후 개정했다.");
        var errorRecord = desk.Memory.Errors(ExecutionMemory.Scope(root)).Single();
        desk.Memory.UpdateError(ExecutionMemory.Scope(root), errorRecord.Key, errorRecord.Tool, "수정 후 출력 결과 확인", "해결 확인");
        check(desk.Memory.Errors(ExecutionMemory.Scope(root)).Single().Status == "해결 확인" && desk.Memory.BlockReason(ExecutionMemory.Scope(root), task.Id, "command", "broken") != null, "marking error resolved preserves original retry audit");
        check(desk.Memory.Recoveries(ExecutionMemory.Scope(root)).Single().Notes.Contains("검증"), "improvement notes persist with matching execution proof");
        check(desk.Memory.Context(ExecutionMemory.Scope(root), "dependency").Contains("오류 목록"), "RAG retrieval includes grouped error registry");
        check(desk.Memory.Recoveries(ExecutionMemory.Scope(root), "개정했다").Count == 1, "RAG retrieves improvements by revised notes as well as original error");
        check(desk.Memory.Errors(ExecutionMemory.Scope(root + "-other")).Count == 0, "error registry isolates project scope");
        using (var complete = JsonDocument.Parse(JsonSerializer.Serialize(new { action = "complete", verification = "실제 결과 파일을 확인하여 원래 작업의 완료를 검증했습니다.", evidenceId = proof.Id }))) desk.DecideProcess(task, complete.RootElement, "t1");
        using (var completed = JsonDocument.Parse("""{"threadId":"loop-thread","turn":{"id":"t1","status":"completed"}}""")) desk.Handle(new("turn/completed", completed.RootElement));
        check(process.State == "완료" && task.Status == "완료", "verified report ends completion loop");
        using (var duplicate = JsonDocument.Parse("""{"threadId":"loop-thread","turn":{"id":"t1","status":"completed"}}""")) desk.Handle(new("turn/completed", duplicate.RootElement));
        check(process.Round == 1 && !process.Active, "duplicate completion does not restart finished process");
        var next = desk.NewTask(project, "wait fixture"); next.ThreadId = "next-thread"; next.TurnId = "t2"; next.Status = "실행 중";
        var waiting = desk.BeginProcess(next, "미완료 작업을 계속 수행한다.");
        using (var incomplete = JsonDocument.Parse("""{"threadId":"next-thread","turn":{"id":"t2","status":"completed"}}""")) desk.Handle(new("turn/completed", incomplete.RootElement));
        check(waiting.State == "다음 실행 대기" && DeskController.IsRunning(next), "final message alone queues continuation and remains running");
        var sibling = desk.NewTask(project, "sibling"); var siblingProcess = desk.BeginProcess(sibling, "별개 작업을 계속 실행한다.");
        await desk.StopProcessAsync(waiting.Id);
        check(waiting.State == "종료됨" && next.Status == "중단됨" && siblingProcess.Active, "stop during retry delay cancels only selected process");
        await Task.Delay(1100);
        check(waiting.Round == 1 && !waiting.Active, "cancelled queued loop cannot resurrect");
        var persisted = new StateStore(desk.DataDirectory).Load();
        check(persisted.Processes.Single(p => p.Id == siblingProcess.Id).State == "앱 종료로 중단됨", "restart preserves process history without silently rerunning work");
        var blockedTask = desk.NewTask(project, "blocked"); blockedTask.ThreadId = "blocked-thread"; blockedTask.TurnId = "blocked-turn"; blockedTask.Status = "실행 중";
        var blockedProcess = desk.BeginProcess(blockedTask, "외부 자격 증명이 필요한 작업이다.");
        using (var blocked = JsonDocument.Parse("""{"action":"blocked","verification":"서버 자격 증명이 없어 사용자 입력을 기다려야 합니다."}""")) desk.DecideProcess(blockedTask, blocked.RootElement, "blocked-turn");
        using (var completed = JsonDocument.Parse("""{"threadId":"blocked-thread","turn":{"id":"blocked-turn","status":"completed"}}""")) desk.Handle(new("turn/completed", completed.RootElement));
        check(blockedProcess.State == "사용자 확인 필요" && !blockedProcess.Active, "external blocker ends automatic spin with explicit reason");
        var retryTask = desk.NewTask(project, "persistent transient");
        retryTask.ThreadId = "persistent-thread"; retryTask.TurnId = "transient-1"; retryTask.Status = "실행 중";
        var retry = desk.BeginProcess(retryTask, "보존된 작업의 결과를 확인한다.");
        retry.PersistentUntilVerified = true; retry.StagnantRounds = retry.Budget.MaxStagnantRounds;
        using (var failed = JsonDocument.Parse("""{"threadId":"persistent-thread","turn":{"id":"transient-1","status":"failed","error":{"code":"service_unavailable","message":"temporarily down"}}}"""))
            desk.Handle(new("turn/completed", failed.RootElement));
        check(retry.State == "다음 실행 대기" && retry.ConsecutiveFailures == 1 && retry.StagnantRounds == 0 &&
            retryTask.TurnId == null, "terminal transient failure queues safe retry before stale budget cutoff");
        await desk.StopProcessAsync(retry.Id);
        check(retry.UserStopped && !retry.Active, "explicit user Stop cancels persistent retry");
        var alternativeTask = desk.NewTask(project, "persistent alternative");
        alternativeTask.ThreadId = "alternate-thread"; alternativeTask.TurnId = "alternate-1"; alternativeTask.Status = "실행 중";
        var alternative = desk.BeginProcess(alternativeTask, "다른 방법으로 남은 산출물을 확인한다.");
        alternative.PersistentUntilVerified = true; alternative.StagnantRounds = alternative.Budget.MaxStagnantRounds;
        using (var done = JsonDocument.Parse("""{"threadId":"alternate-thread","turn":{"id":"alternate-1","status":"completed"}}"""))
            desk.Handle(new("turn/completed", done.RootElement));
        check(alternative.State == "다음 실행 대기" && alternative.RecoveryAtVerifiedCount == 0 && !WorkQueue.AllVerified(alternative),
            "persistent unfinished work gets a distinct safe recovery pass, not completion");
        await desk.StopProcessAsync(alternative.Id);
        var reopened = new ExecutionMemory(Path.Combine(desk.DataDirectory, "knowledge"));
        check(reopened.Errors(ExecutionMemory.Scope(root), "dependency").Single().Occurrences == 2 && reopened.Recoveries(ExecutionMemory.Scope(root)).Count == 1, "error and improvement registries survive reopening database");
    }
}
