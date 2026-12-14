using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hermes.Core;
public static class ProviderErrors
{
    public const string OutputLimitStatus = "답변을 여기까지 저장했습니다. 프로세스에서 이어서 실행할 수 있습니다.";

    public const string ContextLimitAdvice = "대화와 작업 기록이 모델의 입력 한도를 넘었습니다. 새 채팅에서 필요한 내용만 골라 보내세요.";
    public const string ContextLimitStatus = ContextLimitAdvice + " 같은 요청을 자동으로 반복하지 않았습니다.";
    public static bool IsContextLimitMessage(string value) =>
        value.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("[MODEL_CONTEXT_LIMIT]", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("request exceeds the context window", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase) && value.Contains("maximum context length", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex ContextBudgetPattern = new(
        @"^request exceeds the context window:\s*prompt\s*\((\d{1,9}) tokens\)\s*\+\s*max tokens\s*\((\d{1,9})\)\s*exceeds the context\s*\((\d{1,9})\);\s*requests are never truncated\.\s*Send a smaller max_tokens\s*\(at most (\d{1,9}) here\)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(75));

    internal static int? SafeContextBudgetRetry(string error, int requested)
    {
        var m = ContextBudgetPattern.Match(ReadableMessage(error).Trim());
        if (!m.Success) return null;
        var prompt = long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var reported = long.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        var window = long.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        var maximum = long.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (prompt <= 0 || requested != reported || maximum > window - prompt ||
            prompt >= window || prompt + reported <= window) return null;
        var retry = Math.Min(4096, maximum - 64);
        return retry >= 256 && retry < requested ? (int)retry : null;
    }

    public static bool IsOutputLimitMessage(string value) =>
        value.Contains("[MODEL_OUTPUT_LIMIT]", StringComparison.OrdinalIgnoreCase) ||
        value.Contains(OutputLimitStatus, StringComparison.Ordinal) ||
        (value.Contains("max_output_tokens", StringComparison.OrdinalIgnoreCase) &&
            (value.Contains("stream disconnected before", StringComparison.OrdinalIgnoreCase) ||
             value.Contains("Incomplete response returned", StringComparison.OrdinalIgnoreCase) ||
             value.Contains("Incomplete reasponse returned", StringComparison.OrdinalIgnoreCase)));

    public static string ReadableMessage(string value)
    {
        if (IsOutputLimitMessage(value)) return OutputLimitStatus;
        for (var depth = 0; depth < 4; depth++)
        {
            var start = value.IndexOf('{'); var end = value.LastIndexOf('}');
            if (start < 0 || end <= start) break;
            try
            {
                using var json = JsonDocument.Parse(value[start..(end + 1)]);
                var root = json.RootElement;
                var error = root.Property("error") ?? root;
                var message = error.ValueKind == JsonValueKind.String ? error.GetString() ?? "" : error.ValueKind == JsonValueKind.Object ? error.Text("message") : "";
                if (message.Length == 0 && root.Property("detail") is { ValueKind: JsonValueKind.String } detail) message = detail.GetString() ?? "";
                if (message.Length == 0 || message == value) break;
                value = (start == 0 ? "" : value[..start].TrimEnd() + " · ") + message;
            }
            catch (JsonException) { break; }
        }
        return Safety.Redact(Regex.Replace(value, @"\\u([0-9a-fA-F]{4})", match => ((char)Convert.ToInt32(match.Groups[1].Value, 16)).ToString(), RegexOptions.None, TimeSpan.FromMilliseconds(100)));
    }
    public static string Detail(JsonElement root)
    {
        var error = root.Property("error") ?? root;
        var message = error.ValueKind == JsonValueKind.String ? error.GetString() ?? "" : error.ValueKind == JsonValueKind.Object ? error.Text("message") : "";
        if (message.Length == 0 && root.Property("detail") is { } detail)
            message = detail.ValueKind == JsonValueKind.String ? detail.GetString() ?? "" : detail.GetRawText();
        if (error.ValueKind == JsonValueKind.Object)
        {
            var param = error.Text("param"); var code = error.Text("code");
            if (param.Length > 0) message += " · param=" + param;
            if (code.Length > 0) message += " · code=" + code;
        }
        message = Regex.Replace(message, @"\\u([0-9a-fA-F]{4})", match => ((char)Convert.ToInt32(match.Groups[1].Value, 16)).ToString(), RegexOptions.None, TimeSpan.FromMilliseconds(100));
        return Safety.Redact(message[..Math.Min(message.Length, 6000)]);
    }
}
