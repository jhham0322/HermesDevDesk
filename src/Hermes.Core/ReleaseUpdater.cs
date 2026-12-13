using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Hermes.Core;

/// <summary>Authenticated, stable Windows update transport for this repository only.</summary>
public sealed class ReleaseUpdater : IDisposable
{
    private const string Repository = "jhham0322/HermesDevDesk";
    // An owner-controlled offline public key must be reviewed and compiled into a
    // production build. No remote key, settings override, or key-on-first-use.
    private static readonly string ProductionPublisherPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA9di6CCosHuHPIoAT22EL
        P7tsrzl0WzBozwgQbJ9Ylq6I7FK7cGSE9Rn0j/L5fkqOUXG1MxilCxNpfCxn2Kiy
        zVpVR/AhAISO1g/+6ld6CssG3rePAT3gUsLUx+B3OzoJ59VKDvvUDG9F6RsHcvz2
        V9Bp5rgCjXbDrtLq7oz9ow0RrfqUs3jDbhd0hlzEOPH3wYAjH7/f2EYnpD2veMTs
        NLko5+r/EASGKwVjaohyVQSzsMF1OBaM084L0eix1ymKf1EvG3XhPI3ammM3UjG+
        aeNW7xyZSp9+XoELG8uW6nQYFviHPjaafcWMtxCy8k2UHGg8tRWwo2q4Dfuis1wT
        Y+y4NoOu7As0E4bbpFO9AswkM+63IqszN6XNc8bLjQaO0x3wD9XZzt4l0VhXxoqs
        XVSGQ0m15UOHhOwj3BndSx4VqbyqnUIUl+eazuyooJHOH4l212xXJVacgp3kvvlX
        kn14KB00LcrE6EcXEwcvwxh6eFJwSG5WDZOMaUotiPA9AgMBAAE=
        -----END PUBLIC KEY-----
        """;
    private static readonly Version TrustBridge = new(0, 8, 94);
    private static readonly string ProductionServerPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA8EjwAZVku1zWBVzWh5HQ
        T4fdlvjTaQdmBNF0bmyrsS6i5vbhxRpeB7zl+pb6vDdWrVzQnwkLYfmgprHGk6Cz
        FVHNaDO2r1hREulkGx890G9CEsSZrKEBjmcbV5mjnMHlo2ageRZH5ZLHX9o6K9Us
        p+zsc87AuTctfDmIku+MMN9DglOZFSrjdvsmdN28dL845FAvFFrSWJ1RrU5M+91D
        3OGbuqWoJ3zzkRyOXeMKA1sE48q9rEOc4TSq09UkqsZdIhTccVyqmcPOnRd02/7R
        WLKmANKkRSFCNRR6Wcnav1XTPOS+p3hhXFfZhLMjQIHVNm8seKZqbRFR3ePXFimX
        rYDfIjwUXC0YFqEEF6liPR6tQTXtHTFcrapxcn6bZ0Va2xa1tOXykLRFDGda2JLm
        UdQ/9z9CJ3zYZnIO9Jcmc6rTf/oR/KWRH+9Pp86Klw2JQjytd+zbwaQDyHbPKuw0
        yA/+wEsnJahk0/B3qsQ1gAEeLglvpjOBDmYPcZTJFhudAgMBAAE=
        -----END PUBLIC KEY-----
        """;
    private const long MaxInstallerBytes = 1L * 1024 * 1024 * 1024;
    private static readonly Uri Index = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly Uri Releases = new($"https://api.github.com/repos/{Repository}/releases?per_page=20");
    private readonly HttpClient http;
    private readonly RSA? serverPublisher;
    private readonly RSA? publisher;
    public bool HasPublisherPin => publisher != null;

    public sealed record Offer(Version Version, string AssetName, bool SignedAssetsPublished);
    public sealed record StagedUpdate(Version Version, string Path, string Sha256, long Bytes);

