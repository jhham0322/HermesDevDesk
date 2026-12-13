using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private static readonly Uri DotHome = new("https://chatgpt.com/dots");
    private Action<Uri> openDotInBrowser = static uri =>
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();

    private void OpenDot_Click(object sender, RoutedEventArgs e)
    {
        try { openDotInBrowser(DotHome); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, "기본 브라우저를 열지 못했습니다. 브라우저에서 chatgpt.com/dots를 여세요.",
                "내 Dot 열기", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    internal void RunDotEntryCheck(string data)
    {
        var targets = new List<Uri>();
        openDotInBrowser = targets.Add;
        if (!OpenDotButton.IsEnabled || !OpenDotButton.IsVisible || targets.Count != 0)
            throw new InvalidOperationException("Dot entry must be visible and must not launch automatically.");
        OpenDotButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (targets.Count != 1 || targets[0].AbsoluteUri != "https://chatgpt.com/dots")
            throw new InvalidOperationException("Button must open only the official Dot page without account or project data.");
        File.WriteAllText(Path.Combine(data, "dot-entry-pass.txt"), targets[0].AbsoluteUri);
    }
}
