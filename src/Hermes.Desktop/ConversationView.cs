using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private readonly Dictionary<int, TranscriptEntry> renderedEntries = [];
    private readonly Dictionary<string, bool> commandExpansion = [];
    private static bool IsCommandDetail(TranscriptEntry entry) => entry.Origin is "도구: hermes_command" or "도구: commandExecution"
        || entry.Kind is "명령 결과" or "명령 출력"
        || (entry.Kind is "작업 진행" or "도구 오류" && entry.Text.StartsWith("명령 실행", StringComparison.Ordinal));
    private string CommandExpansionKey(TranscriptEntry entry) => (CurrentTask?.Id ?? "empty") + ":" + (entry.ItemId ?? entry.At.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + entry.Kind);
    private string? renderedConversation;
    private int renderedOffset;
    private int renderedEntryCount;
    private int? historyEnd;
    private int? readingEnd;
    private bool scrollFollowPending;
    private const int MinimumChatTextSize = 12;
    private const int MaximumChatTextSize = 32;
    private int ChatTextSize => Math.Clamp(desk.State.Desktop.ChatTextSize, MinimumChatTextSize, MaximumChatTextSize);
    private double ChatFont(double size) => size * ChatTextSize / 20;
    private bool AtConversationBottom => ConversationScroll.ScrollableHeight - ConversationScroll.VerticalOffset <= 2;

    private void ConversationScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (userRequestsOnly || !ReferenceEquals(e.OriginalSource, ConversationScroll) || automaticHistoryPaging ||
            e.VerticalChange == 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) return;
        if (ConversationScroll.IsMouseOver && System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
        {
            if (e.VerticalChange < 0 && ConversationScroll.VerticalOffset <= 2) QueueAutomaticHistoryPage(older: true);
            else if (e.VerticalChange > 0 && AtConversationBottom) QueueAutomaticHistoryPage(older: false);
        }
        if (historyEnd != null || automaticHistoryPaging) return;
        if (!AtConversationBottom)
        {
            readingEnd ??= renderedOffset + MessageStack.Children.Count;
            return;
        }
        if (readingEnd == null) return;
        readingEnd = null;
        RenderConversation();
        QueueConversationFollow();
    }

    private void QueueConversationFollow()
    {
        if (scrollFollowPending || automaticHistoryPaging || readingEnd != null || historyEnd != null) return;
        scrollFollowPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            scrollFollowPending = false;
            if (!automaticHistoryPaging && readingEnd == null && historyEnd == null && ConversationScroll.IsVisible &&
                System.Windows.Input.Mouse.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
                ConversationScroll.ScrollToEnd();
        });
    }

    private void ChatTextSmaller_Click(object sender, RoutedEventArgs e) => ChangeChatTextSize(-2);
    private void ChatTextLarger_Click(object sender, RoutedEventArgs e) => ChangeChatTextSize(2);
    private void ApplyChatTextSize()
    {
        Prompt.FontSize = ChatFont(18);
        ChatTextSmaller.IsEnabled = ChatTextSize > MinimumChatTextSize;
        ChatTextLarger.IsEnabled = ChatTextSize < MaximumChatTextSize;
    }
    private void ChangeChatTextSize(int delta)
    {
        var next = Math.Clamp(ChatTextSize + delta, MinimumChatTextSize, MaximumChatTextSize);
        if (next == ChatTextSize) return;
        desk.State.Desktop.ChatTextSize = next;
        ApplyChatTextSize();
        renderedEntries.Clear();
        conversationStamp = "";
        RenderConversation();
        desk.Save();
    }
    private const int ConversationPageSize = 40;
    private static bool IsLegacyOutputLimitNotice(TranscriptEntry entry) =>
        entry.Kind is "오류" or "호스트 보고" &&
        entry.Text != ProviderErrors.OutputLimitStatus &&
        ProviderErrors.IsOutputLimitMessage(entry.Text);

    private const int HistoryOverlap = 6;
    private bool automaticHistoryPaging;
    private string historyQuery = "";
    private bool userRequestsOnly;

    // TranscriptEntry is immutable. Compare every reference, not just the count or
    // tail: approvals, redaction, or finalization can replace an older row in place.
    // Retain only the selected conversation's projection.
    private TranscriptEntry[] projectionSource = [];
    private List<TranscriptEntry>? projection;
    private string? projectionTask;
    private bool projectionToolMessages;

    private bool TryReuseProjection(List<TranscriptEntry> entries)
    {
        if (projection == null || projectionTask != CurrentTask?.Id || projectionSource.Length != entries.Count)
            return false;
        for (int i = 0; i < entries.Count - 1; ++i)
            if (!ReferenceEquals(entries[i], projectionSource[i])) return false;
        if (entries.Count == 0 || ReferenceEquals(entries[^1], projectionSource[^1])) return true;
        // Only a live answer can change without changing grouping, superseding
        // an older answer or making an error/action visible elsewhere.
        if (entries[^1].Kind != "에이전트 스트림" || projectionSource[^1].Kind != "에이전트 스트림" ||
            projection.Count == 0 || !ReferenceEquals(projection[^1], projectionSource[^1])) return false;
        projection[^1] = projectionSource[^1] = entries[^1];
        return true;
    }

    private List<TranscriptEntry> ConversationEntries()
    {
        var entries = CurrentTask?.Transcript ?? [];
        if (projectionTask != CurrentTask?.Id || projectionToolMessages != desk.State.Desktop.ShowHermesToolMessages ||
            desk.State.Desktop.ShowProgressSummaries ||
            userRequestsOnly || historyQuery.Length != 0)
        {
            projection = null;
            projectionSource = [];
        }
        if (userRequestsOnly || historyQuery.Length != 0)
            return entries.Where(e => (!userRequestsOnly || e.Kind == "사용자") &&
                (historyQuery.Length == 0 || e.Text.Contains(historyQuery, StringComparison.OrdinalIgnoreCase)
                || e.Kind.Contains(historyQuery, StringComparison.OrdinalIgnoreCase)
                || (e.Origin?.Contains(historyQuery, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
        if (!desk.State.Desktop.ShowProgressSummaries)
        {
            if (TryReuseProjection(entries)) return projection!;
            // Unphased provider replies may be real answers. Hide only an intermediate message
            // that is superseded by a known final answer in the same turn.
            var answeredTurns = new HashSet<string>(StringComparer.Ordinal);
            var visible = entries.AsEnumerable().Reverse().Where(entry =>
            {
                if (entry.Kind == "에이전트" && entry.Stage == "완료" && entry.TurnId.Length != 0) answeredTurns.Add(entry.TurnId);
                return IsConversationEntryVisible(entry) && !(entry.Kind == "에이전트" && entry.Stage == "중간보고"
                    && entry.TurnId.Length != 0 && answeredTurns.Contains(entry.TurnId));
            }).Reverse().ToList();
            projectionTask = CurrentTask?.Id;
            projectionToolMessages = desk.State.Desktop.ShowHermesToolMessages;
            projectionSource = entries.ToArray();
            return projection = ConversationDiagnostics.Clean(visible);
        }
        return desk.State.Desktop.ShowProgressSummaries && desk.State.Desktop.ShowHermesToolMessages && !entries.Any(e => IsLegacyOutputLimitNotice(e) || TranscriptPresentation.IsInternalStageNotice(e))
            ? entries : entries.Where(IsConversationEntryVisible).ToList();
    }

    private void UserRequestsOnly_Click(object sender, RoutedEventArgs e)
    {
        userRequestsOnly = UserRequestsOnlyFilter.IsChecked == true;
        OlderMessages.Content = userRequestsOnly ? "이전 사용자 요청" : "이전 기록";
        NewerMessages.Content = userRequestsOnly ? "다음 사용자 요청" : "다음 기록";
        LatestMessages.Content = userRequestsOnly ? "최신 사용자 요청" : "최신 메시지";
        ConversationLatest_Click(sender, e);
    }

    private void MoveUserRequest(int direction)
    {
        var entries = ConversationEntries();
        var count = entries.Count;
        var current = Math.Min(historyEnd ?? readingEnd ?? count, count);
        var target = current + direction;
        if (target < 1 || target > count) return;
        readingEnd = null;
        historyEnd = target;
        RenderConversation(entries);
        ConversationScroll.ScrollToEnd();
    }

    private void HistoryQuery_Changed(object sender, TextChangedEventArgs e)
    {
        if (ConversationScroll is null || HistoryQuery is null) return;
        var value = HistoryQuery.Text.Trim();
        if (value == historyQuery) return;
        historyQuery = value;
        historyEnd = readingEnd = null;
        conversationStamp = "";
        RenderConversation();
    }

    private void HistoryClear_Click(object sender, RoutedEventArgs e)
    { HistoryQuery.Clear(); HistoryQuery.Focus(); }

    private void Conversation_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        var older = e.Delta > 0;
        if (userRequestsOnly || e.Delta == 0 || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
        if (older ? ConversationScroll.VerticalOffset <= 2 : AtConversationBottom)
        {
            if (older ? !OlderMessages.IsEnabled : !NewerMessages.IsEnabled) return;
            e.Handled = true;
            QueueAutomaticHistoryPage(older);
            return;
        }
        var task = CurrentTask?.Id; var query = historyQuery; var offset = renderedOffset;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (task == CurrentTask?.Id && query == historyQuery && offset == renderedOffset &&
                (older ? ConversationScroll.VerticalOffset <= 2 : AtConversationBottom))
                QueueAutomaticHistoryPage(older);
        });
    }

    private void QueueAutomaticHistoryPage(bool older)
    {
        if (userRequestsOnly || automaticHistoryPaging || (older ? !OlderMessages.IsEnabled : !NewerMessages.IsEnabled)) return;
        automaticHistoryPaging = true;
        var task = CurrentTask?.Id; var query = historyQuery; var start = renderedOffset;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            try
            {
                if (userRequestsOnly || task != CurrentTask?.Id || query != historyQuery || start != renderedOffset) return;
                var count = ConversationEntries().Count;
                var end = Math.Min(count, start + MessageStack.Children.Count);
                if (older ? start == 0 : end >= count) return;
                var target = older ? Math.Max(ConversationPageSize, start + HistoryOverlap)
                    : Math.Min(count, end + ConversationPageSize - HistoryOverlap);
                var anchor = older ? start : end - 1;
                historyEnd = target < count ? target : null;
                readingEnd = historyEnd is null ? target : null;
                conversationStamp = "";
                RenderConversation();
                ConversationScroll.UpdateLayout();
                var index = anchor - renderedOffset;
                if (index < 0 || index >= MessageStack.Children.Count) return;
                var element = (FrameworkElement)MessageStack.Children[index];
                var top = element.TranslatePoint(new Point(), ConversationScroll).Y + ConversationScroll.VerticalOffset;
                var y = older ? top + element.ActualHeight - ConversationScroll.ViewportHeight : top;
                ConversationScroll.ScrollToVerticalOffset(Math.Clamp(y, 0, ConversationScroll.ScrollableHeight));
            }
            finally
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                {
                    automaticHistoryPaging = false;
                    if (!userRequestsOnly && historyEnd == null && AtConversationBottom)
                    { readingEnd = null; RenderConversation(); }
                });
            }
        });
    }

    private void ConversationOlder_Click(object sender, RoutedEventArgs e)
    {
        if (userRequestsOnly) { MoveUserRequest(-1); return; }
        historyEnd = Math.Max(ConversationPageSize, (historyEnd ?? readingEnd ?? ConversationEntries().Count) - ConversationPageSize);
        conversationStamp = ""; RenderConversation(); ConversationScroll.ScrollToTop();
    }
    private void ConversationLatest_Click(object sender, RoutedEventArgs e)
    { historyEnd = readingEnd = null; conversationStamp = ""; RenderConversation(); QueueConversationFollow(); }
    private void ConversationNewer_Click(object sender, RoutedEventArgs e)
    {
        if (userRequestsOnly) { MoveUserRequest(1); return; }
        var count = ConversationEntries().Count;
        var next = (historyEnd ?? readingEnd ?? count) + ConversationPageSize;
        readingEnd = null;
        historyEnd = next >= count ? null : next;
        conversationStamp = ""; RenderConversation(); ConversationScroll.ScrollToTop();
    }
    private void ShowProgressSummaries_Click(object sender, RoutedEventArgs e)
    {
        desk.State.Desktop.ConversationDetailsConfigured = true;
        desk.State.Desktop.ShowProgressSummaries = ShowProgressSummaries.IsChecked == true;
        desk.State.Desktop.ShowHermesToolMessages = desk.State.Desktop.ShowProgressSummaries;
        ShowHermesToolMessagesMenu.IsChecked = desk.State.Desktop.ShowHermesToolMessages;
        desk.Save();
        historyEnd = readingEnd = null; renderedConversation = null; renderedEntries.Clear(); conversationStamp = "";
        RenderConversation();
    }
    private void ShowHermesToolMessages_Click(object sender, RoutedEventArgs e)
    {
        desk.State.Desktop.ConversationDetailsConfigured = true;
        desk.State.Desktop.ShowHermesToolMessages = ShowHermesToolMessagesMenu.IsChecked;
        // An explicit request to show tool calls also enables their parent progress category.
        if (ShowHermesToolMessagesMenu.IsChecked)
        {
            desk.State.Desktop.ShowProgressSummaries = true;
            ShowProgressSummaries.IsChecked = true;
        }
        desk.Save();
        historyEnd = null;
        renderedConversation = null;
        conversationStamp = "";
        RenderConversation();
    }

    private bool IsConversationEntryVisible(TranscriptEntry entry) =>
        !IsLegacyOutputLimitNotice(entry) && !TranscriptPresentation.IsInternalStageNotice(entry) &&
        (desk.State.Desktop.ShowProgressSummaries || !ProgressMessages.IsHiddenWhenProgressOff(entry)) &&
        (desk.State.Desktop.ShowHermesToolMessages || !ProgressMessages.IsHiddenWhenHermesToolsOff(entry));

    private void RenderConversation(List<TranscriptEntry>? entries = null)
    {
        entries ??= ConversationEntries();
        if (renderedConversation != CurrentTask?.Id) historyEnd = readingEnd = null;
        var end = Math.Min(historyEnd ?? readingEnd ?? entries.Count, entries.Count);
        var offset = Math.Max(0, end - ConversationPageSize);
        var taskId = CurrentTask?.Id;
        var length = end - offset;
        var sameTask = renderedConversation == taskId;
        if (conversationStamp.Length != 0 && sameTask && renderedOffset == offset &&
            renderedEntryCount == entries.Count && MessageStack.Children.Count == length)
        {
            var unchanged = true;
            for (var i = 0; i < length; i++)
                if (!renderedEntries.TryGetValue(i, out var rendered) || !ReferenceEquals(rendered, entries[offset + i]))
                { unchanged = false; break; }
            if (unchanged) return;
        }
        conversationStamp = "rendered";
        renderedEntryCount = entries.Count;

        OlderMessages.IsEnabled = userRequestsOnly ? end > 1 : offset > 0;
        NewerMessages.IsEnabled = end < entries.Count;
        OlderMessages.Visibility = OlderMessages.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        NewerMessages.Visibility = LatestMessages.Visibility = NewerMessages.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        ConversationRange.Visibility = entries.Count > ConversationPageSize || userRequestsOnly || historyQuery.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        ConversationRange.Text = userRequestsOnly
            ? (entries.Count == 0 ? "사용자 요청 없음" : $"요청 {end} / {entries.Count}")
            : entries.Count == 0 ? (historyQuery.Length == 0 ? "" : "검색 결과 없음")
                : (historyQuery.Length == 0 ? "" : "검색 결과 ") + $"{offset + 1}–{end} / {entries.Count}";

        // Keep the overlapping WPF controls when the visible window moves either way.
        var oldLength = MessageStack.Children.Count;
        var sharedStart = Math.Max(renderedOffset, offset);
        var sharedEnd = Math.Min(renderedOffset + oldLength, end);
        if (!sameTask || sharedEnd <= sharedStart)
        {
            MessageStack.Children.Clear();
            renderedEntries.Clear();
        }
        else if (offset != renderedOffset || length != oldLength)
        {
            for (var i = oldLength - 1; i >= sharedEnd - renderedOffset; i--)
                MessageStack.Children.RemoveAt(i);
            for (var i = renderedOffset; i < sharedStart; i++)
                MessageStack.Children.RemoveAt(0);
            for (var i = offset; i < sharedStart; i++)
                MessageStack.Children.Insert(0, new Border());
            var retained = renderedEntries.Where(kv => kv.Key + renderedOffset >= sharedStart && kv.Key + renderedOffset < sharedEnd).ToList();
            renderedEntries.Clear();
            foreach (var kv in retained) renderedEntries[kv.Key + renderedOffset - offset] = kv.Value;
        }
        renderedOffset = offset;
        renderedConversation = taskId;
        Welcome.Visibility = !userRequestsOnly && entries.Count == 0 && historyQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var index = 0;
        for (var i = offset; i < end; i++)
        {
            var entry = entries[i];
            var position = index++;
            if (renderedEntries.TryGetValue(position, out var previous) && ReferenceEquals(previous, entry) && position < MessageStack.Children.Count) continue;
            if (entry.Kind == "에이전트 스트림" && previous?.Kind == "에이전트 스트림" && position < MessageStack.Children.Count && MessageStack.Children[position] is Border { Child: StackPanel livePanel } && livePanel.Children[^1] is TextBox live)
            { live.Text = entry.Text; if (livePanel.Children[0] is TextBlock liveLabel) liveLabel.Text = TranscriptPresentation.Label(entry); renderedEntries[position] = entry; continue; }
            UIElement view;
            var isError = ProgressMessages.IsErrorDetail(entry);
            if (entry.Kind == "채팅 진단 요약")
            {
                var summary = new StackPanel { Margin = new Thickness(0, 6, 0, 14) };
                summary.Children.Add(new TextBlock { Text = entry.Text, TextWrapping = TextWrapping.Wrap, FontSize = ChatFont(14) });
                var details = new Button { Content = "작업 세부정보 보기", HorizontalAlignment = HorizontalAlignment.Left };
                details.Click += (_, _) =>
                {
                    ShowProgressSummaries.IsChecked = true;
                    ShowProgressSummaries_Click(ShowProgressSummaries, new RoutedEventArgs());
                };
                summary.Children.Add(details);
                view = summary;
            }
            else if (!isError && entry.Kind is "사용자" or "에이전트" or "에이전트 스트림")
            {
                UIElement content = entry.Kind == "에이전트 스트림" ? new TextBox { Text = entry.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = ChatFont(18), BorderThickness = new Thickness(0), Padding = new Thickness(0), Background = Brushes.Transparent } : Markdown(entry.Text, entry.Kind == "에이전트" && entry.Stage == "완료" ? CurrentProject?.Root : null);
                var labeled = new StackPanel(); if (entry.Kind != "사용자" && desk.State.Desktop.ShowProgressSummaries) labeled.Children.Add(new TextBlock { Text = TranscriptPresentation.Label(entry), Foreground = Brush("Muted"), FontSize = ChatFont(12), Margin = new Thickness(0, 0, 0, 6) }); labeled.Children.Add(content);
                var box = new Border { Child = labeled, Padding = new Thickness(entry.Kind == "사용자" ? 12 : 0), Margin = new Thickness(0, 5, 0, 12), CornerRadius = new CornerRadius(16), Background = entry.Kind == "사용자" ? Brush("Hover") : Brushes.Transparent, HorizontalAlignment = entry.Kind == "사용자" ? HorizontalAlignment.Right : HorizontalAlignment.Stretch, MaxWidth = entry.Kind == "사용자" ? 650 : double.PositiveInfinity };
                view = box;
            }
            else
            {
                var firstLine = entry.Text.IndexOf('\n');
                var shortText = isError ? (IsCommandDetail(entry) ? "명령 실패 · 오류 상세 보기" : "오류 상세 보기") : entry.Text[..Math.Min(95, firstLine < 0 ? entry.Text.Length : firstLine)];
                if (!isError && (firstLine < 0 ? entry.Text.Length : firstLine) > 95) shortText += "…";
                var header = new DockPanel(); header.Children.Add(MakeIcon(entry.Kind.Contains("명령") ? "code" : entry.Kind.Contains("파일") ? "document" : "chat", 16));
                header.Children.Add(new TextBlock { Text = TranscriptPresentation.Label(entry) + " " + entry.Kind + "  " + shortText, Foreground = Brush("Muted"), FontSize = ChatFont(13), TextTrimming = TextTrimming.CharacterEllipsis });
                var trackExpansion = isError || IsCommandDetail(entry);
                // Keep a user's explicit command expansion when a running command fails.
                var expansionKey = trackExpansion ? (isError && !IsCommandDetail(entry) ? "error|" : "") + CommandExpansionKey(entry) : "";
                var expander = new Expander { Header = header, Margin = new Thickness(0, 2, 0, 12), IsExpanded = trackExpansion ? commandExpansion.GetValueOrDefault(expansionKey) : entry.Kind is "호스트 보고" or "오류" or "진행 요약" or "작업 진행" or "계획" or "명령 출력" or "브라우저 소스" };
                if (expander.IsExpanded) expander.Content = Markdown(entry.Text);
                expander.Expanded += (_, _) => { if (trackExpansion) commandExpansion[expansionKey] = true; expander.Content ??= Markdown(entry.Text); };
                expander.Collapsed += (_, _) => { if (trackExpansion) commandExpansion[expansionKey] = false; };
                view = expander;
            }
            if (position < MessageStack.Children.Count) { MessageStack.Children.RemoveAt(position); MessageStack.Children.Insert(position, view); }
            else MessageStack.Children.Add(view);
            renderedEntries[position] = entry;
        }
        while (MessageStack.Children.Count > end - offset) MessageStack.Children.RemoveAt(MessageStack.Children.Count - 1);
        QueueConversationFollow();
    }
    private StackPanel Markdown(string text, string? imageRoot = null)
    {
        var panel = new StackPanel(); var lines = text.Replace("\r\n", "\n").Split('\n'); var code = new List<string>(); string? language = null; var fenceLength = 3;
        void CodeBlock()
        {
            var source = string.Join('\n', code); var body = new StackPanel(); var top = new DockPanel();
            var copy = new Button { Content = "복사", FontSize = 11, Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Right }; DockPanel.SetDock(copy, Dock.Right); top.Children.Add(copy);
            top.Children.Add(new TextBlock { Text = language ?? "", Foreground = Brush("Muted"), Margin = new Thickness(8, 6, 0, 0), FontSize = 11 }); body.Children.Add(top);
            copy.Click += (_, _) => Clipboard.SetText(source);
            body.Children.Add(new TextBox { Text = source, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = ChatFont(12), BorderThickness = new Thickness(0), Background = Brush("Code"), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(12) });
            panel.Children.Add(new Border { Child = body, Background = Brush("Code"), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 6, 0, 12) }); code.Clear();
        }
        RichTextBox? prose = null; var inlineImageCount = 0;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart(); var ticks = trimmed.TakeWhile(c => c == '`').Count();
            if (ticks >= 3 && language == null) { fenceLength = ticks; language = trimmed[ticks..].Trim(); prose = null; continue; }
            if (language != null && ticks >= fenceLength) { CodeBlock(); language = null; continue; }
            if (language != null) { code.Add(line); continue; }
            if (imageRoot != null && inlineImageCount < 3 && InlineChatImages.FromLine(imageRoot, line) is { } preview)
            { panel.Children.Add(InlineChatImages.WithViewer(this, imageRoot, line, preview)); inlineImageCount++; prose = null; continue; }
            if (line.Length == 0) { if (prose != null) prose.Document.Blocks.Add(new Paragraph { Margin = new Thickness(0), FontSize = 4 }); continue; }
            var value = line; var size = 20.0; var bold = false;
            if (value.StartsWith("### ", StringComparison.Ordinal)) { value = value[4..]; size = 17; bold = true; }
            else if (value.StartsWith("## ", StringComparison.Ordinal)) { value = value[3..]; size = 20; bold = true; }
            else if (value.StartsWith("# ", StringComparison.Ordinal)) { value = value[2..]; size = 23; bold = true; }
            size = ChatFont(size);
            var document = new FlowDocument { FontFamily = FontFamily, FontSize = size, Foreground = Brush("Ink"), PagePadding = new Thickness(0), LineHeight = size * 1.65 };
            var paragraph = new Paragraph { FontSize = size, LineHeight = size * 1.65, Margin = new Thickness(0, 0, 0, 3), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            var pattern = @"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))";
            foreach (var part in Regex.Split(value, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)))
            {
                if (part.StartsWith("**", StringComparison.Ordinal) && part.EndsWith("**", StringComparison.Ordinal)) paragraph.Inlines.Add(new Bold(new Run(part[2..^2])));
                else if (part.StartsWith('`') && part.EndsWith('`') && part.Length >= 2) paragraph.Inlines.Add(new Run(part[1..^1]) { FontFamily = new FontFamily("Consolas"), Background = Brush("Code") });
                else if (part.StartsWith('[') && part.Contains("](", StringComparison.Ordinal) && part.EndsWith(')'))
                {
                    var index = part.IndexOf("](", StringComparison.Ordinal); var link = new Hyperlink(new Run(part[1..index])); var target = part[(index + 2)..^1];
                    link.Click += (_, _) => _ = Guard(() => { OpenLink(target); return Task.CompletedTask; }); paragraph.Inlines.Add(link);
                }
                else paragraph.Inlines.Add(new Run(part));
            }
            if (prose != null) { prose.Document.Blocks.Add(paragraph); continue; }
            document.Blocks.Add(paragraph);
            prose = new RichTextBox { Document = document, IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(0), Background = Brushes.Transparent, Foreground = Brush("Ink"), VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsDocumentEnabled = true };
            panel.Children.Add(prose);
        }
        if (language != null) CodeBlock();
        return panel;
    }
    private void OpenLink(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http") { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return; }
        var root = CurrentProject?.Root ?? throw new Hermes.Core.HermesException("파일 링크를 열 프로젝트가 없습니다.");
        var path = target; var colon = path.LastIndexOf(':'); if (colon > 2 && int.TryParse(path[(colon + 1)..], out _)) path = path[..colon];
        path = Safety.Resolve(root, System.IO.Path.IsPathFullyQualified(path) ? System.IO.Path.GetRelativePath(root, path) : path);
        FilePreview.Text = WorkspaceFiles.Read(root, System.IO.Path.GetRelativePath(root, path)); OpenPanel(0);
    }
}

