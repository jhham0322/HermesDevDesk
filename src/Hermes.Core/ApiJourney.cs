using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hermes.Core;

public sealed record ApiJourneyRow(int Attempt, string Stage, string Arrow, string Observation, string StageStatus, int? HttpStatus,
    string BusinessCode, string UriPath, string EvidenceTime, decimal? StageMilliseconds, decimal? SincePreviousMilliseconds,
    decimal? FromStartMilliseconds, string PathShape, string Error, string TimeNote, string Metadata);

public sealed record ApiJourneyAction(int Number, string Label);

public sealed record ApiJourneyReport(int MatchingEvents, int IgnoredEvents, int InvalidEvents, bool NeedsCorrelationSelection,
    IReadOnlyList<ApiJourneyRow> Rows, IReadOnlyList<string> Notices, IReadOnlyList<ApiJourneyAction> Actions);

public sealed record ApiJourneyStagePair(ApiJourneyRow? First, ApiJourneyRow? Second, string FirstLabel, string SecondLabel);

public sealed record ApiFieldNode(string Path, string Type, string Status);
public sealed record ApiFieldConnection(ApiFieldNode? Frontend, ApiFieldNode? Backend, ApiFieldNode? Downstream,
    string BackendSource, string MappingEvidence, bool Connected);
public sealed record ApiFieldMapReport(int Attempt, IReadOnlyList<ApiFieldConnection> Rows, IReadOnlyList<string> Notes,
    int? DownstreamHttpStatus, string DownstreamBusinessCode);
