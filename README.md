# DesktopDashboard

A dark, minimal Windows desktop dashboard with a clock, tasks, weather, Gmail (optional), projects, a focus timer, notes, quick links, a finance hub and a music player.

![Dashboard preview](docs/preview.png)

## Install (for users)

1. Download **DesktopDashboard-Setup.exe** from the [Releases](../../releases) page.
2. Run it. Enter your name and confirm your location. Setup detects it automatically; if you use a VPN, search for your city to correct it.
3. Optional: tick **Set up the Gmail inbox widget** and pick your `credentials.json` (see below).
4. Click **Install**. The dashboard is installed to `%LOCALAPPDATA%\Programs\DesktopDashboard`, starts with Windows if you chose that, and opens when setup finishes.

No administrator rights and no extra software are needed.

### Gmail setup (optional)

Each person needs their own Google credentials:

1. Go to the [Google Cloud Console](https://console.cloud.google.com/) and create a project.
2. **APIs & Services → Library**: enable the **Gmail API**.
3. **APIs & Services → OAuth consent screen**: choose **External**, fill in the name and your email, and add your own Google account under **Test users**.
4. **APIs & Services → Credentials → Create credentials → OAuth client ID**: choose **Desktop app**, then **Download JSON**. Keep this file as `credentials.json`.
5. Select that file in the Gmail step of the installer, or copy it into the install folder later and restart the dashboard. The first launch opens your browser to sign in (read-only access).

While the OAuth app is in "Testing" status, Google asks you to sign in again about every 7 days. Deleting the `GmailToken` folder in the install folder forces a fresh sign-in.

## Build the installer (for maintainers)

Requirements: Windows, [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
.\build-installer.ps1
```

This publishes `DesktopDashboard/`, embeds it into `Installer/`, and writes `dist\DesktopDashboard-Setup.exe`. Upload that file to a GitHub Release rather than committing it to the repository.

## Repository layout

| Path | Purpose |
|---|---|
| `DesktopDashboard/` | The dashboard application (WPF) |
| `Installer/` | The setup wizard that installs and configures the dashboard |
| `build-installer.ps1` | Builds the single-file installer |

## Privacy and security

- Your data stays on your computer.
- Location is used only for weather and is looked up from your internet address when you run setup. You can edit it at any time in `settings.json`.
- Gmail access is read-only. The sign-in token stays local.
- Never commit `credentials.json`, `settings.json`, `GmailToken/` or `dashboard_data.json`. They are git-ignored.

## License

[MIT](LICENSE)
