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
        desk.Save(); SelectTask(task); Width = MinWidth; Height = Math.Max(MinHeight, 750); await Pump();
        SearchHistory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Pump();
        var composer = (FrameworkElement)HistorySearchBar.Parent;
        var searchAt = HistorySearchBar.TranslatePoint(new Point(), composer);
        var promptAt = Prompt.TranslatePoint(new Point(), composer);
        var boxAt = HistoryQuery.TranslatePoint(new Point(), HistorySearchBar);
        var clearAt = HistoryClear.TranslatePoint(new Point(), HistorySearchBar);
        Check(HistoryQuery.IsVisible && HistoryClear.IsVisible && Math.Abs(searchAt.X + HistorySearchBar.ActualWidth - composer.ActualWidth) <= 2 &&
            searchAt.Y + HistorySearchBar.ActualHeight <= promptAt.Y + 1 &&
            clearAt.X >= boxAt.X + HistoryQuery.ActualWidth - 1 &&
            clearAt.X + HistoryClear.ActualWidth <= HistorySearchBar.ActualWidth + 1,
            "history search and clear stay in one right-aligned row above the composer at minimum window width");
        Check(renderedOffset == 71 && MessageStack.Children.Count == 40, "opened latest bounded page");
        HistoryQuery.Text = "검색 전용"; await Pump();
        Check(MessageStack.Children.Count == 1 && renderedEntries[0].ItemId == "history-12" && ConversationRange.Text.StartsWith("검색 결과 "), "searched past the initially loaded page");
        HistoryQuery.Text = "NONEXISTENT_MATCH"; await Pump();
        Check(MessageStack.Children.Count == 0 && ConversationRange.Text == "검색 결과 없음", "empty results have explicit status");
        HistoryClear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Pump();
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
        var mixed = desk.NewTask(project, "Mixed request navigation");
        for (var i = 0; i < 46; i++)
        {
            mixed.Transcript.Add(new("사용자", $"request #{i}", DateTime.UtcNow, $"request-{i}"));
            mixed.Transcript.Add(new("에이전트", $"assistant-only-needle #{i}", DateTime.UtcNow, $"reply-{i}"));
        }
        desk.Save(); SelectTask(mixed); await Pump();
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Filter(bool enabled)
        {
            UserRequestsOnlyFilter.IsChecked = enabled;
            UserRequestsOnlyFilter.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        string? LastId() => renderedEntries[MessageStack.Children.Count - 1].ItemId;
        Filter(true); await Pump();
        Check(LastId() == "request-45" && AtConversationBottom && !NewerMessages.IsEnabled &&
            renderedEntries.Values.All(entry => entry.Kind == "사용자"), "requests-only hides replies and opens on the newest user request");
        var originalPageViews = MessageStack.Children.Cast<UIElement>().ToArray();
        var previousTimer = System.Diagnostics.Stopwatch.StartNew();
        Click(OlderMessages); await Pump(); previousTimer.Stop();
        Check(MessageStack.Children.Cast<UIElement>().Skip(1).SequenceEqual(originalPageViews.Take(39)),
            "previous request retains exactly 39 of 40 existing WPF message controls");
        Check(LastId() == "request-44" && AtConversationBottom && NewerMessages.IsEnabled &&
            ConversationRange.Text == "요청 45 / 46", "previous request steps one request, not one page");
        var previousPageViews = MessageStack.Children.Cast<UIElement>().ToArray();
        Click(NewerMessages); await Pump();
        Check(MessageStack.Children.Cast<UIElement>().Take(39).SequenceEqual(previousPageViews.Skip(1)),
            "next request retains exactly 39 of 40 existing WPF message controls");
        checks.Add($"previous request navigation including WPF idle/layout: {previousTimer.ElapsedMilliseconds} ms");
        Check(LastId() == "request-45" && !NewerMessages.IsEnabled, "next request moves forward one and stops at the newest request");
        for (var i = 0; i < 45; i++) Click(OlderMessages);
        await Pump();
        Check(LastId() == "request-0" && !OlderMessages.IsEnabled, "request navigation crosses page boundaries and stops at the oldest request");
        Click(LatestMessages); await Pump();
        Check(LastId() == "request-45" && AtConversationBottom, "latest request restores the end of the request list");
        HistoryQuery.Text = "assistant-only-needle"; await Pump();
        Check(MessageStack.Children.Count == 0 && !OlderMessages.IsEnabled && !NewerMessages.IsEnabled &&
            ConversationRange.Text == "사용자 요청 없음", "requests-only search cannot surface an assistant reply");
        HistoryQuery.Text = "request #12"; await Pump();
        Check(MessageStack.Children.Count == 1 && LastId() == "request-12", "requests-only search still finds an older request");
        HistoryQuery.Clear(); await Pump();
        SelectTask(task); await Pump();
        Check(LastId() == "history-110", "switching chat resets navigation to its own latest request");
        SelectTask(mixed); await Pump();
        Filter(false); await Pump();
        Check(LastId() == "reply-45" && mixed.Transcript.Count == 92 &&
            desk.Store.Load().Tasks.Single(item => item.Id == mixed.Id).Transcript.Count == 92, "normal view restores replies without changing saved chat");
        File.WriteAllLines(Path.Combine(data, "history-navigation-report.txt"), checks.Select(s => "PASS " + s));
    }
}
