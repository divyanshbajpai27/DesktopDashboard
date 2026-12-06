using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DesktopDashboard.Installer;

public partial class MainWindow : Window
{
    private string? _credentialsPath;

    public MainWindow()
    {
        InitializeComponent();
    }

    // ------------------------------------------------------------------ location

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        NameBox.Text = Environment.UserName;
        await DetectAsync();
    }

    private async void OnRedetectClick(object sender, RoutedEventArgs e) => await DetectAsync();

    /// <summary>
    /// Looks up the approximate location from the internet connection (city level).
    /// A VPN makes this show the VPN server's location, which is why the user can correct it.
    /// </summary>
    private async Task DetectAsync()
    {
        RedetectBtn.IsEnabled = false;
        StatusText.Text = "Detecting your location…";
        try
        {
            DetectedLocation? loc = await LocationService.DetectByIpAsync();
            if (loc == null)
            {
                StatusText.Text = "Could not detect your location. Search for your city below.";
                return;
            }

            CityBox.Text = string.IsNullOrWhiteSpace(loc.City) ? loc.Region : loc.City;
            LatBox.Text = loc.Latitude.ToString("0.0000", CultureInfo.InvariantCulture);
            LonBox.Text = loc.Longitude.ToString("0.0000", CultureInfo.InvariantCulture);
            StatusText.Text = $"Detected {CityBox.Text}, {loc.Country} from your internet connection. " +
                              "Using a VPN? Search for your city below to correct it.";
        }
        catch
        {
            StatusText.Text = "Location lookup failed (offline?). Search for your city below, or type coordinates.";
        }
        finally
        {
            RedetectBtn.IsEnabled = true;
        }
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        string query = CityBox.Text.Trim();
        if (query.Length < 2)
        {
            StatusText.Text = "Type at least 2 letters of your city.";
            return;
        }

        SearchBtn.IsEnabled = false;
        try
        {
            var results = await LocationService.SearchCityAsync(query);
            ResultsList.ItemsSource = results;
            ResultsList.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (results.Count == 0)
                StatusText.Text = "No matching places found. Try another spelling, or type coordinates directly.";
            else
                StatusText.Text = "Pick your city from the list.";
        }
        catch
        {
            StatusText.Text = "Search failed. Check your internet connection, or type coordinates directly.";
        }
        finally
        {
            SearchBtn.IsEnabled = true;
        }
    }

    private void OnResultPicked(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is not GeoResult result) return;

        CityBox.Text = result.Name;
        LatBox.Text = result.Latitude.ToString("0.0000", CultureInfo.InvariantCulture);
        LonBox.Text = result.Longitude.ToString("0.0000", CultureInfo.InvariantCulture);
        StatusText.Text = $"Location set to {result.Display}.";

        ResultsList.SelectedItem = null;
        ResultsList.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ gmail (optional)

    private void OnGmailToggled(object sender, RoutedEventArgs e)
    {
        GmailPanel.Visibility = GmailCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPickCredentialsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select credentials.json",
            Filter = "JSON files (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) == true)
        {
            _credentialsPath = dialog.FileName;
            CredText.Text = System.IO.Path.GetFileName(dialog.FileName);
        }
    }

    // ------------------------------------------------------------------ install

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            Warn("Please enter your name.");
            return;
        }

        if (!TryParseCoordinate(LatBox.Text, 90, out double lat) || !TryParseCoordinate(LonBox.Text, 180, out double lon))
        {
            Warn("Latitude must be between -90 and 90, and longitude between -180 and 180.\nUse the Detect or Search buttons to fill them in.");
            return;
        }

        bool useGmail = GmailCheck.IsChecked == true;
        if (useGmail && _credentialsPath == null)
        {
            Warn("Choose your credentials.json file, or untick the Gmail option.");
            return;
        }

        var options = new InstallOptions
        {
            UserName = name,
            Place = CityBox.Text.Trim(),
            Latitude = lat,
            Longitude = lon,
            CredentialsPath = useGmail ? _credentialsPath : null,
            AddToStartup = StartupCheck.IsChecked == true,
            LaunchAfter = LaunchCheck.IsChecked == true
        };

        SetBusy(true);
        var progress = new Progress<InstallStep>(step =>
        {
            InstallProgress.Value = step.Percent;
            InstallMsg.Text = step.Message;
        });

        try
        {
            string exePath = await Task.Run(() => InstallService.InstallAsync(options, progress));

            string? installDir = System.IO.Path.GetDirectoryName(exePath);
            if (!string.IsNullOrEmpty(installDir))
            {
                RegisterUninstaller(installDir);
            }

            if (options.LaunchAfter)
            {
                Process.Start(new ProcessStartInfo(exePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = installDir
                });
            }
            Close();
        }
        catch (Exception ex)
        {
            Warn("Installation failed:\n" + ex.Message);
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        InstallBtn.IsEnabled = !busy;
        InstallProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        InstallMsg.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy) InstallProgress.Value = 0;
    }

    private static bool TryParseCoordinate(string text, double limit, out double value)
    {
        return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               && value >= -limit && value <= limit;
    }

    private void Warn(string message)
    {
        MessageBox.Show(this, message, "DesktopDashboard Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static void RegisterUninstaller(string installDir)
    {
        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(currentExe)) return;

        string uninstallerPath = System.IO.Path.Combine(installDir, "Uninstall.exe");

        if (!string.Equals(currentExe, uninstallerPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(currentExe, uninstallerPath, overwrite: true);
        }

        using var key = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopDashboard");

        key.SetValue("DisplayName", "DesktopDashboard");
        key.SetValue("DisplayVersion", "1.0.0");
        key.SetValue("Publisher", "DesktopDashboard");
        key.SetValue("DisplayIcon", uninstallerPath);
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }
}
