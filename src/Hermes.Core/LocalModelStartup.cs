using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Hermes.Core;

// Only the user's local settings screen creates this opt-in. It is never included in model exports.
public sealed record OllamaLaunchProfile(string Executable, string Sha256, string? ModelsDirectory)
{
    public static OllamaLaunchProfile Approve(string executable, string? modelsDirectory)
    {
        var path = ValidateLocalPath(executable, "ollama.exe", false);
        var models = string.IsNullOrWhiteSpace(modelsDirectory) ? null : ValidateLocalPath(modelsDirectory, null, true);
        using var file = File.OpenRead(path);
        return new(path, Convert.ToHexString(SHA256.HashData(file)), models);
    }

    internal static string ValidateLocalPath(string input, string? exactName, bool directory)
    {
        if (!Path.IsPathFullyQualified(input) || input.StartsWith(@"\\", StringComparison.Ordinal) || input.StartsWith("//", StringComparison.Ordinal))
            throw new HermesException("이 PC의 고정 드라이브에서 실행 파일 또는 모델 폴더를 선택하세요.");
        var path = Path.GetFullPath(input);
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed || path[2..].Contains(':') ||
            (directory ? !Directory.Exists(path) : !File.Exists(path) || !Path.GetFileName(path).Equals(exactName, StringComparison.OrdinalIgnoreCase)))
            throw new HermesException(directory ? "기존 로컬 모델 폴더를 선택하세요." : "설치된 Ollama의 ollama.exe를 직접 선택하세요.");
        Safety.RejectReparseAncestors(path);
        return path;
    }
}

