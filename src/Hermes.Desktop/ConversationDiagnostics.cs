using Hermes.Core;
namespace Hermes.Desktop;

internal static class ConversationDiagnostics
{
    private const string Context = "context";
    private const string Observations = "observations";

    private static string? Group(TranscriptEntry item)
    {
        // Normal user/answer text never participates in a diagnostic group.
        if (item.Kind is "사용자" or "에이전트" or "에이전트 스트림" or "요청 차단" or "반복 실행 차단" ||
            item.Kind.StartsWith("승인", StringComparison.Ordinal) || item.Stage == "승인 대기") return null;
        var end = item.Text.IndexOfAny(['\r', '\n']);
        var firstLine = (end < 0 ? item.Text : item.Text[..end]).Trim();
        // Later text may be recovery notes mentioning a different historical failure.
        var contextLimit = ProviderErrors.IsContextLimitMessage(firstLine);
        if (item.Stage == "입력 필요" && !contextLimit) return null;
        if (contextLimit && (item.Kind is "오류" or "호스트 보고")) return Context;
        if ((ProgressMessages.IsErrorDetail(item) || item.Text.StartsWith("작업 대기:", StringComparison.Ordinal)) &&
            (item.Origin.StartsWith("도구:", StringComparison.Ordinal) || item.Kind is "도구 오류" or "브라우저 오류" ||
             item.Origin == "Hermes" && item.Kind == "호스트 보고" && item.Stage == "에러원인" && !item.Text.StartsWith("[", StringComparison.Ordinal)))
            return Observations;
        if (item.Kind == "오류")
        {
            if (firstLine.Length > 0) return "error:" + firstLine;
        }
        return null;
    }

    internal static List<TranscriptEntry> Clean(List<TranscriptEntry> items)
    {
        var groups = new Dictionary<string, (int Last, int Count)>(StringComparer.Ordinal);
        var keys = new string?[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var key = keys[i] = Group(items[i]);
            if (key != null) groups[key] = (i, groups.GetValueOrDefault(key).Count + 1);
        }
        if (groups.Count == 0) return items;
        var result = new List<TranscriptEntry>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i]; var key = keys[i];
            if (key == null) { result.Add(item); continue; }
            var group = groups[key];
            if (group.Last != i) continue;
            if (key != Observations && key != Context && group.Count == 1) { result.Add(item); continue; }
            var text = key switch
            {
                Context => ProviderErrors.ContextLimitAdvice,
                Observations => "작업 도구의 진단 기록을 접었습니다.",
                _ => Safety.Redact(key.Length <= 245 ? key["error:".Length..] : key["error:".Length..245] + "…")
            };
            result.Add(new("채팅 진단 요약", text + $" (기록 {group.Count}건)", item.At, "chat-diagnostics:" + i));
        }
        return result;
    }
}
