using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Hermes.Core;

namespace Hermes.Desktop;

internal sealed class OpenAiImageApiWindow : Window
{
    private readonly ProtectedKeyStore store;
    private readonly Func<string, string, string, string, byte[]?, string?, Task<byte[]>> send;
    private readonly PasswordBox key = new() { Margin = new Thickness(0,4,0,4) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,8) };
    private readonly TextBox prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxLength = 8000 };
    private readonly ComboBox size = new() { ItemsSource = new[] { "1024x1024", "1536x1024", "1024x1536", "3840x2160" }, SelectedIndex = 0 };
    private readonly ComboBox quality = new() { ItemsSource = new[] { "medium", "high" }, SelectedIndex = 0 };
    private readonly Image preview = new() { MaxHeight = 310 };
    private readonly Button saveImage = new() { Content = "PNG 저장", IsEnabled = false };
    private string? originalPath;
    private byte[]? result;
    private bool busy;
    public OpenAiImageApiWindow(string directory, Func<string,string,string,string,byte[]?,string?,Task<byte[]>>? sender = null, Func<bool>? confirmForTest = null, Action<byte[]>? attachToChat = null)
    {
        store = new(Path.Combine(directory, "secrets", "openai-images"));
        send = sender ?? OpenAiImageRequest.SendAsync;
        Title = "OpenAI 이미지 API"; Width = 650; Height = 760; MinHeight = 500; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Application.Current.TryFindResource(typeof(Window)) as Style;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void Note(string value) => panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,5,0,5) });
        Button Add(string label, Action fn)
        {
            var button = new Button { Content = label }; panel.Children.Add(button); button.Click += (_,_) => fn(); return button;
        }
        Note("ChatGPT 로그인과 별도입니다. OpenAI 프로젝트 API 키는 이 Windows 사용자만 해독할 수 있도록 저장합니다. 채팅에 붙여넣지 마세요.");
        panel.Children.Add(key);
        Add("이미지 API 키 저장", () =>
        {
            try
            {
                string value = key.Password.Trim();
                if (!value.StartsWith("sk-", StringComparison.Ordinal) || value.Length < 16 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) throw new HermesException("OpenAI 프로젝트 API 키 형식을 확인하세요.");
                store.Save(value); status.Text = "키 저장 완료. API 호출은 하지 않았습니다.";
            }
            catch (Exception) { status.Text = "키를 저장하지 못했습니다. 키 형식과 Windows 저장 권한을 확인하세요."; }
            finally { key.Clear(); }
        });
        Add("저장한 이미지 API 키 지우기", () =>
        {
            if (MessageBox.Show(this,"이 PC에 저장한 이미지 API 키만 지울까요? OpenAI의 키는 폐기되지 않습니다.","키 지우기",MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            try { store.DeleteOwnKey(); status.Text = "이 PC에서 저장한 이미지 API 키를 지웠습니다."; }
            catch (Exception) { status.Text = "저장된 키를 지우지 못했습니다."; }
            finally { key.Clear(); }
        });
        status.Text = store.HasKey ? "이미지 API 키가 저장되어 있습니다." : "아직 이미지 API 키가 없습니다.";
        panel.Children.Add(status);
        Note("GPT-Image-2.6 Sunburst · 한 번에 한 장. 사진이나 지시문은 요청을 확인한 뒤에만 OpenAI에 전송됩니다.");
        panel.Children.Add(prompt);
        var refLabel = new TextBlock { Text = "원본 없음: 새 이미지 생성", TextWrapping = TextWrapping.Wrap }; panel.Children.Add(refLabel);
        Add("편집할 원본 선택 (선택 사항)", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "이미지|*.png;*.jpg;*.jpeg;*.webp", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) { originalPath = dialog.FileName; refLabel.Text = "편집 원본: " + Path.GetFileName(originalPath); }
        });
        Add("원본 선택 해제", () => { originalPath = null; refLabel.Text = "원본 없음: 새 이미지 생성"; });
        Note("출력 크기"); panel.Children.Add(size);
        Note("화질"); panel.Children.Add(quality);
        var run = Add("이미지 1장 요청…", () => { });
        run.Click += async (_,_) =>
        {
            if (busy) return;
            string instruction = prompt.Text.Trim(), dimensions = (string)size.SelectedItem, rendering = (string)quality.SelectedItem;
            string? file = originalPath;
            if (instruction.Length == 0 || !store.HasKey) { status.Text = "이미지 API 키를 저장하고 지시문을 입력하세요."; return; }
            var estimate = dimensions == "3840x2160" ? (rendering == "high" ? " 4K 출력 예상 $0.10, 입력 비용 별도." : " 4K 출력 예상 $0.086, 입력 비용 별도.") : "";
            if (!(confirmForTest?.Invoke() ?? (MessageBox.Show(this, "OpenAI API에 이미지 1장을 요청합니다. API 크레딧이 사용될 수 있습니다." + estimate + (file is null ? "" : " 선택한 원본 이미지를 OpenAI에 보냅니다."), "API 요청 확인", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes))) return;
            busy = true; run.IsEnabled = false; status.Text = "응답을 기다리는 중입니다. 자동 재시도는 하지 않습니다.";
            try
            {
                byte[]? original = file is null ? null : await ReadOriginalAsync(file);
                var png = await send(store.ReadOwnKey(), instruction, dimensions, rendering, original, file is null ? null : Path.GetExtension(file));
                using var stream = new MemoryStream(png, false);
                var bitmap = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                bitmap.Freeze(); preview.Source = bitmap; result = png; saveImage.IsEnabled = true; status.Text = "이미지 1장을 받았습니다.";
            }
            catch (HermesException ex) { status.Text = ex.Message; }
            catch (Exception) { status.Text = "이미지 요청 또는 표시를 완료하지 못했습니다. 재시도 전에 API 사용 내역을 확인하세요."; }
            finally { busy = false; run.IsEnabled = true; }
        };
        panel.Children.Add(preview); panel.Children.Add(saveImage);
        if (attachToChat is not null)
        {
            var attach = Add("채팅에 이미지 첨부", () =>
            {
                if (busy || result is not { } bytes) return;
                try { attachToChat(bytes); result = null; saveImage.IsEnabled = false; status.Text = "채팅에 PNG를 첨부했습니다."; }
                catch (Exception) { status.Text = "채팅에 PNG를 첨부하지 못했습니다. 프로젝트와 대화를 확인해 주세요."; }
            });
            attach.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsEnabled") { Source = saveImage });
        }
        saveImage.Click += (_,_) =>
        {
            if (result is not { } png) return;
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", FileName = "openai-image.png", OverwritePrompt = true };
            try { if (dialog.ShowDialog(this) == true) { File.WriteAllBytes(dialog.FileName,png); status.Text = "PNG를 저장했습니다."; } }
            catch (Exception) { status.Text = "PNG를 저장하지 못했습니다."; }
        };
        Closing += (_,e) => { if (busy) e.Cancel = true; };
        Closed += (_,_) => key.Clear();
    }
    internal static async Task RunSmokeAsync(string data, MainWindow main)
    {
        // Synthetic credentials and an in-process HTTP handler only. No network.
        const string fixtureKey = "sk-hermes-test-00000000";
        var pngEncoder = new PngBitmapEncoder();
        pngEncoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 0, 0, 255, 255 }, 4)));
        using var fixture = new MemoryStream(); pngEncoder.Save(fixture);
        var expected = fixture.ToArray();
        int requests = 0;
        bool allow = false;
        using var client = new HttpClient(new Stub(async (request, cancellation) =>
        {
            requests++;
            var body = await request.Content!.ReadAsStringAsync(cancellation);
            if (request.RequestUri!.Host != "api.openai.com" || request.Headers.Authorization?.Parameter != fixtureKey || body.Contains(fixtureKey) || !body.Contains("gpt-image-2.6-sunburst"))
                throw new InvalidOperationException("Invalid routing or secret leakage.");
            if (requests == 1 && (request.RequestUri.AbsolutePath != "/v1/images/generations" || !body.Contains("1024x1024"))) throw new InvalidOperationException("Generate request incorrect.");
            if (requests == 2 && (request.RequestUri.AbsolutePath != "/v1/images/edits" || !body.Contains("3840x2160") || !body.Contains("input.png"))) throw new InvalidOperationException("Edit request incorrect.");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = new[] { new { b64_json = Convert.ToBase64String(expected) } } }) };
        }));
        var projectRoot = Path.Combine(data, "image-chat-project");
        Directory.CreateDirectory(projectRoot);
        var (project, chat, other) = main.NewImageSmokeChats(projectRoot);
        var window = new OpenAiImageApiWindow(data, (k,p,s,q,o,e) => OpenAiImageRequest.SendAsync(client,k,p,s,q,o,e), () => allow, png => main.AttachProviderImage(project, chat, png));
        var panel = (StackPanel)((ScrollViewer)window.Content).Content;
        Button ButtonByLabel(string label) => panel.Children.OfType<Button>().Single(x => Equals(x.Content,label));
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Check(bool ok, string error) { if (!ok) throw new InvalidOperationException(error); }
        try
        {
            window.Show(); window.key.Password = fixtureKey;
            Click(ButtonByLabel("이미지 API 키 저장"));
            Check(window.store.HasKey && window.key.Password.Length == 0 && requests == 0, "Save triggered a request or did not clear the field.");
            Check(!new ProtectedKeyStore(Path.Combine(data, "secrets")).HasKey, "Image credential overwrote model credential.");
            var file = Path.Combine(data,"secrets","openai-images","provider-key.dpapi");
            Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(fixtureKey), "Credential stored in clear text.");
            window.prompt.Text = "Synthetic image fixture";
            Click(ButtonByLabel("이미지 1장 요청…"));
            Check(requests == 0, "Declining confirmation still sent the request.");
            allow = true;
            Click(ButtonByLabel("이미지 1장 요청…"));
            for (int i = 0; i < 100 && window.busy; i++) await Task.Delay(20);
            Check(requests == 1 && window.preview.Source is BitmapSource && window.saveImage.IsEnabled, "Accepted generation did not render.");
            Click(ButtonByLabel("채팅에 이미지 첨부"));
            Click(ButtonByLabel("채팅에 이미지 첨부"));
            var message = chat.Transcript.Single(e => e.Stage == "완료");
            Check(other.Transcript.Count == 0 && InlineChatImages.FromLine(projectRoot, message.Text) != null &&
                Directory.GetFiles(projectRoot, "*.png").Length == 1, "Verified PNG did not attach exactly once to its original chat.");
            var edited = await OpenAiImageRequest.SendAsync(client,window.store.ReadOwnKey(),"fixture edit","3840x2160","high",expected,".png");
            Check(edited.SequenceEqual(expected) && requests == 2, "Multipart edit test failed.");
            using var denied = new HttpClient(new Stub((_,_) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent(fixtureKey) })));
            try { await OpenAiImageRequest.SendAsync(denied,fixtureKey,"fixture","1024x1024","medium",null,null); throw new InvalidOperationException("HTTP authentication error was not handled."); }
            catch (HermesException ex) { Check(!ex.Message.Contains(fixtureKey), "Error echoed credentials."); }
            File.WriteAllText(Path.Combine(data,"image-api-smoke-passed.txt"),"DPAPI and separate storage; no requests on save or declined confirmation; JSON generation and multipart edit; PNG preview; safe HTTP authentication error. No real requests.");
        }
        finally { window.store.DeleteOwnKey(); if (!window.busy) window.Close(); }
    }
    private sealed class Stub(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request,cancellationToken);
    }
    private static async Task<byte[]> ReadOriginalAsync(string path)
    {
        Safety.RejectReparseAncestors(path);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 20_000_000) throw new HermesException("원본은 20MB 이하의 이미지여야 합니다.");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes);
        return bytes;
    }
}

