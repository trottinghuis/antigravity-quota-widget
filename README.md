# Antigravity Quota Widget

A lightweight, native desktop widget for **Windows** and **macOS (Beta)** that monitors your **Google Antigravity** model quota (5-hour and weekly limits for Gemini and Claude/GPT buckets) without consuming any AI credits.

## Features

- **Zero AI credits used:** Calls the official, documented `agy usage --json` CLI command — no prompts sent, no tokens consumed.
- **Zero console flashes:** On Windows, runs `agy.exe` (and any background child processes like its periodic auto-updater) on an isolated, invisible Win32 desktop (`CreateDesktopW` + `CreateProcessW`). On macOS, launches `agy` directly via `Foundation.Process` with null stdin/stderr.
- **Gentle, configurable refresh intervals:** Cycle between `Manual` / `5m` / `15m` / `30m` with a live countdown. Defaults to **`30m`** on startup (only remembers **`Manual`** if closed in Manual mode) to stay polite to Google's backend.
- **Live model labels:** Dynamically reads the active model list for each quota group directly from `agy usage --json` (with full model details on hover tooltip), so newly released models (such as Gemini Helium) appear automatically without needing a widget update.
- **Clean dark-mode UI:** Compact, resizable dark window with live color-coded progress bars (green / amber / red), human-readable reset countdowns, and an **Always on Top** pin toggle.
- **Remembers layout:** Persists window position, size, and Always-on-Top state automatically.
- **Single-file source, zero external dependencies:** Compiles natively with built-in OS toolchains (`.NET Framework 4.x` on Windows, Apple `swiftc` / AppKit on macOS).

---

## Windows (10 / 11, 64-bit)

### Prerequisites
- Windows 10 / 11 (64-bit) with built-in .NET Framework 4.x
- **Google Antigravity CLI (`agy.exe`)** installed and signed in (`%LOCALAPPDATA%\agy\bin\agy.exe` or on `PATH`)

### Option 1 — Download from Releases
1. Download `AntigravityQuotaWidget.exe` (and optionally `quota-widget.ico`) from the [Releases](https://github.com/trottinghuis/antigravity-quota-widget/releases) page into a folder of your choice.
2. Double-click `AntigravityQuotaWidget.exe` (and optionally pin it to your Windows taskbar).

### Option 2 — Build from Source (2 seconds)
```powershell
git clone https://github.com/trottinghuis/antigravity-quota-widget.git
cd antigravity-quota-widget
.\build.ps1 -SmokeTest
```
Then launch `.\AntigravityQuotaWidget.exe`.

---

## macOS (12+ Monterey or later) — *Beta*

> **Note:** The native macOS Swift/AppKit build is automatically compiled and self-tested on GitHub Actions (`macos-latest`), but has not yet been visually tested on a physical Mac by the author. Feedback and bug reports via [Issues](https://github.com/trottinghuis/antigravity-quota-widget/issues) or PRs are very welcome!

### Prerequisites
- macOS 12+ (Apple Silicon or Intel)
- **Google Antigravity CLI (`agy`)** installed and signed in
- Apple Command Line Tools (`xcode-select --install`, if not already installed)

### Recommended — Build & Run Locally (avoids macOS Gatekeeper warnings)
```bash
git clone https://github.com/trottinghuis/antigravity-quota-widget.git
cd antigravity-quota-widget
chmod +x macos/build.sh
./macos/build.sh --self-test
open macos/AntigravityQuotaWidget.app
```
Optionally drag `macos/AntigravityQuotaWidget.app` into your `/Applications` folder and pin it to your Dock.
- Shortcuts: `Cmd+R` refreshes immediately, `Cmd+T` toggles Always on Top, `Cmd+Q` quits.
- Settings are stored in `~/Library/Application Support/AntigravityQuotaWidget/widget-state.json`.

### Alternative — Prebuilt Download from Releases / GitHub Actions
The prebuilt `AntigravityQuotaWidget-macos.zip` is attached to [Releases](https://github.com/trottinghuis/antigravity-quota-widget/releases) (and latest CI artifacts are under the **Actions → Build macOS App** tab). *(Because it is unsigned, macOS Gatekeeper may require right-click → Open or `xattr -cr AntigravityQuotaWidget.app` on first launch; building locally with `./macos/build.sh` avoids this completely.)*

---

## Privacy & Terms of Service Compliance

This widget is strictly a local UI wrapper around Google's official, unmodified `agy usage --json` CLI subcommand. It does **not** extract or reuse OAuth tokens, does **not** call undocumented endpoints, and does **not** send any data to third-party servers.

## License

[MIT](LICENSE)
