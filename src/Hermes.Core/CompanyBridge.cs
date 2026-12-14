using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hermes.Core;
public sealed class CompanyBridge : IAsyncDisposable
{
    private readonly ProviderSettings settings;
    private readonly ProtectedKeyStore keys;
    private readonly bool testLoopback;
    private readonly HttpClient http;
    private readonly LoopbackHttp server;
    private readonly string capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private CancellationTokenSource operation = new();
    private string taskId = "connection-check";
    private string turnId = "";
    private string activeModel = "";
    private sealed class TaskContext(string model, bool textOnly, bool structuredWork)
    {
        public string Model { get; } = model;
        public bool TextOnly { get; } = textOnly;
        public bool StructuredWork { get; } = structuredWork;
        public volatile bool FinalReplyOnly;
        public volatile bool PlanOnly;
        public string TurnId { get; set; } = "";
        public CancellationTokenSource Operation { get; } = new();
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskContext> tasks = new();
    public Uri TaskBaseUri(string id) => new(server.BaseUri.AbsoluteUri.TrimEnd('/') + "/tasks/" + Uri.EscapeDataString(id) + "/v1");
    public void SetTurn(string id, string turn) { if (tasks.TryGetValue(id, out var context)) context.TurnId = turn; }
    internal void SetPlanOnly(string id, bool enabled)
    {
        if (tasks.TryGetValue(id, out var context) && context.StructuredWork) context.PlanOnly = enabled;
    }
    internal void SetFinalReplyOnly(string id, bool enabled)
    {
        if (tasks.TryGetValue(id, out var context) && context.StructuredWork) context.FinalReplyOnly = enabled;
    }
    public void ForgetTask(string id) { if (tasks.TryRemove(id, out var context)) { context.Operation.Cancel(); context.Operation.Dispose(); } }
    public void CancelTask(string id) { if (tasks.TryGetValue(id, out var context)) context.Operation.Cancel(); }
    private readonly HashSet<string> availableModels = new(StringComparer.Ordinal);
    public List<string> DiscoveredModels { get; } = [];
    public int? LastCheckHttpStatus { get; private set; }
    public bool LastCheckSucceeded { get; private set; }
    public event Action<UsageEntry>? Usage;
    public string Capability => capability;
    public Uri BaseUri => new(server.BaseUri.AbsoluteUri.TrimEnd('/') + "/v1");
    public CompanyBridge(ProviderSettings settings, ProtectedKeyStore keys, bool allowLoopbackForTests = false, HttpMessageHandler? handler = null)
    {
        this.settings = settings; this.keys = keys; activeModel = settings.Deployment; availableModels.Add(settings.Deployment); testLoopback = allowLoopbackForTests; settings.Validate(testLoopback);
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = Timeout.InfiniteTimeSpan };
        server = new(Handle);
    }
    public void SetAvailableModels(IEnumerable<string> models) { availableModels.Clear(); availableModels.Add(settings.Deployment); foreach (var model in models) availableModels.Add(model); }
    public void BeginTask(string id, string? model = null, bool textOnly = false, bool structuredWork = false) { if (model != null) { if (!availableModels.Contains(model)) throw new HermesException("설정/서버 목록에 없는 모델입니다."); activeModel = model; } operation.Dispose(); operation = new(); taskId = id; turnId = "";
        if (tasks.TryRemove(id, out var previous)) { previous.Operation.Cancel(); previous.Operation.Dispose(); }
        tasks[id] = new(activeModel, textOnly, structuredWork && !textOnly); }
    public void SetTurn(string id) => turnId = id;
    public void CancelCurrent() => operation.Cancel();
    private HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        if (settings.IsAnthropic) request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        if (settings.Authentication != ProviderAuth.None)
        {
            var key = keys.ReadOwnKey();
            if (settings.Authentication == ProviderAuth.ApiKeyHeader) request.Headers.TryAddWithoutValidation(settings.IsAnthropic ? "x-api-key" : "api-key", key);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        return request;
    }
    public async Task<string> CheckConnectionAsync(CancellationToken ct = default)
    {
        using var checkTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var entry = StartEntry(); LastCheckSucceeded = false; LastCheckHttpStatus = null; DiscoveredModels.Clear();
        try
        {
            using var request = Request(settings.IsAnthropic || settings.IsChat ? HttpMethod.Post : HttpMethod.Get, settings.RequestUri(!settings.IsChat, testLoopback));
            if (settings.IsAnthropic || settings.IsChat) request.Content = new StringContent(JsonSerializer.Serialize(new { model = settings.Deployment, max_tokens = 1, stream = false, messages = new[] { new { role = "user", content = "Reply OK." } } }), Encoding.UTF8, "application/json");
            entry.Requests = 1; using var response = await http.SendAsync(request, checkTimeout.Token); entry.HttpStatus = (int)response.StatusCode; LastCheckHttpStatus = entry.HttpStatus;
            if (!response.IsSuccessStatusCode)
            {
                var raw = Safety.Redact(await response.Content.ReadAsStringAsync(checkTimeout.Token));
                entry.Status = "failed"; entry.Note = raw.Length == 0 ? $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}" : raw; Emit(entry);
                return ProviderErrors.ReadableMessage(entry.Note);
            }
            entry.Status = response.IsSuccessStatusCode ? "completed" : "failed"; entry.Note = settings.IsAnthropic || settings.IsChat ? "POST messages/chat completions 최소 생성 검사 (최대 출력 1토큰)" : "GET models 검사: 생성 요청/토큰 사용량 없음. 배포별 추론 가능 여부는 보장하지 않음"; Emit(entry);
            if ((settings.IsAnthropic || settings.IsChat) && response.IsSuccessStatusCode)
            {
                var text = Safety.Redact(await response.Content.ReadAsStringAsync(checkTimeout.Token));
                if (text.Length > 2_000_000) throw new HermesException("Connection response size limit");
                using var doc = JsonDocument.Parse(text); var empty = new AnthropicAdaptation(new(), new());
                var converted = settings.IsChat ? ChatAdapter.Response(doc.RootElement, new(new(), new()), allowEmptyProbe: true) : AnthropicAdapter.Response(doc.RootElement, empty); using var usage = JsonDocument.Parse(converted.ToJsonString());
                entry.Tokens = TokenCounts.FromResponse(usage.RootElement); entry.Note = "POST " + settings.RequestUri(false, testLoopback).AbsolutePath + " · max_tokens=1 기본 생성 검사"; Emit(entry);
                LastCheckSucceeded = true;
                return "설정 모델 " + settings.Deployment + " · " + (settings.IsChat ? "Chat Completions" : "Anthropic messages") + " 기본 응답 확인 (최대 출력 1토큰 검사) · 에이전트 도구 지원은 실행 시 확인";
            }
            if (!settings.IsAnthropic && !settings.IsChat && response.IsSuccessStatusCode)
            {
                using var list = JsonDocument.Parse(await response.Content.ReadAsStringAsync(checkTimeout.Token));
                if (list.RootElement.Property("data") is { ValueKind: JsonValueKind.Array } models) foreach (var item in models.EnumerateArray().Take(200))
                {
                    var id = item.Text("id"); if (id.Length is > 0 and <= 200 && !id.Any(char.IsControl) && !DiscoveredModels.Contains(id)) DiscoveredModels.Add(id);
                }
                LastCheckSucceeded = true;
            }
            if ((int)response.StatusCode is >= 300 and < 400) return "Redirect 차단. 다른 서버로 전송하지 않았습니다.";
            return response.IsSuccessStatusCode ? "설정된 서버의 models 경로 응답 확인. 실제 추론은 아직 확인하지 않았습니다." : $"서버 응답 HTTP {(int)response.StatusCode}. 요청 경로: {settings.RequestUri(!settings.IsChat, testLoopback).AbsolutePath}. 경로/모델/권한을 확인하세요. 모델 목록 경로 404만으로 추론 실패를 판단하지 않습니다. 외부 fallback 없음.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException) { entry.Status = "failed"; entry.Note = ConnectionErrors.Describe(ex, ct) + " · 요청 경로: " + settings.RequestUri(!settings.IsChat, testLoopback).AbsolutePath; if (entry.Requests == null) entry.Requests = 0; Emit(entry); return entry.Note; }
    }
    private void Emit(UsageEntry entry)
    {
        if (string.IsNullOrEmpty(entry.TurnId) && tasks.TryGetValue(entry.TaskId, out var context)) entry.TurnId = context.TurnId ?? "";
        Usage?.Invoke(JsonSerializer.Deserialize<UsageEntry>(JsonSerializer.Serialize(entry))!);
    }
    private UsageEntry StartEntry(string? id = null, TaskContext? context = null)
    {
        var entry = new UsageEntry { Id = Guid.NewGuid().ToString("N"), At = DateTimeOffset.UtcNow, TaskId = id ?? taskId, TurnId = context?.TurnId ?? turnId, Deployment = context?.Model ?? activeModel, Model = "", Source = "company-api-response", Requests = null };
        Emit(entry); return entry;
    }
    private async Task Handle(LoopRequest incoming, NetworkStream stream, CancellationToken ct)
    {
        if (!incoming.Headers.TryGetValue("Authorization", out var auth) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth), Encoding.UTF8.GetBytes("Bearer " + capability))) { await LoopbackHttp.Reply(stream, 403, "application/json", "{\"error\":{\"message\":\"[HERMES_ERROR] Local capability required\"}}", ct); return; }
        var route = incoming.Path.Split('?')[0];
        var segments = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? requestTask = null; TaskContext? context = null;
        if (segments.Length == 4 && segments[0] == "tasks" && segments[2] == "v1" && segments[3] == "responses")
        {
            requestTask = Uri.UnescapeDataString(segments[1]);
            if (tasks.TryGetValue(requestTask, out context)) route = "/v1/responses";
            else { await LoopbackHttp.Reply(stream, 409, "application/json", JsonSerializer.Serialize(new { error = new { message = "[HERMES_ERROR] 로컬 작업 세션이 만료되었습니다. 엔진을 다시 연결하고 대화를 재개하세요.", type = "local_session_expired" } }), ct); return; }
        }
        if (incoming.Method != "POST" || route != "/v1/responses") { await LoopbackHttp.Reply(stream, 404, "application/json", "{\"error\":{\"message\":\"[HERMES_ERROR] Unsupported local route\"}}", ct); return; }
        var entry = StartEntry(requestTask, context); var streaming = false; using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, context?.Operation.Token ?? operation.Token);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Observe(string model, bool useful)
        {
            var changed = false;
            if (!string.IsNullOrWhiteSpace(model) && model != entry.Model) { entry.Model = model; changed = true; }
            if (useful && entry.FirstUsefulOutputMs == null) { entry.FirstUsefulOutputMs = clock.ElapsedMilliseconds; changed = true; }
            if (changed) Emit(entry);
        }
        await using var downstream = new ModelResponseStream(stream, linked.Token);
        try
        {
            if (incoming.Headers.ContainsKey("Content-Encoding")) throw new HermesException("Compressed request body not supported by the local adapter");
            var body = JsonNode.Parse(incoming.Body)?.AsObject() ?? throw new HermesException("Invalid request JSON"); body["model"] = context?.Model ?? activeModel; body["store"] = false;
            if (context?.TextOnly == true)
            {
                body.Remove("tools"); body.Remove("tool_choice"); body.Remove("parallel_tool_calls");
            }
            if (context?.StructuredWork == true) body = WorkHistoryCompaction.DeduplicateReadOnlyHistory(body);
            body = ToolHistoryRecovery.Prepare(body);
            var wantsStream = body["stream"]?.GetValue<bool>() == true;
            // The model connection owns the generation budget; the local engine's
            // hint may be for a different model profile than the one routed upstream.
            // Keep the provider default for Responses when no budget was requested.
            if (settings.IsChat || settings.IsAnthropic || body["max_output_tokens"] != null)
            {
                body["max_output_tokens"] = settings.MaxOutputTokens;
                entry.RequestedOutputTokens = settings.MaxOutputTokens;
            }
            ChatAdaptation? adaptation = settings.IsChat ? ChatAdapter.Request(body) : null;
            AnthropicAdaptation? anthropic = settings.IsAnthropic ? AnthropicAdapter.Request(body, settings.MaxOutputTokens) : null;
            var outbound = anthropic?.Body ?? adaptation?.Body ?? body;
            // Keep historical tool/result pairs intact. The Chat adapter has already resolved
            // tool namespaces, and recovery has classified history using the original catalog.
            if (adaptation != null && context?.StructuredWork == true && outbound["tools"] is JsonArray catalog)
            {
                if (context.FinalReplyOnly) outbound.Remove("tools");
                else if (context.PlanOnly)
                {
                    var planner = catalog.OfType<JsonObject>().SingleOrDefault(t => t["function"]?["name"]?.GetValue<string>() == "hermes_task");
                    if (planner != null)
                    {
                        // Shape the planner copy only; never mutate the original tool catalog.
                        var scoped = planner.DeepClone();
                        if (scoped["function"]?["parameters"]?["properties"]?["action"] is JsonObject action &&
                            action["enum"] is JsonArray choices)
                        {
                            var allowed = choices.OfType<JsonValue>().Where(v => v.TryGetValue<string>(out var name) &&
                                name is "plan" or "blocked" or "read_request").Select(v => v.DeepClone()).ToArray();
                            if (allowed.Any(v => v.GetValue<string>() == "plan")) action["enum"] = new JsonArray(allowed);
                        }
                        outbound["tools"] = new JsonArray(scoped);
                    }
                }
            }
            var payload = outbound.ToJsonString();
            entry.AdvertisedTools = (outbound["tools"] as JsonArray)?.Count ?? 0;
            entry.PayloadUtf8Bytes = Encoding.UTF8.GetByteCount(payload);
            var upstreamUri = settings.RequestUri(false, testLoopback);
            HttpRequestMessage MakeRequest(string json)
            {
                var request = Request(HttpMethod.Post, upstreamUri);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                return request;
            }
            async Task<string> ReadRejection(HttpResponseMessage rejected)
            {
                using var errorBody = await rejected.Content.ReadAsStreamAsync(linked.Token);
                using var memory = new MemoryStream(); var buffer = new byte[8192];
                while (memory.Length < 65536)
                {
                    var length = await errorBody.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, 65536 - memory.Length)), linked.Token);
                    if (length == 0) break;
                    memory.Write(buffer, 0, length);
                }
                return Safety.Redact(Encoding.UTF8.GetString(memory.ToArray()));
            }
            using var first = await TransientHttp.Send(http, () => MakeRequest(payload),
                () => entry.Requests = (entry.Requests ?? 0) + 1, linked.Token);
            // The first HTTP 400 is a pre-generation rejection. No output, tool call
            // or SSE frame has been delivered. Retry only this precise local case,
            // once, changing only the output budget and never stripping inputs.
            var rejection = first.IsSuccessStatusCode ? null : await ReadRejection(first);
            var fitted = upstreamUri.IsLoopback && settings.IsChat && context?.StructuredWork == true &&
                (int)first.StatusCode == 400 && rejection != null && entry.RequestedOutputTokens is int requested
                ? ProviderErrors.SafeContextBudgetRetry(rejection, requested) : null;
            async Task<HttpResponseMessage?> RetryOnce()
            {
                if (fitted is not int tokens) return null;
                linked.Token.ThrowIfCancellationRequested();
                outbound["max_tokens"] = tokens;
                var adjusted = outbound.ToJsonString();
                entry.OriginalOutputTokens = entry.RequestedOutputTokens;
                entry.RequestedOutputTokens = tokens;
                entry.PayloadUtf8Bytes = Encoding.UTF8.GetByteCount(adjusted);
                using var retry = MakeRequest(adjusted);
                entry.Requests = (entry.Requests ?? 0) + 1;
                return await http.SendAsync(retry, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            }
            using var retried = await RetryOnce();
            var response = retried ?? first;
            entry.HeadersMs = clock.ElapsedMilliseconds;
            entry.HttpStatus = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var serverError = retried == null ? rejection! : await ReadRejection(response);
                entry.Status = "failed";
                entry.Note = serverError.Length == 0 ? $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}" : serverError;
                if (ProviderErrors.IsContextLimitMessage(entry.Note))
                {
                    entry.FailureKind = "response_context_limit";
                    entry.Note = "[MODEL_CONTEXT_LIMIT] " + ProviderErrors.ReadableMessage(entry.Note);
                }
                else if ((int)response.StatusCode is 503 or 529)
                {
                    entry.FailureKind = "response_upstream_unavailable";
                    entry.Note = ResponseInterruption.Message(entry.FailureKind) + " " + ProviderErrors.ReadableMessage(entry.Note);
                }
                Emit(entry);
                await LoopbackHttp.Reply(stream, (int)response.StatusCode, response.Content.Headers.ContentType?.ToString() ?? "text/plain", serverError, ct); return;
            }
            if (adaptation != null && response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                if (!wantsStream) throw new HermesException("Unexpected Chat SSE response");
                streaming = true;
                await downstream.StartAsync(linked.Token);
                var converted = await ChatStream.Translate(await response.Content.ReadAsStreamAsync(linked.Token), downstream, adaptation, linked.Token, Observe);
                using var parsed = JsonDocument.Parse(converted.ToJsonString()); entry.Tokens = TokenCounts.FromResponse(parsed.RootElement); entry.Model = parsed.RootElement.Text("model"); entry.Status = parsed.RootElement.Text("status"); entry.Note = "Chat SSE → Responses 실시간 전달"; ResponseInterruption.Terminal(entry, parsed.RootElement); Emit(entry); return;
            }
            if (anthropic != null && response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                if (!wantsStream) throw new HermesException("Unexpected Anthropic SSE response");
                streaming = true;
                await downstream.StartAsync(linked.Token);
                var converted = await AnthropicStream.Translate(await response.Content.ReadAsStreamAsync(linked.Token), downstream, anthropic, linked.Token, Observe);
                using var parsed = JsonDocument.Parse(converted.ToJsonString()); entry.Tokens = TokenCounts.FromResponse(parsed.RootElement); entry.Model = parsed.RootElement.Text("model"); entry.Status = parsed.RootElement.Text("status"); entry.Note = "Anthropic SSE → Responses 변환"; ResponseInterruption.Terminal(entry, parsed.RootElement); Emit(entry); return;
            }
            if (anthropic == null && adaptation == null && wantsStream && response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                streaming = true;
                await downstream.StartAsync(linked.Token);
                await downstream.FlushAsync(linked.Token);
                using var upstream = new StreamReader(await response.Content.ReadAsStreamAsync(linked.Token), Encoding.UTF8);
                var frame = new StringBuilder(); var completion = new ResponseStreamCompletion(); JsonElement? final = null; long total = 0;
                async Task Forward()
                {
                    if (frame.Length == 0) return;
                    var eventText = Safety.Redact(frame.ToString());
                    total += eventText.Length; if (total > 64_000_000) throw new HermesException("Company stream size limit");
                    var observed = completion.Accept(eventText);
                    if (observed.HasValue) { final = observed; await downstream.StopHeartbeatAsync(); }
                    var data = ResponseStreamCompletion.Data(eventText);
                    if (data.Length > 0 && data != "[DONE]")
                    {
                        using var json = JsonDocument.Parse(data); var value = json.RootElement;
                        Observe(value.Property("response")?.Text("model") ?? value.Text("model"), value.Text("type") is "response.output_text.delta" or "response.function_call_arguments.delta" or "response.reasoning_summary_text.delta");
                    }
                    await downstream.WriteAsync(Encoding.UTF8.GetBytes(eventText + "\n"), linked.Token);
                    await downstream.FlushAsync(linked.Token); frame.Clear();
                }
                while (!completion.Terminated && await upstream.ReadLineAsync(linked.Token) is { } line)
                {
                    if (line.Length == 0) await Forward();
                    else { frame.AppendLine(line); if (frame.Length > 2_000_000) throw new HermesException("Company event size limit"); }
                }
                if (!completion.Terminated) await Forward();
                completion.RequireTerminal();
                entry.Tokens = final.HasValue ? TokenCounts.FromResponse(final.Value) : TokenCounts.Missing;
                entry.Model = final?.Text("model") is { Length: > 0 } streamModel ? streamModel : "";
                entry.Status = final?.Text("status") ?? "unknown";
                entry.Note = "실시간 Responses SSE 전달 · 최종 서버 usage만 집계"; if (final.HasValue) ResponseInterruption.Terminal(entry, final.Value); Emit(entry); return;
            }
            entry.Buffered = true;
            var text = Safety.Redact(await response.Content.ReadAsStringAsync(linked.Token));
            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream") { using var buffered = JsonDocument.Parse(text); var value = buffered.RootElement;
                var useful = value.Property("output") is { ValueKind: JsonValueKind.Array } o && o.GetArrayLength() > 0 || value.Property("content") is { ValueKind: JsonValueKind.Array } c && c.GetArrayLength() > 0 || value.Property("choices") is { ValueKind: JsonValueKind.Array } choices && choices.EnumerateArray().Any(x => x.Property("message") is { } m && (m.Text("content").Length > 0 || m.Property("tool_calls") is { ValueKind: JsonValueKind.Array } calls && calls.GetArrayLength() > 0));
                Observe(value.Text("model"), useful); }
            string output; string contentType; string finalStatus = "completed"; JsonElement? terminalResponse = null;
            if (anthropic != null)
            {
                using var message = JsonDocument.Parse(text); var converted = AnthropicAdapter.Response(message.RootElement, anthropic);
                using var parsed = JsonDocument.Parse(converted.ToJsonString()); entry.Tokens = TokenCounts.FromResponse(parsed.RootElement); entry.Model = parsed.RootElement.Text("model"); finalStatus = parsed.RootElement.Text("status"); terminalResponse = parsed.RootElement.Clone();
                output = wantsStream ? ResponseWire.Sse(converted) : converted.ToJsonString(); contentType = wantsStream ? "text/event-stream" : "application/json";
            }
            else if (adaptation != null)
            {
                using var chat = JsonDocument.Parse(text); entry.Tokens = TokenCounts.FromResponse(chat.RootElement); entry.Model = chat.RootElement.Text("model") is { Length: > 0 } model ? model : "";
                var converted = ChatAdapter.Response(chat.RootElement, adaptation); finalStatus = converted["status"]!.GetValue<string>(); terminalResponse = JsonSerializer.SerializeToElement(converted); output = wantsStream ? ResponseWire.Sse(converted) : converted.ToJsonString(); contentType = wantsStream ? "text/event-stream" : "application/json";
            }
            else if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                JsonElement? final = ResponseWire.LastResponse(text);
                entry.Tokens = final.HasValue ? TokenCounts.FromResponse(final.Value) : TokenCounts.Missing; entry.Model = final?.Text("model") is { Length: > 0 } model ? model : "";
                finalStatus = final?.Text("status") ?? "unknown"; terminalResponse = final;
                output = text; contentType = "text/event-stream";
            }
            else
            {
                using var parsed = JsonDocument.Parse(text); entry.Tokens = TokenCounts.FromResponse(parsed.RootElement); entry.Model = parsed.RootElement.Text("model") is { Length: > 0 } model ? model : "";
                finalStatus = parsed.RootElement.Text("status") is { Length: > 0 } status ? status : "unknown";
                terminalResponse = parsed.RootElement.Clone(); var node = JsonNode.Parse(text)!.AsObject(); output = wantsStream ? ResponseWire.Sse(node) : text; contentType = wantsStream ? "text/event-stream" : "application/json";
            }
            entry.Status = finalStatus; entry.Note = "응답 usage 관측. reasoning/cache는 부분집합, 별도 합산 안 함"; if (terminalResponse.HasValue) ResponseInterruption.Terminal(entry, terminalResponse.Value); Emit(entry);
            await LoopbackHttp.Reply(stream, 200, contentType, output, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or NotSupportedException or ArgumentException)
        {
            entry.Status = ex is IncompleteResponseStreamException ? "unknown" : ex is OperationCanceledException && (ct.IsCancellationRequested || (context?.Operation.Token ?? operation.Token).IsCancellationRequested) ? "cancelled" : "failed"; entry.Note = ConnectionErrors.Describe(ex, context?.Operation.Token ?? operation.Token); if (ex is IncompleteResponseStreamException) entry.FailureKind = "response_early_eof"; else if (ex is OperationCanceledException && entry.Status != "cancelled" || ex is TimeoutException) entry.FailureKind = "response_timeout"; if (ex is HttpRequestException transport)
            {
                entry.FailureKind = "response_upstream_transport";
                var cause = transport.InnerException?.Message ?? transport.Message;
                entry.Note = Safety.Redact($"{ResponseInterruption.Message(entry.FailureKind)} {settings.RequestUri(false, testLoopback).Host} · {transport.HttpRequestError} · {cause}");
            }
            else if (entry.FailureKind.Length > 0) entry.Note = ResponseInterruption.Message(entry.FailureKind);
            AppLog.Write(ex, "company-bridge"); Emit(entry);
            if (streaming && !ct.IsCancellationRequested)
            {
                var errorEvent = JsonSerializer.Serialize(new { type = "error", code = "server_error", message = entry.Note });
                await downstream.WriteAsync(Encoding.UTF8.GetBytes("event: error\ndata: " + errorEvent + "\n\n"), ct); await downstream.FlushAsync(ct);
            }
            if (!streaming && !ct.IsCancellationRequested) await LoopbackHttp.Reply(stream, ex is OperationCanceledException ? 499 : ex is HttpRequestException ? 502 : 500, "application/json", JsonSerializer.Serialize(new { error = new { message = entry.Note, type = ex is HttpRequestException ? "network_error" : ex is ModelServerException ? "model_error" : "hermes_error" } }), ct);
        }
        finally { entry.TotalMs = clock.ElapsedMilliseconds; Emit(entry); }
    }
    public async ValueTask DisposeAsync() { operation.Cancel(); foreach (var context in tasks.Values) context.Operation.Cancel(); await server.DisposeAsync(); http.Dispose(); operation.Dispose(); foreach (var context in tasks.Values) context.Operation.Dispose(); }
}
public static class ResponseWire
{
    public static JsonElement? LastResponse(string sse)
    {
        JsonElement? result = null;
        foreach (var line in sse.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)))
        {
            try { using var doc = JsonDocument.Parse(line[6..]); if (doc.RootElement.Text("type") is "response.completed" or "response.failed" or "response.incomplete" && doc.RootElement.Property("response") is { } response) result = response.Clone(); } catch (JsonException) { }
        }
        return result;
    }
    public static string Sse(JsonObject response)
    {
        var result = new StringBuilder(); var sequence = 0;
        void Event(string type, JsonObject fields) { fields["type"] = type; fields["sequence_number"] = sequence++; result.Append("event: ").Append(type).Append("\ndata: ").Append(fields.ToJsonString()).Append("\n\n"); }
        var start = (JsonObject)response.DeepClone(); start["output"] = new JsonArray(); start["status"] = "in_progress";
        Event("response.created", new() { ["response"] = start });
        var output = response["output"]?.AsArray() ?? new();
        for (int i = 0; i < output.Count; i++)
        {
            var item = output[i]!.AsObject(); var begun = (JsonObject)item.DeepClone(); var type = item["type"]?.GetValue<string>();
            if (type == "message") begun["content"] = new JsonArray();
            Event("response.output_item.added", new() { ["output_index"] = i, ["item"] = begun });
            if (type == "message")
            {
                var text = item["content"]?[0]?["text"]?.GetValue<string>() ?? "";
                Event("response.content_part.added", new() { ["item_id"] = item["id"]!.DeepClone(), ["output_index"] = i, ["content_index"] = 0, ["part"] = new JsonObject { ["type"] = "output_text", ["text"] = "", ["annotations"] = new JsonArray() } });
                Event("response.output_text.delta", new() { ["item_id"] = item["id"]!.DeepClone(), ["output_index"] = i, ["content_index"] = 0, ["delta"] = text });
                Event("response.output_text.done", new() { ["item_id"] = item["id"]!.DeepClone(), ["output_index"] = i, ["content_index"] = 0, ["text"] = text });
            }
            Event("response.output_item.done", new() { ["output_index"] = i, ["item"] = item.DeepClone() });
        }
        var finalEvent = response["status"]?.GetValue<string>() switch { "failed" => "response.failed", "incomplete" => "response.incomplete", _ => "response.completed" };
        Event(finalEvent, new() { ["response"] = response.DeepClone() }); return result.ToString();
    }
}
