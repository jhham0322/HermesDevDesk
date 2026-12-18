namespace Hermes.Core;

public sealed class TaskProcess
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TaskId { get; set; } = "";
    public string ThreadId { get; set; } = "";
    public string ResumeIdentity { get; set; } = "";
    public HashSet<string> CompletedTurnIds { get; set; } = new(StringComparer.Ordinal);
    public string Goal { get; set; } = "";
    public string State { get; set; } = "실행 중";
    public bool ContinuationEnabled { get; set; }
    public bool PersistentUntilVerified { get; set; }
    public bool UserStopped { get; set; }
    public bool RequirePlan { get; set; }
    public bool NeedsPlan { get; set; }
    public string BlockKind { get; set; } = "";
    public int StageNumber { get; set; } = 1;
    public int StageRoundOffset { get; set; }
    public DateTime? StageStarted { get; set; }
    public string StageProgressDigest { get; set; } = "";
    public List<QueuedWork> Items { get; set; } = [];
    public List<WorkRequirement> Requirements { get; set; } = [];
    public List<OperationReceipt> Operations { get; set; } = [];
    public int Round { get; set; } = 1;
    public ExecutionBudget Budget { get; set; } = new();
    public int ToolCalls { get; set; }
    public int TaskRequests { get; set; }
    public int StatusRequests { get; set; }
    public int CompactStatusReplies { get; set; }
    public int CommandRequests { get; set; }
    public int CommandDispatches { get; set; }
    public int CommandCacheHits { get; set; }
    public int ValidationRejections { get; set; }
    internal TestRecheck? PendingRecheck { get; set; }
    internal string LastQueueReplyDigest { get; set; } = "";
    public int ObservedToolResults { get; set; }
    public int StagnantRounds { get; set; }
    public string LastProgressDigest { get; set; } = "";
    public string Checkpoint { get; set; } = "";
    public DateTimeOffset? DailyQuotaResumeAt { get; set; }
    public DateTimeOffset? DailyQuotaClaimedAt { get; set; }
    public int DailyQuotaResumeAttempts { get; set; }
    public bool DailyQuotaCancelled { get; set; }
    public string BudgetReason { get; set; } = "";
    public long ToolQueueMs { get; set; }
    public long ToolExecutionMs { get; set; }
    public long AutomaticWaitMs { get; set; }
    public bool PausedForBudget { get; set; }
    public int LastAutoCompactionVerified { get; set; } = -1;
    public int OutputLimitContinuations { get; set; }
    public string OutputContinuationTail { get; set; } = "";
    public int ConsecutiveFailures { get; set; }
    public int RecoveryAtVerifiedCount { get; set; } = -1;
    public int ConnectionRecoveryAttempts { get; set; }
    public string Detail { get; set; } = "완료 근거를 확인할 때까지 자동으로 이어갑니다.";
    public string? Decision { get; set; }
    public string LastCompletedTurnId { get; set; } = "";
    public string DecisionTurnId { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.UtcNow;
    public DateTime Updated { get; set; } = DateTime.UtcNow;
    public bool Active => State is "실행 중" or "다음 실행 대기" or "종료 중" or "승인 대기";
    public override string ToString() => $"{Goal[..Math.Min(55, Goal.Length)]} · {State} · {Round}회";
}
