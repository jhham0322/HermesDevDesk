using System.Text.Json;

namespace Hermes.Core;

public sealed partial class DeskController
{
    private const string RecoveryInstruction = "Read the last observed error and saved TODO. Try a different, reversible method or an independent authorized item. No hacking, permission bypass, harm, or retry of an uncertain action.";
    private const int MaxConnectionRecoveryAttempts = 3;

    internal static bool CanSafelyRecover(TaskProcess p) => p.PersistentUntilVerified &&
        p.ContinuationEnabled && !p.UserStopped && p.BlockKind.Length == 0 &&
        p.DailyQuotaResumeAt == null && p.DailyQuotaClaimedAt == null && !p.Operations.Any(o => o.NeedsReview);

    internal static bool IsTransientTurnFailure(JsonElement turn)
    {
        if (turn.Text("status") != "failed" || turn.Property("error") is not { ValueKind: JsonValueKind.Object } error ||
            ExternalStopReason(turn).Length > 0) return false;
        // Recognize only provider errors on a terminal turn, never descriptions written by the model.
        if (error.Text("code") is "server_overloaded" or "service_unavailable" or "connection_reset" or "upstream_timeout") return true;
        if (error.Property("codexErrorInfo") is not { ValueKind: JsonValueKind.Object } info) return false;
        foreach (var variant in new[] { "responseStreamConnectionFailed", "responseStreamDisconnected", "httpConnectionFailed" })
            if (info.Property(variant) is { ValueKind: JsonValueKind.Object } detail &&
                (detail.Property("httpStatusCode") is not { } status || status.ValueKind == JsonValueKind.Null ||
                    status.ValueKind == JsonValueKind.Number && status.TryGetInt32(out var n) && n is 502 or 503 or 504)) return true;
        return false;
    }

    internal static bool CanTryAlternate(TaskProcess p) => CanSafelyRecover(p) && !WorkQueue.AllVerified(p) &&
        p.RecoveryAtVerifiedCount != p.Items.Count(i => i.State == "verified");

    private bool TryAlternateRecovery(WorkItem task, TaskProcess p, string status)
    {
        if (status != "completed" || !CanTryAlternate(p) || Approvals.Any(a => a.Params.Text("threadId") == task.ThreadId) ||
            p.Budget.Reason(p, true, DateTime.UtcNow).Length == 0 ||
            ProgressDigest(task) != p.StageProgressDigest && p.StagnantRounds < p.Budget.MaxStagnantRounds)
            return false;
        p.RecoveryAtVerifiedCount = p.Items.Count(i => i.State == "verified");
        p.Detail = RecoveryInstruction; p.Decision = null;
        p.StageStarted = DateTime.UtcNow; p.StageRoundOffset = p.Round - 1; p.StagnantRounds = 0; p.BudgetReason = "";
        ScheduleContinuation(task, p); Save(); return true;
    }

