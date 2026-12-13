using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private void ImageForChat_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentProject is not { } project || CurrentTask is not { } chat)
        {
            MessageBox.Show(this, "이미지를 첨부할 프로젝트 채팅을 먼저 열어 주세요.");
            return;
        }
        new OpenAiImageApiWindow(desk.DataDirectory, attachToChat: png => AttachProviderImage(project, chat, png))
            { Owner = this }.ShowDialog();
    }

    internal (ProjectEntry, WorkItem, WorkItem) NewImageSmokeChats(string root)
    {
        var project = desk.Register(root);
        return (project, desk.NewTask(project, "Image attachment fixture"), desk.NewTask(project, "Other chat fixture"));
    }

    internal void AttachProviderImage(ProjectEntry project, WorkItem chat, byte[] png)
    {
        if (chat.ProjectId != project.Id || !desk.State.Tasks.Contains(chat) || png.Length is < 24 or > 12 * 1024 * 1024 ||
            !png.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }))
            throw new InvalidDataException();
        using var stream = new MemoryStream(png, writable: false);
        var frames = new PngBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames;
        if (frames.Count != 1 || frames[0].PixelWidth < 1 || frames[0].PixelHeight < 1 ||
            (long)frames[0].PixelWidth * frames[0].PixelHeight > 32_000_000)
            throw new InvalidDataException();
        var id = Guid.NewGuid().ToString("N");
        var file = $"hermes-image-{id}.png";
        var root = Safety.ProjectRoot(project.Root);
        if (new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed) throw new InvalidDataException();
        var path = Safety.Resolve(root, file);
        using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            target.Write(png);
        var content = $"![OpenAI 생성 이미지]({file})";
        if (InlineChatImages.FromLine(root, content) is null) throw new InvalidDataException();
        ChatMessages.Complete(chat, "provider-image-" + id, content, finalAnswer: true);
        desk.Save();
        if (ReferenceEquals(CurrentTask, chat)) RenderTask();
    }
}
