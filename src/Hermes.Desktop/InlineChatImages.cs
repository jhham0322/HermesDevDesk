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
    internal static Image? FromLine(string root, string line)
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
            if (frame.PixelWidth >= frame.PixelHeight && frame.PixelWidth > PreviewLongSide)
                bitmap.DecodePixelWidth = PreviewLongSide;
            else if (frame.PixelHeight > PreviewLongSide)
                bitmap.DecodePixelHeight = PreviewLongSide;
            bitmap.EndInit();
            bitmap.Freeze();
            if (label.Length == 0) label = Path.GetFileName(path);
        }
        catch (Exception e) when (e is IOException or FileFormatException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        { return null; }

        var image = new Image { Source = bitmap, MaxWidth = PreviewLongSide, MaxHeight = PreviewLongSide,
            StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 10) };
        if (label.Length > 160) label = label[..160];
        AutomationProperties.SetName(image, label);
        image.ToolTip = label;
        return image;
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