using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace Hermes.Core;

public static class LocalAiCatalog
{
    public static Uri ModelsUri(string input)
    {
        var endpoint = ProviderSettings.ResolveEndpointInput(input, EndpointSchemeChoice.Http);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || !IsLocal(uri))
            throw new HermesException("로컬 AI의 localhost 또는 사설 IP 주소를 입력하세요.");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Equals("/v1/chat/completions", StringComparison.OrdinalIgnoreCase)) path = "/v1";
        if (path.Equals("/v1/models", StringComparison.OrdinalIgnoreCase)) path = "/v1";
        if (path.Length == 0) path = "/v1";
        if (!path.Equals("/v1", StringComparison.OrdinalIgnoreCase))
            throw new HermesException("서버 주소 또는 /v1 주소를 입력하세요.");
        return new UriBuilder(uri) { Path = "/v1/models" }.Uri;
    }

    private static bool IsLocal(Uri uri)
    {
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == AddressFamily.InterNetwork
            ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            : (b[0] & 0xfe) == 0xfc;
    }

    public static async Task<IReadOnlyList<string>> ReadModelsAsync(string endpoint, string token, CancellationToken ct = default)
    {
        const int maxResponseBytes = 512 * 1024;
        var uri = ModelsUri(endpoint);
        if (token.Length > 0 && uri.Scheme == "http" && !uri.IsLoopback)
            throw new HermesException("다른 PC 서버에 토큰을 보낼 때는 HTTPS 주소를 사용하세요.");
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = maxResponseBytes
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HermesException($"로컬 AI 모델 목록을 읽지 못했습니다 (HTTP {(int)response.StatusCode}).");
        using var content = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct), new JsonDocumentOptions { MaxDepth = 16 });
        if (content.RootElement.ValueKind != JsonValueKind.Object
            || !content.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new HermesException("로컬 서버의 /v1/models 응답 형식이 맞지 않습니다.");
        return data.EnumerateArray().Take(1000)
            .Select(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null)
            .OfType<string>().Where(id => id.Length is > 0 and <= 200 && !id.Any(char.IsControl))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}
