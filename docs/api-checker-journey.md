# API 체커: offline journey traces

Use **Help → API 체커 → API 체커 · 요청 흐름…**. Paste or explicitly choose a redacted local UTF-8 JSON capture. This viewer never intercepts an application, instruments it, sends requests, retries, or opens a URI. It has no capture agent or company integration. Opening a recorded action only selects already imported events. Clear or close to discard unsaved inputs.

## Small capture format

```json
{
  "version": 1,
  "events": [
    {"requestId":"synthetic-17","attempt":1,"stage":"frontend-send","source":"frontend","actionId":"form-click-1","actionKind":"submit","at":"2026-12-13T09:00:00.000Z","clockId":"one-capture-clock","uri":"/api/v1/orders/example?omitted=1","body":{"quantity":3}},
    {"requestId":"synthetic-17","attempt":1,"stage":"backend-receive","source":"backend","at":"2026-12-13T09:00:00.035Z","clockId":"one-capture-clock","body":{"quantity":"3"}}
  ]
}
```

Stages in order: frontend-send (source frontend), backend-receive, downstream-send, downstream-response, backend-response (all observed by source backend), frontend-receive (source frontend). Use actual observed stages only. Request ID is required per event. Optionally include a lower-case W3C hexadecimal traceId, spanId, or traceparent v00. Events lacking the trace ID are not silently joined to events with one. A mixed capture requires a group choice, exact request/trace filter, or a recorded frontend action. A recorded action binds only attempts with one matching frontend-send event. No general OTLP import. Duplicate same-stage events for an attempt stay ambiguous.

Optional fields: at (ISO 8601 with offset), clockId, durationMs, status (ok/error/pending/unknown), httpStatus, businessCode, errorKind (timeout/connection/validation/authentication/authorization/http/business/parse/other), uri, body. Duration is the supplied stage measurement; only adjacent comparable timestamps yield a gap. Clock IDs must genuinely represent the same capture clock; arbitrary values should not be invented. Time inversions, unavailable times, and cross-clock gaps are not measured.

Click an action to select its recorded request and attempts; click a stage to compare the preceding or following captured pair on the matching request/response side. Field/type additions, disappearances, and changed shapes are observations, not errors without an independent contract/business record. Missing, truncated, or duplicate shapes do not prove disappearance. Code 200 does not prove business or process success. The app does not verify the authenticity of a supplied trace.

Hosts, queries, userinfo, custom URI path segments, body values and raw error text are hidden in the result; only allowlisted static route segments survive. Do not import credentials even though the stage view redacts common private fields. Whether an externally clicked action generated a request is knowable here only if authorized frontend instrumentation already captured the matching IDs. Such instrumentation is not included.

### Two different contracts

A backend can intentionally transform documentId into contentId. The side-by-side journey compares observed field names and types but does not classify renamed fields as errors. On a downstream-send or downstream-response step, choose **선택한 외부 API 요청을 계약과 비교…**. This opens a fresh offline inspector with only the matching attempt’s captured downstream request JSON and matching downstream HTTP status/body. Input values remain hidden and the previous/frontend contract is not copied. Paste the actual downstream contract and select its documented OpenAPI operation yourself. The observed JSON is not changed. If the captured parameter source is query/path/form/headers, this JSON-body handoff is unavailable. A structurally compliant request can still return HTTP 400; the viewer locates the observed hop but does not infer the server cause. Method, media type and parameter source appear only when their safe values were included in the capture.

### Exact field connections (optional)

The **필드 연결 보기** tab draws three columns: frontend input, backend binding and source, and outgoing API JSON field/type. Connections are not inferred from equal values or names. Optional `fieldMappings` entries must match the selected request ID, W3C trace ID if present, and attempt, and explicitly name three field pointers plus evidence. For example:

```json
{"requestId":"synthetic-17","attempt":1,"frontendPointer":"/documentId","backendPointer":"/documentId","backendSource":"json-body","downstreamPointer":"/contentId","evidence":"code-location","codeLocation":{"file":"src/SubmissionHandler.java","line":42}}
```

Use `evidence:"recorded-binding"` for an explicitly supplied mapping record without a source location. A supplied relative code location is a label only; no repository/file is opened. Only the sanitized basename and line can appear. Other observed leaves stay isolated without arrows. Solid arrows mean an explicit connection with fields observed at both ends; dotted arrows indicate an explicit connection with incomplete observation. Use simple non-sensitive field names and optional numeric array indices in pointers. Query, path, form, and header bindings can be labeled but cannot borrow a type from a coincidentally named JSON body field. An explicit edge can point to a missing field: this shows the provided mapping and observed absence, not a cause of HTTP 400.
