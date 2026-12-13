using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private async Task MeasureWorkspace(string data, WorkItem task)
    {
        // No outside files, network, company project, or real provider.
        desk.State.Desktop.ShowProgressSummaries = false;
        desk.State.Desktop.ShowHermesToolMessages = false;
        task.Status = "실행 중";
        for (var i = 0; i < 1000; ++i)
        {
            task.Transcript.Add(new("도구 오류", "명령 실행: 대기 중인 도구 기록 " + i, DateTime.UtcNow, $"tool-{i}") { Origin = "도구: hermes_command" });
            task.Transcript.Add(new("작업 진행", "탐색 기록 " + i, DateTime.UtcNow));
        }
        task.Transcript.Add(new("에이전트 스트림", "검증 중", DateTime.UtcNow, "workspace-delta"));
        RenderTask(); UpdateLayout();
        var retained = MessageStack.Children[^1];
        var rounds = new List<double>();
        for (var pass = 0; pass < 6; ++pass)
        {
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < 25; ++i)
            {
                task.Transcript[^1] = task.Transcript[^1] with { Text = "테스트 결과를 정리하는 중입니다. " + (25 * pass + i) };
                QueueTranscriptRefresh(task.Id);
                ApplyQueuedStreamRefresh();
                UpdateLayout();
            }
            if (pass > 0) rounds.Add(clock.Elapsed.TotalMilliseconds);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        if (!ReferenceEquals(retained, MessageStack.Children[^1]) || renderedEntries[MessageStack.Children.Count-1] != task.Transcript[^1])
            throw new IOException("The streamed response was not preserved.");
        var count = task.Transcript.Count;
        var changed = task.Transcript[2];
        task.Transcript[2] = changed with { Text = "earlier-edit" };
        if (!ConversationEntries().Any(e => e.Text == "earlier-edit")) throw new IOException("A same-length history edit was skipped.");
        task.Transcript[2] = changed;
        task.Status = "완료";
        var view = desk.NewTask(CurrentProject!, "로그인 화면 개선");
        view.Transcript.Add(new("사용자", "로그인 화면을 작은 창에서도 쓰기 편하게 정리해 주세요.", DateTime.UtcNow));
        view.Transcript.Add(new("에이전트", "입력란과 버튼을 한 줄에 맞추고, 창을 줄이면 두 줄로 바뀌도록 수정했습니다.\n\n**검증 결과**\n기본 창과 최소 창에서 모두 버튼이 보입니다.", DateTime.UtcNow));
        SelectTask(view);
        var sizes = new List<object>();
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new IOException(name); checks.Add(name); }
        void VerifyState(string status, string label)
        {
            view.Status = status; RenderTask(); UpdateLayout();
            Check(TaskStatus.IsVisible && TaskStatus.Text == label && StopButton.IsVisible == DeskController.IsRunning(view)
                && StartButton.IsVisible && ContinueUntilComplete.IsVisible && Model.IsVisible,
                $"Visible status and controls: {label}, compact={composerCollapsed}");
        }
        void VerifyStates()
        {
            VerifyState("대기", "입력 대기");
            VerifyState("종료 확인 필요", "종료 확인 필요");
            Check(RecheckButton.IsVisible && !StartButton.IsEnabled, "Missing stop receipt exposes status check, no replay");
            VerifyState("완료 확인 필요", "완료 확인 필요");
            Check(RecheckButton.IsVisible && !StartButton.IsEnabled, "Missing final receipt exposes status check, no replay");
            VerifyState("실행 중", "실행 중");
            var process = new TaskProcess { TaskId = view.Id, Items = [new QueuedWork { State = "pending" }] };
            desk.State.Processes.Add(process);
            VerifyState("실행 중", "실행 중 · 대기 1건");
            desk.State.Processes.Remove(process);
            VerifyState("계속 실행 대기", "다음 작업 대기");
            view.ThreadId = "synthetic-approval";
            var approval = new ServerRequest(JsonSerializer.SerializeToElement(1), "requestApproval", JsonSerializer.SerializeToElement(new { threadId = view.ThreadId }));
            desk.Approvals.Add(approval);
            VerifyState("승인 대기", "승인 대기");
            Check(ApprovalBadge.IsVisible && ApprovalBadge.IsEnabled, "Review approval without opening options");
            desk.Approvals.Remove(approval);
            VerifyState("실패", "작업 실패");
            VerifyState("대화 길이 한도", "대화 길이 한도");
            VerifyState("완료", "작업 완료");
        }
        async Task Capture(string name, int width, int height, string state)
        {
            Width = width; Height = height; view.Status = state; RenderTask();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); UpdateLayout();
            Check(ConversationScroll.ActualHeight >= (width == 1280 ? 450 : 205) &&
                StartButton.TranslatePoint(new Point(0,StartButton.ActualHeight),this).Y < ActualHeight &&
                Prompt.ActualHeight >= 35, "Conversation and input are usable: " + name);
            sizes.Add(new { name, state, width = ActualWidth, height = ActualHeight, viewportWidth = ConversationScroll.ActualWidth, viewportHeight = ConversationScroll.ActualHeight, inputHeight = ChatComposer.ActualHeight });
            var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(this);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(data, name + ".png")); encoder.Save(file);
        }
        await Capture("standard",1280,840,"완료");
        await Capture("narrow",900,620,"실행 중");
        VerifyStates();
        ComposerToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Capture("alternate",900,620,"완료");
        VerifyStates();
        ComposerToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        desk.State.Desktop.InspectorWidth = 820;
        SetInspector(true); UpdateLayout();
        Check(ConversationScroll.ActualWidth >= MinimumConversationWidth - 1 && TaskStatus.ActualWidth >= 80 &&
            StartButton.TranslatePoint(new Point(StartButton.ActualWidth,0),this).X <= InspectorPane.TranslatePoint(new Point(),this).X,
            "Saved wide inspector cannot cover composer at the minimum size");
        // CI can have a desktop narrower than the requested test window.
        // Exercise the full 1280-DIP layout, not a monitor-clamped restore.
        var minimum = MinWidth;
        try
        {
            MinWidth = Width = 1280;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); UpdateLayout();
            Check(ActualWidth >= 1279 && Math.Abs(InspectorColumn.ActualWidth - 820) < 2 &&
                InspectorColumn.Width.Value == 820 && ConversationScroll.ActualWidth >= MinimumConversationWidth - 1,
                $"Saved inspector size returns when the window widens (window={ActualWidth}, pane={InspectorColumn.ActualWidth}, chat={ConversationScroll.ActualWidth})");
        }
        finally { MinWidth = minimum; }
        SetInspector(false);
        File.WriteAllText(Path.Combine(data, "workspace.json"), JsonSerializer.Serialize(new
        {
            count, measuredDeltas = 125, warmUp = 25, median25Ms = rounds.Order().ElementAt(2), rounds, sizes, checks, realModelCalls = 0
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
