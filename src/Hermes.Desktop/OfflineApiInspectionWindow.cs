using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;
using Microsoft.Win32;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private void OfflineApiInspection_Click(object sender, RoutedEventArgs e) =>
        new OfflineApiInspectionWindow { Owner = this }.ShowDialog();
}

internal sealed class OfflineApiInspectionWindow : Window
{
    private readonly TextBox contract = Editor(), request = Editor(), response = Editor(), evidence = Editor(), oldRequest = Editor(), oldResponse = Editor();
    private readonly TextBox method = new() { Text = "POST", MaxLength = 10, MinWidth = 58, IsUndoEnabled = false };
    private readonly TextBox operation = new() { MaxLength = 384, MinWidth = 176, IsUndoEnabled = false };
    private readonly TextBox oldStatus = new() { MaxLength = 6, MinWidth = 46, IsUndoEnabled = false };
    private readonly TextBox statusCode = new() { MaxLength = 6, MinWidth = 46, IsUndoEnabled = false };
    private readonly TextBox business = new() { MaxLength = 512, MinWidth = 117, Text = "/code", IsUndoEnabled = false };
    private readonly TextBox correlation = new() { MaxLength = 512, MinWidth = 128, Text = "/requestId", IsUndoEnabled = false };
    private readonly TextBox result = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsUndoEnabled = false };
    private readonly Button inspect = new() { Content = "오프라인 검사" };
    private readonly Button clear = new() { Content = "입력 지우기" };
    private readonly TextBlock captureNotice = new() { TextWrapping = TextWrapping.Wrap };
    private ApiJourneyContractCapture? seededCapture;
    private readonly SwaggerCoveragePane swagger;
    private readonly TabControl inspectionTabs;
    private readonly TabItem swaggerTab;
    private static TextBox Editor() => new() { AcceptsReturn = true, MaxLength = OfflineApiInspection.MaxInputCharacters,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new("Consolas"), IsUndoEnabled = false };
    internal OfflineApiInspectionWindow(ApiJourneyContractCapture? capture = null)
    {
        Title = "API 체커 · 계약 비교"; Width = 980; Height = 730; MinWidth = 600; MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var dock = new DockPanel { Margin = new Thickness(14) }; Content = dock;
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        top.Children.Add(new TextBlock { Text = "이전 정상 캡처, 현재 실패 캡처, 현재 계약을 비교합니다. 서버 호출·저장·모델 전달을 하지 않습니다. 비밀번호·토큰·개인정보는 붙여넣기 전에 가려 주세요.",
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        top.Children.Add(captureNotice);
        var controls = new WrapPanel(); top.Children.Add(controls);
        Inline(controls, "OpenAPI 메서드", method); Inline(controls, "계약 경로", operation);
        Inline(controls, "현재 HTTP 상태", statusCode); Inline(controls, "이전 HTTP 상태", oldStatus); Inline(controls, "업무 코드 Pointer", business);
        Inline(controls, "상관 ID Pointer", correlation);
        var tabs = inspectionTabs = new TabControl { Height = 265, Margin = new Thickness(0, 8, 0, 0) }; top.Children.Add(tabs);
        tabs.Items.Add(Tab("계약", "JSON Schema(요청 기준) 또는 JSON OpenAPI 3.x. 계약 파일의 경로를 정확히 선택하세요. 예시 값은 필수값이 아닙니다.", contract));
        tabs.Items.Add(Tab("현재 요청", "실제로 보낸 요청의 민감 정보를 가린 JSON을 붙여넣으세요.", request));
        tabs.Items.Add(Tab("현재 응답", "실제 HTTP 상태는 위에, 민감 정보를 가린 JSON 응답은 여기에 입력하세요.", response));
        tabs.Items.Add(Tab("이전 정상 요청", "실제로 성공했던 요청 또는 이전 코드의 검증된 비교용 요청을 붙여넣으세요. 없으면 비워 두세요.", oldRequest));
        tabs.Items.Add(Tab("이전 정상 응답", "해당 이전 요청의 응답 본문을 붙여넣으세요. 이전 HTTP 상태는 위에 따로 입력합니다.", oldResponse));
        tabs.Items.Add(Tab("서버 증빙", "선택: receipt(kind: server-receipt), parsing(kind: server-parse), effect(kind: readback) 아래에 requestId·kind·observed:true. 선택 diagnostic(kind: server-field-error, pointer 포함). 동일 요청의 실제 기록만 옮기세요.", evidence));
        swagger = new SwaggerCoveragePane((editor, report) =>
        {
            if (LoadLocal(editor)) report(result.Text);
        });
        swaggerTab = new TabItem { Header = "Swagger 검사", Content = swagger };
        tabs.Items.Add(swaggerTab);
        var action = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
        var sample = new Button { Content = "합성 예시 보기" }; action.Children.Add(inspect); action.Children.Add(clear); action.Children.Add(sample);
        var journey = new Button { Content = "API 체커 · 요청 흐름…" };
        journey.Click += (_, _) => new ApiJourneyWindow { Owner=this }.ShowDialog();
        action.Children.Add(journey); top.Children.Add(action);
        dock.Children.Add(result);
        tabs.SelectionChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, tabs)) return;
            var show = ReferenceEquals(tabs.SelectedItem, swaggerTab);
            tabs.Height = show ? 465 : 265;
            controls.Visibility = action.Visibility = result.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        };
        inspect.Click += (_, _) => Run();
        clear.Click += (_, _) => Clear();
        sample.Click += (_, _) =>
        {
            if ((contract.Text.Length + request.Text.Length + response.Text.Length + evidence.Text.Length + oldRequest.Text.Length + oldResponse.Text.Length > 0) &&
                MessageBox.Show(this, "현재 임시 입력을 합성 예시로 바꿀까요?", "합성 예시", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            SetExample();
        };
        Closed += (_, _) => { Clear(); swagger.Clear(); };
        if (capture != null)
        {
            seededCapture = capture;
            request.IsReadOnly = response.IsReadOnly = true;
            request.Text = "선택한 외부 API 전송 캡처 · 본문 값은 표시하지 않습니다.";
            response.Text = capture.Response == null ? "이 시도에 연결된 외부 API 응답 본문 없음" : "선택한 외부 API 응답 캡처 · 본문 값은 표시하지 않습니다.";
            statusCode.Text = capture.HttpStatus?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
            statusCode.IsReadOnly = capture.HttpStatus.HasValue;
            method.Text = capture.Method;
            captureNotice.Text = "선택한 외부 API 전송 JSON에 대해서만 검사합니다. 프런트/백엔드 계약과 다를 수 있으므로 외부 API가 사용하는 계약을 직접 지정하세요.";
        }
    }
    private static void Inline(Panel target, string label, TextBox text)
    {
        var row = new StackPanel { Margin = new Thickness(0, 4, 12, 4) };
        row.Children.Add(new TextBlock { Text = label }); row.Children.Add(text); target.Children.Add(row);
    }
    private TabItem Tab(string name, string instructions, TextBox editor)
    {
        var dock = new DockPanel { Margin = new Thickness(6) };
        var hint = new TextBlock { Text = instructions, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(hint, Dock.Top); dock.Children.Add(hint);
        var load = new Button { Content = "로컬 JSON 파일 열기…", HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(load, Dock.Top); dock.Children.Add(load);
        dock.Children.Add(editor); load.Click += (_, _) => LoadLocal(editor);
        return new() { Header = name, Content = dock };
    }
    private bool LoadLocal(TextBox target)
    {
        if (target.IsReadOnly) { result.Text = "선택한 관측 캡처는 바꾸지 않습니다. 직접 비교하려면 입력을 지우세요."; return true; }
        var picker = new OpenFileDialog { Title = "이 PC에 저장된 민감정보 제거 JSON 선택", Filter = "JSON|*.json", Multiselect = false, AddToRecent = false };
        if (picker.ShowDialog(this) != true) return false;
        try
        {
            var path = picker.FileName;
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            { result.Text = "직접 연결된 이 PC의 폴더만 읽을 수 있습니다."; return true; }
            Safety.RejectReparseAncestors(path);
            if (!File.Exists(path) || new FileInfo(path).Length > OfflineApiInspection.MaxInputCharacters * 4L + 3)
            { result.Text = "파일이 없거나 검사할 수 있는 크기를 넘었습니다."; return true; }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            var buffer = new char[OfflineApiInspection.MaxInputCharacters + 2];
            var count = reader.ReadBlock(buffer, 0, buffer.Length);
            var value = new string(buffer, 0, count).TrimStart('\uFEFF');
            if (value.Length > OfflineApiInspection.MaxInputCharacters) { result.Text = "텍스트 길이 제한을 넘었습니다."; return true; }
            target.Text = value;
            result.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { result.Text = "이 파일을 읽을 수 없습니다. 로컬 UTF-8 JSON을 확인하세요."; }
        return true;
    }
    private void Run()
    {
        static bool Invalid(TextBox box) => !string.IsNullOrWhiteSpace(box.Text) && !int.TryParse(box.Text.Trim(), out _);
        if (Invalid(statusCode) || Invalid(oldStatus))
        { result.Text = "실제 HTTP 상태는 정수로 입력하세요. 업무 코드는 JSON 응답에서 따로 표시합니다."; return; }
        var http = int.TryParse(statusCode.Text.Trim(), out var code) ? code : (int?)null;
        var historicalHttp = int.TryParse(oldStatus.Text.Trim(), out var oldCode) ? oldCode : (int?)null;
        result.Text = OfflineApiInspection.Inspect(new(contract.Text, method.Text, operation.Text, seededCapture?.Request ?? request.Text, http,
            seededCapture != null ? seededCapture.Response ?? "" : response.Text, business.Text.Trim(), correlation.Text.Trim(), evidence.Text,
            oldRequest.Text, oldResponse.Text, historicalHttp)).Display();
    }
    private void Clear()
    {
        seededCapture = null; request.IsReadOnly = response.IsReadOnly = statusCode.IsReadOnly = false; captureNotice.Text = "";
        foreach (var field in new[] { contract, request, response, evidence, oldRequest, oldResponse, method, operation, statusCode, oldStatus, business, correlation, result }) field.Clear();
    }
    private void SetExample()
    {
        Clear();
        contract.Text = """
            {
              "type": "object",
              "required": ["count", "target"],
              "properties": {
                "count": {"type":"integer", "example":32},
                "target": {"type":"object", "required":["name"], "properties":{"name":{"type":"string"}}}
              }
            }
            """;
        request.Text = """
            {"requestId":"synthetic-1","count":10,"target":{}}
            """;
        response.Text = """
            {"requestId":"synthetic-1","code":300}
            """;
        oldRequest.Text = """
            {"requestId":"synthetic-old","count":32,"target":{"name":"sample"}}
            """;
        oldResponse.Text = """
            {"requestId":"synthetic-old","code":0}
            """;
        evidence.Clear(); statusCode.Text = "200"; oldStatus.Text = "200"; business.Text = "/code"; correlation.Text = "/requestId";
        method.Text = "POST"; operation.Clear(); Run();
    }
    internal void VerifySeededDownstream()
    {
        if (seededCapture == null || !request.IsReadOnly || request.Text.Contains("outbound-private-id") || !contract.Text.Equals("") ||
            statusCode.Text != "400") throw new IOException("Captured downstream visit exposed raw body or borrowed another contract.");
        contract.Text = """{"required":["contentId"],"properties":{"contentId":{"type":"string"},"count":{"type":"integer"}},"additionalProperties":false}""";
        inspect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!result.Text.Contains("HTTP: 400") || !result.Text.Contains("업무 코드: 300") || !result.Text.Contains("[일치] 요청") || result.Text.Contains("outbound-private-id") ||
            !result.Text.Contains("실제 처리 효과: 미확인"))
            throw new IOException("Structurally compliant actual downstream 400 erroneously inferred a failed field or processing.");
    }
    internal void VerifyFixture(string proof)
    {
        var previous = inspectionTabs.SelectedItem;
        inspectionTabs.SelectedItem = swaggerTab;
        UpdateLayout();
        if (!swagger.IsVisible) throw new InvalidOperationException("Swagger coverage tab was not visible.");
        swagger.VerifySynthetic();
        inspectionTabs.SelectedItem = previous;
        SetExample(); inspect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!result.Text.Contains("HTTP: 200") || !result.Text.Contains("응답 JSON 업무 코드: 300") ||
            !result.Text.Contains("$.target.name") || result.Text.Contains("[불일치] 요청 $.count") ||
            !result.Text.Contains("[값 변경] 요청 차이 $.count") || !result.Text.Contains("캡처된 HTTP 상태 또는 업무 코드가 다릅니다") ||
            !result.Text.Contains("실제 처리 효과: 미확인")) throw new IOException("Offline API WPF result showed incorrect evidence or constraints.");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (contract.Text.Length + response.Text.Length + request.Text.Length + oldRequest.Text.Length + oldResponse.Text.Length + result.Text.Length != 0)
            throw new IOException("Offline inspector Clear retained input.");
        File.WriteAllText(proof, "WPF offline JSON inspector: HTTP/business split, real missing field only, unverified effect. Swagger: visible tab, no-evidence and verified rows, editing invalidates stale results, no retained data.");
    }
}
