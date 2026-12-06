using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopDashboard.Installer;

public sealed record DetectedLocation(string City, string Region, string Country, double Latitude, double Longitude);

public sealed record GeoResult(string Name, string Region, string Country, double Latitude, double Longitude)
{
    public string Display => string.Join(", ", new[] { Name, Region, Country }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public override string ToString() => Display;
}

/// <summary>
/// Free, keyless lookups. Detection is approximate (city level, based on the IP address).
/// Search uses Open-Meteo's geocoding API, which the dashboard also uses for weather.
/// </summary>
public static class LocationService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopDashboard-Setup/1.0");
        return client;
    }

    public static async Task<DetectedLocation?> DetectByIpAsync()
    {
        using JsonDocument json = await GetJsonAsync("https://ipapi.co/json/");
        JsonElement root = json.RootElement;

        if (root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.True)
            return null;

        if (!TryGetDouble(root, "latitude", out double lat) || !TryGetDouble(root, "longitude", out double lon))
            return null;

        return new DetectedLocation(GetString(root, "city"), GetString(root, "region"), GetString(root, "country_name"), lat, lon);
    }

    public static async Task<List<GeoResult>> SearchCityAsync(string name)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(name)
                     + "&count=8&language=en&format=json";

        using JsonDocument json = await GetJsonAsync(url);
        var results = new List<GeoResult>();

        if (!json.RootElement.TryGetProperty("results", out JsonElement items)) return results;

        foreach (JsonElement item in items.EnumerateArray())
        {
            if (!TryGetDouble(item, "latitude", out double lat) || !TryGetDouble(item, "longitude", out double lon))
                continue;

            results.Add(new GeoResult(GetString(item, "name"), GetString(item, "admin1"), GetString(item, "country"), lat, lon));
        }
        return results;
    }

    private static async Task<JsonDocument> GetJsonAsync(string url)
    {
        using HttpResponseMessage response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static string GetString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    }

    private static bool TryGetDouble(JsonElement element, string property, out double value)
    {
        value = 0;
        return element.TryGetProperty(property, out JsonElement v)
               && v.ValueKind == JsonValueKind.Number
               && v.TryGetDouble(out value);
    }
}
