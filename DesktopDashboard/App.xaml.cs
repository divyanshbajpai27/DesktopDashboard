using System;
using System.Threading;
using System.Windows;

namespace DesktopDashboard;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Only one dashboard at a time (a second copy would also fight over the desktop layer).
        _singleInstance = new Mutex(true, @"Local\DesktopDashboard.SingleInstance", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            Shutdown();
            return;
        }

        try
        {
            // When launched at logon the app starts before Explorer has built the taskbar.
            // Showing a window sized to the screen at that moment is what made the taskbar vanish.
            await DesktopPinner.WaitForShellAsync();
        }
        catch (Exception ex)
        {
            DesktopPinner.Log("WaitForShell failed: " + ex.Message);
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
