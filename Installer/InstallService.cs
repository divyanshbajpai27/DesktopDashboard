using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopDashboard.Installer;

public sealed class InstallOptions
{
    public string UserName { get; init; } = "";
    public string Place { get; init; } = "";
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public string? CredentialsPath { get; init; }
    public bool AddToStartup { get; init; }
    public bool LaunchAfter { get; init; }
}

public readonly record struct InstallStep(int Percent, string Message);

/// <summary>
/// Installs DesktopDashboard into the current user's LocalAppData folder.
/// No administrator rights are needed, and the folder is user-writable, so the app can keep its data there.
/// </summary>
public static class InstallService
{
    private const string AppExeName = "DesktopDashboard.exe";
    private const string StartupShortcutName = "DesktopDashboard.lnk";

    public static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DesktopDashboard");

    public static async Task<string> InstallAsync(InstallOptions options, IProgress<InstallStep> progress)
    {
        string dir = InstallDir;

        progress.Report(new InstallStep(5, "Closing any running dashboard…"));
        StopRunningDashboard();

        progress.Report(new InstallStep(20, "Unpacking DesktopDashboard…"));
        string tempZip = Path.Combine(Path.GetTempPath(), "DesktopDashboard-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
                         ?? throw new InvalidOperationException("The installer payload is missing. Rebuild with build-installer.ps1."))
            await using (FileStream target = File.Create(tempZip))
            {
                await source.CopyToAsync(target);
            }

            progress.Report(new InstallStep(45, "Copying files to " + dir + "…"));
            Directory.CreateDirectory(dir);
            // Overwrites program files only. Existing data (dashboard_data.json, GmailToken, Slideshow) is left alone.
            ZipFile.ExtractToDirectory(tempZip, dir, overwriteFiles: true);
        }
        finally
        {
            try { File.Delete(tempZip); } catch { /* temp cleanup is best effort */ }
        }

        progress.Report(new InstallStep(65, "Saving your settings…"));
        WriteSettings(dir, options);

        if (!string.IsNullOrEmpty(options.CredentialsPath))
        {
            progress.Report(new InstallStep(75, "Adding Gmail credentials…"));
            File.Copy(options.CredentialsPath, Path.Combine(dir, "credentials.json"), overwrite: true);
        }

        progress.Report(new InstallStep(85, "Setting up start with Windows…"));
        string exePath = Path.Combine(dir, AppExeName);
        if (options.AddToStartup) CreateStartupShortcut(exePath);
        else RemoveStartupShortcut();

        progress.Report(new InstallStep(100, "Finished."));
        return exePath;
    }

    private static void WriteSettings(string dir, InstallOptions options)
    {
        var settings = new
        {
            UserName = options.UserName,
            WeatherPlace = options.Place,
            WeatherLatitude = options.Latitude,
            WeatherLongitude = options.Longitude
        };
        string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(dir, "settings.json"), json);
    }

    /// <summary>Closes a running copy so its files can be replaced. Only processes with this exact name are touched.</summary>
    private static void StopRunningDashboard()
    {
        foreach (Process process in Process.GetProcessesByName("DesktopDashboard"))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            catch
            {
                // Already closed, or no permission. The copy step will report a clear error if files are still locked.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static string StartupShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupShortcutName);

    private static void CreateStartupShortcut(string exePath)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return;

        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic link = shell.CreateShortcut(StartupShortcutPath);
        link.TargetPath = exePath;
        link.WorkingDirectory = Path.GetDirectoryName(exePath);
        link.Description = "DesktopDashboard";
        link.Save();
    }

    private static void RemoveStartupShortcut()
    {
        try { if (File.Exists(StartupShortcutPath)) File.Delete(StartupShortcutPath); } catch { }
    }
}
