using System.Text.Json;

namespace Hermes.Core;

public sealed partial class DeskController
{
    // A turn/interrupt acknowledgement accepts the request, not the outcome. A
    // final message is not a receipt either. Watch only those two explicit edges;
    // never infer completion from general inactivity, a long tool or a pause.
    private const string StopUnknown = "종료 확인 필요";
    private const string FinishUnknown = "완료 확인 필요";
    public static bool NeedsTerminalCheck(WorkItem task) => task.Status is StopUnknown or FinishUnknown;
    private readonly Dictionary<string, CancellationTokenSource> terminalWatches = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> terminalQueries = new();

    private void CancelTerminalWatch(WorkItem task)
    {
        if (!terminalWatches.Remove(task.Id, out var source)) return;
        source.Cancel();
        source.Dispose();
    }

    private void WatchTerminal(WorkItem task, bool stop)
    {
        if (Engine is not { } engine || task.ThreadId is not { Length: > 0 } thread ||
            task.TurnId is not { Length: > 0 } turn || task.Status != (stop ? "중단 중" : "실행 중")) return;
        CancelTerminalWatch(task);
        var source = terminalWatches[task.Id] = new();
        _ = WaitForReceiptAsync();
        async Task WaitForReceiptAsync()
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(stop ? 8 : 20), source.Token);
                dispatch(() =>
                {
                    if (disposed || terminalWatches.GetValueOrDefault(task.Id) != source) return;
                    CancelTerminalWatch(task);
                    if (task.ThreadId != thread || task.TurnId != turn || Engine != engine ||
                        task.Status != (stop ? "중단 중" : "실행 중")) return;
                    SetUnconfirmed(task, stop);
                    _ = QueryTerminalAsync(task);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { AppLog.Write(e, "terminal-watch"); }
        }
    }

    private void SetUnconfirmed(WorkItem task, bool stop)
    {
        var process = ActiveProcess(task);
        task.Status = stop ? StopUnknown : FinishUnknown;
        var detail = (stop ? "중단 요청 후 종료 신호가 오지 않았습니다." : "최종 답변 후 완료 신호가 오지 않았습니다.") +
            " 결과와 초안은 보존했습니다. 중복 실행하지 않고 상태만 확인합니다.";
        task.Transcript.Add(TranscriptPresentation.Host("입력 필요", detail, task.TurnId));
        if (process == null) { Save(); return; }
        EndProcess(task, task.Status, detail);
        SaveCheckpoint(process);
    }

    // One bounded metadata-only query per deadline (or explicit recheck),
    // never a replay, restart or resumption of work. Ignore unrelated turns.
    public async Task QueryTerminalAsync(WorkItem task)
    {
        if (disposed || !NeedsTerminalCheck(task) || Engine is not { } engine ||
            task.ThreadId is not { Length: > 0 } thread || task.TurnId is not { Length: > 0 } turn ||
            ResolveThreadOwner(thread) != task || task.ProviderFingerprint != connectedFingerprint ||
            !terminalQueries.TryAdd(task.Id, 0)) return;
        try
        {
            var result = await engine.RequestAsync("thread/turns/list",
                new { threadId = thread, limit = 1, sortDirection = "desc", itemsView = "notLoaded" }, 4)
                .WaitAsync(TimeSpan.FromSeconds(5));
            if (result.Property("data") is not { ValueKind: JsonValueKind.Array } data ||
                data.GetArrayLength() != 1 || data[0].Text("id") != turn ||
                data[0].Text("status") is not ("completed" or "interrupted" or "failed")) return;
            dispatch(() =>
            {
                if (disposed || Engine != engine || task.ThreadId != thread || task.TurnId != turn ||
                    !NeedsTerminalCheck(task) || ResolveThreadOwner(thread) != task) return;
                Handle(new("turn/completed", JsonSerializer.SerializeToElement(new { threadId = thread, turn = data[0] })));
            });
        }
        catch (Exception e) { AppLog.Write(e, "terminal-lookup"); }
        finally { terminalQueries.TryRemove(task.Id, out _); }
    }
}
