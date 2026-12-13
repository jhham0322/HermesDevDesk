using System.Windows;
using System.Windows.Shell;

namespace Hermes.Desktop;

public partial class MainWindow
{
    private void InitializeWindowFrame()
    {
        // A narrow WindowChrome glass margin lets the DWM provide a native shadow.
        // Keep the existing custom caption and resize hit targets; don't use WPF effects.
        void ApplyChrome()
        {
            if (WindowChrome.GetWindowChrome(this) is { } chrome)
            {
                var margin = new Thickness(WindowState == WindowState.Normal ? 1 : 0);
                if (chrome.GlassFrameThickness != margin) chrome.GlassFrameThickness = margin;
            }
        }
        SourceInitialized += (_, _) => ApplyChrome();
        StateChanged += (_, _) => ApplyChrome();
    }
}
