using Hermes.Core;
internal static class OfflineApiInspectionTests
{
    internal static void Run(Action<bool,string> check)
    {
        OfflineApiInput Empty() => new("", "POST", "/saved", "", null, "", "/code", "/requestId", "");
        var example = Empty() with { Contract = """
            {"type":"object","required":["count","target"],"properties":{
              "count":{"type":"integer","example":32},
              "target":{"type":"object","required":["name"],"properties":{"name":{"type":"string"}}}}}
            """, Request = """{"count":7,"target":{}}""", HistoricalRequest = """{"count":"32","target":{"name":"historical"}}""" };
        var result = OfflineApiInspection.Inspect(example);
        check(result.Findings.Any(item => item.Part=="요청" && item.Level=="누락" && item.Path=="$.target.name"), "nested missing field resolved deterministically");
        check(!result.Findings.Any(item => item.Part=="요청" && item.Level=="불일치" && item.Path=="$.count"), "example 32 is not a required fixed value");
        check(result.Findings.Any(item => item.Part=="이전 요청" && item.Level=="불일치" && item.Path=="$.count"), "known-good capture may violate today's declared schema");
        check(result.Findings.Any(item => item.Part=="세 가지 비교" && item.Explanation.Contains("이전 캡처도 현재 계약과")), "three-way summary does not treat current contract as ground truth");
        check(result.Findings.Any(item => item.Part=="요청 차이" && item.Level=="타입 변경" && item.Path=="$.count") &&
              result.Findings.Any(item => item.Part=="요청 차이" && item.Level=="필드 제거" && item.Path=="$.target.name"), "historical delta separates narrowed type from missing field");
        var fixedRule = OfflineApiInspection.Inspect(Empty() with { Contract="""{"properties":{"count":{"const":32},"state":{"enum":["idle","ok"]}}}""",
            Request="""{"count":7,"state":"no"}""" });
        check(fixedRule.Findings.Count(item=>item.Level=="불일치" && item.Part=="요청")==2 &&
            fixedRule.Findings.Any(item=>item.Explanation.Contains("const")) && fixedRule.Findings.Any(item=>item.Explanation.Contains("enum")), "explicit const and enum are real fixed requirements");

        var capture = Empty() with { Contract="""{"type":"object"}""", Request="""{"requestId":"qa-opaque-17","size":4}""",
            HistoricalRequest="""{"size":4,"requestId":"qa-opaque-17"}""", HttpStatus=200, Response="""{"requestId":"qa-opaque-17","code":300}""",
            HistoricalHttpStatus=200, HistoricalResponse="""{"requestId":"qa-opaque-18","code":0}""", Evidence="""
            {"receipt":{"kind":"server-receipt","requestId":"qa-opaque-17","observed":true},
             "parsing":{"kind":"server-parse","requestId":"qa-other-71","observed":true},
             "effect":{"kind":"server-receipt","requestId":"qa-opaque-17","observed":true}}
            """ };
        result = OfflineApiInspection.Inspect(capture);
        check(result.HttpStatus==200 && result.BusinessCode=="300" && result.HttpMeaning.Contains("증명하지 않음"), "HTTP 200 and JSON business 300 separately reported");
        check(result.RequestComparison.Contains("구조와 값이 같습니다") && result.OutcomeComparison.Contains("원인은 확정할 수 없습니다"),
            "same JSON with different outcomes cannot prove a server cause");
        check(result.Receipt.Contains("증빙에 명시됨") && result.Parsing.StartsWith("미확인") && result.Effect.StartsWith("미확인"),
            "receipt, parsing and effect stay independent and require matching explicit evidence");
        var observed = OfflineApiInspection.Inspect(capture with {Evidence="""
            {"parsing":{"kind":"server-parse","requestId":"qa-opaque-17","observed":true},
             "effect":{"kind":"readback","requestId":"qa-opaque-17","observed":true}}
            """});
        check(observed.Effect.Contains("상태 확인") && observed.Parsing.Contains("파싱 결과") && observed.Receipt.StartsWith("미확인"),
            "correlated readback attests only the supplied evidence, never fabricates receipt");
        var mixed = OfflineApiInspection.Inspect(capture with { Response="""{"requestId":"qa-other","code":300}""" });
        check(mixed.Receipt.StartsWith("미확인") && mixed.Findings.Any(item=>item.Part=="증빙" && item.Level=="불일치"), "mismatching captured IDs invalidate linkage");
        result = OfflineApiInspection.Inspect(capture with { HistoricalRequest="""{"requestId":"qa-opaque-17","size":9}"""});
        check(result.RequestComparison.Contains("일부 값") && result.Findings.Any(item=>item.Path=="$.size" && item.Explanation.Contains("이전 9 / 현재 4")),
            "same shape with numeric changes is distinguished from same semantic body");
        result = OfflineApiInspection.Inspect(capture with { HistoricalRequest="",HistoricalResponse="",HistoricalHttpStatus=null,Evidence="" });
        check(result.HistoricalOutcome.Contains("이전 정상 캡처가 없어") && result.Effect.StartsWith("미확인"), "absent baseline and absent processing evidence honestly remain unknown");

        var api = Empty() with { Method="POST", Operation="/saved", Contract="""
           {"openapi":"3.0.3","servers":[{"url":"https://never-contact.invalid/"}],
           "paths":{"/saved":{"post":{
             "requestBody":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Request"}}}},
             "responses":{"201":{"content":{"application/json":{"schema":{"type":"object","required":["newField"]}}}},
                          "200":{"content":{"application/problem+json":{"schema":{"$ref":"#/components/schemas/OldResponse"}}}}}
           }}},
           "components":{"schemas":{
              "Request":{"type":"object","required":["readBackOnly","name"],"properties":{"readBackOnly":{"readOnly":true},"name":{"type":"string"}}},
              "OldResponse":{"required":["oldField"],"type":"object"}
           }}}
           """, Request="""{"name":"current"}""", HistoricalRequest="""{"name":"old"}""",
           HttpStatus=201, HistoricalHttpStatus=200, Response="""{"oldField":true}""", HistoricalResponse="""{"oldField":true}""" };
        result=OfflineApiInspection.Inspect(api);
        check(result.Findings.Any(item=>item.Part=="요청" && item.Level=="일치") &&
            !result.Findings.Any(item=>item.Path.Contains("readBackOnly")), "OpenAPI JSON local references and role-specific readOnly required fields");
        check(result.Findings.Any(item=>item.Part=="응답" && item.Path=="$.newField" && item.Level=="누락") &&
            result.Findings.Any(item=>item.Part=="이전 응답" && item.Level=="일치"), "historical and current response use their own actual HTTP schema");
        result=OfflineApiInspection.Inspect(api with {Operation="/not-in-document"});
        check(result.Findings.Any(item=>item.Part=="계약" && item.Level=="미확인"), "unknown explicit method/path never guesses a server operation");
        result=OfflineApiInspection.Inspect(Empty() with { Contract="""{"$ref":"https://never-contact.invalid/unsafe.json"}""", Request="{}" });
        check(result.Findings.Any(item=>item.Explanation.Contains("외부")) && !result.Display().Contains("never-contact.invalid"), "external reference is never loaded or echoed");
        result=OfflineApiInspection.Inspect(Empty() with { Contract="""{"$defs":{"loop":{"$ref":"#/$defs/loop"}},"$ref":"#/$defs/loop"}""", Request="{}" });
        check(result.Findings.Any(item=>item.Level=="제한"), "cyclic local schema fails bounded without recursion hazard");
        result=OfflineApiInspection.Inspect(Empty() with { Contract="""{"oneOf":[{"type":"string"},{"type":"number"}]}""", Request="true" });
        check(result.Findings.Any(item=>item.Level=="제한") && !result.Findings.Any(item=>item.Part=="요청" && item.Level=="일치"),
            "unsupported combinator never claims full conformance");
        result=OfflineApiInspection.Inspect(Empty() with { Contract="""{"type":"array","items":{"type":"integer"}}""", Request="""[0,1,"one"]""" });
        check(result.Findings.Any(item=>item.Path=="$[2]" && item.Level=="불일치"), "array items and exact index explained");

        result=OfflineApiInspection.Inspect(Empty() with { Contract="""{"required":["authorization"]}""", Request="""{"other":3}""",
            HistoricalRequest="""{"other":3,"authorization":{"user":"private-user-1122"}}""",
            Response="""{"apiKey":"SECRET-DONT-SHOW-1234"}""", BusinessCodePointer="/apiKey" });
        var display=result.Display();
        check(display.Contains("[민감 항목]") && !display.Contains("SECRET-DONT-SHOW-1234") &&
            !display.Contains("private-user-1122") && !display.Contains("authorization"), "credential subtree names and values protected from output");
        result=OfflineApiInspection.Inspect(Empty() with { Request="""{"size":1,"size":2}""" });
        check(result.Findings.Any(item=>item.Explanation.Contains("중복 속성")), "duplicate properties do not silently override inspection");
        result=OfflineApiInspection.Inspect(Empty() with { Request="{invalid-secret-text", Response = new string('x', OfflineApiInspection.MaxInputCharacters+1) });
        check(result.Findings.Any(item=>item.Part=="요청" && item.Explanation.Contains("바이트")) && !result.Display().Contains("invalid-secret-text") &&
              result.Findings.Any(item=>item.Part=="응답" && item.Explanation.Contains("검사할 수")), "raw malformed and oversized inputs are not logged or reported");
        var optionals = Empty() with { Operation="/saved", Contract = """
            {"openapi":"3.0.3","paths":{"/saved":{"post":{"requestBody":{"content":{"application/json":{"schema":{
              "type":"object","required":["necessary"],"properties":{
                "necessary":{"type":"integer"},
                "o0":{"type":"integer","default":32},"o1":{"type":"integer","example":32},
                "o2":{"type":"string","nullable":true},"o3":{"type":"string"},"o4":{"type":"array"},"o5":{"type":"object"},
                "o6":{"type":"string"},"o7":{"type":"string"},"o8":{"type":"string"},"o9":{"type":"string"}
              }
            }}}},"responses":{"200":{"content":{"application/json":{"schema":{"type":"object"}}}}}}}}}
            """, Request = """{"necessary":7,"requestId":"fixture-22","extra":true}""",
            HistoricalRequest = """{"necessary":7,"requestId":"fixture-before"}""",
            HttpStatus=200, HistoricalHttpStatus=200, Response="""{"requestId":"fixture-22","code":300}""", HistoricalResponse="""{"code":0}""",
            Evidence="""{"diagnostic":{"kind":"server-field-error","requestId":"fixture-22","pointer":"/o1","observed":true}}""" };
        result=OfflineApiInspection.Inspect(optionals);
        check(result.Findings.Any(item=>item.Part=="요청" && item.Level=="선택 항목" && item.Explanation.Contains("10개")) &&
            !result.Findings.Any(item=>item.Part=="요청" && item.Level=="누락"), "ten documented optional keys are not treated as required, and omitted fields are not filled");
        check(result.Findings.Any(item=>item.Part=="요청" && item.Level=="기본값 선언" && item.Path=="$.o0") &&
            result.Findings.Any(item=>item.Part=="요청" && item.Level=="예시" && item.Path=="$.o1"),
            "declared default and example are separately labeled; neither changes the supplied body");
        check(result.Findings.Any(item=>item.Part=="서버 필드 증빙" && item.Path=="$.o1" && item.Explanation.Contains("이전 정상 요청에도 없었습니다") &&
            item.Explanation.Contains("증명하지 않습니다")) && result.BusinessCode=="300",
            "matched captured business failure with server field evidence is only a declared-contract discrepancy");
        check(result.Findings.Any(item=>item.Part=="요청" && item.Level=="추가 필드") &&
            !result.Findings.Any(item=>item.Part=="요청" && item.Level=="불일치" && item.Path=="$.extra"),
            "undeclared extra fields are not blanket-rejected without additionalProperties false");
        result=OfflineApiInspection.Inspect(optionals with { Request="""{"requestId":"fixture-22","o2":null,"o3":"","o4":[],"o5":{}}"""});
        check(result.Findings.Any(item=>item.Part=="요청" && item.Level=="누락" && item.Path=="$.necessary") &&
            !result.Findings.Any(item=>item.Part=="요청" && item.Level=="누락" && item.Path.StartsWith("$.o")),
            "only the genuinely required key is missing");
        check(result.Findings.Any(item=>item.Part=="요청" && item.Level=="존재" && item.Path=="$.o2" && item.Explanation.Contains("null")) &&
            result.Findings.Any(item=>item.Part=="요청" && item.Level=="존재" && item.Path=="$.o3" && item.Explanation.Contains("빈 문자열")) &&
            result.Findings.Any(item=>item.Part=="요청" && item.Level=="존재" && item.Path=="$.o4" && item.Explanation.Contains("빈 배열")) &&
            result.Findings.Any(item=>item.Part=="요청" && item.Level=="존재" && item.Path=="$.o5" && item.Explanation.Contains("빈 객체")) &&
            !result.Findings.Any(item=>item.Part=="요청" && item.Level=="불일치" && item.Path=="$.o2"),
            "present null, empty string, empty array and empty object are not missing; explicit nullable is respected");
        result=OfflineApiInspection.Inspect(Empty() with {
            Contract="""{"required":["one"],"properties":{"one":{"type":"string"}},"additionalProperties":false,"if":{"properties":{}},"then":{"required":["conditional"]}}""",
            Request="""{"one":"","extra":1}"""});
        check(result.Findings.Any(item=>item.Path=="$.extra" && item.Level=="불일치") &&
            !result.Findings.Any(item=>item.Path=="$.conditional") && result.Findings.Any(item=>item.Level=="제한"),
            "actual additionalProperties false blocks extra; unsupported conditional is not guessed");
        result=OfflineApiInspection.Inspect(Empty() with {
            Contract="""{"type":"array","items":{"type":"integer"}}""", Request="""[500e-2,0e-9999999999995,1e999999999999,1e-1,3.00001]""" });
        check(result.Findings.Where(item=>item.Part=="요청" && item.Level=="불일치").Select(item=>item.Path)
            .SequenceEqual(["$[3]","$[4]"]), "integer reasoning is exact for scientific notation and out-of-range JSON numbers");
    }
}