public sealed class ApiJourneyContractCapture
{
    internal ApiJourneyContractCapture(string request, string? response, int? httpStatus, string method)
    { Request = request; Response = response; HttpStatus = httpStatus; Method = method; }
    public string Request { get; }
    public string? Response { get; }
    public int? HttpStatus { get; }
    public string Method { get; }
    public override string ToString() => "Ephemeral downstream capture (body not displayed)";
}
/// <summary>Inspection only: no transport, no file access, no side effects.</summary>
public static partial class ApiJourney
{
    public const int MaxInputCharacters = 192_000;
    private const int MaxEvents = 240, MaxAttempt = 8;
    private sealed record Definition(string Stage, string Arrow, string Source);
    private static readonly Definition[] Stages =
    [
        new("frontend-send", "프런트엔드 → 백엔드 · 요청 전송", "frontend"),
        new("backend-receive", "프런트엔드 → 백엔드 · 요청 수신", "backend"),
        new("downstream-send", "백엔드 → 외부 API · 요청 전달", "backend"),
        new("downstream-response", "외부 API → 백엔드 · 응답 수신", "backend"),
        new("backend-response", "백엔드 → 프런트엔드 · 응답 전송", "backend"),
        new("frontend-receive", "백엔드 → 프런트엔드 · 응답 수신", "frontend")
    ];
    private sealed record Event(string RequestId, string Trace, int Attempt, string Stage, string ActionId, string ActionKind, DateTimeOffset? At, string Clock,
        decimal? Duration, string Status, int? Http, string Business, string Uri, string Shape, string Error, string Metadata, string Method, bool BodyEligible, string? Body);
    private static readonly HashSet<string> StaticSegments = new(StringComparer.Ordinal)
    { "api","v1","v2","v3","v4","backend","gateway","graphql","rpc","health","status","orders","order","users","user",
      "items","item","products","product","payments","payment","requests","responses","receipts","documents","jobs","job","tasks","task",
      "reports","report","events","search","lookup","readback","submit","validate","process","create","update","result","results","public" };
    private static readonly Dictionary<string, string> ErrorKinds = new(StringComparer.Ordinal)
    { ["timeout"]="시간 초과", ["connection"]="연결 오류", ["validation"]="유효성 오류", ["authentication"]="인증 오류",
      ["authorization"]="권한 오류", ["http"]="HTTP 오류", ["business"]="업무 오류", ["parse"]="파싱 오류", ["other"]="기타 오류" };
    private static readonly string[] Sensitive = ["password","passwd","token","authorization","secret","cookie","apikey","credential","sessionid",
        "privatekey","signature","bearer","accountnumber","creditcard","resident","phone","ssn","otp"];
    private static readonly Regex Id = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,95}\z", RegexOptions.CultureInvariant);
    private static readonly Regex TraceId = new(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SpanId = new(@"\A[0-9a-f]{16}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Parent = new(@"\A00-([0-9a-f]{32})-([0-9a-f]{16})-[0-9a-f]{2}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Time = new(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})\z", RegexOptions.CultureInvariant);
    private static readonly Regex Field = new(@"\A[\p{L}\p{Nd}_-]{1,32}\z", RegexOptions.CultureInvariant);

    public static ApiJourneyReport Build(string json, string? requestFilter = null, string? traceFilter = null, int? selectedAction = null) =>
        BuildScoped(json, requestFilter, traceFilter, selectedAction, null);

    public static ApiJourneyContractCapture? GetDownstreamContractCapture(string json, int attempt, string? requestFilter = null,
        string? traceFilter = null, int? selectedAction = null)
    {
        ApiJourneyContractCapture? result = null;
        BuildScoped(json, requestFilter, traceFilter, selectedAction, events =>
        {
            var maybe = events.Where(e => e.Attempt == attempt && e.Stage == "downstream-send").Take(2).ToArray();
            if (maybe.Length != 1 || !maybe[0].BodyEligible || maybe[0].Body is not string outbound) return;
            var responses = events.Where(e => e.Attempt == attempt && e.Stage == "downstream-response").Take(2).ToArray();
            var response = responses.Length == 1 ? responses[0] : null;
            result = new(outbound, response?.Body, response?.Http, maybe[0].Method);
        });
        return result;
    }

    private static ApiJourneyReport BuildScoped(string json, string? requestFilter, string? traceFilter, int? selectedAction, Action<Event[]>? onCapture)
    {
        var notes = new List<string>();
        var output = new List<ApiJourneyRow>();
        var actions = new List<ApiJourneyAction>();
        ApiJourneyReport Stop(string reason, int ignored = 0, int invalidCount = 0, bool select = false)
        { notes.Add(reason); return new(0, ignored, invalidCount, select, output, notes, actions); }

        if (string.IsNullOrWhiteSpace(json)) return Stop("민감 정보를 제거한 로컬 추적 JSON을 선택하거나 붙여넣으세요.");
        if (json.Length > MaxInputCharacters) return Stop("입력 길이 한도를 넘었습니다. 한 요청의 필요한 이벤트만 남기세요.");
        requestFilter = (requestFilter ?? "").Trim(); traceFilter = (traceFilter ?? "").Trim();
        if ((requestFilter.Length > 0 && !Id.IsMatch(requestFilter)) || (traceFilter.Length > 0 && !ValidTrace(traceFilter)))
            return Stop("선택 ID 형식이 올바르지 않습니다. 요청 ID와 W3C 추적 ID는 정확히 입력하세요.", select: true);
        List<Event> parsed = []; int invalid = 0, timingIssues = 0, bodyBudget = 6_000;
        try
        {
            using var document = JsonDocument.Parse(json, new() { MaxDepth = 28 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !UniqueKeys(root) ||
                Get(root, "version") is not { ValueKind: JsonValueKind.Number } version || !version.TryGetInt32(out int v) || v != 1 ||
                Get(root, "events") is not { ValueKind: JsonValueKind.Array } array)
                return Stop("version: 1 및 events 배열이 있는 지원 형식이 필요합니다. OTLP 원본은 자동 해석하지 않습니다.");
            if (array.GetArrayLength() > MaxEvents) return Stop($"이벤트는 한 번에 {MaxEvents}개까지입니다.");
            foreach (var item in array.EnumerateArray())
            {
                var observed = Read(item, ref timingIssues, ref bodyBudget, retainBody: onCapture != null);
                if (observed == null) invalid++; else parsed.Add(observed);
            }
        }
        catch (JsonException ex)
        {
            return Stop($"JSON 구문 오류입니다. 줄 {(ex.LineNumber ?? 0) + 1}, 바이트 {(ex.BytePositionInLine ?? 0) + 1}.");
        }
        if (invalid > 0) notes.Add($"잘못된 상관 정보, 이벤트 종류, 출처 또는 형식 때문에 {invalid}개 이벤트는 연결하지 않았습니다.");
        if (timingIssues > 0) notes.Add($"형식이 잘못된 시간 값 {timingIssues}개는 사용하지 않았습니다.");
        if (bodyBudget <= 0) notes.Add("본문 구조 개수 한도에 도달해 일부 요약을 생략했습니다.");
        // An action is selectable only when explicitly correlated to the frontend send.
        // Multiple different action IDs in the same request attempt make that attempt unselectable by action.
        var eligible = parsed.Where(e => e.Stage == "frontend-send")
            .GroupBy(e => (e.RequestId, e.Trace, e.Attempt))
            .Where(attempt => attempt.Count() == 1 && attempt.First().ActionId.Length > 0)
            .Select(attempt => attempt.Single()).ToArray();
        var keys = eligible.GroupBy(e => (e.RequestId, e.Trace, e.ActionId)).ToArray();
        for (var i = 0; i < keys.Length; i++)
            actions.Add(new(i + 1, "관측 동작 " + (i + 1) + " · " + ActionLabel(keys[i].First().ActionKind)));
        IEnumerable<Event> chosen = parsed;
        if (selectedAction is { } number)
        {
            if (number < 1 || number > keys.Length) return Stop("선택 동작을 현재 추적에서 확인하지 못했습니다.", parsed.Count, invalid, true);
            var key = keys[number - 1];
            var attempts = key.Select(e => e.Attempt).ToHashSet();
            chosen = chosen.Where(e => e.RequestId == key.Key.RequestId && e.Trace == key.Key.Trace && attempts.Contains(e.Attempt));
            notes.Add("가져온 프런트엔드 동작의 상관 ID와 해당 시도만 선택했습니다. 버튼을 다시 실행하지 않았습니다.");
        }
        else chosen = chosen.Where(e => (requestFilter.Length == 0 || e.RequestId == requestFilter) &&
            (traceFilter.Length == 0 || e.Trace == traceFilter));
        var groups = chosen.GroupBy(e => (e.RequestId, e.Trace)).ToArray();
        if (groups.Length == 0) return Stop("선택과 정확히 일치하는 유효한 요청 이벤트가 없습니다.", parsed.Count, invalid);
        if (groups.Length > 1)
            return Stop("상관 그룹이 여러 개입니다. 정확한 요청 ID와 필요한 경우 추적 ID를 지정하세요. 서로 다른 요청이나 추적 ID를 합치지 않았습니다.",
                parsed.Count, invalid, true);
        var selected = groups[0].ToArray();
        onCapture?.Invoke(selected);
        var ignored = parsed.Count - selected.Length;
        if (ignored > 0) notes.Add($"선택한 요청과 다른 상관 그룹 {ignored}개 이벤트는 제외했습니다.");
        notes.Add("표시는 가져온 로컬 기록에만 근거합니다. 모르는 단계는 실패 또는 성공으로 간주하지 않습니다.");
        notes.Add("서버 주소·쿼리·인증 정보와 알려지지 않은 URI 경로 부분은 표시하지 않습니다. 본문 값은 표시하지 않습니다.");
        foreach (var attempt in selected.GroupBy(e => e.Attempt).OrderBy(g => g.Key))
        {
            Event? previous = null, first = null;
            foreach (var def in Stages)
            {
                var found = attempt.Where(e => e.Stage == def.Stage).ToArray();
                if (found.Length != 1)
                {
                    output.Add(new(attempt.Key, def.Stage, def.Arrow, found.Length == 0 ? "미관측" : "중복 · 결정 안 함",
                        "-", null, "-", "-", "-", null, null, null, "-", "-", found.Length == 0 ? "이 단계 증빙 없음" : "같은 시도의 동일 단계 기록이 여러 개입니다.", "-"));
                    previous = null; first = null;
                    continue;
                }
                var item = found[0];
                decimal? prior = null, fromStart = null;
                var timeNote = item.Duration.HasValue ? "이벤트에 기록된 소요 시간" : "단계 자체 소요 시간 미제공";
                if (previous != null && item.At != null && previous.At != null)
                {
                    if (item.Clock.Length == 0 || item.Clock != previous.Clock) timeNote += " · 다른/알 수 없는 시계 간격 미확인";
                    else if (item.At < previous.At) timeNote += " · 기록 시간 역전, 간격 미확인";
                    else prior = (decimal)(item.At.Value - previous.At.Value).TotalMilliseconds;
                }
                if (first != null && item.At != null && first.At != null && item.Clock.Length > 0 && item.Clock == first.Clock && prior != null && item.At >= first.At)
                    fromStart = (decimal)(item.At.Value - first.At.Value).TotalMilliseconds;
                else { first = item; if (item.At.HasValue && item.Clock.Length > 0) fromStart = 0; }
                var status = item.Status switch { "ok" => "정상으로 기록", "error" => "오류로 기록", "pending" => "대기로 기록", _ => "처리 상태 미확인" };
                if (item.Http is >= 400) status += " · HTTP 오류 코드 관측";
                output.Add(new(attempt.Key, def.Stage, def.Arrow, "관측", status, item.Http, item.Business, item.Uri,
                    item.At?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture) ?? "-",
                    item.Duration, prior, fromStart, item.Shape, item.Error, timeNote, item.Metadata));
                previous = item;
            }
        }
        return new(selected.Length, ignored, invalid, false, output, notes, actions);
    }

    private static Event? Read(JsonElement node, ref int timingIssues, ref int bodyBudget, bool retainBody)
    {
        if (node.ValueKind != JsonValueKind.Object || !UniqueKeys(node)) return null;
        var request = Text(node, "requestId"); var stage = Text(node, "stage"); var source = Text(node, "source");
        var definition = Stages.FirstOrDefault(x => x.Stage == stage);
        if (!Id.IsMatch(request) || definition == null || source != definition.Source) return null;
        int attempt = 1;
        if (Get(node, "attempt") is { } a && (!a.TryGetInt32Safe(out attempt) || attempt is < 1 or > MaxAttempt)) return null;
        var trace = Text(node, "traceId");
        if (Get(node, "traceId") != null && !ValidTrace(trace)) return null;
        if (Get(node, "spanId") != null && !ValidSpan(Text(node, "spanId"))) return null;
        if (Get(node, "traceparent") != null)
        {
            var p = Parent.Match(Text(node, "traceparent"));
            if (!p.Success || !ValidTrace(p.Groups[1].Value) || !ValidSpan(p.Groups[2].Value) ||
                (trace.Length > 0 && trace != p.Groups[1].Value)) return null;
            trace = p.Groups[1].Value;
        }
        var actionId = stage == "frontend-send" ? Text(node, "actionId") : "";
        if (!Id.IsMatch(actionId)) actionId = "";
        var actionKind = stage == "frontend-send" ? Text(node, "actionKind") : "";
        var clock = Text(node, "clockId"); if (!Id.IsMatch(clock)) clock = "";
        DateTimeOffset? at = null; var time = Text(node, "at");
        if (Get(node, "at") != null)
        {
            if (Time.IsMatch(time) && DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)) at = value;
            else timingIssues++;
        }
        decimal? duration = null;
        if (Get(node, "durationMs") is { } measured)
        {
            if (measured.ValueKind == JsonValueKind.Number && measured.TryGetDecimal(out decimal result) && result is >= 0 and <= 86_400_000)
                duration = result;
            else timingIssues++;
        }
        var http = Get(node, "httpStatus") is { } status && status.TryGetInt32Safe(out var code) && code is >= 100 and <= 599 ? code : (int?)null;
        var explicitStatus = Text(node, "status");
        if (Get(node, "status") != null && explicitStatus is not ("ok" or "error" or "pending" or "unknown")) return null;
        var errorValue = Text(node, "errorKind");
        var error = ErrorKinds.TryGetValue(errorValue, out var summary) ? summary : Get(node, "error") != null || errorValue.Length > 0 ? "오류 상세 숨김" : "-";
        var body = Get(node, "body");
        var shape = body is { } captured ? Shape(captured, ref bodyBudget) : "본문 구조 미제공";
        var method = Text(node, "method").ToUpperInvariant();
        if (method is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS" or "TRACE")) method = "";
        var rawMedia = Text(node, "contentType").Split(';',2)[0].Trim().ToLowerInvariant();
        var media = rawMedia switch
        { "application/json" or "application/problem+json" or "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain" or "application/xml" or "text/xml" => rawMedia, _ => "" };
        var sourceId = Text(node, "parameterSource");
        var sourceName = sourceId switch
        { "json-body" => "JSON 본문", "query" => "쿼리", "path" => "경로", "form" => "폼", "headers" => "헤더", _ => "" };
        var yesJson = rawMedia.Length == 0 || rawMedia == "application/json" || rawMedia.StartsWith("application/", StringComparison.Ordinal) && rawMedia.EndsWith("+json", StringComparison.Ordinal);
        var bodyEligible = yesJson && (sourceId.Length == 0 || sourceId == "json-body");
        var metadata = string.Join(" · ", new[] { method, media, sourceName.Length == 0 ? "" : "인자 출처: " + sourceName }.Where(v => v.Length > 0));
        return new(request, trace, attempt, stage, actionId, actionKind, at, clock, duration, explicitStatus, http, SafeCode(Get(node, "businessCode")),
            SafePath(Text(node, "uri")), shape, error, metadata, method, bodyEligible, retainBody ? body?.GetRawText() : null);
    }

    private static string ActionLabel(string kind) => kind switch
    { "submit" => "양식 전송", "read" => "조회", "refresh" => "새로고침", "update" => "수정", "upload" => "첨부 전송", _ => "종류 미기록" };

    public static string DescribeStage(ApiJourneyReport report, int attempt, string stage)
    {
        var clicked = report.Rows.SingleOrDefault(row => row.Attempt == attempt && row.Stage == stage);
        if (clicked == null) return "이 추적에서 선택할 수 있는 단계가 없습니다.";
        var pair = PairForStage(report, attempt, stage);
        var left = pair.First; var right = pair.Second;
        var firstLabel = pair.FirstLabel; var secondLabel = pair.SecondLabel;
        var lines = new List<string> { "시도 " + attempt + " · 선택: " + clicked.Arrow,
            "선택 단계 상태: " + clicked.Observation + " · " + clicked.StageStatus,
            "두 지점에서 실제 관측된 형태만 비교합니다. 값은 표시하지 않습니다.", "" };
        string Describe(ApiJourneyRow? value) => value is not { Observation: "관측" } ? "관측된 단일 기록이 없습니다." :
            value.Arrow + "\n" + value.StageStatus + " · HTTP " + (value.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "-") +
            " · 업무 코드 " + value.BusinessCode + " · URI " + value.UriPath + " · 오류 " + value.Error + "\n" +
            (value.Metadata.Length == 0 ? "" : value.Metadata + "\n") + value.PathShape;
        lines.Add("앞 지점 · " + firstLabel);
        lines.Add(Describe(left));
        lines.Add("");
        lines.Add("뒤 지점 · " + secondLabel);
        lines.Add(Describe(right));
        lines.Add("");
        lines.Add("관측된 필드·타입 차이");
        if (left is not { Observation: "관측" } || right is not { Observation: "관측" } ||
            !left.PathShape.StartsWith("$", StringComparison.Ordinal) || !right.PathShape.StartsWith("$", StringComparison.Ordinal))
            lines.Add("두 지점의 본문 관측이 모두 있어야 비교할 수 있습니다.");
        else
        {
            var first = ShapeFields(left.PathShape); var second = ShapeFields(right.PathShape);
            var clipped = left.PathShape.Contains("…", StringComparison.Ordinal) || right.PathShape.Contains("…", StringComparison.Ordinal);
            foreach (var path in first.Keys.Union(second.Keys).Order(StringComparer.Ordinal))
            {
                var before = first.GetValueOrDefault(path); var after = second.GetValueOrDefault(path);
                if (before == after) continue;
                if (before == null || after == null)
                {
                    if (!clipped) lines.Add(path + (after == null ? " · 앞에서만 관측" : " · 뒤에서만 관측"));
                }
                else lines.Add(path + " · 관측 유형/형태 " + before + " → " + after);
            }
            if (clipped) lines.Add("본문 요약에 생략된 부분이 있어 미관측 필드는 제거로 판단하지 않았습니다.");
            else if (lines[^1] == "관측된 필드·타입 차이") lines.Add("표시 가능한 필드 구조에서 차이를 찾지 못했습니다.");
            lines.Add("보이지 않는 필드는 관측 차이일 뿐입니다. 필수 계약이나 업무 실패 근거 없이 오류로 판단하지 않습니다.");
        }
        return string.Join(Environment.NewLine, lines);
    }

    public static ApiJourneyStagePair PairForStage(ApiJourneyReport report, int attempt, string stage)
    {
        var (from, to, firstLabel, secondLabel) = stage switch
        {
            "frontend-send" => ("frontend-send", "backend-receive", "프런트엔드가 보낸 요청", "백엔드가 받은 요청"),
            "backend-receive" or "downstream-send" => ("backend-receive", "downstream-send", "백엔드가 받은 요청", "외부 API에 보낸 요청"),
            "downstream-response" or "backend-response" => ("downstream-response", "backend-response", "외부 API에서 받은 응답", "프런트엔드에 보낸 응답"),
            "frontend-receive" => ("backend-response", "frontend-receive", "백엔드가 보낸 응답", "프런트엔드가 받은 응답"),
            _ => ("", "", "", "")
        };
        ApiJourneyRow? left = report.Rows.SingleOrDefault(row => row.Attempt == attempt && row.Stage == from);
        ApiJourneyRow? right = report.Rows.SingleOrDefault(row => row.Attempt == attempt && row.Stage == to);
        return new(left, right, firstLabel, secondLabel);
    }

    private static Dictionary<string, string> ShapeFields(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var split = line.IndexOf(": ", StringComparison.Ordinal);
            if (line.StartsWith('$') && split > 0 && !line.Contains("[민감 항목]", StringComparison.Ordinal) &&
                !line.Contains("[이름 숨김]", StringComparison.Ordinal)) result[line[..split]] = line[(split + 2)..];
        }
        return result;
    }
    public static ApiFieldMapReport BuildFieldMap(string json, int attempt, string? requestFilter = null, string? traceFilter = null,
        int? selectedAction = null)
    {
        Event[]? capture = null;
        BuildScoped(json, requestFilter, traceFilter, selectedAction, events => capture = events.Where(e => e.Attempt == attempt).ToArray());
        var lines = new List<ApiFieldConnection>();
        var notes = new List<string>();
        if (capture is not { Length: > 0 })
            return new(attempt, lines, ["먼저 정확한 동작 또는 요청을 선택하세요. 같은 요청의 다른 시도를 섞지 않습니다."], null, "-");
        var selected = capture;
        var ids = (selected[0].RequestId, selected[0].Trace);
        Event? Stage(string stage)
        {
            var row = selected.Where(e => e.Stage == stage).Take(2).ToArray();
            return row.Length == 1 ? row[0] : null;
        }
        var frontend = Stage("frontend-send");
        var backend = Stage("backend-receive");
        var downstream = Stage("downstream-send");
        var outcome = Stage("downstream-response");
        using var source = FieldDocument(frontend?.Body);
        using var binding = FieldDocument(backend?.Body);
        using var output = FieldDocument(downstream?.Body);
        var seenInput = new HashSet<string>(StringComparer.Ordinal);
        var seenBinding = new HashSet<string>(StringComparer.Ordinal);
        var seenOutput = new HashSet<string>(StringComparer.Ordinal);
        int skipped = 0;
        // BuildScoped accepted this same bounded document as a valid typed envelope.
        using var doc = JsonDocument.Parse(json, new() { MaxDepth = 28 });
        if (Get(doc.RootElement, "fieldMappings") is { ValueKind: JsonValueKind.Array } mappings)
        {
            foreach (var map in mappings.EnumerateArray().Take(48))
            {
                if (map.ValueKind != JsonValueKind.Object || !UniqueKeys(map) || Text(map, "requestId") != ids.Item1 ||
                    Text(map, "traceId") != ids.Item2 || (Get(map, "traceId") != null && !ValidTrace(Text(map,"traceId"))) ||
                    (Get(map,"attempt") is not { } observedAttempt || !observedAttempt.TryGetInt32Safe(out var declaredAttempt) || declaredAttempt != attempt))
                { skipped++; continue; }
                var fi = FieldPointer(Text(map,"frontendPointer")); var bi = FieldPointer(Text(map,"backendPointer")); var oi = FieldPointer(Text(map,"downstreamPointer"));
                var evidence = Text(map,"evidence") switch
                { "code-location" => SafeLocation(Get(map,"codeLocation")), "recorded-binding" => "제공된 명시적 연결 기록", _ => null };
                var method = Text(map,"backendSource") switch
                { "json-body" => "JSON 본문", "query" => "쿼리", "path" => "경로", "form" => "폼", "headers" => "헤더", _ => "출처 미기록" };
                if (fi == null || bi == null || oi == null || evidence == null) { skipped++; continue; }
                seenInput.Add(fi.Pointer); seenBinding.Add(bi.Pointer); seenOutput.Add(oi.Pointer);
                var from = FieldAt(source, fi);
                var midway = method is "쿼리" or "경로" or "폼" or "헤더"
                    ? new ApiFieldNode(bi.Label,"-","본문 밖 바인딩 · 실제 타입 미확인")
                    : FieldAt(binding, bi);
                var target = FieldAt(output, oi);
                lines.Add(new(from, midway, target, method, evidence, true));
            }
            if (mappings.GetArrayLength() > 48) notes.Add("필드 연결 증빙은 처음 48개만 검사했습니다.");
        }
        else notes.Add("해당 시도에 명시적 필드 연결 증빙이 없습니다. 같은 이름 또는 같아 보이는 값만으로 연결하지 않습니다.");
        if (skipped > 0) notes.Add($"다른 상관 범위, 민감 경로, 또는 불완전한 연결 기록 {skipped}개는 그리지 않았습니다.");
        if (lines.Count == 0 && !notes.Any(n => n.Contains("명시적", StringComparison.Ordinal)))
            notes.Add("선택 시도에 명시적으로 확인할 수 있는 연결 기록이 없습니다. 값에서 경로를 추정하지 않습니다.");
        var columns = new[] { Isolated(source,seenInput), Isolated(binding,seenBinding), Isolated(output,seenOutput) };
        for (int col = 0; col < columns.Length; col++)
        {
            foreach (var node in columns[col])
                lines.Add(new(col == 0 ? node : null, col == 1 ? node : null, col == 2 ? node : null, "-", "연결 미확인 · 이 지점에서만 관측", false));
        }
        if (columns.Any(column => column.Count == 48)) notes.Add("각 지점의 독립 관측은 처음 48개 경로만 표시했습니다.");
        notes.Add("선은 제공한 위치/연결 기록을 나타냅니다. 실제 값·코드 실행·서버 실패 원인은 입증하지 않습니다.");
        return new(attempt, lines, notes, outcome?.Http, outcome?.Business ?? "-");
    }

    private sealed record PointerInfo(string Pointer, string Label, string[] Parts);
    private static PointerInfo? FieldPointer(string text)
    {
        if (text.Length is < 2 or > 220 || !text.StartsWith('/')) return null;
        var parts = text[1..].Split('/');
        if (parts.Length > 8 || parts.Any(part => !Field.IsMatch(part) || IsSensitive(part))) return null;
        return new(text, "$." + string.Join(".", parts.Select(Safety.Redact)), parts);
    }
    private static JsonDocument? FieldDocument(string? body)
    {
        if (body == null) return null;
        var document = JsonDocument.Parse(body, new() { MaxDepth = 28 });
        if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        { document.Dispose(); return null; }
        return document;
    }
    private static string? SafeLocation(JsonElement? location)
    {
        if (location is not { ValueKind: JsonValueKind.Object } origin || !UniqueKeys(origin) ||
            Get(origin,"line") is not { } v || !v.TryGetInt32Safe(out var line) || line is < 1 or > 5_000_000)
            return null;
        var path = Text(origin,"file");
        if (path.Length is < 1 or > 200 || path.Contains("..", StringComparison.Ordinal) || path.Contains(':') ||
            path.StartsWith('/') || path.StartsWith('\\') || path.Any(char.IsControl)) return null;
        var local = path.Split(['/','\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (local == null || IsSensitive(local) || !Regex.IsMatch(local, @"\A[\p{L}\p{Nd}_-]{1,48}\.(?:cs|java|js|ts|tsx|jsx|kt|py|go|json|xml)\z", RegexOptions.CultureInvariant)) return null;
        return "제공된 코드 위치 " + Safety.Redact(local) + ":" + line.ToString(CultureInfo.InvariantCulture);
    }
    private static ApiFieldNode FieldAt(JsonDocument? doc, PointerInfo path)
    {
        if (doc == null) return new(path.Label,"-","본문 미관측");
        var node = doc.RootElement;
        foreach (var part in path.Parts)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (!UniqueKeys(node)) return new(path.Label,"-","중복 키 · 관측 미확인");
                if (!node.TryGetProperty(part,out var property)) return new(path.Label,"-","캡처 본문에 없음");
                node = property;
            }
            else if (node.ValueKind == JsonValueKind.Array && int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out var ix) &&
                ix >= 0 && ix < node.GetArrayLength() && ix.ToString(CultureInfo.InvariantCulture) == part) node = node[ix];
            else return new(path.Label,"-","캡처 본문에 없음");
        }
        return new(path.Label, Kind(node),"관측");
    }
    private static string Kind(JsonElement value) => value.ValueKind switch
    { JsonValueKind.String=>"string", JsonValueKind.Number=>"number", JsonValueKind.Object=>"object", JsonValueKind.Array=>"array",
        JsonValueKind.True or JsonValueKind.False=>"boolean", _=>"null" };
    private static List<ApiFieldNode> Isolated(JsonDocument? document, HashSet<string> mapped)
    {
        var found = new List<ApiFieldNode>();
        if (document == null) return found;
        int budget = 460;
        void Walk(JsonElement node, string pointer, string label, int depth)
        {
            if (--budget < 0 || depth > 5 || found.Count >= 48) return;
            if (node.ValueKind == JsonValueKind.Object && UniqueKeys(node))
            {
                foreach (var p in node.EnumerateObject())
                {
                    if (budget < 0 || found.Count >= 48) break;
                    if (!Field.IsMatch(p.Name) || IsSensitive(p.Name)) continue;
                    Walk(p.Value, pointer + "/" + p.Name, label + "." + Safety.Redact(p.Name), depth+1);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                for (int i=0; i<Math.Min(3,node.GetArrayLength()); i++)
                { var index=i.ToString(CultureInfo.InvariantCulture); Walk(node[i],pointer+"/"+index,label+"."+index,depth+1); }
            }
            else if (node.ValueKind != JsonValueKind.Object && pointer.Length > 0 && !mapped.Contains(pointer))
                found.Add(new(label,Kind(node),"관측"));
        }
        Walk(document.RootElement,"","$",0);
        return found;
    }

    private static bool TryGetInt32Safe(this JsonElement value, out int result)
    { result = 0; return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out result); }
    private static JsonElement? Get(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var e) ? e : null;
    private static string Text(JsonElement node, string name) =>
        Get(node, name) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? "" : "";
    private static bool UniqueKeys(JsonElement node)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        return node.EnumerateObject().All(field => names.Add(field.Name));
    }
    private static bool ValidTrace(string value) => TraceId.IsMatch(value) && value.Any(c => c != '0');
    private static bool ValidSpan(string value) => SpanId.IsMatch(value) && value.Any(c => c != '0');
    private static bool IsSensitive(string field)
    {
        var key = new string(field.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return Sensitive.Any(s => key.Contains(s, StringComparison.Ordinal));
    }
    private static string SafeCode(JsonElement? code)
    {
        if (code is { ValueKind: JsonValueKind.Number } num && num.TryGetInt64(out var number)) return number.ToString(CultureInfo.InvariantCulture);
        if (code is { ValueKind: JsonValueKind.String } s && s.GetString() is string text &&
            Id.IsMatch(text) && text.Length <= 24 && !IsSensitive(text)) return Safety.Redact(text);
        return code == null ? "-" : "숨김";
    }
    private static string SafePath(string uri)
    {
        if (uri.Length is < 1 or > 2_048 || uri.Any(char.IsControl)) return "-";
        string path;
        if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return "-";
            path = parsed.AbsolutePath;
        }
        else if (uri.StartsWith('/') && !uri.StartsWith("//", StringComparison.Ordinal))
            path = uri.Split(['?', '#'], 2)[0];
        else return "-";
        return "/" + string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries).Take(12).Select(s =>
            StaticSegments.Contains(s) ? s : ":…"));
    }
    private static string Shape(JsonElement root, ref int budget)
    {
        if (budget <= 0) return "본문 요약 한도 초과";
        var rows = new List<string>();
        ShapeNode(root,"$", 0, rows, ref budget);
        return string.Join("\n", rows);
    }
    private static void ShapeNode(JsonElement node, string path, int depth, List<string> rows, ref int budget)
    {
        if (--budget < 0 || rows.Count >= 46)
        { if (rows.Count == 46 || budget == -1) rows.Add("… 이하 구조 요약 생략"); return; }
        var type = node.ValueKind switch
        { JsonValueKind.Object => "object", JsonValueKind.Array => "array(" + node.GetArrayLength() + ")",
            JsonValueKind.String => "string", JsonValueKind.Number => "number", JsonValueKind.True or JsonValueKind.False => "boolean", _ => "null" };
        rows.Add(path + ": " + type);
        if (depth >= 4) { if (node.ValueKind is JsonValueKind.Object or JsonValueKind.Array) rows.Add("… 더 깊은 구조 숨김"); return; }
        if (node.ValueKind == JsonValueKind.Object)
        {
            if (!UniqueKeys(node)) { rows.Add("… 중복 속성이 있어 하위 구조 미확인"); return; }
            foreach (var field in node.EnumerateObject())
            {
                if (rows.Count >= 46 || budget <= 0) { rows.Add("… 이하 구조 요약 생략"); break; }
                if (IsSensitive(field.Name)) { rows.Add(path + ".[민감 항목]: 숨김"); continue; }
                var key = Field.IsMatch(field.Name) ? Safety.Redact(field.Name) : "[이름 숨김]";
                ShapeNode(field.Value, path + "." + key, depth + 1, rows, ref budget);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            for (var i = 0; i < Math.Min(3, node.GetArrayLength()) && rows.Count < 46; i++)
                ShapeNode(node[i], path + "[" + i + "]", depth + 1, rows, ref budget);
            if (node.GetArrayLength() > 3) rows.Add("… 처음 3개 항목의 구조만 표시");
        }
    }
}
