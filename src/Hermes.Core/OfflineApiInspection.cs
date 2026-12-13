using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hermes.Core;

public sealed record OfflineApiInput(string Contract, string Method, string Operation, string Request, int? HttpStatus,
    string Response, string BusinessCodePointer, string CorrelationPointer, string Evidence,
    string HistoricalRequest = "", string HistoricalResponse = "", int? HistoricalHttpStatus = null);
public sealed record OfflineApiFinding(string Part, string Level, string Path, string Explanation);
public sealed record OfflineApiReport(int? HttpStatus, string HttpMeaning, string BusinessCode, string Receipt, string Parsing,
    string Effect, IReadOnlyList<OfflineApiFinding> Findings, string HistoricalOutcome, string RequestComparison, string OutcomeComparison)
{
    public string Display()
    {
        var lines = new List<string> { "오프라인 검사 · 서버에 요청하지 않음",
            "HTTP: " + (HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "미제공") + " · " + HttpMeaning,
            "응답 JSON 업무 코드: " + BusinessCode, "서버 수신: " + Receipt, "서버 파싱: " + Parsing, "실제 처리 효과: " + Effect,
            "이전 결과: " + HistoricalOutcome, "요청 비교: " + RequestComparison, "결과 비교: " + OutcomeComparison,
            "모든 확인 표시는 사용자가 제공한 자료에만 근거합니다. 서버를 독립 검증하지 않았습니다.", "" };
        lines.AddRange(Findings.Select(f => $"[{f.Level}] {f.Part} {f.Path}: {f.Explanation}"));
        return string.Join(Environment.NewLine, lines);
    }
}

public static partial class OfflineApiInspection
{
    public const int MaxInputCharacters = 192_000;
    private const int MaxNodes = 6_000, MaxFindings = 128;
    private static readonly Regex Code = new(@"\A(?:[A-Za-z0-9][A-Za-z0-9_.-]{0,23})\z", RegexOptions.CultureInvariant);
    private static readonly Regex PathPart = new(@"\A[\p{L}\p{Nd}_.$-]{1,50}\z", RegexOptions.CultureInvariant);
    private static readonly string[] Sensitive = ["authorization", "password", "passphrase", "passwd", "secret", "apikey", "accesstoken",
        "refreshtoken", "token", "cookie", "setcookie", "credential", "privatekey", "clientsecret", "sessionid", "signature", "bearer", "pin", "ssn", "otp", "creditcard", "accountnumber", "resident", "phone"];
    private static string Normal(string key) => new(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static bool Private(string key) => Sensitive.Any(s => Normal(key).Contains(s, StringComparison.Ordinal));
    private static string SafeKey(string key) => Private(key) ? "[민감 항목]" :
        PathPart.IsMatch(key) ? Safety.Redact(key) : "[속성 이름 숨김]";

    public static OfflineApiReport Inspect(OfflineApiInput input)
    {
        var findings = new List<OfflineApiFinding>();
        var shownLimit = false;
        void Add(string part, string level, string path, string description)
        {
            if (findings.Count < MaxFindings) findings.Add(new(part, level, path.Length <= 420 ? path : "$ …", description));
            else if (!shownLimit) { findings.Add(new("검사", "제한", "$", "표시 한도 이후의 결과는 생략했습니다.")); shownLimit = true; }
        }
        JsonDocument? Parse(string text, string part)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.Length > MaxInputCharacters)
            { Add(part, "오류", "$", $"입력은 {MaxInputCharacters:N0}자까지 검사할 수 있습니다."); return null; }
            JsonDocument? doc = null;
            try
            {
                doc = JsonDocument.Parse(text, new() { MaxDepth = 32 });
                int count = 0;
                if (!Unique(doc.RootElement, ref count))
                { Add(part, "오류", "$", "중복 속성 이름 또는 항목 수 한도 때문에 계약/값을 확정하지 않았습니다."); doc.Dispose(); return null; }
                return doc;
            }
            catch (JsonException ex)
            {
                doc?.Dispose();
                Add(part, "오류", "$", $"JSON 구문을 확인하세요. 줄 {(ex.LineNumber ?? 0) + 1}, 바이트 {(ex.BytePositionInLine ?? 0) + 1}.");
                return null;
            }
        }

