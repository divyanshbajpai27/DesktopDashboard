using System;
using System.IO;
using System.Text.Json;

namespace DesktopDashboard;

/// <summary>
/// Personal settings read from settings.json next to the executable.
/// Copy settings.example.json to settings.json and edit it. settings.json is git-ignored.
/// </summary>
public static class AppSettings
{
    private sealed class Data
    {
        public string UserName { get; set; } = "there";
        public double WeatherLatitude { get; set; } = 0;
        public double WeatherLongitude { get; set; } = 0;
        public string WeatherPlace { get; set; } = "";
    }

    private static readonly Data _data = Load();

    public static string UserName => string.IsNullOrWhiteSpace(_data.UserName) ? "there" : _data.UserName.Trim();
    public static double WeatherLatitude => _data.WeatherLatitude;
    public static double WeatherLongitude => _data.WeatherLongitude;
    public static string WeatherPlace => string.IsNullOrWhiteSpace(_data.WeatherPlace) ? "Weather" : _data.WeatherPlace;
    public static bool HasWeatherLocation => _data.WeatherLatitude != 0 || _data.WeatherLongitude != 0;

    private static Data Load()
    {
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
        try
        {
            if (File.Exists(path))
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                return JsonSerializer.Deserialize<Data>(File.ReadAllText(path), options) ?? new Data();
            }
        }
        catch (Exception ex)
        {
            DesktopPinner.Log("settings.json could not be read: " + ex.Message);
        }
        return new Data();
    }
}
