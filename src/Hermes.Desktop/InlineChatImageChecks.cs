using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal void RunInlineChatImageChecks(string data)
    {
        static void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException(name); }
        var root = Path.Combine(data, "image-project");
        var output = Path.Combine(root, "output");
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(Path.Combine(root, "secrets"));
        var pixels = Enumerable.Repeat((byte)174, 800 * 400 * 3).ToArray();
        var source = BitmapSource.Create(800, 400, 96, 96, PixelFormats.Bgr24, null, pixels, 800 * 3);
        var png = Path.Combine(output, "sample output.png");
        var jpg = Path.Combine(output, "sample.jpg");
        static void Encode(string path, BitmapSource image, BitmapEncoder encoder)
        {
            encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(path); encoder.Save(file);
        }
        Encode(png, source, new PngBitmapEncoder());
        Encode(jpg, source, new JpegBitmapEncoder());
        var webp = Path.Combine(output, "fixture.webp");
        File.WriteAllBytes(webp, Convert.FromBase64String("UklGRjoAAABXRUJQVlA4IC4AAADQAQCdASoMAAcAAUAmJaACdLoB+AADsAD++LUX/zNDPJR5cP/SbPE2eJs+AAAA"));
        var webpPreview = InlineChatImages.FromLine(root, webp);
        Check(webpPreview == null || webpPreview.Source is BitmapSource { PixelWidth: 12, PixelHeight: 7 }, "WebP decoded accurately when OS codec is available");
        File.Copy(png, Path.Combine(root, "secrets", "private.png"));
        File.Copy(png, Path.Combine(data, "outside.png"));
        File.Copy(jpg, Path.Combine(output, "spoof.png"));
        File.WriteAllBytes(Path.Combine(output, "corrupt.png"), [137,80,78,71,13,10,26,10,0,0,0,0]);

        const string markdown = "![생성된 이미지](<output/sample output.png>)";
        var thumbnail = InlineChatImages.FromLine(root, markdown);
        Check(thumbnail?.Source is BitmapSource { PixelWidth: 640, PixelHeight: 320 } &&
            AutomationProperties.GetName(thumbnail) == "생성된 이미지", "real PNG preview and alt text");
        Check(InlineChatImages.FromLine(root, jpg)?.Source is BitmapSource { PixelWidth: 640 }, "absolute project JPEG");
        Check(InlineChatImages.FromLine(root, "[이미지 파일](output/sample.jpg)") != null, "image link converted");
        foreach (var bad in new[] { "https://example.invalid/a.png", @"\\127.0.0.1\share\a.png",
            "../outside.png", Path.Combine(data, "outside.png"), "secrets/private.png",
            "output/spoof.png", "output/corrupt.png", "output/nonexistent.png", "output/sample.jpg:other.png" })
            Check(InlineChatImages.FromLine(root, bad) == null, "blocked " + bad);

        var project = desk.Register(root);
        var task = desk.NewTask(project, "Inline image fixture");
        task.Transcript.Add(new("사용자", markdown, DateTime.UtcNow));
        task.Transcript.Add(new("에이전트 스트림", markdown, DateTime.UtcNow));
        ChatMessages.Complete(task, "fixture-answer", markdown + "\n\n응답 본문", true);
        Refresh();
        Projects.SelectedItem = project;
        Refresh();
        Tasks.SelectedItem = task;
        RenderTask();
        static int CountImages(DependencyObject? element) => element switch
        {
            Image => 1, Panel pane => pane.Children.Cast<UIElement>().Sum(CountImages),
            Decorator decorator => CountImages(decorator.Child), _ => 0
        };
        Check(CountImages(MessageStack) == 1, "only originating final assistant card renders");
        var viewer = InlineChatImages.CreateViewer(this, root, markdown);
        Check(viewer.Content is DockPanel pane && pane.Children.OfType<Image>().Single().Source is BitmapSource
            { PixelWidth: 800, PixelHeight: 400 } && pane.Children.OfType<Button>().Single().IsCancel,
            "in-app viewer uses larger validated bitmap and Escape-close");
        viewer.Close();
        var invalidViewer = InlineChatImages.CreateViewer(this, root, "../outside.png");
        Check(CountImages(invalidViewer.Content as DependencyObject) == 0, "viewer still rejects outside paths");
        invalidViewer.Close();
        var other = desk.NewTask(project, "Other chat fixture");
        Refresh(); Tasks.SelectedItem = other; RenderTask();
        Check(CountImages(MessageStack) == 0, "no cross-chat preview");
        Check(CountImages(Markdown("```\n" + markdown + "\n```", root)) == 0, "fenced text stays code");
        File.WriteAllText(Path.Combine(data, "inline-chat-image-pass.txt"), "PNG/JPEG decoded; same chat only; remote, secret, outside and malformed inputs blocked. WebP: " + (webpPreview != null ? "decoded" : "OS codec unavailable"));
    }
}