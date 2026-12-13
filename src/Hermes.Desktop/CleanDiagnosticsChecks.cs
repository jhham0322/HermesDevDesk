using System.IO;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal void RunCleanDiagnosticsSmoke(string data)
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new IOException(name); checks.Add(name); }
        var root = Path.Combine(data, "synthetic-project"); Directory.CreateDirectory(root);
        var project = desk.Register(root); var task = desk.NewTask(project, "Previously saved verbose diagnostic fixture");
        var now = DateTime.UtcNow;
        var records = new List<TranscriptEntry> { new("사용자","TEST REQUEST",now) };
        for (int i = 0; i < 15; i++)
            records.Add(new("도구 오류", "RAW COMMAND ERROR " + i, now, $"tool-{i}") { Stage = "에러원인", Origin = "도구: hermes_command" });
        records.Add(new("작업 진행","작업 대기: explore 먼저 완료해야 verify-selftest 항목을 실행하거나 검증할 수 있습니다.",now,"dependency") { Origin = "도구: hermes_task", Stage = "완료" });
        records.Add(new("호스트 보고","승인 요청 보존",now,"approval") { Stage = "승인 대기", Origin = "Hermes" });
        records.Add(new("호스트 보고","예산 검토 필요",now,"budget") { Stage = "입력 필요", Origin = "Hermes" });
        records.Add(new("에이전트","DELIBERATE NORMAL ANSWER",now,"answer") { Stage = "완료" });
        var raw = "request exceeds the context window: prompt (63379 tokens) + max tokens (8192) exceeds the context (65536)";
        records.Add(new("오류", raw, now, "provider") { Stage = "에러원인", Origin = "회사 API" });
        records.Add(new("오류", raw, now, "duplicate1"));
        records.Add(new("오류", raw + "\nINTERNAL RECOVERY", now, "duplicate2"));
        records.Add(new("오류", "명시적 인증 실패", now, "auth"));
        task.Transcript.AddRange(records); desk.Save(); SelectTask(task);
        var visible = ConversationEntries();
        var summaries = visible.Where(e => e.Kind == "채팅 진단 요약").ToArray();
        Check(summaries.Length==2 && summaries.Any(e => e.Text.Contains(ProviderErrors.ContextLimitAdvice) && e.Text.Contains("3건")), "single actionable context notice counts 3 stored envelopes");
        Check(summaries.Any(e => e.Text.Contains("15건")) && !visible.Any(e => e.Kind == "도구 오류"), "observational tools collapse to one row; dependency wait is not an error");
        Check(new[] {"approval","budget","answer","auth"}.All(id => visible.Any(e => e.ItemId==id)), "approval, budget, ordinary answer and genuine unrelated auth error visible");
        var summaryIndex=renderedEntries.Single(pair=>pair.Value.Text.Contains(ProviderErrors.ContextLimitAdvice)).Key;
        var details = ((StackPanel)MessageStack.Children[summaryIndex]).Children.OfType<Button>().Single();
        details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ConversationEntries().Any(e => e.ItemId=="tool-1") && ConversationEntries().Count(e => e.Kind=="오류") == 4, "actual details button reveals exact saved errors");
        Check(desk.Store.Load().Tasks.Single(t => t.Id==task.Id).Transcript.SequenceEqual(records), "projection does not rewrite existing durable history");
        ShowProgressSummaries.IsChecked=false; ShowProgressSummaries_Click(this,new RoutedEventArgs());
        var other=desk.NewTask(project,"Normal chat");
        other.Transcript.Add(new("에이전트","NORMAL_CHAT_UNCHANGED",now,"normal"));
        SelectTask(other);
        Check(ConversationEntries().Single().ItemId=="normal", "ordinary chat has no diagnostics summary");
        File.WriteAllLines(Path.Combine(data,"clean-diagnostics-pass.txt"),checks);
    }
}