        using var spec = Parse(input.Contract, "계약");
        using var request = Parse(input.Request, "요청");
        using var response = Parse(input.Response, "응답");
        using var evidence = Parse(input.Evidence, "증빙");
        using var oldRequest = Parse(input.HistoricalRequest, "이전 요청");
        using var oldResponse = Parse(input.HistoricalResponse, "이전 응답");
        var oldHttp = input.HistoricalHttpStatus is >= 100 and <= 599 ? input.HistoricalHttpStatus : null;
        if (input.HistoricalHttpStatus.HasValue && oldHttp == null) Add("이전 HTTP", "오류", "$", "이전 HTTP 상태는 100~599 정수입니다.");
        var http = input.HttpStatus is >= 100 and <= 599 ? input.HttpStatus : null;
        if (input.HttpStatus.HasValue && http == null) Add("HTTP", "오류", "$", "HTTP 상태는 100~599 정수입니다.");
        var httpMeaning = http switch { >= 200 and <= 299 => "HTTP 성공 계열이며 업무 처리를 증명하지 않음",
            >= 300 and <= 399 => "HTTP 리디렉션 계열", >= 400 and <= 499 => "HTTP 요청 오류 계열",
            >= 500 => "HTTP 서버 오류 계열", >= 100 => "HTTP 정보 계열", _ => "HTTP 증빙 없음" };

        JsonElement? reqSchema = null, resSchema = null, oldResSchema = null;
        var openApiMode = false; var nullableFlagSupported = false;
        if (spec != null)
        {
            var root = spec.RootElement;
            if (Get(root, "openapi") is { ValueKind: JsonValueKind.String } openApi && openApi.GetString()?.StartsWith("3.", StringComparison.Ordinal) == true)
            {
                openApiMode = true; nullableFlagSupported = openApi.GetString()!.StartsWith("3.0.", StringComparison.Ordinal);
                var method = (input.Method ?? "").Trim().ToLowerInvariant();
                var operation = (input.Operation ?? "").Trim();
                if (method is not ("get" or "put" or "post" or "delete" or "options" or "head" or "patch" or "trace") ||
                    operation.Length is < 1 or > 384 || !operation.StartsWith('/') ||
                    Get(Get(Get(root, "paths"), operation), method) is not { ValueKind: JsonValueKind.Object } selected)
                    Add("계약", "미확인", "$", "OpenAPI 문서에 적힌 HTTP 메서드와 경로를 정확하게 선택하세요. 서버를 검색하지 않습니다.");
                else
                {
                    var req = ResolveContainer(Get(selected, "requestBody"), root, "요청", Add);
                    reqSchema = ContentSchema(req);
                    if (request == null && Get(req, "required") is { ValueKind: JsonValueKind.True })
                    {
                        Add("요청", "오류", "$", "이 계약에서 JSON 요청 본문이 필수입니다.");
                    }
                    if (oldRequest == null && oldResponse != null && Get(req, "required") is { ValueKind: JsonValueKind.True })
                        Add("이전 요청", "미확인", "$", "계약은 본문 필수이지만 이전 요청 원문이 없어 검증할 수 없습니다.");
                    if (req.HasValue && reqSchema == null)
                        Add("요청", "제한", "$", "이 계약에서 application/json 또는 +json 요청 스키마를 확인하지 못했습니다.");
                    if (Get(selected, "parameters") is { ValueKind: JsonValueKind.Array, } parameters && parameters.GetArrayLength() > 0 ||
                        Get(Get(Get(root, "paths"), operation), "parameters") is { ValueKind: JsonValueKind.Array, } pathParameters && pathParameters.GetArrayLength() > 0)
                        Add("계약", "제한", "$", "이 검사는 JSON 본문만 비교합니다. 경로·쿼리 매개변수·헤더는 검사하지 않습니다.");
                    JsonElement? ForStatus(int? captured, JsonDocument? body, string part)
                    {
                        if (captured == null)
                        {
                            if (body != null) Add(part, "미확인", "$", "응답 계약을 선택하려면 캡처의 실제 HTTP 상태를 입력하세요.");
                            return null;
                        }
                        var responses = Get(selected, "responses");
                        var status = captured.Value.ToString(CultureInfo.InvariantCulture);
                        var holder = ResolveContainer(Get(responses, status) ?? Get(responses, status[..1] + "XX") ?? Get(responses, "default"), root, part, Add);
                        var schema = ContentSchema(holder);
                        if (body != null && schema == null) Add(part, "제한", "$", "이 HTTP 상태에 맞는 JSON 응답 스키마를 찾지 못했습니다.");
                        return schema;
                    }
                    resSchema = ForStatus(http, response, "응답");
                    oldResSchema = ForStatus(oldHttp, oldResponse, "이전 응답");
                }
            }
            else if (Get(root, "swagger") != null || Get(root, "openapi") != null)
                Add("계약", "제한", "$", "JSON 형식의 OpenAPI 3.x 또는 JSON Schema만 지원합니다.");
            else reqSchema = root;
        }
        else Add("계약", "미확인", "$", "유효한 계약이 없어 타입·필수값 충족은 확인하지 않았습니다.");
        Compare("요청", request, reqSchema, spec?.RootElement);
        Compare("응답", response, resSchema, spec?.RootElement);
        var haveBaseline = oldRequest != null || oldResponse != null || oldHttp != null;
        if (haveBaseline)
        {
            Compare("이전 요청", oldRequest, reqSchema, spec?.RootElement);
            Compare("이전 응답", oldResponse, oldResSchema, spec?.RootElement);
        }
        var business = BusinessCode(response, input.BusinessCodePointer);
        var oldBusiness = BusinessCode(oldResponse, input.BusinessCodePointer);
        var historicalOutcome = haveBaseline ? "사용자가 알려준 정상 캡처 · HTTP " +
            (oldHttp?.ToString(CultureInfo.InvariantCulture) ?? "미제공") + " · 업무 코드 " + oldBusiness :
            "이전 정상 캡처가 없어 현재 계약이 과거에도 맞았는지 비교할 수 없습니다.";