    private bool TryRecoverCheckpointConnection(WorkItem task, TaskProcess p, AppServerClient engine, string? exe, string cwd)
    {
        if (disposed || string.IsNullOrWhiteSpace(exe) || !CanSafelyRecover(p) ||
            p.State != "다음 실행 대기" || task.TurnId != null || task.ThreadId is not { Length: > 0 } thread ||
            task.ProviderFingerprint != State.Provider.Fingerprint || task.ProviderFingerprint != connectedFingerprint ||
            Approvals.Any(a => a.Params.Text("threadId") == thread)) return false;
        if (p.ConnectionRecoveryAttempts >= MaxConnectionRecoveryAttempts) return false;
        if (loopWaits.Remove(task.Id, out var prior)) { prior.Cancel(); prior.Dispose(); }
        var wait = new CancellationTokenSource();
        loopWaits[task.Id] = wait;
        var fingerprint = task.ProviderFingerprint;
        var model = task.Model;
        task.Status = "계속 실행 대기";
        p.Detail = "연결이 끊겼습니다. 접수가 확정된 안전한 지점에서 같은 연결을 복구합니다.";
        SaveCheckpoint(p);
        _ = RetryAsync();
        return true;

        bool IsSameWork() => !disposed && loopWaits.GetValueOrDefault(task.Id) == wait &&
            ActiveProcess(task) == p && CanSafelyRecover(p) && p.State == "다음 실행 대기" &&
            task.TurnId == null && task.ThreadId == thread && task.Model == model && !task.Archived &&
            task.ProviderFingerprint == fingerprint && State.Provider.Fingerprint == fingerprint &&
            !Approvals.Any(a => a.Params.Text("threadId") == thread);

        void Preserve(string reason)
        {
            if (loopWaits.GetValueOrDefault(task.Id) != wait || ActiveProcess(task) != p || p.UserStopped) return;
            EndProcess(task, "연결 복구 필요", reason);
            task.Status = "연결 복구 필요"; SaveCheckpoint(p);
        }

        async Task RetryAsync()
        {
            var ct = wait.Token;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3 * (1 << p.ConnectionRecoveryAttempts)), ct);
                dispatch(() => { _ = RecoverOnOwnerAsync(); });
            }
            catch (OperationCanceledException) { }
        }

        async Task RecoverOnOwnerAsync()
        {
            if (!IsSameWork()) { Preserve("연결 설정 또는 작업이 바뀌어 자동 실행하지 않았습니다."); return; }
            if (connecting)
            {
                if (++p.ConnectionRecoveryAttempts < MaxConnectionRecoveryAttempts) _ = RetryAsync();
                else Preserve("같은 연결을 확인하지 못했습니다. 이후 안전한 지점에서 재개할 수 있습니다.");
                return;
            }
            if (State.Tasks.Any(t => t != task && (t.Status is "시작 중" or "실행 중" or "승인 대기" or "중단 중")) &&
                (Engine is not { Connected: true } || !SubscriptionReady))
            { Preserve("다른 작업 또는 승인을 방해할 수 있어 연결을 강제로 바꾸지 않았습니다."); return; }
            p.ConnectionRecoveryAttempts++; Save();
            try
            {
                if (Engine is not { Connected: true } || !SubscriptionReady)
                {
                    if (!ReferenceEquals(Engine, engine) && p.ConnectionRecoveryAttempts == 1)
                    { Preserve("다른 연결을 덮어쓰지 않았습니다."); return; }
                    await ConnectAsync(exe, cwd, restoreOtherWork: false);
                }
                if (!IsSameWork()) { Preserve("연결 복구 중 작업 또는 설정이 바뀌었습니다."); return; }
                if (!SubscriptionReady || connectedFingerprint != fingerprint)
                { Preserve("같은 계정의 연결 또는 로그인을 확인해야 합니다."); return; }
                p.Detail = RecoveryInstruction;
                EndProcess(task, "재개 대기", RecoveryInstruction);
                task.Status = "재개 대기";
                SaveCheckpoint(p);
                await ResumeSavedProcessAsync(p.Id);
                if (p.Active) { p.ConnectionRecoveryAttempts = 0; Save(); }
            }
            catch (Exception ex)
            {
                if (!IsSameWork())
                {
                    if (!p.Active && !p.UserStopped && p.State == "재개 대기")
                    { p.State = task.Status = "연결 복구 필요"; p.Detail = ConnectionErrors.Describe(ex); SaveCheckpoint(p); }
                    else Preserve("연결이 바뀌어 중복 요청 없이 일시 중지했습니다.");
                    return;
                }
                if (p.ConnectionRecoveryAttempts < MaxConnectionRecoveryAttempts &&
                    (ex is TimeoutException or HttpRequestException or System.Net.Sockets.SocketException ||
                     ex is IOException and not (HermesException or ModelServerException)))
                    _ = RetryAsync();
                else Preserve(ConnectionErrors.Describe(ex));
            }
        }
    }
}
