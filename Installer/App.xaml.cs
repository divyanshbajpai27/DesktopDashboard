using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace DesktopDashboard.Installer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            RunUninstall();
            Shutdown();
            return;
        }

        base.OnStartup(e);
        new MainWindow().Show();
    }

    private static void RunUninstall()
    {
        var result = MessageBox.Show(
            "Remove DesktopDashboard and its startup entry from your PC?",
            "Uninstall DesktopDashboard",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        // 1. Stop DesktopDashboard if it's running
        foreach (var proc in Process.GetProcessesByName("DesktopDashboard"))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
        }

        // 2. Remove Windows Startup entry (adjust key name if yours differs)
        using (var runKey = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
        {
            runKey?.DeleteValue("DesktopDashboard", throwOnMissingValue: false);
        }

        // 3. Remove from Windows "Installed Apps"
        Registry.CurrentUser.DeleteSubKeyTree(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopDashboard",
            throwOnMissingSubKey: false);

        // 4. Delete Start Menu / Desktop shortcuts if your installer creates them
        string startMenuShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            "DesktopDashboard.lnk");
        if (File.Exists(startMenuShortcut)) File.Delete(startMenuShortcut);

        // 5. Schedule self-deletion of the install folder after this process exits
        string? installDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/C timeout /t 2 /nobreak > NUL & rmdir /S /Q \"{installDir}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
    }
}