internal static class OpenAiImageRequest
{
    private const string Model = "gpt-image-2.6-sunburst";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 68_000_000 };
    internal static async Task<byte[]> SendAsync(string key,string prompt,string size,string quality,byte[]? original,string? extension) =>
        await SendAsync(Client,key,prompt,size,quality,original,extension);
    internal static async Task<byte[]> SendAsync(HttpClient client,string key,string prompt,string size,string quality,byte[]? original,string? extension)
    {
        if (size is not ("1024x1024" or "1536x1024" or "1024x1536" or "3840x2160") || quality is not ("medium" or "high")) throw new HermesException("지원하는 크기와 화질을 선택하세요.");
        using var request = new HttpRequestMessage(HttpMethod.Post,original is null ? "https://api.openai.com/v1/images/generations" : "https://api.openai.com/v1/images/edits");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",key);
        if (original is null) request.Content = JsonContent.Create(new {model=Model,prompt,size,quality,n=1,output_format="png"});
        else
        {
            var mime = extension?.ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", _ => throw new HermesException("PNG, JPEG 또는 WebP 원본을 선택하세요.") };
            var part = new MultipartFormDataContent(); request.Content = part;
            void Field(string name, string value) => part.Add(new StringContent(value),name);
            Field("model",Model); Field("prompt",prompt); Field("size",size); Field("quality",quality); Field("n","1"); Field("output_format","png");
            var source = new ByteArrayContent(original); source.Headers.ContentType = new MediaTypeHeaderValue(mime);
            part.Add(source,"image","input"+extension);
        }
        using var response = await client.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new HermesException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "API 키 권한 또는 OpenAI 조직 인증을 확인하세요.",
            HttpStatusCode.TooManyRequests => "API 사용 한도 또는 크레딧 잔액을 확인하세요.",
            _ => "OpenAI 이미지 API가 요청을 완료하지 못했습니다. HTTP " + (int)response.StatusCode
        });
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        var data = json.RootElement.GetProperty("data");
        if(data.GetArrayLength()!=1) throw new HermesException("이미지 한 장을 받지 못했습니다.");
        var bytes = Convert.FromBase64String(data[0].GetProperty("b64_json").GetString() ?? "");
        if(bytes.Length < 24 || !bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})) throw new HermesException("API 응답에 올바른 PNG 이미지가 없습니다.");
        return bytes;
    }
}
