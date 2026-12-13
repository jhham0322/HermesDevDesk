using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hermes.Core;

public sealed record SwaggerCoverageRow(string Method,string Route,string State,string Reason);
public sealed record SwaggerCoverageReport(IReadOnlyList<SwaggerCoverageRow> Rows,IReadOnlyList<string> Notices);

public static partial class OfflineApiInspection
{
    private sealed record OperationShape(Dictionary<string,string> Fields,List<string> Unknown,HashSet<int> Responses,bool Business);
    private sealed record Observed(int Expected,int Actual,string Business);
    private static readonly HashSet<string> CoverageMethods = new(StringComparer.Ordinal)
        { "get","put","post","delete","options","head","patch","trace" };
    private static readonly Regex CoverageRoute = new(@"\A/(?:[\p{L}\p{Nd}_.~-]|\{[\p{L}\p{Nd}_-]+\}|/)*\z",RegexOptions.CultureInvariant);

    public static SwaggerCoverageReport CompareSwagger(string contract,string swagger,string observations="")
    {
        var notes = new List<string>(); var rows = new List<SwaggerCoverageRow>();
        using var a=CoverageJson(contract,"전달받은 계약",notes);
        using var b=CoverageJson(swagger,"Swagger 내보내기",notes);
        if(a==null || b==null) return new(rows,notes);
        var lhs=Operations(a.RootElement,"전달받은 계약",notes);
        var rhs=Operations(b.RootElement,"Swagger 내보내기",notes);
        if(lhs==null || rhs==null) return new(rows,notes);
        using var e=string.IsNullOrWhiteSpace(observations)?null:CoverageJson(observations,"실행 기록",notes);
        var seen=Evidence(e?.RootElement,notes);
        var keys=lhs.Keys.Union(rhs.Keys).OrderBy(k=>k.Route,StringComparer.Ordinal).ThenBy(k=>k.Method,StringComparer.Ordinal).ToArray();
        if(keys.Length==0) notes.Add("비교 가능한 메서드·경로 선언이 없습니다.");
        var unmatched=seen.Keys.Except(keys).Count();
        if(unmatched>0) notes.Add($"문서와 정확히 연결되지 않은 실행 기록 경로 {unmatched}개는 반영하지 않았습니다.");
        foreach(var key in keys)
        {
            lhs.TryGetValue(key,out var x); rhs.TryGetValue(key,out var y);
            string state, reason;
            if(x==null || y==null)
            { state="문서 불일치"; reason=x==null?"전달받은 계약에 경로·메서드 없음":"Swagger에 경로·메서드 없음"; }
            else
            {
                var unknown=x.Unknown.Concat(y.Unknown).Distinct().ToArray();
                var differences=x.Fields.Keys.Union(y.Fields.Keys).OrderBy(k=>k,StringComparer.Ordinal)
                    .Where(k=>x.Fields.GetValueOrDefault(k)!=y.Fields.GetValueOrDefault(k)).ToArray();
                // Values from both explicitly parsed declarations remain
                // actionable even when unrelated schema constraints are unsupported.
                var definitive=unknown.Length==0?differences:differences.Where(k=>x.Fields.ContainsKey(k)&&y.Fields.ContainsKey(k)).ToArray();
                if(definitive.Length>0)
                {
                    state="문서 불일치"; reason=string.Join("; ",definitive.Take(12).Select(k=>CoverageLabel(k)+": "+
                        (x.Fields.GetValueOrDefault(k)??"없음")+" → "+(y.Fields.GetValueOrDefault(k)??"없음")));
                    if(definitive.Length>12) reason+=$"; 외 {definitive.Length-12}개";
                    if(unknown.Length>0) reason+="; 그 외 미지원: "+string.Join(", ",unknown.Take(3));
                }
                else if(unknown.Length>0)
                {
                    state="미검증"; reason="완전 비교할 수 없음: "+string.Join(", ",unknown.Take(5));
                    if(differences.Length>0) reason+=$"; 지원 범위에서 후보 차이 {differences.Length}개 (미지원 항목 때문에 확정하지 않음)";
                }
                else if(!seen.TryGetValue(key,out var checks))
                { state="미검증"; reason="지원 범위 문서 일치 · 연결된 실행 기록 없음"; }
                else
                {
                    var declared=checks.Where(r=>x.Responses.Contains(r.Expected)).ToArray();
                    var business=x.Business||y.Business;
                    if(declared.Any(r=>r.Expected!=r.Actual || r.Business=="failed"))
                    { state="문서 일치·실행 실패"; reason="기록의 선언된 예상 HTTP와 관측 HTTP 또는 업무 검사가 불일치"; }
                    else if(declared.Length!=checks.Count|| declared.Any(r=>business ? r.Business!="passed" : r.Business is not ("passed" or "not-applicable")))
                    { state="미검증"; reason="문서에 선언된 HTTP의 예상·관측 기록과 명시적 업무 검사(또는 해당 없음)가 필요"; }
                    else { state="정상 확인"; reason=$"지원 범위 문서 일치 · 가져온 합성/마스킹 기록 {declared.Length}건의 HTTP·업무 조건 일치 (직접 실행 아님)"; }
                }
            }
            rows.Add(new(key.Method,CoverageDisplayRoute(key.Route),state,reason));
        }
        return new(rows,notes);
    }
    private static JsonDocument? CoverageJson(string text,string label,List<string> notes)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>MaxInputCharacters)
        { notes.Add(label+": 비어 있거나 크기 제한을 넘었습니다."); return null; }
        try
        {
            var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=40}); int n=0;
            if(Unique(doc.RootElement,ref n)) return doc;
            doc.Dispose(); notes.Add(label+": 중복 JSON 키 또는 항목 한도 초과");
        }
        catch(JsonException){notes.Add(label+": 유효한 UTF-8 텍스트 JSON을 입력하세요.");}
        return null;
    }
    private static Dictionary<(string Method,string Route),OperationShape>? Operations(JsonElement doc,string label,List<string> notes)
    {
        if(Get(doc,"openapi") is not {ValueKind:JsonValueKind.String} version||
           !Regex.IsMatch(version.GetString()!,@"\A3\.[01]\.[0-9]+\z")||
           Get(doc,"paths") is not {ValueKind:JsonValueKind.Object} paths)
        {notes.Add(label+": JSON OpenAPI 3.0/3.1 문서와 paths가 필요합니다.");return null;}
        if(Get(doc,"webhooks")!=null) notes.Add(label+": webhooks는 비교하지 않습니다.");
        if(Get(doc,"security")!=null) notes.Add(label+": 보안 규칙은 지원하는 계약 비교 범위에 포함되지 않습니다.");
        var results=new Dictionary<(string,string),OperationShape>(); int skipped=0;
        foreach(var path in paths.EnumerateObject())
        {
            if(path.Name.StartsWith("x-",StringComparison.Ordinal)) continue;
            if(!CoverageValidRoute(path.Name)||path.Value.ValueKind!=JsonValueKind.Object||Get(path.Value,"$ref")!=null)
            {skipped++; continue;}
            foreach(var op in path.Value.EnumerateObject())
            {
                if(!CoverageMethods.Contains(op.Name)) continue;
                var fields=new Dictionary<string,string>(StringComparer.Ordinal);
                var unknown=new List<string>(); var statuses=new HashSet<int>(); bool business=false;
                if(op.Value.ValueKind!=JsonValueKind.Object||Get(op.Value,"$ref")!=null) unknown.Add("작업 선언");
                if(Get(op.Value,"callbacks")!=null) unknown.Add("콜백 선언");
                var parameters=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
                ReadParameters(Get(path.Value,"parameters"),parameters);
                ReadParameters(Get(op.Value,"parameters"),parameters);
                var pathVariables=Regex.Matches(path.Name,@"\{([^{}]+)\}").Select(m=>m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
                var declaredPath=parameters.Keys.Where(k=>k.StartsWith("path\u001f",StringComparison.Ordinal)).Select(k=>k[5..]);
                if(!pathVariables.SetEquals(declaredPath)) unknown.Add("경로 변수와 매개변수 선언 불일치");
                foreach(var (key,p) in parameters)
                {
                    var location=key.Split('\u001f')[0];
                    var req=Required(p,"매개변수 required");
                    if(location=="path"&&!req) unknown.Add("경로 매개변수 필수 선언");
                    fields[key]="필수="+(req?"예":"아니요");
                    var schema=Get(p,"schema");
                    if(schema==null) unknown.Add("매개변수 schema");
                    else Flatten(schema.Value,key,0);
                    if(Get(p,"style")!=null||Get(p,"explode")!=null||Get(p,"content")!=null) unknown.Add("매개변수 직렬화");
                }
                if(Get(op.Value,"requestBody") is {} request)
                {
                    if(Resolve(request) is not {} rb) unknown.Add("본문 참조");
                    else
                    {
                        fields["body"]="필수="+(Required(rb,"본문 required")?"예":"아니요");
                        if(Get(rb,"content") is not {ValueKind:JsonValueKind.Object} content || content.EnumerateObject().Count()!=1 ||
                            Get(Get(content,"application/json"),"schema") is not {} schema) unknown.Add("JSON 본문 미지원/누락");
                        else Flatten(schema,"body\u001f$",0);
                    }
                }
                if(Get(op.Value,"responses") is not {ValueKind:JsonValueKind.Object} responses || !responses.EnumerateObject().Any())
                    unknown.Add("응답 코드 선언 누락");
                else foreach(var resp in responses.EnumerateObject())
                {
                    if(!HttpCode(resp.Name,out var status)) {if(!resp.Name.StartsWith("x-",StringComparison.Ordinal)) unknown.Add("응답 코드 범위/default"); continue;}
                    if(Resolve(resp.Value) is not {} response)
                    { unknown.Add("응답 참조"); continue; }
                    statuses.Add(status); fields["response\u001f"+resp.Name]="선언";
                    if(ContentSchema(response) is {} schema)
                    {
                        if(Resolve(schema) is not {} resolved || Get(resolved,"allOf")!=null || Get(resolved,"oneOf")!=null || Get(resolved,"anyOf")!=null)
                            unknown.Add("응답 업무 코드 구조 미확인");
                        else if(Get(Get(resolved,"properties"),"code")!=null || Get(Get(resolved,"properties"),"businessCode")!=null) business=true;
                    }
                }
                results.Add((op.Name.ToUpperInvariant(),path.Name),new(fields,unknown,statuses,business));

                bool Required(JsonElement node,string context)
                {
                    var flag=Get(node,"required");
                    if(flag is {ValueKind:not (JsonValueKind.False or JsonValueKind.True)}) unknown.Add(context);
                    return flag is {ValueKind:JsonValueKind.True};
                }
                JsonElement? Resolve(JsonElement node)
                {
                    // The existing inspector resolves only local JSON pointers.
                    for(int i=0;i<12 && node.ValueKind==JsonValueKind.Object;i++)
                    {
                        var reference=Get(node,"$ref");
                        if(reference==null) return node;
                        if(node.EnumerateObject().Count()!=1||reference is not {ValueKind:JsonValueKind.String} token||
                           token.GetString() is not {Length:>2} pointer||!pointer.StartsWith("#/",StringComparison.Ordinal)||
                           ReadPointer(doc,pointer[1..],safePointer:false) is not {} next) break;
                        node=next;
                    }
                    return null;
                }
                void ReadParameters(JsonElement? block,Dictionary<string,JsonElement> target)
                {
                    if(block==null) return;
                    if(block is not {ValueKind:JsonValueKind.Array} arr) {unknown.Add("매개변수 배열");return;}
                    var local=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var item in arr.EnumerateArray())
                    {
                        if(Resolve(item) is not {} p || Get(p,"name") is not {ValueKind:JsonValueKind.String} name ||
                           name.GetString() is not {Length:>0 and <=128} id ||id.Contains('\u001f') || Get(p,"in") is not {ValueKind:JsonValueKind.String} where ||
                           where.GetString() is not ("query" or "path" or "header"))
                        {unknown.Add("매개변수 위치/참조");continue;}
                        var loc=where.GetString()!;
                        var key=loc+"\u001f"+(loc=="header"?id.ToLowerInvariant():id);
                        if(!local.Add(key)) {unknown.Add("중복 매개변수"); continue;}
                        target[key]=p;
                    }
                }
                void Flatten(JsonElement input,string key,int depth)
                {
                    if(depth>12||fields.Count>1000||Resolve(input) is not {} schema)
                    {unknown.Add("스키마 참조/중첩 제한");return;}
                    if(schema.EnumerateObject().Any(p=>!SchemaFields.Contains(p.Name)&&!p.Name.StartsWith("x-",StringComparison.Ordinal)))
                        unknown.Add("미지원 스키마 제약");
                    var type=Get(schema,"type");
                    if(type is not {ValueKind:JsonValueKind.String} t|| !IsType(t.GetString()!))
                    {unknown.Add("명시적 단일 type 누락/미지원");return;}
                    fields[key+"\u001ftype"]=t.GetString()!;
                    if(t.GetString()=="array")
                    {
                        if(Get(schema,"items") is {} items) Flatten(items,key+"\u001f[]",depth+1);
                        else unknown.Add("배열 items 누락");
                    }
                    if(t.GetString()!="object") return;
                    var required=Get(schema,"required");
                    var mandatory=new HashSet<string>(StringComparer.Ordinal);
                    if(required is {ValueKind:JsonValueKind.Array} list)
                    {
                        foreach(var item in list.EnumerateArray())
                            if(item.ValueKind!=JsonValueKind.String||!mandatory.Add(item.GetString()!)) unknown.Add("본문 required 선언");
                    }
                    else if(required!=null) unknown.Add("본문 required 선언");
                    var props=Get(schema,"properties");
                    if(props is {ValueKind:JsonValueKind.Object} all)
                    {
                        foreach(var p in all.EnumerateObject())
                        {
                            if(p.Name.Length>128||p.Name.Contains('\u001f')) {unknown.Add("속성 이름 제한");continue;}
                            var child=key+"\u001f"+p.Name;
                            fields[child]="필수="+(mandatory.Remove(p.Name)?"예":"아니요");
                            Flatten(p.Value,child,depth+1);
                        }
                    }
                    else if(props!=null) unknown.Add("properties 선언");
                    if(mandatory.Count>0) unknown.Add("본문 required 속성 미정의");
                }
            }
        }
        if(skipped>0) notes.Add(label+$": 경로 항목 {skipped}개는 유효 형식이 아니거나 참조된 경로 항목으로 비교하지 못했습니다.");
        // A skipped path could be the other side's apparent missing operation.
        return skipped==0?results:null;
    }
    private static readonly HashSet<string> SchemaFields=new(StringComparer.Ordinal)
        {"type","properties","items","required","title","description","example","examples","externalDocs","deprecated","$comment"};
    private static bool CoverageValidRoute(string route)=>route.Length<=380&&!route.Contains("//",StringComparison.Ordinal)&&CoverageRoute.IsMatch(route);
    private static string CoverageDisplayRoute(string route)=>string.Join('/',route.Split('/').Select(p=>
        Private(p)||p.Length>64||p.All(char.IsDigit)&&p.Length>0?"[민감 항목]":p));
    private static string CoverageLabel(string key)=>string.Join(" / ",key.Split('\u001f').Select(p=>p is "$" or "[]"?p:SafeKey(p)));
    private static bool HttpCode(string value,out int code)=>int.TryParse(value,System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture,out code)&&value.Length==3&&code is >=100 and <=599;
    private static Dictionary<(string,string),List<Observed>> Evidence(JsonElement? input,List<string> notes)
    {
        var result=new Dictionary<(string,string),List<Observed>>();
        if(input==null) return result;
        if(input is not {ValueKind:JsonValueKind.Array} rows)
        {notes.Add("실행 기록: 배열 [{method, route, expectedHttp, observedHttp, businessCheck}] 형식이 필요합니다.");return result;}
        int invalid=0;
        foreach(var row in rows.EnumerateArray())
        {
            if(Get(row,"method") is not {ValueKind:JsonValueKind.String} method ||
               !CoverageMethods.Contains(method.GetString()!.ToLowerInvariant())||
               Get(row,"route") is not {ValueKind:JsonValueKind.String} route||!CoverageValidRoute(route.GetString()!)||
               Get(row,"expectedHttp") is not {ValueKind:JsonValueKind.Number} exp||!exp.TryGetInt32(out var expected)||expected is <100 or >599||
               Get(row,"observedHttp") is not {ValueKind:JsonValueKind.Number} obs||!obs.TryGetInt32(out var actual)||actual is <100 or >599||
               row.EnumerateObject().Any(p=>p.Name is not ("method" or "route" or "expectedHttp" or "observedHttp" or "businessCheck" or "expectedBusiness" or "observedBusiness")))
            {invalid++;continue;}
            var check=Get(row,"businessCheck");
            string decision=check is {ValueKind:JsonValueKind.String} c?c.GetString()!:"";
            var expectedBusiness=Get(row,"expectedBusiness");
            var observedBusiness=Get(row,"observedBusiness");
            if(decision=="passed")
                decision=Comparable(expectedBusiness)&&Comparable(observedBusiness)?
                    (expectedBusiness!.Value.ValueEquals(observedBusiness!.Value.GetString()!)?"passed":"failed"):"";
            if(decision=="not-applicable"&&(expectedBusiness!=null||observedBusiness!=null)) decision="";
            var key=(method.GetString()!.ToUpperInvariant(),route.GetString()!);
            if(!result.TryGetValue(key,out var list)) result[key]=list=[];
            list.Add(new(expected,actual,decision));
        }
        if(invalid>0)
        {
            // Fail closed for mixed valid/invalid import: an invalid entry may
            // represent a conflicting observation of the same operation.
            notes.Add($"유효하지 않은 실행 기록 {invalid}건: 이 파일의 기록은 모두 반영하지 않았습니다.");
            result.Clear();
        }
        return result;
    }
    private static bool Comparable(JsonElement? node)=>node is {ValueKind:JsonValueKind.String} s&&
        s.GetString() is {Length:>0 and <=24} code&&Code.IsMatch(code);
}
