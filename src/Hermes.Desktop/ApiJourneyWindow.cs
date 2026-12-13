using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using Hermes.Core;
using Microsoft.Win32;

namespace Hermes.Desktop;

internal sealed class ApiJourneyWindow : Window
{
    private readonly TextBox input = new() { AcceptsReturn = true, IsUndoEnabled = false, MaxLength = ApiJourney.MaxInputCharacters,
        FontFamily = new("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox request = new() { MaxLength = 96, Width = 175, IsUndoEnabled = false };
    private readonly TextBox trace = new() { MaxLength = 32, Width = 245, IsUndoEnabled = false };
    private readonly TextBlock headline = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock notes = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,10) };
    private readonly StackPanel rows = new();
    private readonly WrapPanel actions = new() { Margin = new Thickness(0, 3, 0, 8) };
    private readonly TextBox detail = new() { IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true, Margin = new Thickness(10) };
    private readonly TabControl tabs = new();
    private readonly Button check = new() { Content = "가져온 흐름 보기" };
    private readonly Button clear = new() { Content = "입력 지우기" };
    private ApiJourneyReport? last;
    private ApiJourneyRow? activeRow;
    private int? activeAction;
    private string activeRequest = "", activeTrace = "", inspectedDigest = "";
    private readonly TextBlock frontSide = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) };
    private readonly TextBlock backSide = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) };
    private readonly Button showFields = new() { Content = "필드 연결 보기", IsEnabled = false };
    private readonly StackPanel fieldRows = new() { Margin = new Thickness(10) };
    private ApiFieldMapReport? openedFields;
    private readonly Button downstreamCheck = new() { Content = "선택한 외부 API 요청을 계약과 비교…", IsEnabled = false };

    internal ApiJourneyWindow()
    {
        Title = "API 체커 · 요청 흐름"; Width = 1020; Height = 730; MinWidth = 620; MinHeight = 490;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var dock = new DockPanel { Margin = new Thickness(14) }; Content = dock;
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        top.Children.Add(new TextBlock { Text = "이미 수집해 민감 정보를 제거한 추적만 읽습니다. 회사·서버를 자동 감시하거나 요청을 보내지 않습니다.",
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        var selectors = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        Selectors(selectors, "요청 ID", request); Selectors(selectors, "추적 ID(선택)", trace);
        selectors.Children.Add(check); selectors.Children.Add(showFields); selectors.Children.Add(clear);
        var sample = new Button { Content = "합성 예시" }; selectors.Children.Add(sample);
        var import = new Button { Content = "로컬 추적 JSON 열기…" }; selectors.Children.Add(import);
        top.Children.Add(selectors);
        dock.Children.Add(tabs);
        tabs.Items.Add(new TabItem { Header = "추적 입력", Content = input });
        var reportPanel = new StackPanel { Margin = new Thickness(10) };
        reportPanel.Children.Add(headline); reportPanel.Children.Add(notes); reportPanel.Children.Add(actions); reportPanel.Children.Add(rows);
        tabs.Items.Add(new TabItem { Header = "화살표·단계별 시간", Content =
            new ScrollViewer { Content = reportPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var detailDock = new DockPanel();
        var side = new Grid { Margin = new Thickness(8) };
        side.ColumnDefinitions.Add(new ColumnDefinition()); side.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(backSide, 1); side.Children.Add(frontSide); side.Children.Add(backSide);
        DockPanel.SetDock(side, Dock.Top); detailDock.Children.Add(side);
        DockPanel.SetDock(downstreamCheck, Dock.Top); detailDock.Children.Add(downstreamCheck);
        detailDock.Children.Add(detail);
        tabs.Items.Add(new TabItem { Header = "선택 단계 상세", Content = detailDock });
        tabs.Items.Add(new TabItem { Header = "필드 연결", Content = new ScrollViewer { Content = fieldRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        showFields.Click += (_, _) => ShowFieldMap();
        downstreamCheck.Click += (_, _) =>
        {
            var handoff = DownstreamInspector();
            if (handoff == null)
            {
                detail.AppendText("\n\n이 시도에서 하나로 연결된 외부 API 전송 JSON을 확인할 수 없습니다. 본문이 아닌 인자는 별도 확인하세요.");
                return;
            }
            handoff.ShowDialog();
        };
        check.Click += (_, _) => Run();
        clear.Click += (_, _) => Reset();
        sample.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text) &&
                MessageBox.Show(this, "현재 입력을 합성 예시로 바꾸시겠어요?", "합성 예시", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            input.Text = Sample; request.Clear(); trace.Clear(); Run();
        };
        import.Click += (_, _) => Import();
        Closed += (_, _) => Reset();
    }

    private static void Selectors(Panel wrap, string label, TextBox box)
    {
        var column = new StackPanel { Margin = new Thickness(0, 0, 10, 4) };
        column.Children.Add(new TextBlock { Text = label }); column.Children.Add(box); wrap.Children.Add(column);
    }
    private void Reset()
    {
        input.Clear(); request.Clear(); trace.Clear(); rows.Children.Clear(); actions.Children.Clear(); ClearDetail(); fieldRows.Children.Clear(); openedFields = null; showFields.IsEnabled = false; headline.Text = notes.Text = ""; last = null; inspectedDigest = ""; tabs.SelectedIndex = 0;
    }
    private void Import()
    {
        var picker = new OpenFileDialog { Filter = "JSON|*.json", Title = "이 PC의 민감정보 제거 추적 JSON", AddToRecent = false };
        if (picker.ShowDialog(this) == true) ReadCapture(picker.FileName);
    }
    private void ReadCapture(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            { ShowImportFailure("직접 연결된 이 PC의 폴더만 읽을 수 있습니다."); return; }
            Safety.RejectReparseAncestors(path);
            if (!File.Exists(path) || new FileInfo(path).Length > ApiJourney.MaxInputCharacters * 4L + 3)
            { ShowImportFailure("파일이 없거나 입력 크기 한도를 넘었습니다."); return; }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var text = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            var buffer = new char[ApiJourney.MaxInputCharacters + 2];
            var len = text.ReadBlock(buffer, 0, buffer.Length);
            var capture = new string(buffer, 0, len).TrimStart('\uFEFF');
            if (capture.Length > ApiJourney.MaxInputCharacters) { ShowImportFailure("입력 길이 한도를 넘었습니다."); return; }
            input.Text = capture;
            Run();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ShowImportFailure("직접 연결된 로컬 UTF-8 JSON만 가져올 수 있습니다."); }
    }
    private void ShowImportFailure(string message)
    {
        rows.Children.Clear(); actions.Children.Clear(); ClearDetail(); fieldRows.Children.Clear(); openedFields = null; showFields.IsEnabled = false; headline.Text = "파일을 가져오지 못했습니다."; notes.Text = message; last = null; tabs.SelectedIndex = 1;
    }
    private void Run(int? selectedAction = null)
    {
        activeRequest = request.Text; activeTrace = trace.Text; activeAction = selectedAction;
        inspectedDigest = CaptureDigest();
        last = ApiJourney.Build(input.Text, activeRequest, activeTrace, activeAction);
        rows.Children.Clear(); fieldRows.Children.Clear(); openedFields = null; showFields.IsEnabled = last.MatchingEvents > 0;
        headline.Text = $"연결된 이벤트 {last.MatchingEvents}개 · 제외 {last.IgnoredEvents}개 · 잘못된 이벤트 {last.InvalidEvents}개";
        notes.Text = string.Join("\n", last.Notices);
        ClearDetail(); actions.Children.Clear();
        foreach (var action in last.Actions.Take(30))
        {
            var pick = new Button { Content = action.Label, Margin = new Thickness(0, 0, 5, 4),
                IsEnabled = action.Number != selectedAction, ToolTip = "가져온 동작의 요청 흐름만 보기 (재실행 없음)" };
            pick.Click += (_, _) => Run(action.Number);
            actions.Children.Add(pick);
        }
        if (last.Actions.Count > 30)
            actions.Children.Add(new TextBlock { Text = "동작이 30개보다 많습니다. 요청 ID로 나머지를 찾으세요." });
        foreach (var group in last.Rows.GroupBy(row => row.Attempt))
        {
            rows.Children.Add(new TextBlock { Text = $"시도 {group.Key} · 프런트엔드 → 백엔드 → 외부 API → 백엔드 → 프런트엔드",
                FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,10,0,4) });
            var scale = Math.Max(1m, group.Max(r => (r.FromStartMilliseconds ?? 0m) + (r.StageMilliseconds ?? 0m)));
            foreach (var row in group) rows.Children.Add(Card(row, scale));
        }
        tabs.SelectedIndex = 1;
    }
    private static string Millis(decimal value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " ms";
    private Border Card(ApiJourneyRow row, decimal scale)
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        var visible = row.Observation == "관측";
        panel.Children.Add(new TextBlock { Text = row.Arrow + " · " + row.Observation, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        if (visible)
        {
            panel.Children.Add(new TextBlock { Text = row.StageStatus + "   |   HTTP " + (row.HttpStatus?.ToString() ?? "-") +
                "   |   업무 코드 " + row.BusinessCode + "   |   URI " + row.UriPath, TextWrapping = TextWrapping.Wrap });
            if (row.Metadata.Length > 0) panel.Children.Add(new TextBlock { Text = row.Metadata, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = row.EvidenceTime + "   |   기록된 소요 " +
                (row.StageMilliseconds.HasValue ? Millis(row.StageMilliseconds.Value) : "미확인") + "   |   앞 단계에서 " +
                (row.SincePreviousMilliseconds.HasValue ? Millis(row.SincePreviousMilliseconds.Value) : "미확인") +
                (row.Error == "-" ? "" : "   |   " + row.Error), TextWrapping = TextWrapping.Wrap });
            if (row.FromStartMilliseconds.HasValue || row.StageMilliseconds.HasValue)
            {
                var track = new Canvas { Height=11, Margin = new Thickness(0,4,0,2), Background = new SolidColorBrush(Color.FromArgb(24,120,125,140)),
                    ToolTip = "이 시도의 상대 표시입니다. 같은 시계의 연속 관측만 위치에 사용하며, 중간 생략·다른 시계는 공통 시간축이 아닙니다." };
                var mark = new Rectangle { Height = 7, RadiusX=3, RadiusY=3,
                    Fill = row.StageStatus.Contains("오류", StringComparison.Ordinal) ? Brushes.IndianRed : Brushes.SeaGreen };
                track.Children.Add(mark); Canvas.SetTop(mark, 2);
                track.SizeChanged += (_, _) =>
                {
                    var width = track.ActualWidth;
                    var offset = row.FromStartMilliseconds.HasValue ? (double)(row.FromStartMilliseconds.Value / scale) * width : 0;
                    mark.Width = Math.Max(3, (double)((row.StageMilliseconds ?? 0) / scale) * width);
                    Canvas.SetLeft(mark, Math.Clamp(offset, 0, Math.Max(0, width-mark.Width)));
                };
                panel.Children.Add(track);
            }
            panel.Children.Add(new Expander { Header = "전송 데이터 구조와 시간 근거", Content = new TextBlock
                { Text = row.PathShape + "\n\n" + row.TimeNote, TextWrapping = TextWrapping.Wrap } });
        }
        else panel.Children.Add(new TextBlock { Text = row.TimeNote, TextWrapping = TextWrapping.Wrap });
        var select = new Button { Content = "이 단계 검사", HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "선택한 시도의 실제 수신·전송 기록 비교", Margin = new Thickness(0, 4, 0, 0), Tag = row.Stage };
        select.Click += (_, _) =>
        {
            if (last == null) return;
            activeRow = row;
            var pair = ApiJourney.PairForStage(last, row.Attempt, row.Stage);
            frontSide.Text = Side(pair.FirstLabel, pair.First);
            backSide.Text = Side(pair.SecondLabel, pair.Second);
            downstreamCheck.IsEnabled = row.Stage is "downstream-send" or "downstream-response";
            detail.Text = ApiJourney.DescribeStage(last, row.Attempt, row.Stage);
            tabs.SelectedIndex = 2;
        };
        panel.Children.Add(select);
        return new Border { Margin = new Thickness(0, 2, 0, 3), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(85,120,125,140)), Child = panel };
    }
    private void ShowFieldMap()
    {
        if (last is not { MatchingEvents: > 0 } report || inspectedDigest != CaptureDigest())
        { notes.Text = "추적 입력이 달라졌습니다. 먼저 흐름을 다시 확인하세요."; tabs.SelectedIndex = 1; return; }
        var attempt = activeRow?.Attempt ?? report.Rows.First().Attempt;
        var map = ApiJourney.BuildFieldMap(input.Text, attempt, activeRequest, activeTrace, activeAction);
        openedFields = map;
        fieldRows.Children.Clear();
        fieldRows.Children.Add(new TextBlock { Text = $"시도 {attempt} · 외부 API HTTP {map.DownstreamHttpStatus?.ToString() ?? "-"} · 업무 코드 {map.DownstreamBusinessCode}",
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
        fieldRows.Children.Add(new TextBlock { Text = string.Join("\n", map.Notes), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) });
        var titles = new Grid();
        FieldColumns(titles);
        FieldTitle(titles, 0, "프런트엔드 입력");
        FieldTitle(titles, 2, "백엔드 바인딩 · 출처");
        FieldTitle(titles, 4, "외부 API로 보낸 JSON");
        fieldRows.Children.Add(titles);
        foreach (var row in map.Rows)
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            FieldColumns(grid);
            FieldCell(grid, 0, row.Frontend, "");
            FieldCell(grid, 2, row.Backend, row.Connected ? row.BackendSource + "\n" + row.MappingEvidence : "");
            FieldCell(grid, 4, row.Downstream, "");
            if (row.Connected)
            {
                AddArrow(grid, 1, row.Frontend?.Status == "관측" && row.Backend?.Status == "관측");
                AddArrow(grid, 3, row.Backend?.Status == "관측" && row.Downstream?.Status == "관측");
            }
            fieldRows.Children.Add(grid);
        }
        tabs.SelectedIndex = 3;
    }
    private static void FieldColumns(Grid grid)
    {
        for (var i = 0; i < 5; i++)
            grid.ColumnDefinitions.Add(i % 2 == 0 ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } :
                new ColumnDefinition { Width = new GridLength(34) });
    }
    private static void FieldTitle(Grid grid, int column, string title)
    {
        var label = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) };
        Grid.SetColumn(label, column); grid.Children.Add(label);
    }
    private static void FieldCell(Grid grid, int column, ApiFieldNode? field, string extra)
    {
        if (field == null) return;
        var text = new TextBlock { Text = field.Path + "\n" + field.Type + " · " + field.Status +
                (extra.Length > 0 ? "\n" + extra : ""), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7) };
        var edge = new Border { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90,120,125,140)), Child = text };
        Grid.SetColumn(edge, column); grid.Children.Add(edge);
    }
    private static void AddArrow(Grid grid, int column, bool endpointsObserved)
    {
        var arrow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var color = endpointsObserved ? Brushes.DodgerBlue : Brushes.DarkGoldenrod;
        arrow.ToolTip = endpointsObserved ? "명시적 연결 기록 · 양쪽에서 관측" : "명시적 연결 기록 · 양쪽 모두 관측되지는 않음";
        if (endpointsObserved) arrow.Children.Add(new Rectangle { Width = 12, Height = 2, Fill = color, VerticalAlignment = VerticalAlignment.Center });
        else for (int index = 0; index < 3; index++) arrow.Children.Add(new Rectangle { Width = 3, Height = 2, Margin = new Thickness(0,0,1,0), Fill = color, VerticalAlignment = VerticalAlignment.Center });
        arrow.Children.Add(new TextBlock { Text = "›", FontSize = 22, Foreground = color, FontWeight = FontWeights.Bold });
        Grid.SetColumn(arrow, column); grid.Children.Add(arrow);
    }
    private static string Side(string label, ApiJourneyRow? row) => label + "\n" +
        (row is { Observation: "관측" } ? row.StageStatus + " · HTTP " + (row.HttpStatus?.ToString() ?? "-") + " · 업무 코드 " + row.BusinessCode +
            "\n" + row.Metadata + "\n" + row.PathShape : "미관측 또는 중복 기록");
    private void ClearDetail()
    {
        detail.Clear(); activeRow = null; frontSide.Text = backSide.Text = ""; downstreamCheck.IsEnabled = false;
    }
    private string CaptureDigest() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(input.Text)));
    private OfflineApiInspectionWindow? DownstreamInspector()
    {
        if (activeRow?.Stage is not ("downstream-send" or "downstream-response") || inspectedDigest != CaptureDigest()) return null;
        var capture = ApiJourney.GetDownstreamContractCapture(input.Text, activeRow.Attempt, activeRequest, activeTrace, activeAction);
        return capture == null ? null : new OfflineApiInspectionWindow(capture) { Owner = this };
    }
    internal void VerifyFixture(string path)
    {
        var fixture = Path.Combine(Path.GetDirectoryName(path)!, "synthetic-journey.json");
        File.WriteAllText(fixture, Sample);
        ReadCapture(fixture);
        check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (last?.Rows.Count != 6 || last.MatchingEvents != 4 || rows.Children.Count != 7 ||
            last.Rows.Single(r=>r.Stage=="downstream-response") is not { HttpStatus:400, BusinessCode:"300" } ||
            !last.Rows.Single(r=>r.Stage=="downstream-response").StageStatus.StartsWith("오류로 기록", StringComparison.Ordinal) ||
            last.Rows.Single(r=>r.Stage=="frontend-receive").Observation != "미관측" || tabs.SelectedIndex != 1)
            throw new IOException("Offline journey WPF did not expose the expected arrows/error/missing stage.");
        var action = actions.Children.OfType<Button>().Single();
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (last?.MatchingEvents != 4 || tabs.SelectedIndex != 1 || !notes.Text.Contains("다시 실행하지 않았습니다"))
            throw new IOException("Recorded UI action does not select its captured request.");
        var clicked = rows.Children.OfType<Border>().SelectMany(b => ((StackPanel)b.Child).Children.OfType<Button>())
            .Single(b => Equals(b.Tag, "downstream-send"));
        clicked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (tabs.SelectedIndex != 2 || !detail.Text.Contains("$.legacy · 앞에서만 관측") ||
            !detail.Text.Contains("$.count · 관측 유형/형태 string → number") ||
            !detail.Text.Contains("백엔드가 받은 요청") || !detail.Text.Contains("외부 API에 보낸 요청") ||
            !detail.Text.Contains("오류로 판단하지 않습니다") || detail.Text.Contains("secret-hidden"))
            throw new IOException("Native stage click did not show the exact redacted observed field delta.");
        using (var closeAfterProof = new OwnedInspectorProof(DownstreamInspector()))
            closeAfterProof.Inspector.VerifySeededDownstream();
        showFields.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (tabs.SelectedIndex != 3 || openedFields == null || openedFields.Rows.Count(r => r.Connected) != 1 ||
            openedFields.Rows.Single(r => r.Connected) is not { Frontend.Path: "$.documentId", Backend.Path: "$.documentId", Downstream.Path: "$.contentId" } ||
            !openedFields.Rows.Any(r => !r.Connected && r.Backend?.Path == "$.legacy"))
            throw new IOException("Native visual field graph did not preserve the observed mapping and isolated field.");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (input.Text.Length != 0 || rows.Children.Count != 0 || actions.Children.Count != 0 || detail.Text.Length != 0 || fieldRows.Children.Count != 0 || last != null || tabs.SelectedIndex != 0)
            throw new IOException("Offline journey Clear retained a trace.");
        File.WriteAllText(path, "WPF API Checker: recorded action click, six arrows, clicked hop input/output delta, explicit visual field links, downstream HTTP/business separation, missing stage, cleared unsaved trace.");
    }
    private sealed class OwnedInspectorProof : IDisposable
    {
        internal OfflineApiInspectionWindow Inspector { get; }
        internal OwnedInspectorProof(OfflineApiInspectionWindow? inspector)
        { Inspector = inspector ?? throw new IOException("Clicked downstream contract handoff unavailable."); Inspector.Show(); }
        public void Dispose() => Inspector.Close();
    }
    internal const string Sample = """
        {"version":1,"events":[
          {"requestId":"synthetic-one","stage":"frontend-send","source":"frontend","actionId":"synthetic-click-a","actionKind":"submit","at":"2026-12-12T09:00:00.010Z","clockId":"demo-clock","uri":"/api/v1/orders/secret-slug?token=private-not-shown","body":{"documentId":"incoming-private-id","apiKey":"secret-hidden"}},
          {"requestId":"synthetic-one","stage":"backend-receive","source":"backend","at":"2026-12-12T09:00:00.040Z","clockId":"demo-clock","status":"ok","body":{"legacy":"removed from observed sent shape","documentId":"incoming-private-id","count":"10"}},
          {"requestId":"synthetic-one","stage":"downstream-send","source":"backend","at":"2026-12-12T09:00:00.070Z","clockId":"demo-clock","uri":"/api/v1/validate","method":"POST","contentType":"application/json; charset=utf-8","parameterSource":"json-body","body":{"count":10,"contentId":"outbound-private-id"}},
          {"requestId":"synthetic-one","stage":"downstream-response","source":"backend","at":"2026-12-12T09:00:00.240Z","clockId":"demo-clock","httpStatus":400,"businessCode":300,"status":"error","errorKind":"business","body":{"code":300}}
        ],"fieldMappings":[
          {"requestId":"synthetic-one","attempt":1,"frontendPointer":"/documentId","backendPointer":"/documentId","backendSource":"json-body","downstreamPointer":"/contentId","evidence":"code-location","codeLocation":{"file":"src/SubmissionService.java","line":42}}
        ]}
        """;
}
