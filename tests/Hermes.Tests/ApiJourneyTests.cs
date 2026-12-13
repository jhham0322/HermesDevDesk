using System.Text.Json;
using Hermes.Core;

internal static class ApiJourneyTests
{
    private const string TraceA = "abcdefabcdefabcdefabcdefabcdefab";
    private const string TraceB = "1234567890abcdef1234567890abcdef";
    private static ApiJourneyReport Inspect(string events, string? request = null, string? trace = null, int? action = null) =>
        ApiJourney.Build("{\"version\":1,\"events\":[" + events + "]}", request, trace, action);

    internal static void Run(Action<bool,string> check)
    {
        var happy = Inspect("""
          {"requestId":"one","stage":"frontend-receive","source":"frontend","at":"2026-12-13T10:00:00.300Z","clockId":"monotonic-capture"},
          {"requestId":"one","stage":"frontend-send","source":"frontend","at":"2026-12-13T10:00:00.001Z","clockId":"monotonic-capture","actionId":"private-recorded-action","actionKind":"submit","uri":"https://private.example/api/v1/orders/account-private?token=private-query#private-fragment"},
          {"requestId":"one","stage":"downstream-send","source":"backend","at":"2026-12-13T10:00:00.040Z","clockId":"monotonic-capture","body":{"count":12}},
          {"requestId":"one","stage":"backend-receive","source":"backend","at":"2026-12-13T10:00:00.020Z","clockId":"monotonic-capture","body":{"legacy":"hidden-source-value","count":"hidden-old-type","authorization":{"user":"hidden-credential"}}},
          {"requestId":"one","stage":"backend-response","source":"backend","at":"2026-12-13T10:00:00.203Z","clockId":"monotonic-capture","httpStatus":200},
          {"requestId":"one","stage":"downstream-response","source":"backend","at":"2026-12-13T10:00:00.200Z","clockId":"monotonic-capture","durationMs":104.5,"httpStatus":200,"businessCode":0}
          """);
        check(happy.Rows.Count == 6 && happy.Rows.All(row=>row.Observation=="관측") && happy.Rows[0].Stage=="frontend-send" &&
            happy.Rows[5].Stage=="frontend-receive", "shuffled happy event array still renders six canonical observed arrows");
        var down = happy.Rows.Single(row => row.Stage=="downstream-response");
        check(down.StageMilliseconds==104.5m && down.SincePreviousMilliseconds==160m && down.FromStartMilliseconds==199m,
            "recorded duration and comparable capture-clock intervals are distinct");
        check(down.HttpStatus==200 && down.BusinessCode=="0" && down.StageStatus=="처리 상태 미확인",
            "HTTP and business codes do not infer processed status");
        var projected = JsonSerializer.Serialize(happy);
        check(happy.Rows[0].UriPath == "/api/v1/orders/:…" && !projected.Contains("private.example") && !projected.Contains("private-query") &&
            !projected.Contains("private-fragment") && !projected.Contains("account-private") && !projected.Contains("hidden-source-value") &&
            !projected.Contains("hidden-credential") && !projected.Contains("private-recorded-action"),
            "projected capture redacts endpoint, query, unknown path, action ID and all body/credential values");
        var detail = ApiJourney.DescribeStage(happy,1,"downstream-send");
        check(detail.Contains("$.legacy · 앞에서만 관측") && detail.Contains("$.count · 관측 유형/형태 string → number") &&
            detail.Contains("오류로 판단하지 않습니다") && !detail.Contains("hidden"), "clicked backend forwarding compares observed receive/send without implying loss is an error");

        var failure=Inspect("""
          {"requestId":"two","stage":"downstream-send","source":"backend","body":{"payment":{"amount":11}}},
          {"requestId":"two","stage":"downstream-response","source":"backend","status":"error","httpStatus":200,"businessCode":300,"errorKind":"business","error":"sensitive stack"},
          {"requestId":"two","stage":"backend-response","source":"backend","status":"pending","httpStatus":202}
          """);
        down=failure.Rows.Single(row=>row.Stage=="downstream-response");
        check(down.HttpStatus==200 && down.BusinessCode=="300" && down.StageStatus=="오류로 기록" && down.Error=="업무 오류",
            "captured downstream business refusal remains a failure despite HTTP 200");
        check(failure.Rows.Single(row=>row.Stage=="backend-response").StageStatus=="대기로 기록" &&
            failure.Rows.Single(row=>row.Stage=="frontend-receive").Observation=="미관측",
            "asynchronous 202 and a missing UI receipt remain pending versus unobserved");
        check(!JsonSerializer.Serialize(failure).Contains("sensitive stack"), "raw remote errors never echoed");

        var stopped=Inspect("""
          {"requestId":"three","stage":"frontend-send","source":"frontend","status":"ok"},
          {"requestId":"three","stage":"backend-receive","source":"backend","status":"error","httpStatus":400,"businessCode":"VALIDATION","errorKind":"validation"}
          """);
        check(stopped.Rows.Single(row=>row.Stage=="backend-receive").StageStatus.Contains("HTTP 오류") &&
            stopped.Rows.Skip(2).All(row=>row.Observation=="미관측"), "failure before external API does not invent any downstream traffic");
        check(ApiJourney.DescribeStage(stopped,1,"downstream-send").Contains("본문 관측이 모두 있어야"),
            "a missing hop cannot manufacture shape differences");

        const string mixed="""
          {"requestId":"one","source":"frontend","stage":"frontend-send","actionId":"act-one","actionKind":"read"},
          {"requestId":"two","source":"frontend","stage":"frontend-send","actionId":"act-two","actionKind":"upload"},
          {"requestId":"two","source":"backend","stage":"backend-receive"}
          """;
        check(Inspect(mixed) is { NeedsCorrelationSelection:true, MatchingEvents:0, Actions.Count:2 },
            "mixed requests never merge and offer only recorded frontend actions");
        check(Inspect(mixed,"one") is { MatchingEvents:1, IgnoredEvents:2 } &&
            Inspect(mixed,action:2) is { MatchingEvents:2, IgnoredEvents:1 }, "manual request and clicked action filter exactly their own records");

        var idConflict = $$"""
          {"requestId":"shared","traceId":"{{TraceA}}","traceparent":"00-{{TraceA}}-1234567890abcdef-01","stage":"frontend-send","source":"frontend","actionId":"first"},
          {"requestId":"shared","traceId":"{{TraceB}}","stage":"backend-receive","source":"backend"},
          {"requestId":"shared","stage":"backend-response","source":"backend"},
          {"requestId":"shared","traceId":"{{TraceA}}","traceparent":"00-{{TraceB}}-1234567890abcdef-01","stage":"downstream-send","source":"backend"},
          {"requestId":"shared","traceparent":"00-00000000000000000000000000000000-1234567890abcdef-01","stage":"frontend-receive","source":"frontend"}
          """;
        var conflict=Inspect(idConflict,"shared");
        check(conflict is { NeedsCorrelationSelection:true, InvalidEvents:2 }, "same request ID with different/missing W3C trace is split; conflicting/zero traceparent discarded");
        var scoped=Inspect(idConflict,"shared",TraceA);
        check(scoped is { MatchingEvents:1, IgnoredEvents:2, InvalidEvents:2 } &&
            scoped.Rows.Skip(1).All(row=>row.Observation=="미관측"), "full trace selector cannot mix another span or claim missing captures");

        var attempts=Inspect("""
          {"requestId":"retry","stage":"frontend-send","source":"frontend","actionId":"actionA","attempt":1},
          {"requestId":"retry","stage":"backend-receive","source":"backend","attempt":1},
          {"requestId":"retry","stage":"frontend-send","source":"frontend","actionId":"actionB","attempt":2},
          {"requestId":"retry","stage":"downstream-response","source":"backend","attempt":2},
          {"requestId":"retry","stage":"backend-response","source":"frontend","attempt":2}
          """, action:2);
        check(attempts is { MatchingEvents:2, InvalidEvents:1, Rows.Count:6 } && attempts.Rows.All(row=>row.Attempt==2) &&
            attempts.Rows.Single(row=>row.Stage=="backend-receive").Observation=="미관측", "clicked second action isolates attempts and rejects wrong observing source");
        var duplicates=Inspect("""
          {"requestId":"d","stage":"frontend-send","source":"frontend","actionId":"act-x"},
          {"requestId":"d","stage":"frontend-send","source":"frontend","actionId":"act-y"},
          {"requestId":"d","stage":"frontend-receive","source":"frontend"}
          """);
        check(duplicates.Actions.Count==0 && duplicates.Rows[0].Observation=="중복 · 결정 안 함", "duplicate stage and conflicting action cannot fabricate a single observed event");

        var wrongTime=Inspect("""
          {"requestId":"time","stage":"frontend-send","source":"frontend","at":"2026-12-13T10:00:00.020Z","clockId":"captureA"},
          {"requestId":"time","stage":"backend-receive","source":"backend","at":"2026-12-13T10:00:00.010Z","clockId":"captureA"},
          {"requestId":"time","stage":"downstream-send","source":"backend","at":"2026-12-13T10:00:01.050Z","clockId":"captureB","durationMs":11}
          """);
        check(wrongTime.Rows[1].SincePreviousMilliseconds == null && wrongTime.Rows[1].TimeNote.Contains("역전") &&
            wrongTime.Rows[2].SincePreviousMilliseconds==null && wrongTime.Rows[2].StageMilliseconds==11,
            "clock inversions/cross-clock elapsed are unknown; explicit stage duration remains");
        check(Inspect("""{"requestId":"bad","requestId":"other","source":"frontend","stage":"frontend-send"}""").InvalidEvents==1 &&
            Inspect("""{"requestId":"bad","source":"frontend","stage":"totally-unknown"}""").InvalidEvents==1,
            "duplicate JSON keys and unknown event kinds are not merged");
        check(ApiJourney.Build("{\"spans\":[{invalid-secret-content] }").Notices.All(note=>!note.Contains("invalid-secret-content")) &&
            ApiJourney.Build("""{"resourceSpans":[]}""").Notices.Any(note=>note.Contains("OTLP")),
            "raw malformed input not echoed and unsupported OTLP envelope not claimed");
        check(ApiJourney.Build(new string('x',ApiJourney.MaxInputCharacters+1)).Rows.Count==0 &&
            Inspect(string.Join(",",Enumerable.Repeat("{}",241))).Notices.Any(note=>note.Contains("240")),
            "length and event count limits preclude partial untrusted mergers");

        var clipped=Inspect("""
          {"requestId":"partial","stage":"backend-receive","source":"backend","body":{"known":{"x":{"y":{"z":{"k":3}}}},"fieldOnlyBefore":true}},
          {"requestId":"partial","stage":"downstream-send","source":"backend","body":{"foo":true}}
          """);
        check(ApiJourney.DescribeStage(clipped,1,"downstream-send").Contains("요약에 생략") &&
            !ApiJourney.DescribeStage(clipped,1,"downstream-send").Contains("$.fieldOnlyBefore · 앞에서만"),
            "truncated shapes cannot assert removal");
        const string mappedEvents = """
          {"requestId":"mapped","source":"frontend","stage":"frontend-send","actionId":"from-form","actionKind":"submit","body":{"documentId":"doc-example"}},
          {"requestId":"mapped","source":"backend","stage":"backend-receive","body":{"documentId":"doc-example"}},
          {"requestId":"mapped","source":"backend","stage":"downstream-send","method":"POST","contentType":"application/json; charset=utf-8","parameterSource":"json-body","body":{"contentId":"mapped-id"}},
          {"requestId":"mapped","source":"backend","stage":"downstream-response","httpStatus":400,"status":"error","businessCode":300,"body":{"code":300}},
          {"requestId":"elsewhere","source":"backend","stage":"downstream-response","httpStatus":201,"body":{"code":0}}
          """;
        var mapped = Inspect(mappedEvents, action:1);
        var mapping = ApiJourney.DescribeStage(mapped,1,"downstream-send");
        check(mapping.Contains("$.documentId · 앞에서만 관측") && mapping.Contains("$.contentId · 뒤에서만 관측") &&
            mapping.Contains("오류로 판단하지 않습니다") && mapping.Contains("POST · application/json · 인자 출처: JSON 본문") &&
            !mapping.Contains("doc-example") && !mapping.Contains("mapped-id") && !mapping.Contains("charset"),
            "frontend documentId → downstream contentId is an observed transform, never a validation error across contracts");
        var selection = ApiJourney.GetDownstreamContractCapture("{\"version\":1,\"events\":["+mappedEvents+"]}", 1, selectedAction:1);
        check(selection?.HttpStatus==400 && selection.Response=="""{ "code":300 }""".Replace(" ", "") && selection.Method=="POST" &&
            !selection.ToString().Contains("mapped-id"), "contract handoff uses only the clicked downstream request and actual matching HTTP400, not unrelated 201");
        const string contract = """{"type":"object","required":["contentId"],"properties":{"contentId":{"type":"string"},"mode":{"type":"string"}},"additionalProperties":false}""";
        var goodBody = OfflineApiInspection.Inspect(new(contract,"POST","",selection!.Request,selection.HttpStatus,selection.Response!, "/code","/requestId",""));
        check(goodBody.Findings.Any(item=>item.Part=="요청" && item.Level=="일치") && goodBody.Effect.StartsWith("미확인") &&
            goodBody.HttpStatus==400 && goodBody.BusinessCode=="300", "compliant downstream JSON can still receive observed 400/300 without an inferred cause");
        var badCapture = ApiJourney.GetDownstreamContractCapture("{\"version\":1,\"events\":["+
            mappedEvents.Replace("""{"contentId":"mapped-id"}""","""{"documentId":"doc-example","extra":5}""")+"]}", 1, selectedAction:1);
        var wrongBody = OfflineApiInspection.Inspect(new(contract,"POST","",badCapture!.Request,badCapture.HttpStatus,badCapture.Response!,"/code","/requestId",""));
        check(wrongBody.Findings.Any(item=>item.Path=="$.contentId" && item.Level=="누락") &&
            wrongBody.Findings.Any(item=>item.Path=="$.extra" && item.Explanation.Contains("additionalProperties:false")) &&
            !wrongBody.Findings.Any(item=>item.Path=="$.mode" && item.Level=="누락"),
            "actual downstream mismatch catches its own required field and forbidden extra, not allowed optional omission");
        var nonbody = ApiJourney.GetDownstreamContractCapture("{\"version\":1,\"events\":["+
            mappedEvents.Replace("\"parameterSource\":\"json-body\"","\"parameterSource\":\"query\"")+"]}", 1, selectedAction:1);
        check(nonbody==null, "captured query parameters cannot silently be tested against a JSON-body contract");
        const string fieldSeed = """
          {"version":1,"events":[
            {"requestId":"r","attempt":1,"source":"frontend","stage":"frontend-send","actionId":"clicked","body":{"documentId":"same-value-never-infer","loose":"same-value-never-infer","authorization":"SECRET-VALUE"}},
            {"requestId":"r","attempt":1,"source":"backend","stage":"backend-receive","body":{"arg":{"documentId":12},"loose":"same-value-never-infer"}},
            {"requestId":"r","attempt":1,"source":"backend","stage":"downstream-send","body":{"contentId":12,"loose":"same-value-never-infer"}},
            {"requestId":"r","attempt":1,"source":"backend","stage":"downstream-response","httpStatus":400,"businessCode":300},
            {"requestId":"other","attempt":1,"source":"backend","stage":"downstream-send","body":{"privateOther":true}}
          ],"fieldMappings":[
            {"requestId":"r","attempt":1,"frontendPointer":"/documentId","backendPointer":"/arg/documentId","backendSource":"json-body","downstreamPointer":"/contentId","evidence":"code-location","codeLocation":{"file":"controllers/SubmissionHandler.java","line":42}},
            {"requestId":"other","attempt":1,"frontendPointer":"/loose","backendPointer":"/loose","backendSource":"json-body","downstreamPointer":"/privateOther","evidence":"recorded-binding"},
            {"requestId":"r","attempt":2,"frontendPointer":"/loose","backendPointer":"/loose","backendSource":"json-body","downstreamPointer":"/loose","evidence":"recorded-binding"},
            {"requestId":"r","attempt":1,"frontendPointer":"/authorization","backendPointer":"/loose","backendSource":"json-body","downstreamPointer":"/loose","evidence":"recorded-binding"}
          ]}
          """;
        var map = ApiJourney.BuildFieldMap(fieldSeed,1, selectedAction:1);
        var linked = map.Rows.Single(row=>row.Connected);
        check(linked.Frontend is { Path:"$.documentId", Type:"string", Status:"관측" } &&
            linked.Backend is { Path:"$.arg.documentId", Type:"number", Status:"관측" } &&
            linked.Downstream is { Path:"$.contentId", Type:"number", Status:"관측" } &&
            linked.MappingEvidence.Contains("SubmissionHandler.java:42") && map.DownstreamHttpStatus==400 && map.DownstreamBusinessCode=="300",
            "explicit field path links show captured input, binding source/code location, outgoing name/type and separate observed status");
        check(map.Rows.Count(row=>!row.Connected && (row.Frontend?.Path=="$.loose" || row.Backend?.Path=="$.loose" || row.Downstream?.Path=="$.loose"))==3,
            "equal values and equal names without evidence remain three isolated observations");
        var fieldDisplay = JsonSerializer.Serialize(map);
        check(!fieldDisplay.Contains("same-value-never-infer") && !fieldDisplay.Contains("SECRET-VALUE") &&
            !fieldDisplay.Contains("privateOther") && !fieldDisplay.Contains("controllers"),
            "field graph masks values, sensitive names, unrelated requests and full code paths");
        var missingField = ApiJourney.BuildFieldMap(fieldSeed.Replace("\"contentId\":12,\"loose\"","\"replacement\":12,\"loose\""),1,selectedAction:1);
        check(missingField.Rows.Single(row=>row.Connected).Downstream?.Status=="캡처 본문에 없음" && missingField.DownstreamHttpStatus==400,
            "explicitly mapped but absent outgoing field is an observation, not inferred as 400 cause");
        var queryField = ApiJourney.BuildFieldMap(fieldSeed.Replace("\"backendSource\":\"json-body\"","\"backendSource\":\"query\""),1, selectedAction:1);
        check(queryField.Rows.Single(row=>row.Connected).Backend is { Type:"-", Status:"본문 밖 바인딩 · 실제 타입 미확인" },
            "claimed query binding cannot appropriate a same-named JSON field type");
        var unsafeCode = ApiJourney.BuildFieldMap(fieldSeed.Replace("controllers/SubmissionHandler.java","C:/private/SubmissionHandler.java"),1,selectedAction:1);
        check(unsafeCode.Rows.All(row=>!row.Connected), "raw or unsafe code location does not authorize drawing a field edge");
        var traceField = ApiJourney.BuildFieldMap(fieldSeed.Replace("\"frontendPointer\":\"/documentId\"","\"traceId\":\"abcdefabcdefabcdefabcdefabcdefab\",\"frontendPointer\":\"/documentId\""),1,selectedAction:1);
        check(traceField.Rows.All(row=>!row.Connected), "explicit mapping with different trace ID cannot attach to request field");
        var invalidAttempt = ApiJourney.BuildFieldMap(fieldSeed,2,selectedAction:1);
        check(invalidAttempt.Rows.Count==0, "unanswered or different attempt stays isolated");

    }
}
