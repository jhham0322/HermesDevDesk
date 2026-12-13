using System.Text.Json;

namespace Hermes.Core;

internal static class ToolProgress
{
    private static string Label(JsonElement item) => item.Text("tool") switch
    {
        "hermes_task" => "작업 완료·차단 확인",
        "hermes_memory" => "작업 기록 검색·관리",
        "hermes_command" => "명령 실행",
        "hermes_browser" => "브라우저 작업",
        "hermes_computer" => "컴퓨터 작업",
        _ => "도구 실행 · " + item.Text("tool")
    };
    internal static void Start(WorkItem task, JsonElement item) => Put(task, item, "작업 진행", Label(item) + " 중…");
    internal static void Complete(WorkItem task, JsonElement item)
    {
        var failed = item.Property("success") is { ValueKind: JsonValueKind.False } || item.Text("status") == "failed";
        var detail = "";
        if (item.Property("contentItems") is { ValueKind: JsonValueKind.Array } contents)
        {
            if (failed) detail = string.Join("\n", contents.EnumerateArray().Select(c => c.Text("text")).Where(t => t.Length > 0));
            else if (contents.GetArrayLength() > 0) detail = contents[0].Text("text");
        }
        if (failed && detail.StartsWith("{\"kind\":\"input_rejected\"", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(detail);
                var reason = doc.RootElement.Text("message");
                if (reason.Length != 0)
                {
                    Put(task, item, "도구 오류", (item.Text("tool") == "hermes_command" ? "명령 실행 전 반려" : "도구 입력 반려") + "\n" + reason);
                    return;
                }
            }
            catch (JsonException) { } // Preserve the original error if the payload was truncated.
        }
        if (!failed && item.Text("tool") == "hermes_task" && detail.StartsWith("작업 대기:", StringComparison.Ordinal))
        {
            Put(task, item, "작업 진행", detail);
            return;
        }
        if (!failed && item.Text("tool") == "hermes_command")
        {
            if (detail.StartsWith("저장된 실행 결과 (재실행하지 않음):", StringComparison.Ordinal))
            {
                Put(task, item, "작업 진행", "저장된 명령 결과 재사용 · 다시 실행하지 않음");
                return;
            }
            if (detail.StartsWith("evidenceId=", StringComparison.Ordinal))
            {
                var first = detail.Split('\n', 2)[0];
                var exit = first.IndexOf("; exit=", StringComparison.Ordinal);
                if (exit > 0 && long.TryParse(first.AsSpan(exit + 7), out var code) && code != 0)
                {
                    // Actual output remains in the separate 명령 결과 card.
                    Put(task, item, "작업 진행", $"명령 종료 코드 {code} · 명령 결과 확인");
                    return;
                }
            }
        }
        Put(task, item, failed ? "도구 오류" : "작업 진행", Label(item) + (failed ? " 실패" + (detail.Length > 0 ? "\n" + detail : " · 상세 결과를 확인하지 못했습니다.") : " 완료"));
    }
    private static void Put(WorkItem task, JsonElement item, string kind, string text)
    {
        var key = "tool-progress:" + item.Text("id");
        var index = task.Transcript.FindLastIndex(t => t.ItemId == key);
        var entry = new TranscriptEntry(kind, Safety.Redact(text), DateTime.UtcNow, key) { Origin = "도구: " + item.Text("tool"), Stage = item.Property("success") is { ValueKind: JsonValueKind.False } || item.Text("status") == "failed" ? "에러원인" : text.EndsWith("완료", StringComparison.Ordinal) ? "완료" : "중간보고" };
        if (index >= 0) task.Transcript[index] = entry;
        else task.Transcript.Add(entry);
    }
}
