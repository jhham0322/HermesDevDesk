using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Hermes.Desktop;

public partial class MainWindow
{
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int bytes);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);

    internal async Task RunWindowFrameChecks(string directory)
    {
        var results = new List<string>();
        void Check(bool condition, string text) { if (!condition) throw new IOException(text); results.Add(text); }
        var backdrop = new Window { Width=Width+60, Height=Height+60, Top=Top-30, Left=Left-30,
            WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize, Background=Brushes.White,
            ShowInTaskbar=false, ShowActivated=false, Title="Hermes window frame white test backdrop" };
        var focus = new Window { Width=120, Height=58, Top=Top+66, Left=Left+26,
            ShowInTaskbar=false, Owner=this, Background=Brushes.White, Title="Hermes frame focus fixture" };
        async Task Layout()
        {
            await Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
            UpdateLayout();
        }
        async Task AwaitFocus(Window expected)
        {
            expected.Activate();
            for (var i=0; i<24 && !expected.IsActive; i++) { await Task.Delay(40); await Layout(); }
            Check(expected.IsActive, "Real HWND keyboard activation switched to " + expected.Title);
        }
        Color Edge() => ((SolidColorBrush)WindowFrame.BorderBrush).Color;
        Color Shade(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        int HitTest(Point point)
        {
            var screen = PointToScreen(point);
            var packed = ((ushort)(int)screen.Y << 16) | (ushort)(int)screen.X;
            return SendMessage(new WindowInteropHelper(this).Handle, 0x84, IntPtr.Zero, new IntPtr(packed)).ToInt32();
        }
        var dark = desk.State.Desktop.DarkTheme;
        bool composition = false, nativeFrame = false;
        try
        {
            WindowState=WindowState.Normal;
            desk.State.Desktop.DarkTheme=false; ApplyTheme();
            backdrop.Show();
            await AwaitFocus(this); await Layout();
            var chrome = WindowChrome.GetWindowChrome(this);
            Check(WindowFrame.BorderThickness==new Thickness(1) && Edge()==Shade("#90979F"), "Visible one-DIP active edge on white against white");
            Check(chrome is { UseAeroCaptionButtons:false } && chrome.GlassFrameThickness==new Thickness(1) &&
                chrome.ResizeBorderThickness==new Thickness(6) && chrome.CaptionHeight==46 &&
                MinWidth==900 && MinHeight==620 && ResizeMode==ResizeMode.CanResize,
                "Native glass shadow requested without competing caption buttons, changed resize bounds or lost min size");
            Check(HitTest(new Point(2,ActualHeight*0.5))==10 && HitTest(new Point(ActualWidth*0.5,ActualHeight-2))==15,
                "Actual left and bottom HWND hit tests remain resizable");
            Check(WindowChrome.GetIsHitTestVisibleInChrome(TitleBar), "Title strip retains its WPF input routing");
            try
            {
                composition = DwmIsCompositionEnabled(out var enabled)==0 && enabled;
                nativeFrame = composition && DwmGetWindowAttribute(new WindowInteropHelper(this).Handle, 1, out var rendering, 4)==0 && rendering!=0;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            focus.Show();
            await AwaitFocus(focus); await Layout();
            Check(!IsActive && Edge()==Shade("#AAB1B8"), "Inactive edge stays visible on white");
            focus.Hide();
            await AwaitFocus(this);
            desk.State.Desktop.DarkTheme=true; ApplyTheme(); await Layout();
            Check(Edge()==Shade("#797F86") && WindowFrame.BorderThickness==new Thickness(1), "Dark active edge uses dark palette");
            focus.Show();
            await AwaitFocus(focus); await Layout();
            Check(!IsActive && Edge()==Shade("#5D636B"), "Dark inactive edge uses dark palette");
            focus.Hide(); await AwaitFocus(this);
            Maximize_Click(this,new RoutedEventArgs()); await Layout();
            Check(WindowState==WindowState.Maximized && WindowFrame.BorderThickness==new Thickness(0) &&
                chrome!.GlassFrameThickness==new Thickness(0), "Maximized mode has no frame allocation or glass margin");
            Maximize_Click(this,new RoutedEventArgs()); await Layout();
            Check(WindowState==WindowState.Normal && WindowFrame.BorderThickness==new Thickness(1) &&
                chrome!.GlassFrameThickness==new Thickness(1), "Normal frame and native composition request are restored");
            File.WriteAllText(Path.Combine(directory,"window-frame-pass.json"),JsonSerializer.Serialize(new
            { checks=results, whiteBackdrop=true, composition, nativeFrame, nativeShadowPixelsMeasured=false, systemSettingsChanged=false },
                new JsonSerializerOptions { WriteIndented=true }));
        }
        finally { focus.Close(); backdrop.Close(); WindowState=WindowState.Normal; desk.State.Desktop.DarkTheme=dark; ApplyTheme(); }
    }
}