public sealed class CapabilitiesWindow : Window
{
    public CapabilitiesWindow(DeskController desk)
    {
        Title = "Hermes 0.8.11 · 기능 및 연결 상태"; Width = 740; Height = 640; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "기능 및 연결 상태", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        panel.Children.Add(new TextBlock { Text = desk.AccountStatus, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        var rows = new (string Name, string Status)[] {
            ("프로젝트 · 채팅 · 고정 · 검색 · 이름 변경", "로컬 구현 · 앱 이력에 저장"),
            ("실시간 대화 · 실행 중 추가 지시 · 중단 · 재개", "공식 App Server 연결 필요"),
            ("모델 및 추론 수준", "연결된 model/list가 제공한 옵션 사용"),
            ("회사 API · 보호 키 · 사용량", "회사 주소 / 배포 / 인증 설정 필요"),
            ("파일 · Git diff · worktree · AI 검토", "로컬 구현 · AI 검토는 모델 연결 필요"),
            ("이미지 입력 · 스킬 · 대화 분기 · 보관", "공식 엔진 연결 지원"),
            ("터미널 명령", "Hermes 샌드박스 없음 · 일회성 명령 · 완료 후 출력"),
            ("MCP", "현재 프로젝트 로컬 서버 · 외부 OAuth 통합은 추가 개발 필요"),
            ("예약", "앱 실행 중 초안 생성 / 알림 · 자동 AI 실행은 추가 개발 필요"),
            ("브라우저", "WebView2 앱 전용 프로필 · 새 채팅에서 연결 · 자동 허용 · 공통 탭 · 사용 중인 채팅에만 표시 · 탐색/읽기/클릭/입력/JavaScript/업로드"),
            ("데스크톱 컴퓨터 제어", "선택한 Windows 창 · 화면/클릭/입력/스크롤/드래그 · 요청별 승인"),
            ("음성 · 이미지 생성", "지원 provider / 장치 연결 및 추가 개발 필요"),
            ("클라우드 작업 · 원격 모바일 · 공식 프로젝트 동기화", "독립 앱용 공식 연결 계약 및 서비스 접근 미확보"),
            ("플러그인 스토어 · Space / 문서 아티팩트 · Pets", "현재 앱에 서비스 구현 / 연결 없음")
        };
        foreach (var row in rows) { panel.Children.Add(new TextBlock { Text = row.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) }); panel.Children.Add(new TextBlock { Text = row.Status, TextWrapping = TextWrapping.Wrap }); }
        panel.Children.Add(new TextBlock { Text = "독립 Windows 클라이언트입니다. 위 연결되지 않은 기능은 구현 완료로 표시하지 않습니다.", Margin = new Thickness(0, 22, 0, 0), TextWrapping = TextWrapping.Wrap });
    }
}
