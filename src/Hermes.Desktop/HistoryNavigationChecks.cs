using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal async Task RunHistoryNavigationChecks(string data)
    {
        var checks = new List<string>();
        void Check(bool ok, string message) { if (!ok) throw new IOException(message); checks.Add(message); }
        async Task Pump()
        {
            for (var i = 0; i < 3; i++)
            {
                UpdateLayout();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
        }
        void Wheel(int delta) => ConversationScroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        var folder = Directory.CreateDirectory(Path.Combine(data, "history-fixture")).FullName;
        var project = desk.Register(folder); Projects.SelectedItem = project;
        var task = desk.NewTask(project, "Work history navigation fixture");
        for (var i = 0; i < 111; i++)
            task.Transcript.Add(new TranscriptEntry("사용자", i == 12 ? "오래된 검색 전용 문구" : $"record #{i}", DateTime.UtcNow, $"history-{i}"));
        desk.Save(); SelectTask(task); await Pump();
        Check(renderedOffset == 71 && MessageStack.Children.Count == 40, "opened latest bounded page");
        HistoryQuery.Text = "검색 전용"; await Pump();
        Check(MessageStack.Children.Count == 1 && renderedEntries[0].ItemId == "history-12" && ConversationRange.Text.StartsWith("검색 결과 "), "searched past the initially loaded page");
        HistoryQuery.Text = "NONEXISTENT_MATCH"; await Pump();
        Check(MessageStack.Children.Count == 0 && ConversationRange.Text == "검색 결과 없음", "empty results have explicit status");
        HistoryQuery.Clear(); await Pump();
        Check(renderedOffset == 71 && AtConversationBottom, "clearing search restores latest view");
        ConversationScroll.ScrollToTop(); await Pump();
        Wheel(120); Wheel(120); await Pump();
        Check(renderedOffset == 37 && MessageStack.Children.Count == 40, "upward edge gesture turns one older page");
        var anchor = (FrameworkElement)MessageStack.Children[71 - renderedOffset];
        var y = anchor.TranslatePoint(new Point(), ConversationScroll).Y;
        Check(y < ConversationScroll.ViewportHeight + 1 && y + anchor.ActualHeight > -1 && ConversationScroll.VerticalOffset > 0, "previous boundary record is still visible");
        ConversationScroll.ScrollToEnd(); await Pump();
        Wheel(-120); await Pump();
        Check(renderedOffset == 71 && MessageStack.Children.Count == 40, "downward edge gesture returns to newer page");
        for (var i = 0; i < 3; i++) { ConversationScroll.ScrollToTop(); await Pump(); Wheel(120); await Pump(); }
        Check(renderedOffset == 0 && !OlderMessages.IsEnabled, "stops at oldest page");
        ConversationScroll.ScrollToTop(); await Pump(); Wheel(120); await Pump();
        Check(renderedOffset == 0 && MessageStack.Children.Count == 40 && renderedEntries.Values.Select(e => e.ItemId).Distinct().Count() == 40, "oldest edge never repeats or duplicates");
        Check(task.Transcript.Count == 111 && desk.Store.Load().Tasks.Single(t => t.Id == task.Id).Transcript.Count == 111, "navigation does not change stored history");
        File.WriteAllLines(Path.Combine(data, "history-navigation-report.txt"), checks.Select(s => "PASS " + s));
    }
}
