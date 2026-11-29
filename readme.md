# App Internet Blocker

A lightweight, native Windows 11 desktop utility that lets you toggle internet access for any running or manually added application using Windows Defender Firewall.

## Features

- **Per-App Internet Toggles:** Instantly block or allow outbound and inbound network traffic for individual `.exe` files.
- **Live Connection Indicators:** Shows a green/red status dot next to each app as well as your device's live internet connection state.
- **Add Any App by Path:** Paste any `.exe` path directly into the search bar (quotes are stripped automatically) to add and block apps that aren't currently running.
- **Quick Filters:** Search by app name or path, toggle background processes on/off, or switch between **Show blocked** and **Show all**.
- **Right-Click Context Menu:** Right-click any app in the list to jump straight to its executable in File Explorer.
- **One-Click Reset:** Use **Allow All** to cleanly remove every firewall rule created by the app.
- **Native Windows 11 Look:** Uses Windows 11 Mica transparency and dark mode so it blends in with built-in system apps.
- **Local & Zero Bloat:** No background services, no telemetry, and no third-party dependencies.

## How It Works

App Internet Blocker manages inbound and outbound block rules through the built-in Windows Defender Firewall COM API (`HNetCfg.FwPolicy2`). All rules are prefixed with `AppInternetBlocker_` so the app only modifies its own rules and never touches existing Windows firewall entries. Because modifying firewall rules requires elevated permissions, the app requests Administrator access on launch.

## Requirements

- Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build from source)

## Build

```powershell
# Dev build
dotnet build

# Standalone single-file executable
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true