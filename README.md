# Antigravity Quota Widget

A lightweight, native Windows WPF desktop widget that monitors your **Google Antigravity** model quota (5-hour and weekly limits for Gemini and Claude/GPT buckets) without consuming any AI credits.

## Features

- **Zero AI credits used:** Calls the official, documented `agy usage --json` CLI command — no prompts sent, no tokens consumed.
- **Zero console flashes:** Runs `agy.exe` (and any background child processes it spawns, such as its periodic auto-updater) on an isolated, invisible Win32 desktop (`CreateDesktopW` + `CreateProcessW`), preventing black `conhost.exe` window flashes on your screen.
- **Gentle, configurable refresh intervals:** Cycle between `Manual` / `5m` / `15m` / `30m` with a live countdown. Defaults to **`30m`** on startup (only remembers **`Manual`** if closed in Manual mode) to stay polite to Google's backend.
- **Clean dark-mode UI:** Borderless, resizable WPF window with live color-coded progress bars (green / amber / red), human-readable reset countdowns, and an **Always on Top** pin toggle.
- **Remembers layout:** Persists window position, size, and Always-on-Top state in a local `widget-state.json` next to the executable.
- **Single-file build, zero dependencies:** Compiles directly with the built-in Windows `.NET Framework 4.x` C# compiler (`csc.exe`) — no Visual Studio or .NET SDK needed.

## Prerequisites

- **Windows 10 / 11 (64-bit)** with .NET Framework 4.x (included with Windows)
- **Google Antigravity CLI (`agy.exe`)** installed and signed in (`%LOCALAPPDATA%\agy\bin\agy.exe` or on `PATH`)

## Quick Start

### Option 1 — Download from Releases
1. Download `AntigravityQuotaWidget.exe` (and optionally `quota-widget.ico`) from the [Releases](https://github.com/trottinghuis/antigravity-quota-widget/releases) page into a folder of your choice.
2. Double-click `AntigravityQuotaWidget.exe` (and optionally pin it to your Windows taskbar).

### Option 2 — Build from Source (2 seconds)
Clone the repository and run the included PowerShell build script:

```powershell
git clone https://github.com/trottinghuis/antigravity-quota-widget.git
cd antigravity-quota-widget
.\build.ps1 -SmokeTest
```

Then launch `.\AntigravityQuotaWidget.exe`.

## Privacy & Terms of Service Compliance

This widget is strictly a local UI wrapper around Google's official, unmodified `agy usage --json` CLI subcommand. It does **not** extract or reuse OAuth tokens, does **not** call undocumented endpoints, and does **not** send any data to third-party servers.

## License

[MIT](LICENSE)