    public ReleaseUpdater() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false }, ProductionPublisherPublicKey, ProductionServerPublicKey) { }

    internal ReleaseUpdater(HttpMessageHandler handler, string? pinnedPublicKey, string? serverPublicKey = null)
    {
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HermesDevDesk-Update");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        try
        {
            if (!string.IsNullOrWhiteSpace(pinnedPublicKey)) publisher = PublicPin(pinnedPublicKey);
            if (serverPublicKey != null)
            {
                serverPublisher = PublicPin(serverPublicKey);
                if (publisher == null || publisher.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(serverPublisher.ExportSubjectPublicKeyInfo()))
                    throw new CryptographicException("Two distinct publisher pins are required for the bridge");
            }
        }
        catch { Dispose(); throw; }
    }

    private static RSA PublicPin(string pem)
    {
        if (!pem.Trim().StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
            throw new CryptographicException("Only a compiled public publisher key is permitted");
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(pem);
            if (key.KeySize < 3072) throw new CryptographicException("Publisher key too small");
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    public static bool EligibleForAutomaticInstall(bool pinnedPublisher, bool userOptIn, bool idle,
        bool installedInUserAppRoot, Version installed, Version? offered, Version? staged) =>
        pinnedPublisher && userOptIn && idle && installedInUserAppRoot && offered != null &&
        offered == staged && offered > installed;

    public static Uri ReleasePage(Version version) => new($"https://github.com/{Repository}/releases/tag/v{ExactVersion(version)}");
    internal static string AssetName(Version version) => $"HermesDevDesk-{ExactVersion(version)}-win-x64-Setup.exe";
    private static string ExactVersion(Version version) => version.Build >= 0 && version.Revision < 0
        ? version.ToString(3) : throw new IOException("Only stable numeric release versions are supported");
    internal static Version StableVersion(string value)
    {
        if (value.Length > 33 || !Regex.IsMatch(value, @"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)\z", RegexOptions.CultureInvariant) ||
            !Version.TryParse(value.TrimStart('v'), out var version) || version.Revision >= 0)
            throw new IOException("Invalid stable release version");
        return version;
    }
    private static Uri AssetUri(Version version, string name) => new($"https://github.com/{Repository}/releases/download/v{ExactVersion(version)}/{name}");

    public async Task<Offer?> CheckAsync(Version installed, CancellationToken ct)
    {
        // Legacy clients ask for /latest and know only the original key. Keep that
        // endpoint on v0.8.94. Never take a URL or a verification key from GitHub.
        if (installed < TrustBridge)
        {
            using var response = await Get(Index, false, ct);
            using var doc = JsonDocument.Parse(await SmallBody(response, 128_000, ct));
            var legacy = ParseOffer(doc.RootElement, installed);
            if (legacy?.Version > TrustBridge) throw new IOException("기존 버전용 업데이트 경로가 올바르지 않습니다.");
            return legacy;
        }
        using var list = await Get(Releases, false, ct);
        using var page = JsonDocument.Parse(await SmallBody(list, 1_048_576, ct));
        if (page.RootElement.ValueKind != JsonValueKind.Array || page.RootElement.GetArrayLength() > 20)
            throw new IOException("안정 릴리스 목록이 올바르지 않습니다.");
        Version? highest = null;
        JsonElement selected = default;
        var duplicates = false;
        foreach (var release in page.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || release.Property("draft")?.ValueKind != JsonValueKind.False ||
                release.Property("prerelease")?.ValueKind != JsonValueKind.False) continue;
            var tag = release.Text("tag_name");
            if (!tag.StartsWith('v')) continue;
            Version version;
            try { version = StableVersion(tag); } catch (IOException) { continue; }
            if (tag != "v" + ExactVersion(version) || version <= installed || version < highest) continue;
            duplicates = version == highest;
            highest = version;
            selected = release;
        }
        if (highest == null) return null;
        // Pick the version before examining its assets. A broken newest release
        // must never silently redirect users to an older signed installer.
        if (duplicates || ParseOffer(selected, installed) is not { SignedAssetsPublished: true } candidate)
            throw new IOException("최신 안정 버전의 설치 파일 또는 서명 구성이 올바르지 않습니다.");
        return candidate;
    }

    private static Offer? ParseOffer(JsonElement release, Version installed)
    {
        if (release.Property("draft")?.ValueKind != JsonValueKind.False ||
            release.Property("prerelease")?.ValueKind != JsonValueKind.False)
            return null;
        var version = StableVersion(release.Text("tag_name"));
        if (version <= installed) return null;
        var name = AssetName(version);
        if (release.Property("assets") is not { ValueKind: JsonValueKind.Array } assets) return null;
        var exact = assets.EnumerateArray().Where(a => a.Text("state") == "uploaded").ToArray();
        bool Published(string file) => exact.Count(a => a.Text("name") == file &&
            string.Equals(a.Text("browser_download_url"), AssetUri(version,file).AbsoluteUri, StringComparison.Ordinal)) == 1;
        if (!Published(name)) return null;
        return new(version, name, Published(name + ".manifest.json") && Published(name + ".manifest.sig"));
    }

    public async Task<StagedUpdate> DownloadVerifiedAsync(Offer offer, Version installed, string ownedCache, CancellationToken ct)
    {
        if (publisher == null || !offer.SignedAssetsPublished) throw new IOException("검증할 게시자 서명이 없어 자동 다운로드·설치를 하지 않습니다.");
        var name = AssetName(offer.Version);
        if (offer.Version <= installed || offer.AssetName != name) throw new IOException("요청한 업데이트 버전 또는 파일명이 올바르지 않습니다.");
        byte[] contents, signature;
        using (var r = await Get(AssetUri(offer.Version, name + ".manifest.json"), true, ct)) contents = await SmallBody(r, 16_384, ct);
        using (var r = await Get(AssetUri(offer.Version, name + ".manifest.sig"), true, ct)) signature = await SmallBody(r, 1024, ct);
        var signed = VerifyManifest(contents, signature, offer.Version);
        var root = Path.GetFullPath(ownedCache); Safety.RejectReparseAncestors(root);
        Directory.CreateDirectory(root); Safety.RejectReparseAncestors(root);
        var id = Guid.NewGuid().ToString("N");
        var destination = Path.Combine(root, id + "-" + name);
        var partial = destination + ".part";
        try
        {
            // Keep a fresh per-attempt handoff filename. The current pinned manifest, not the cache, determines trusted bytes.
            foreach (var cached in Directory.EnumerateFiles(root, "*-" + name, SearchOption.TopDirectoryOnly)
                .Where(p => Guid.TryParseExact(Path.GetFileName(p).Split('-')[0], "N", out _)).Take(12))
            {
                Safety.RejectReparseAncestors(cached);
                try
                {
                    await using var input = new FileStream(cached, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
                    if (input.Length != signed.Bytes) continue;
                    var hash = await SHA256.HashDataAsync(input, ct);
                    if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(signed.Sha256))) continue;
                    input.Position = 0;
                    await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
                        await input.CopyToAsync(output, ct);
                    ct.ThrowIfCancellationRequested(); Safety.RejectReparseAncestors(root);
                    File.Move(partial, destination);
                    return new(offer.Version, destination, signed.Sha256, signed.Bytes);
                }
                catch (IOException ex) when (!File.Exists(partial) && (ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) || ex is FileNotFoundException)) { }
            }
            using var response = await Get(AssetUri(offer.Version, name), true, ct);
            if (response.Content.Headers.ContentLength is long expected && expected != signed.Bytes)
                throw new IOException("설치 파일의 길이가 서명된 명세와 다릅니다.");
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[128 * 1024]; long total = 0;
                for (int read; (read = await input.ReadAsync(buffer, ct)) > 0;)
                {
                    total += read;
                    if (total > signed.Bytes) throw new IOException("설치 파일 크기 상한을 초과했습니다.");
                    hasher.AppendData(buffer.AsSpan(0, read)); await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                var digest = hasher.GetHashAndReset();
                if (total != signed.Bytes || !CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(signed.Sha256)))
                    throw new IOException("설치 파일의 해시 또는 길이가 서명된 명세와 다릅니다.");
            }
            ct.ThrowIfCancellationRequested(); Safety.RejectReparseAncestors(root);
            File.Move(partial, destination);
            return new(offer.Version, destination, signed.Sha256, signed.Bytes);
        }
        finally { if (File.Exists(partial)) { Safety.RejectReparseAncestors(root); File.Delete(partial); } }
    }

    internal (string Sha256, long Bytes) VerifyManifest(byte[] bytes, byte[] signature, Version expected)
    {
        bool Valid(RSA? pin) => pin != null && signature.Length == pin.KeySize / 8 &&
            pin.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        // Never accept a server signature for the compatibility anchor itself.
        if (!Valid(publisher) && !(expected > TrustBridge && Valid(serverPublisher)))
            throw new IOException("게시자 서명이 맞지 않아 설치 파일을 받지 않았습니다.");
        using var doc = JsonDocument.Parse(bytes);
        var m = doc.RootElement;
        if (m.ValueKind != JsonValueKind.Object || m.EnumerateObject().Select(p => p.Name).Distinct().Count() != m.EnumerateObject().Count() ||
            m.Text("purpose") != "HermesDevDesk stable installer v1" || m.Text("repository") != Repository ||
            StableVersion(m.Text("version")) != expected || m.Text("asset") != AssetName(expected) ||
            m.Property("bytes") is not { ValueKind: JsonValueKind.Number } size || !size.TryGetInt64(out var length) ||
            length < 1 || length > MaxInstallerBytes || !Regex.IsMatch(m.Text("sha256"), @"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
            throw new IOException("서명된 업데이트 명세의 대상, 버전 또는 해시가 올바르지 않습니다.");
        return (m.Text("sha256"), length);
    }

    private async Task<HttpResponseMessage> Get(Uri initial, bool allowAssetRedirect, CancellationToken ct)
    {
        var uri = initial;
        for (int hop = 0; hop <= 2; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var next = response.Headers.Location; response.Dispose();
                if (!allowAssetRedirect || next is not { IsAbsoluteUri: true } || next.Scheme != "https" || !next.IsDefaultPort ||
                    next.UserInfo.Length > 0 || next.Fragment.Length > 0 ||
                    next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com") ||
                    hop > 0 && next.IdnHost != uri.IdnHost)
                    throw new IOException("허용되지 않은 배포 주소로 이동하려는 요청을 차단했습니다.");
                uri = next; continue;
            }
            if (!response.IsSuccessStatusCode) { var code = response.StatusCode; response.Dispose(); throw new IOException($"배포 서버 응답 HTTP {(int)code}"); }
            return response;
        }
        throw new IOException("업데이트 다운로드의 이동 한도를 초과했습니다.");
    }

    private static async Task<byte[]> SmallBody(HttpResponseMessage response, int limit, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long expected && expected > limit) throw new IOException("업데이트 메타데이터 크기 상한을 초과했습니다.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct); using var result = new MemoryStream();
        var buffer = new byte[4096]; for (int read; (read = await stream.ReadAsync(buffer, ct)) > 0;)
        {
            if (result.Length + read > limit) throw new IOException("업데이트 메타데이터 크기 상한을 초과했습니다.");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }
    public void Dispose() { http.Dispose(); publisher?.Dispose(); serverPublisher?.Dispose(); }
}
