using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hermes.Core;

namespace Hermes.Desktop;

internal static partial class InlineChatImages
{
    private const int MaximumFileBytes = 12 * 1024 * 1024;
    private const long MaximumSourcePixels = 32_000_000;
    private const int PreviewLongSide = 640;

    // A standalone Markdown image, image link, or file path. Arbitrary prose and code fences
    // are never interpreted as output files, and only a completed agent card calls this.
    internal static Image? FromLine(string root, string line, int longSide = PreviewLongSide)
    {
        if (line.Length > 1024) return null;
        var target = line.Trim();
        var match = MarkdownImage().Match(target);
        var label = match.Success ? match.Groups["label"].Value.Trim() : "";
        if (match.Success) target = match.Groups["path"].Value.Trim();
        if (target.Length >= 2 && (target[0], target[^1]) is ('<','>') or ('`','`') or ('"','"'))
            target = target[1..^1];
        if (target.Length is < 1 or > 768 || target.Contains("://", StringComparison.Ordinal) ||
            target.StartsWith(@"\\", StringComparison.Ordinal) || target.StartsWith("//", StringComparison.Ordinal) ||
            target.Contains('?') || target.Contains('#') || target.Any(char.IsControl)) return null;

        BitmapImage? bitmap;
        try
        {
            var ext = Path.GetExtension(target).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp")) return null;
            root = Safety.ProjectRoot(root);
            if (new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed) return null;
            var relative = Path.IsPathFullyQualified(target) ? Path.GetRelativePath(root, target) : target;
            if (relative.Split('\\','/').Any(p => p == ".." || p.TrimEnd(' ', '.') != p && p != ".")) return null;
            var path = Safety.Resolve(root, relative);
            if (!File.Exists(path)) return null;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is < 12 or > MaximumFileBytes) return null;
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (!HasExpectedSignature(bytes, ext)) return null;

            using var metadata = new MemoryStream(bytes, writable: false);
            var frames = BitmapDecoder.Create(metadata, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames;
            if (frames.Count != 1) return null;
            var frame = frames[0];
            if (frame.PixelWidth < 1 || frame.PixelHeight < 1 ||
                (long)frame.PixelWidth * frame.PixelHeight > MaximumSourcePixels) return null;

            using var pixels = new MemoryStream(bytes, writable: false);
            bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = pixels;
            if (frame.PixelWidth >= frame.PixelHeight && frame.PixelWidth > longSide)
                bitmap.DecodePixelWidth = longSide;
            else if (frame.PixelHeight > longSide)
                bitmap.DecodePixelHeight = longSide;
            bitmap.EndInit();
            bitmap.Freeze();
            if (label.Length == 0) label = Path.GetFileName(path);
        }
        catch (Exception e) when (e is IOException or FileFormatException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        { return null; }

        var image = new Image { Source = bitmap, MaxWidth = longSide, MaxHeight = longSide,
            StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 10) };
        if (label.Length > 160) label = label[..160];
        AutomationProperties.SetName(image, label);
        image.ToolTip = label;
        return image;
    }

    internal static StackPanel WithViewer(Window owner, string root, string line, Image thumbnail)
    {
        var card = new StackPanel();
        card.Children.Add(thumbnail);
        var open = new Button { Content = "결과 크게 보기", HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetName(open, "이미지 크게 보기: " + AutomationProperties.GetName(thumbnail));
        open.Click += (_, _) => CreateViewer(owner, root, line).ShowDialog();
        card.Children.Add(open);
        return card;
    }

    internal static Window CreateViewer(Window owner, string root, string line)
    {
        // Read and validate again on click: a moved or changed file is never opened by the shell.
        var image = FromLine(root, line, 1600);
        var view = new DockPanel { Margin = new Thickness(16) };
        var close = new Button { Content = "닫기", IsCancel = true, MinWidth = 72,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(close, Dock.Bottom);
        view.Children.Add(close);
        if (image != null)
        {
            image.HorizontalAlignment = HorizontalAlignment.Center;
            image.VerticalAlignment = VerticalAlignment.Center;
            view.Children.Add(image);
        }
        else view.Children.Add(new TextBlock { Text = "이미지를 열 수 없습니다. 파일이 이동했거나 변경됐을 수 있어요.",
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        return new Window
        {
            Owner = owner, Title = image == null ? "이미지 결과" : AutomationProperties.GetName(image),
            Content = view, Width = 940, Height = 760, MinWidth = 300, MinHeight = 220,
            MaxWidth = SystemParameters.WorkArea.Width, MaxHeight = SystemParameters.WorkArea.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
    }

    private static bool HasExpectedSignature(ReadOnlySpan<byte> bytes, string extension) => extension switch
    {
        ".png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        ".jpg" or ".jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
        ".webp" => bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
        _ => false
    };

    [GeneratedRegex(@"^!?\[(?<label>[^\]]{0,200})\]\((?<path>[^\r\n]+)\)$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex MarkdownImage();
}