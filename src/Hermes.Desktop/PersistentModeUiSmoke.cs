using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using Hermes.Core;

namespace Hermes.Desktop;

public partial class MainWindow
{
    internal void RunPersistentModeUiSmoke(string data)
    {
        if (!PersistentWork.IsVisible || PersistentWork.IsChecked != false)
            throw new IOException("Persistent mode must be visible and off by default.");
        PersistentWork.IsChecked = true;
        PersistentWork.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (!new StateStore(data).Load().Desktop.PersistentWorkDefault)
            throw new IOException("Enabling persistent mode did not save its preference.");
        PersistentWork.IsChecked = false;
        PersistentWork.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (new StateStore(data).Load().Desktop.PersistentWorkDefault)
            throw new IOException("Disabling persistent mode did not save its preference.");
        File.WriteAllText(Path.Combine(data, "persistent-mode-ui-pass.txt"), "Visible, default off, toggle on/off persisted.");
    }
}