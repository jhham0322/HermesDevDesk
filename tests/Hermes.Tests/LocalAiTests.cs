using System.Net;
using System.Text;
using Hermes.Core;

internal static class LocalAiTests
{
    public static async Task Run(Action<bool, string> check)
    {
        check(LocalAiCatalog.ModelsUri("127.0.0.1:11434") == new Uri("http://127.0.0.1:11434/v1/models"), "Ollama address normalization");
        check(LocalAiCatalog.ModelsUri("http://[::1]:1234/v1/chat/completions").AbsolutePath == "/v1/models", "IPv6 and full chat endpoint normalization");
        check(LocalAiCatalog.ModelsUri("https://192.168.21.10:1234/v1").Port == 1234, "private LAN server preserves port and TLS");
        foreach (var bad in new[] { "https://example.com/v1", "http://public.invalid/v1", "http://127.0.0.1:1234/v1?x=a", "http://example.org@127.0.0.1:1234/v1", "http://127.0.0.1:1234/unrelated", "file:///etc/passwd" })
        {
            try { _ = LocalAiCatalog.ModelsUri(bad); check(false, "unsafe or malformed address rejected"); }
            catch (HermesException) { check(true, "unsafe or malformed address rejected"); }
        }
        int requests = 0;
        await using var fixture = new LoopbackHttp((request, stream, ct) =>
        {
            var n = Interlocked.Increment(ref requests);
            check(request.Path == "/v1/models", "catalog requests only the configured local models route");
            check(request.Headers.GetValueOrDefault("Authorization") == (n == 1 ? null : "Bearer local-fixture-key"), "catalog does not send an unintended token");
            var json = "{\"data\":[{\"id\":\"qwen-fixture\"},{\"id\":\"qwen-fixture\"},null,{\"id\":42},{\"id\":\"other\"}]}";
            return LoopbackHttp.Reply(stream, 200, "application/json", json, ct);
        });
        var endpoint = fixture.BaseUri.AbsoluteUri;
        var models = await LocalAiCatalog.ReadModelsAsync(endpoint, "");
        check(models.SequenceEqual(new[] { "other", "qwen-fixture" }), "catalog handles duplicate and malformed model rows");
        models = await LocalAiCatalog.ReadModelsAsync(endpoint, "local-fixture-key");
        check(requests == 2 && models.Count == 2, "catalog fetches actual loopback server responses");
        try { _ = await LocalAiCatalog.ReadModelsAsync("http://192.168.21.10:1234/v1", "token"); check(false, "HTTP LAN token blocked"); }
        catch (HermesException) { check(true, "HTTP LAN token blocked"); }
    }
}
