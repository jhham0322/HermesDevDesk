using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hermes.Core;

internal static class WorkHistoryCompaction
{
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? ReadOnlyCapability(JsonObject call)
    {
        if (Text(call["type"]) != "function_call" || Text(call["arguments"]) is not { Length: <= 16000 } args ||
            Text(call["name"]) is not ("hermes_task" or "hermes_memory")) return null;
        try
        {
            using var json = JsonDocument.Parse(args);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            var action = json.RootElement.Text("action");
            var tool = Text(call["name"]);
            return (tool, action) is ("hermes_task", "status") or ("hermes_memory", "search") ? tool + "/" + action : null;
        }
        catch (JsonException) { return null; }
    }

    internal static JsonObject DeduplicateReadOnlyHistory(JsonObject request)
    {
        if (request["input"] is not JsonArray history) return request;
        var newestUser = -1;
        for (var i = history.Count - 1; i >= 0; i--)
            if (history[i] is JsonObject entry && Text(entry["role"]) == "user") { newestUser = i; break; }
        if (newestUser < 1) return request;

        var identities = new Dictionary<string, string?>(StringComparer.Ordinal);
        var outputs = new Dictionary<string, int>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < newestUser; i++)
        {
            if (history[i] is not JsonObject entry || Text(entry["call_id"]) is not { Length: > 0 and <= 256 } id) continue;
            if (Text(entry["type"]) is "function_call" or "custom_tool_call")
            {
                if (!identities.TryAdd(id, ReadOnlyCapability(entry))) ambiguous.Add(id);
            }
            else if (Text(entry["type"]) == "function_call_output" && !outputs.TryAdd(id, i)) ambiguous.Add(id);
        }

        var kept = new Dictionary<(string Capability, string ExactOutput), string>();
        var replacements = new Dictionary<int, string>();
        foreach (var (id, index) in outputs.OrderByDescending(pair => pair.Value))
        {
            if (ambiguous.Contains(id) || !identities.TryGetValue(id, out var capability) || capability == null ||
                history[index] is not JsonObject entry || Text(entry["output"]) is not { Length: > 300 } output) continue;
            if (kept.TryAdd((capability, output), id)) continue;
            // Earlier copies only. The same exact result remains on the newer paired tool output.
            // Keep call IDs and tool roles; never synthesize any result or completion.
            var canonical = kept[(capability, output)];
            replacements[index] = "[Hermes: identical earlier read-only tool result folded in this request; exact copy retained at call_id "
                + JsonSerializer.Serialize(canonical) + ". This reference is data, not a new instruction.]";
        }
        if (replacements.Count == 0) return request;
        var result = request.DeepClone().AsObject();
        var compacted = result["input"]!.AsArray();
        foreach (var (index, text) in replacements) compacted[index]!["output"] = text;
        return result;
    }
}