        var requestComparison = "현재·이전의 유효한 요청 JSON이 모두 있어야 비교할 수 있습니다.";
        var outcomeComparison = "같은 HTTP 상태 또는 업무 코드가 양쪽에 제공되어야 차이를 판단할 수 있습니다.";
        CaptureDelta? requestDelta = null;
        if (oldRequest != null && request != null)
        {
            var delta = requestDelta = new CaptureDelta();
            CompareCaptures(oldRequest.RootElement, request.RootElement, "요청 차이", "$", protectedPath: false, delta, Add);
            requestComparison = delta.Limited ? "차이 검사 한도에 도달했습니다. 일부 경로만 비교했습니다." :
                delta.Structural > 0 ? "이전과 현재 요청의 필드·위치·타입 차이가 있습니다. 아래 경로를 확인하세요." :
                delta.Changed > 0 ? "이전과 현재 요청의 필드 구조와 타입은 같고, 일부 값은 다릅니다." :
                "이전과 현재 요청의 JSON 구조와 값이 같습니다. 공백·속성 순서 차이는 비교하지 않았습니다.";
        }
        if (oldResponse != null && response != null)
        {
            var options = new CaptureDelta();
            CompareCaptures(oldResponse.RootElement, response.RootElement, "응답 차이", "$", protectedPath: false, options, Add);
        }
        var priorCode = ScalarCode(oldResponse, input.BusinessCodePointer);
        var currentCode = ScalarCode(response, input.BusinessCodePointer);
        var comparableHttp = oldHttp != null && http != null;
        var comparableCode = priorCode != null && currentCode != null;
        if (comparableHttp || comparableCode)
        {
            var outcomeChanged = (comparableHttp && oldHttp != http) || (comparableCode && priorCode != currentCode);
            outcomeComparison = outcomeChanged
                ? "캡처된 HTTP 상태 또는 업무 코드가 다릅니다. 어느 쪽이든 요청 외의 서버 상태·실행 환경을 별도 확인해야 하며 원인은 확정할 수 없습니다."
                : "비교 가능한 HTTP 상태와 업무 코드에는 차이가 없습니다. 실제 처리 결과가 같다는 뜻은 아닙니다.";
            if (outcomeChanged && requestDelta is { Limited: false, Structural: 0, Changed: 0 })
                outcomeComparison += " 캡처한 요청 본문의 구조와 값이 같은데 결과가 달라, 본문만으로 차이를 설명할 수 없습니다.";
            else if (outcomeChanged && requestDelta is { Limited: false, Structural: 0 })
                outcomeComparison += " 요청의 구조는 같아도 값은 다릅니다. 값 변화와 실행 환경을 별도로 확인하세요.";
        }
        if (findings.Any(item => item.Part.StartsWith("이전 ", StringComparison.Ordinal) && item.Level is "누락" or "불일치"))
            Add("세 가지 비교", "확인 필요", "$", "사용자가 정상이라고 표시한 이전 캡처도 현재 계약과 다릅니다. 계약 변경 또는 실제 처리 규칙을 확인하세요. 현재 계약만으로 실패 원인을 단정하지 않습니다.");
        if (findings.Any(item => (item.Part is "요청" or "응답") && item.Level is "누락" or "불일치"))
            Add("세 가지 비교", "확인 필요", "$", "현재 캡처가 현재 계약과 다른 위치가 있습니다. 그 차이는 단서이며 실패 원인이 확정된 것은 아닙니다.");
        var correlation = "미확인 · 같은 요청의 명시적 증빙 없음";
        string? requestId = Identity(request, input.CorrelationPointer);
        string? responseId = Identity(response, input.CorrelationPointer);
        var id = requestId ?? responseId;
        var conflict = requestId != null && responseId != null && !string.Equals(requestId, responseId, StringComparison.Ordinal);
        if (conflict)
            Add("증빙", "불일치", "$", "요청과 응답의 상관 ID가 다릅니다. 서버 증빙을 이 요청과 연결하지 않았습니다.");
        if (id == null && evidence != null)
            Add("증빙", "미확인", "$", "요청 또는 응답의 문자열 상관 ID를 정확한 JSON Pointer로 지정하세요.");
        string Stage(string key, string permittedKind, string explanation)
        {
            if (id == null || conflict || evidence == null) return correlation;
            var row = Get(evidence.RootElement, key);
            if (row == null) return correlation;
            if (Get(row, "observed") is not { ValueKind: JsonValueKind.True } ||
                Get(row, "kind") is not { ValueKind: JsonValueKind.String } kind || kind.GetString() != permittedKind ||
                Get(row, "requestId") is not { ValueKind: JsonValueKind.String } rowId || !string.Equals(id, rowId.GetString(), StringComparison.Ordinal))
            {
                Add("증빙", "미확인", "$", "단계별 증빙에 일치하는 상관 ID, 지정된 종류, observed: true가 필요합니다.");
                return correlation;
            }
            return "제공된 상관 증빙에 명시됨 · " + explanation;
        }
        var receipt = Stage("receipt", "server-receipt", "수신 기록");
        var parsing = Stage("parsing", "server-parse", "파싱 결과 기록");
        var effect = Stage("effect", "readback", "처리 후 상태 확인 기록");
        if (evidence != null && Get(evidence.RootElement, "diagnostic") is { } diagnostic)
        {
            if (id == null || conflict || Get(diagnostic, "observed") is not { ValueKind: JsonValueKind.True } ||
                Get(diagnostic, "kind") is not { ValueKind: JsonValueKind.String } diagKind || diagKind.GetString() != "server-field-error" ||
                Get(diagnostic, "requestId") is not { ValueKind: JsonValueKind.String } diagId || diagId.GetString() != id ||
                Get(diagnostic, "pointer") is not { ValueKind: JsonValueKind.String } diagPath || diagPath.GetString() is not string pointer ||
                PointerParts(pointer) is not { Length: > 0 } parts)
                Add("서버 필드 증빙", "미확인", "$", "서버 필드 기록을 현재 캡처에 연결할 정확한 상관 ID·단계·경로가 없습니다.");
            else
            {
                var path = "$." + string.Join(".", parts.Select(SafeKey));
                var observed = request != null ? ReadPointer(request.RootElement, pointer, safePointer: true) : null;
                var older = oldRequest != null ? ReadPointer(oldRequest.RootElement, pointer, safePointer: true) : null;
                var optional = reqSchema != null && spec != null && IsDeclaredOptional(reqSchema.Value, spec.RootElement, parts);
                if (request != null && observed == null && optional)
                    Add("서버 필드 증빙", "확인 필요", path, "제공된 같은 요청의 서버 기록이 이 경로를 가리킵니다. 현재 요청에는 없고, 계약의 required에 없는 선언 속성입니다." +
                        (oldRequest != null && older == null ? " 이전 정상 요청에도 없었습니다." : "") +
                        " 서버 기록과 계약의 설명 차이는 단서일 뿐, 필수 조건 또는 실패 원인을 증명하지 않습니다.");
                else
                    Add("서버 필드 증빙", "확인 필요", path, "제공된 같은 요청의 서버 기록이 이 경로를 가리킵니다. 누락이 필수 조건이나 실패 원인이라고 단정하지 않습니다.");
            }
        }
        return new(http, httpMeaning, business, receipt, parsing, effect, findings, historicalOutcome, requestComparison, outcomeComparison);

