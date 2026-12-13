using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal async Task CheckCompactHeader(string data)
    {
        if (OfficeAddinMonitor.FixtureRoot == null || desk.State.Tasks.Count != 0 || desk.State.Projects.Count != 0)
            throw new IOException("Use only a new isolated fixture.");
        var root = Path.Combine(data, "demo");
        Directory.CreateDirectory(root);
        var project = desk.Register(root);
        Projects.SelectedItem = project;
        var measurements = new List<object>();
        var task = desk.NewTask(project, "짧은 제목");
        task.Transcript.Add(new("사용자", "오늘 진행 상황은요?", DateTime.UtcNow));
        task.Transcript.Add(new("에이전트", "두 가지 창 크기에서 모두 확인했습니다.", DateTime.UtcNow));
        SelectTask(task);
        async Task Layout()
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UpdateLayout();
        }
        static void Require(bool ok, string why) { if (!ok) throw new IOException(why); }
        void Verify(string name)
        {
            Require(WorkspaceHeader.ActualHeight <= 60 && TaskStatus.IsVisible && TaskTitle.ActualWidth >= 65, name + ": header or status");
            Require(RootLabel.Text == project.Name && RootLabel.ToolTip?.ToString()?.Contains(project.Name) == true, name + ": full project");
            Require(TaskTitle.Text == ShortTitle(task.Title) && TitleCopy.IsEnabled && TitleExpand.IsEnabled, name + ": title controls");
            Require(SearchHistoryCaption.IsVisible == (TaskHeader.ActualWidth >= 620), name + ": responsive captions");
            foreach (var element in new FrameworkElement[] { RootLabel, TaskTitle, TabScroller, AddTab, ChatOverflow, ChatReview,
                     ChatInspector, TitleExpand, TitleCopy, SearchHistory, ChatProcesses, ChatCommit })
            {
                var top = element.TranslatePoint(new Point(), WorkspaceHeader);
                Require(element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0 &&
                    top.X >= -1 && top.Y >= -1 && top.X + element.ActualWidth <= WorkspaceHeader.ActualWidth + 1 &&
                    top.Y + element.ActualHeight <= WorkspaceHeader.ActualHeight + 1, name + ": clipped " + element.Name);
            }
            measurements.Add(new { name, width = ActualWidth, height = ActualHeight, header = WorkspaceHeader.ActualHeight,
                title = TaskTitle.ActualWidth, tabs = TabScroller.ViewportWidth, workWidth = ConversationScroll.ActualWidth,
                workHeight = ConversationScroll.ActualHeight });
            var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(this);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(data, name + ".png"));
            png.Save(stream);
        }
        SetSidebar(true);
        SetInspector(false);
        Width = 1280; Height = 840;
        RenderTask(); await Layout();
        Verify("standard");
        Require(!TabPrevious.IsVisible && !TabNext.IsVisible, "Unused arrows");
        project.Name = string.Concat(Enumerable.Repeat("긴 이름 프로젝트 ", 14));
        for (var i = 0; i < 10; ++i)
            SelectTask(desk.NewTask(project, "파일 검증 과정을 진행하는 테스트 채팅 " + i));
        task.Title = "창을 줄이고 긴 제목을 펼쳐 보기\n" + new string('W', 650);
        task.Status = "실행 중";
        try
        {
            SelectTask(task);
            Width = 900; Height = 620;
            RenderTask(); await Layout();
            Verify("narrow");
            Require(StopButton.IsVisible && TaskStatus.Text == "실행 중", "Running status");
        }
        finally { task.Status = "완료"; RenderTask(); await Layout(); }
        Require(TabPrevious.IsVisible && TabNext.IsVisible && TabScroller.ScrollableWidth > 0, "Tab navigation");
        TabScroller.ScrollToLeftEnd(); await Layout();
        TabNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        Require(TabScroller.HorizontalOffset > 0, "Scroll next");
        TabPrevious.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        Require(TabScroller.HorizontalOffset < 1, "Scroll previous");
        desk.State.Desktop.InspectorWidth = 820;
        SetInspector(true); await Layout();
        Verify("with-inspector");
        TitleExpand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        Require(TaskTitle.Text == task.Title && TitleScroll.ScrollableHeight > 0, "Full title");
        TitleScroll.ScrollToEnd(); await Layout();
        Require(TitleScroll.VerticalOffset > 0 && TitleScroll.VerticalOffset >= TitleScroll.ScrollableHeight - 1, "Full title end");
        TitleExpand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        Verify("collapsed");
        task.Title = new string('W', 34);
        RenderTask(); await Layout();
        TitleExpand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        Require(TaskTitle.Text == task.Title && TaskTitle.ActualHeight > 21, "Short title fits on multiple lines");
        TitleExpand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        Verify("short");
        File.WriteAllText(Path.Combine(data, "header.json"), JsonSerializer.Serialize(measurements));
    }
}