internal sealed class LocalModelStartup
{
    private enum Readiness { Offline, Ready, WrongModel, OtherService, Unknown }
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> ByPort = new();
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) });
    private readonly Func<OllamaLaunchProfile, int, Process?> launch;
    private readonly TimeSpan startupTimeout;
    internal LocalModelStartup(Func<OllamaLaunchProfile, int, Process?>? fixture = null, TimeSpan? timeout = null)
    {
        launch = fixture ?? Launch;
        startupTimeout = timeout ?? TimeSpan.FromSeconds(35);
    }

    internal static Uri Validate(ProviderSettings settings)
    {
        var uri = settings.Validate();
        if (settings.Mode != ConnectionMode.CompanyApi || settings.Authentication != ProviderAuth.None || settings.Protocol is not (ProviderProtocol.GatewayChatCompletions or ProviderProtocol.GatewayAuto) ||
            uri.Scheme != "http" || !uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
            uri.AbsolutePath.TrimEnd('/') is not ("/v1" or "/v1/chat/completions"))
            throw new HermesException("Ollama 자동 시작은 http://127.0.0.1:포트/v1 주소, Chat Completions, 인증 없음에서만 사용할 수 있습니다.");
        return new Uri("http://127.0.0.1:" + uri.Port);
    }

    internal async Task EnsureAsync(ModelConnection? connection, CancellationToken cancellation)
    {
        if (connection?.LocalLauncher is not { } profile) return;
        var settings = connection.Settings;
        var server = Validate(settings);
        var model = settings.Deployment;
        var gate = ByPort.GetOrAdd(server.Port, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation);
        try
        {
            var state = await Probe(server, model, cancellation);
            if (state == Readiness.Ready) return;
            CheckUnavailable(state, model, server.Port);
            // Refusal alone is not enough. Some Windows setups time out on unused loopback ports.
            // An exclusive bind confirms the port is free without changing another listener.
            using var child = (state == Readiness.Offline || state == Readiness.Unknown) && CanBind(server.Port) ? launch(profile, server.Port) : null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(startupTimeout);
            try
            {
                while (true)
                {
                    await Task.Delay(350, deadline.Token);
                    state = await Probe(server, model, deadline.Token);
                    if (state == Readiness.Ready) return;
                    CheckUnavailable(state, model, server.Port);
                    if (child is { HasExited: true } && (state == Readiness.Offline || state == Readiness.Unknown))
                        throw new HermesException($"Ollama가 시작 직후 종료됐습니다. 127.0.0.1:{server.Port} 포트나 모델 폴더 설정을 확인하세요.");
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { throw new HermesException($"Ollama 127.0.0.1:{server.Port}에서 지정 모델 준비를 확인하지 못했습니다. 프로그램과 모델 폴더를 확인한 뒤 다시 보내세요."); }
        }
        finally { gate.Release(); }
    }

    private static bool CanBind(int port)
    {
        var socket = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        try { socket.Start(); return true; }
        catch (SocketException) { return false; }
        finally { socket.Stop(); }
    }
    private static void CheckUnavailable(Readiness readiness, string model, int port)
    {
        if (readiness == Readiness.WrongModel)
            throw new HermesException($"Ollama 127.0.0.1:{port}에 '{model}' 모델이 없습니다. 설정에 표시 이름이 아닌 서버 모델 ID(태그 포함)를 입력하세요. 자동으로 내려받지 않습니다.");
        if (readiness == Readiness.OtherService)
            throw new HermesException($"127.0.0.1:{port}의 기존 프로그램에서 Ollama 모델 목록을 확인할 수 없습니다. 다른 서비스를 끄지 않으니 연결 주소를 확인하세요.");
    }

    private static async Task<Readiness> Probe(Uri server, string model, CancellationToken cancellation)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        probe.CancelAfter(TimeSpan.FromSeconds(2));
        async Task<JsonDocument?> Get(string route)
        {
            using var result = await Http.GetAsync(new Uri(server, route), HttpCompletionOption.ResponseHeadersRead, probe.Token);
            if (!result.IsSuccessStatusCode || result.Content.Headers.ContentLength is > 262144) return null;
            await using var stream = await result.Content.ReadAsStreamAsync(probe.Token);
            using var buffer = new MemoryStream();
            var block = new byte[8192]; int count;
            while ((count = await stream.ReadAsync(block, probe.Token)) > 0)
            {
                if (buffer.Length + count > 262144) return null;
                buffer.Write(block, 0, count);
            }
            buffer.Position = 0; return await JsonDocument.ParseAsync(buffer, cancellationToken: probe.Token);
        }

        bool httpReached = false;
        try
        {
            using var ollama = await Get("/api/tags");
            httpReached = true;
            if (ollama == null || ollama.RootElement.ValueKind != JsonValueKind.Object || !ollama.RootElement.TryGetProperty("models", out var tags) || tags.ValueKind != JsonValueKind.Array)
                return Readiness.OtherService;
            if (!tags.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object && (x.Text("name") == model || x.Text("model") == model))) return Readiness.WrongModel;
            using var compatible = await Get("/v1/models");
            if (compatible == null || compatible.RootElement.ValueKind != JsonValueKind.Object || !compatible.RootElement.TryGetProperty("data", out var models) || models.ValueKind != JsonValueKind.Array)
                return Readiness.OtherService;
            return models.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object && x.Text("id") == model) ? Readiness.Ready : Readiness.WrongModel;
        }
        catch (HttpRequestException e) when (!httpReached && e.GetBaseException() is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) { return Readiness.Offline; }
        catch (HttpRequestException) { return Readiness.Unknown; }
        catch (IOException) { return Readiness.Unknown; }
        catch (JsonException) { return Readiness.OtherService; }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { return Readiness.Unknown; }
    }

    private static Process Launch(OllamaLaunchProfile profile, int port)
    {
        var path = OllamaLaunchProfile.ValidateLocalPath(profile.Executable, "ollama.exe", false);
        var directory = profile.ModelsDirectory is null ? null : OllamaLaunchProfile.ValidateLocalPath(profile.ModelsDirectory, null, true);
        // Lock the approved image against writes/replacement through process creation.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(profile.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new HermesException("승인한 ollama.exe가 달라졌습니다. 모델 설정에서 실행 파일을 다시 선택·저장하세요.");
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(path) ?? throw new IOException("Ollama directory missing")
        };
        info.ArgumentList.Add("serve");
        // Pass only OS/profile/runtime locations; no ambient API, SSH, GitHub or login credentials.
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SystemRoot", "windir", "SystemDrive",
            "USERPROFILE", "HOME", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "ProgramData",
            "ProgramFiles", "ProgramFiles(x86)", "CommonProgramFiles", "CommonProgramFiles(x86)",
            "OS", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "DOTNET_ROOT" };
        foreach (var k in info.Environment.Keys.Where(k => !allowed.Contains(k)).ToArray()) info.Environment.Remove(k);
        info.Environment["PATH"] = string.Join(Path.PathSeparator, Path.GetDirectoryName(path),
            Environment.GetFolderPath(Environment.SpecialFolder.System), Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        info.Environment["OLLAMA_HOST"] = "127.0.0.1:" + port;
        info.Environment["OLLAMA_KEEP_ALIVE"] = "2m";
        info.Environment["OLLAMA_MAX_LOADED_MODELS"] = "1";
        info.Environment["OLLAMA_NUM_PARALLEL"] = "1";
        info.Environment["OLLAMA_NO_CLOUD"] = "1";
        if (directory != null) info.Environment["OLLAMA_MODELS"] = directory;
        try { return Process.Start(info) ?? throw new IOException("Ollama process unavailable"); }
        catch (System.ComponentModel.Win32Exception) { throw new HermesException("Ollama 실행 파일을 시작할 수 없습니다. 설치 상태를 확인하거나 모델 설정에서 다시 선택하세요."); }
    }
}