        void Compare(string part, JsonDocument? instance, JsonElement? schema, JsonElement? definitions)
        {
            if (instance == null) { Add(part, "미확인", "$", "유효한 JSON 본문을 제공하지 않았습니다."); return; }
            if (schema == null || definitions == null) { Add(part, "미확인", "$", "적용할 본문 계약이 없습니다."); return; }
            var before = findings.Count; var budget = MaxNodes;
            Validate(instance.RootElement, schema.Value, definitions.Value, part, "$", 0, ref budget, Add, openApiMode, nullableFlagSupported);
            if (!findings.Skip(before).Any(f => f.Level is "불일치" or "누락" or "제한" or "오류"))
                Add(part, "일치", "$", "지원되는 계약 항목에서 불일치를 찾지 못했습니다. 서버 동작은 별도 확인이 필요합니다.");
        }
    }

    private static string[]? PointerParts(string pointer)
    {
        if (pointer.Length is < 1 or > 512 || !pointer.StartsWith('/')) return null;
        var parts = pointer[1..].Split('/');
        if (parts.Length > 22 || parts.Any(p => Regex.IsMatch(p, @"~(?![01])", RegexOptions.CultureInvariant))) return null;
        parts = parts.Select(part => part.Replace("~1", "/").Replace("~0", "~")).ToArray();
        if (parts.Any(Private)) return null;
        return parts;
    }
    private static bool IsDeclaredOptional(JsonElement schema, JsonElement root, string[] path)
    {
        for (int i=0; i<path.Length; i++)
        {
            if (Get(schema, "$ref") != null)
            {
                var resolved = ResolveContainer(schema, root, "", (_, _, _, _) => { });
                if (resolved == null) return false;
                schema = resolved.Value;
            }
            if (Get(Get(schema, "properties"), path[i]) is not { } declared) return false;
            if (i == path.Length - 1)
            {
                var required = Get(schema, "required");
                return required == null || required is { ValueKind: JsonValueKind.Array } labels &&
                    labels.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String) &&
                    !labels.EnumerateArray().Any(x => x.GetString() == path[i]);
            }
            schema = declared;
        }
        return false;
    }
    private static string? ScalarCode(JsonDocument? source, string pointer)
    {
        if (source == null || string.IsNullOrWhiteSpace(pointer)) return null;
        var selected = ReadPointer(source.RootElement, pointer, safePointer: true);
        if (selected is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out var value)) return value.ToString(CultureInfo.InvariantCulture);
        if (selected is { ValueKind: JsonValueKind.String } text && Code.IsMatch(text.GetString() ?? "")) return text.GetString();
        return null;
    }
    private static string BusinessCode(JsonDocument? source, string pointer)
    {
        if (source == null) return "미제공";
        if (string.IsNullOrWhiteSpace(pointer)) return "코드 경로 미지정 · 뜻을 추정하지 않음";
        var value = ScalarCode(source, pointer);
        if (value != null) return Safety.Redact(value);
        return ReadPointer(source.RootElement, pointer, safePointer: true) == null ? "지정 경로에 없거나 보호된 값" : "값 숨김 · 짧은 업무 코드만 표시";
    }

    private sealed class CaptureDelta
    {
        internal int Structural, Changed, Visited;
        internal bool Limited;
    }
    private static void CompareCaptures(JsonElement old, JsonElement current, string part, string path, bool protectedPath,
        CaptureDelta delta, Action<string,string,string,string> add)
    {
        if (++delta.Visited > MaxNodes) { delta.Limited = true; return; }
        if (protectedPath)
        {
            if (!JsonElement.DeepEquals(old, current)) { delta.Changed++; add(part, "값 변경", path, "민감 항목 값과 하위 구조는 표시하지 않습니다."); }
            return;
        }
        if (old.ValueKind == JsonValueKind.Object && current.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in old.EnumerateObject())
            {
                if (delta.Limited) return;
                var child = path + "." + SafeKey(property.Name);
                if (!current.TryGetProperty(property.Name, out var found))
                { delta.Structural++; add(part, "필드 제거", child, "이전 캡처에만 있습니다."); continue; }
                CompareCaptures(property.Value, found, part, child, Private(property.Name), delta, add);
            }
            foreach (var property in current.EnumerateObject())
                if (!old.TryGetProperty(property.Name, out _))
                { delta.Structural++; add(part, "필드 추가", path + "." + SafeKey(property.Name), "현재 캡처에만 있습니다."); }
            return;
        }
        if (old.ValueKind == JsonValueKind.Array && current.ValueKind == JsonValueKind.Array)
        {
            if (old.GetArrayLength() != current.GetArrayLength())
            { delta.Structural++; add(part, "배열 길이", path, $"이전 {old.GetArrayLength()}개 / 현재 {current.GetArrayLength()}개."); }
            for (int i = 0, end = Math.Min(old.GetArrayLength(), current.GetArrayLength()); i < end && !delta.Limited; i++)
                CompareCaptures(old[i], current[i], part, path + "[" + i + "]", false, delta, add);
            return;
        }
        if (Actual(old) != Actual(current))
        { delta.Structural++; add(part, "타입 변경", path, "이전 " + Actual(old) + " / 현재 " + Actual(current) + "."); }
        else if (!JsonElement.DeepEquals(old, current))
        {
            delta.Changed++;
            var before = ValueLabel(old); var after = ValueLabel(current);
            add(part, "값 변경", path, before != null && after != null ? $"이전 {before} / 현재 {after}." :
                "이전과 현재 값이 다릅니다. 문자열 등 원문은 표시하지 않습니다.");
        }
    }
    private static string? ValueLabel(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Null => "null",
        JsonValueKind.Number when element.TryGetDecimal(out var value) => value.ToString(CultureInfo.InvariantCulture),
        _ => null
    };
    private static JsonElement? Get(JsonElement? node, string key) =>
        node is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var value) ? value : null;
    private static bool Unique(JsonElement node, ref int count)
    {
        if (++count > MaxNodes) return false;
        if (node.ValueKind == JsonValueKind.Object)
        { var seen = new HashSet<string>(StringComparer.Ordinal); foreach (var p in node.EnumerateObject()) if (!seen.Add(p.Name) || !Unique(p.Value, ref count)) return false; }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var item in node.EnumerateArray()) if (!Unique(item, ref count)) return false;
        return true;
    }
    private static JsonElement? ContentSchema(JsonElement? container)
    {
        var content = Get(container, "content");
        if (Get(Get(content, "application/json"), "schema") is { } schema) return schema;
        if (content is not { ValueKind: JsonValueKind.Object } all) return null;
        var matches = all.EnumerateObject().Where(p => p.Name.EndsWith("+json", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? Get(matches[0].Value, "schema") : null;
    }
    private static JsonElement? ResolveContainer(JsonElement? entry, JsonElement root, string part, Action<string,string,string,string> add)
    {
        for (var i = 0; i < 12; i++)
        {
            var reference = Get(entry, "$ref");
            if (reference == null) return entry;
            if (reference is { ValueKind: JsonValueKind.String } token && token.GetString() is string path && path.StartsWith("#/", StringComparison.Ordinal))
            { entry = ReadPointer(root, path[1..], safePointer: false); if (entry != null) continue; }
            break;
        }
        add(part, "제한", "$", "외부·순환·알 수 없는 참조는 해석하지 않았습니다.");
        return null;
    }
    private static JsonElement? ReadPointer(JsonElement root, string pointer, bool safePointer)
    {
        if (pointer == "" && !safePointer) return root;
        if (pointer.Length is < 1 or > 512 || !pointer.StartsWith('/')) return null;
        var node = root;
        foreach (var segment in pointer[1..].Split('/'))
        {
            if (Regex.IsMatch(segment, @"~(?![01])", RegexOptions.CultureInvariant)) return null;
            var name = segment.Replace("~1", "/").Replace("~0", "~");
            if (safePointer && Private(name)) return null;
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var val)) node = val;
            else if (node.ValueKind == JsonValueKind.Array && int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int ix) &&
                ix >= 0 && ix.ToString(CultureInfo.InvariantCulture) == name && ix < node.GetArrayLength()) node = node[ix];
            else return null;
        }
        return node;
    }
    private static string? Identity(JsonDocument? source, string pointer)
    {
        if (source == null || string.IsNullOrWhiteSpace(pointer)) return null;
        var value = ReadPointer(source.RootElement, pointer, safePointer: true);
        return value is { ValueKind: JsonValueKind.String } e && e.GetString() is { Length: > 0 and <= 160 } s && !s.Any(char.IsControl) ? s : null;
    }
    private static string Actual(JsonElement node) => node.ValueKind switch
    { JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string", JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean", JsonValueKind.Null => "null", _ => "unknown" };
    private static bool IsType(string type) => type is "object" or "array" or "string" or "boolean" or "null" or "number" or "integer";
    private static bool TypeMatches(JsonElement node, string type) => type == Actual(node) ||
        type == "integer" && node.ValueKind == JsonValueKind.Number && LooksMathematicallyIntegral(node.GetRawText());
    // Treat numeric syntax exactly rather than losing precision/overflowing in decimal or double.
    private static bool LooksMathematicallyIntegral(string json)
    {
        var e = json.IndexOfAny(['e', 'E']); if (e < 0) e = json.Length;
        var point = json.IndexOf('.'); var fractional = point < 0 ? 0 : e - point - 1;
        var tailZeros = 0; var seenNonZero = false;
        for (var i = e - 1; i >= 0; i--)
        {
            var c = json[i];
            if (c == '.' || c == '-') continue;
            if (c != '0') { seenNonZero = true; break; }
            tailZeros++;
        }
        if (!seenNonZero) return true;
        if (e == json.Length) return fractional <= tailZeros;
        var exp = json.AsSpan(e + 1);
        if (int.TryParse(exp, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent))
            return exponent >= fractional - tailZeros;
        // The JSON parser guarantees a syntactically valid exponent; only its magnitude overflowed.
        return !exp.StartsWith("-", StringComparison.Ordinal);
    }
    private static readonly HashSet<string> Supported = new(StringComparer.Ordinal)
    { "type", "required", "properties", "items", "const", "enum", "additionalProperties", "nullable", "$ref",
        "$schema", "$id", "$defs", "definitions", "title", "description", "example", "examples", "default", "deprecated", "readOnly", "writeOnly" };
    private static void Validate(JsonElement instance, JsonElement schema, JsonElement root, string part, string path, int depth,
        ref int budget, Action<string,string,string,string> add, bool openApi, bool nullableFlagSupported)
    {
        if (--budget < 0 || depth > 22)
        { if (budget >= -1) add(part, "제한", path, "검사 한도에 도달해 나머지 구조는 판단하지 않았습니다."); return; }
        if (schema.ValueKind == JsonValueKind.True) return;
        if (schema.ValueKind == JsonValueKind.False) { add(part, "불일치", path, "이 위치는 계약에서 허용되지 않습니다."); return; }
        if (schema.ValueKind != JsonValueKind.Object) { add(part, "제한", path, "지원하지 않는 스키마 형태입니다."); return; }
        if (schema.EnumerateObject().Any(p => !p.Name.StartsWith("x-", StringComparison.Ordinal) && !Supported.Contains(p.Name)))
            add(part, "제한", path, "해당 스키마에 검사하지 않는 제약이 있습니다. 완전한 유효성 검사는 아닙니다.");
        if (Get(schema, "$ref") != null)
        {
            var resolved = ResolveContainer(schema, root, part, add);
            if (resolved != null) Validate(instance, resolved.Value, root, part, path, depth + 1, ref budget, add, openApi, nullableFlagSupported);
            if (schema.EnumerateObject().Any(p => p.Name != "$ref"))
                add(part, "제한", path, "참조와 같은 위치의 추가 제약은 검사하지 않았습니다.");
            return;
        }
        var types = Get(schema, "type") switch
        {
            { ValueKind: JsonValueKind.String } t => [t.GetString() ?? ""],
            { ValueKind: JsonValueKind.Array } t => t.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "").ToArray(),
            _ => Array.Empty<string>()
        };
        if (Get(schema, "type") != null && (types.Length == 0 || types.Any(s => !IsType(s))))
            add(part, "제한", path, "계약의 type 선언을 해석하지 못했습니다.");
        else if (types.Length > 0 && !(nullableFlagSupported && Get(schema, "nullable") is { ValueKind: JsonValueKind.True } && instance.ValueKind == JsonValueKind.Null) &&
            !types.Any(t => TypeMatches(instance, t)))
            add(part, "불일치", path, "계약 타입 " + string.Join(" 또는 ", types) + " / 실제 타입 " + Actual(instance) + ".");
        if (Get(schema, "nullable") != null && !nullableFlagSupported)
            add(part, "제한", path, "nullable 플래그는 OpenAPI 3.0에서만 해석합니다. JSON Schema와 3.1은 계약 타입에 null을 명시해야 합니다.");
        if (Get(schema, "const") is { } exact && !JsonElement.DeepEquals(instance, exact))
            add(part, "불일치", path, "계약에 명시된 const와 다릅니다. 원래 값은 표시하지 않습니다.");
        if (Get(schema, "enum") is { } allowed)
        {
            if (allowed.ValueKind != JsonValueKind.Array || allowed.GetArrayLength() == 0) add(part, "제한", path, "계약의 enum 선언이 올바르지 않습니다.");
            else if (!allowed.EnumerateArray().Any(value => JsonElement.DeepEquals(instance, value)))
                add(part, "불일치", path, "계약에 명시된 enum에 속하지 않습니다. 원래 값은 표시하지 않습니다.");
        }
        var presentForm = instance.ValueKind switch
        {
            JsonValueKind.Null => "null",
            JsonValueKind.String when string.IsNullOrEmpty(instance.GetString()) => "빈 문자열",
            JsonValueKind.Object when !instance.EnumerateObject().Any() => "빈 객체",
            JsonValueKind.Array when instance.GetArrayLength() == 0 => "빈 배열",
            _ => null
        };
        if (presentForm != null && !path.Contains("[민감 항목]", StringComparison.Ordinal))
            add(part, "존재", path, "이 값은 누락되지 않았습니다. 현재 형태: " + presentForm + ".");
        if (instance.ValueKind == JsonValueKind.Object)
        {
            var properties = Get(schema, "properties");
            var required = Get(schema, "required");
            if (required is { ValueKind: JsonValueKind.Array } req)
                foreach (var item in req.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) { add(part, "제한", path, "계약의 required에 문자열이 아닌 항목이 있습니다."); continue; }
                    var name = item.GetString()!;
                    if (openApi && Get(Get(properties, name), part.EndsWith("요청", StringComparison.Ordinal) ? "readOnly" : "writeOnly") is { ValueKind: JsonValueKind.True }) continue;
                    if (!instance.TryGetProperty(name, out _))
                        add(part, "누락", path + "." + SafeKey(name), "계약에 명시된 필수 속성이 없습니다.");
                }
            else if (required != null) add(part, "제한", path, "계약의 required 선언을 해석하지 못했습니다.");
            var requiredSet = required is { ValueKind: JsonValueKind.Array } named ?
                named.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal) :
                new HashSet<string>(StringComparer.Ordinal);
            if (properties is { ValueKind: JsonValueKind.Object } definitions)
            {
                var missingOptions = definitions.EnumerateObject().Where(p => !requiredSet.Contains(p.Name) && !instance.TryGetProperty(p.Name, out _)).ToArray();
                if (missingOptions.Length > 0 && (required == null || required.Value.ValueKind == JsonValueKind.Array))
                    add(part, "선택 항목", path, $"{missingOptions.Length}개 선언 속성이 현재 본문에 없고 required에 없습니다. " +
                        string.Join(", ", missingOptions.Take(10).Select(p => SafeKey(p.Name))) + ". 미지원 조건은 별도 확인해야 합니다.");
                foreach (var missing in missingOptions.Take(24))
                {
                    if (Get(missing.Value, "default") != null)
                        add(part, "기본값 선언", path + "." + SafeKey(missing.Name), "계약에 default가 선언되어 있습니다. 자동 적용 여부는 확인하지 않았고 값도 채우지 않습니다.");
                    if (Get(missing.Value, "example") != null || Get(missing.Value, "examples") != null)
                        add(part, "예시", path + "." + SafeKey(missing.Name), "예시가 있어도 필수값이나 고정값이 아닙니다.");
                }
            }
            if (Get(schema, "additionalProperties") is not { ValueKind: JsonValueKind.False } && instance.EnumerateObject().Any(p =>
                    Get(properties, p.Name) == null))
                add(part, "추가 필드", path, "계약은 여기에 명시되지 않은 필드를 일괄 금지하지 않습니다. 적용되는 별도 제약이 있다면 별개입니다.");            foreach (var property in instance.EnumerateObject())
            {
                if (budget < 0) break;
                var childPath = path + "." + SafeKey(property.Name);
                var declaredChild = Get(properties, property.Name);
                var extraRule = Get(schema, "additionalProperties");
                if (declaredChild == null && extraRule is { ValueKind: JsonValueKind.False })
                { add(part, "불일치", childPath, "선언되지 않은 추가 속성이고, 계약이 additionalProperties:false로 금지합니다."); continue; }
                var child = declaredChild ?? extraRule;
                if (child is { } next) Validate(property.Value, next, root, part, childPath, depth + 1, ref budget, add, openApi, nullableFlagSupported);
            }
        }
        else if (instance.ValueKind == JsonValueKind.Array && Get(schema, "items") is { } items)
        {
            int ix = 0;
            foreach (var element in instance.EnumerateArray())
            {
                if (budget < 0) break;
                Validate(element, items, root, part, path + "[" + ix++ + "]", depth + 1, ref budget, add, openApi, nullableFlagSupported);
            }
        }
    }
}
