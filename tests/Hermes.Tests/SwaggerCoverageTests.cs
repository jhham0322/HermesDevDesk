using Hermes.Core;
internal static class SwaggerCoverageTests
{
    internal static void Run(Action<bool,string> check)
    {
        const string a="""
        {"openapi":"3.1.0","paths":{"/items/{id}":{
        "parameters":[{"in":"path","name":"id","required":true,"schema":{"type":"integer"}}],
        "post":{"parameters":[{"in":"query","name":"offset","schema":{"type":"integer"}},{"in":"header","name":"Authorization","schema":{"type":"string"}}],
        "requestBody":{"required":true,"content":{"application/json":{"schema":{"type":"object","required":["q"],"properties":{"q":{"type":"string"}}}}}},
        "responses":{"200":{"description":"success","content":{"application/json":{"schema":{"type":"object","properties":{"code":{"type":"string"}}}}}}}},
        "get":{"responses":{"200":{"description":"success"}}}}}}
        """;
        const string yes="""[{"method":"post","route":"/items/{id}","expectedHttp":200,"observedHttp":200,"businessCheck":"passed","expectedBusiness":"OK","observedBusiness":"OK"}]""";
        var mismatch=a.Replace("\"offset\",\"schema\":{\"type\":\"integer\"}","\"offset\",\"required\":true,\"schema\":{\"type\":\"number\"}",StringComparison.Ordinal)
            .Replace("\"Authorization\",\"schema\":{\"type\":\"string\"}","\"authorization\",\"schema\":{\"type\":\"integer\"}",StringComparison.Ordinal)
            .Replace("\"q\":{\"type\":\"string\"}","\"q\":{\"type\":\"integer\"}",StringComparison.Ordinal);
        SwaggerCoverageRow Post(string left,string right,string e="") => OfflineApiInspection.CompareSwagger(left,right,e).Rows.Single(r=>r.Method=="POST");
        SwaggerCoverageReport C(string left,string right,string e="")=>OfflineApiInspection.CompareSwagger(left,right,e);
        var matched=Post(a,a,yes);check(matched.State=="정상 확인","exact method + templated route + declared HTTP + business facts");
        check(C(a,a,yes).Rows.Single(r=>r.Method=="GET").State=="미검증","same route different method has no evidence");
        var diff=Post(a,mismatch,yes);
        check(diff.State=="문서 불일치" && diff.Reason.Contains("offset")&&diff.Reason.Contains("[민감 항목]")&&
            !diff.Reason.Contains("authorization",StringComparison.OrdinalIgnoreCase)&&diff.Reason.Contains("body"),"required/location/header/body type changes without sensitive label leak");
        check(Post(a,a,yes.Replace("\"observedHttp\":200","\"observedHttp\":400")).State=="문서 일치·실행 실패","explicit observed HTTP failure");
        check(Post(a,a,yes.Replace("\"observedBusiness\":\"OK\"","\"observedBusiness\":\"DECLINED\"")).State=="문서 일치·실행 실패","claimed passed cannot override observed mismatch");
        check(Post(a,a,yes.Replace("\"expectedHttp\":200","\"expectedHttp\":201").Replace("\"observedHttp\":200","\"observedHttp\":201")).State=="미검증","undeclared claimed success not credited");
        check(Post(a,a,yes.Replace("\"passed\",\"expectedBusiness\":\"OK\",\"observedBusiness\":\"OK\"","\"not-applicable\"")).State=="미검증","known declared business field needs matching observed code");
        check(Post(a,a,yes.Replace("/items/{id}","/items/12")).State=="미검증","concrete route is not guessed as a template");
        check(Post(a,a,yes.Replace("\"observedHttp\":200","\"observedHttp\":200,\"token\":\"example-private\"")).State=="미검증","unapproved evidence shape not partially credited");
        check(Post(a,a.Replace("\"type\":\"object\",\"required\"","\"type\":\"object\",\"additionalProperties\":false,\"required\"")).State=="미검증","unsupported schema stays visually unverified");
        check(Post(a,a.Replace("\"q\":{\"type\":\"string\"}","\"q\":{\"$ref\":\"https://example.invalid/schema\"}")).State=="미검증","external ref never loaded or classified as verified");
        check(C(a,"{\"paths\":{}}").Rows.Count==0 && C(a,a.Replace("\"openapi\":\"3.1.0\"","\"openapi\":\"3.1.0\",\"openapi\":\"3.1.0\"")).Rows.Count==0,"not OpenAPI and duplicate-key docs rejected");
        var onlyGet="""{"openapi":"3.0.3","paths":{"/items/{id}":{"get":{"responses":{"200":{"description":"ok"}}}}}}""";
        check(Post(a,onlyGet).State=="문서 불일치","missing POST does not disappear from coverage");
        check(C(a,"{\"openapi\":\"3.1.0\",\"paths\":{\"/external\":{\"$ref\":\"https://example.invalid/path\"}}}").Rows.Count==0,"unresolved path prevents unsupported missing-operation inference");
        check(Post(a,a.Replace("\"200\"","\"201\"")).State=="문서 불일치","declared HTTP code difference");
    }
}
