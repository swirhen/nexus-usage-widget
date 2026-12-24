# Nexus Usage Widget

English | [日本語](README.ja.md)

An unofficial Windows desktop companion that shows the Fireworks Nexus monthly plan usage as a circular gauge next to the Codex desktop composer.

![Circular usage widget](docs/images/circle-widget.png)

## Features

- Shows a circular monthly-usage gauge beside the Codex desktop input field only while the Codex window is active.
- Detects the composer with Windows UI Automation and follows window moves and resizes.
- Left-click the circular widget to toggle a detailed card with the usage bar, remaining percentage, reset time, billing period, and fetch time.
- Right-click the circular widget to refresh immediately.
- Renders a live circular graph on the taskbar app button and uses the static app icon in the notification area.
- Refreshes usage every 15 seconds and updates the widget, detail card, and taskbar icon together. The tray icon stays static.
- Uses colors sampled from the Nexus dark-mode UI.

![Detail card](docs/images/detail-card.png)

| Taskbar app button | Tray icon |
| --- | --- |
| ![Taskbar app button](docs/images/taskbar-app-icon.png) | ![Tray icon](docs/images/tray-icon.png) |

Hovering the taskbar button shows the detail card above the icon:

![Taskbar hover card](docs/images/taskbar-hover-card.png)

## Controls

| Target | Left click | Right click | Middle click |
| --- | --- | --- | --- |
| Circular widget | Show or hide the detail card | Refresh usage | — |
| Tray icon | Show or hide the circular widget | Open the menu: Show/Hide, Refresh, Exit | — |
| Taskbar app button | Toggle the circular widget and return focus to Codex | Close hides the widget and tray icon and leaves a static taskbar icon; click it to wake the app | — |
| Taskbar app button hover | Show the detail card above the icon | — | — |

The circular widget and detail card use `WS_EX_NOACTIVATE`, so clicking them does not take keyboard focus away from Codex.

## Requirements

- Windows 11
- .NET 9 SDK to build, or the .NET 9 Windows Desktop runtime to run the published app
- [Nexus CLI](https://docs.fireworks.ai/nexus) signed in with `nexus login`
- Codex desktop app installed from the OpenAI Codex Windows package

## Authentication and API

The widget is read-only and does not store API keys.

- The Fireworks API key is read at runtime from the Windows Credential Manager entry used by Nexus CLI: `fireworks-api-key.FireworksAI`.
- The account and user resource are read from `~/.nexus/minted-key.json` (`userName`).
- If that file is unavailable, set `NEXUS_USER_RESOURCE` to `accounts/<account>/users/<user>`.
- Usage is read from `GET https://api.fireworks.ai/v1/accounts/{account}/users/{user}/nexusPlanUsage`.
- The widget displays `monthly.usedPercent`, `monthly.startTime`, and `monthly.endTime`. It intentionally does not display the 5-hour or weekly limits.

## Build

```powershell
dotnet publish -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist
```

The published executable is `dist\NexusUsageWidget.exe`.

## Run

```powershell
# Start in the tray with the circular widget closed
.\dist\NexusUsageWidget.exe

# Start with the circular widget open (useful for testing)
.\dist\NexusUsageWidget.exe --open
```

To start automatically at sign-in, create a shortcut to `NexusUsageWidget.exe` in:

`%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup`

## Installer

Build the installer with Inno Setup 6:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist

& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\NexusUsageWidget.iss
```

The installer is written to `installer\Output\NexusUsageWidget-Setup-<version>.exe`.

The installer:

- installs per user into `%LOCALAPPDATA%\Programs\Nexus Usage Widget`
- creates a Start Menu shortcut
- optionally creates a desktop shortcut
- optionally registers the app to start at sign-in
- launches the app after installation so the running taskbar button and tray icon register immediately
- registers an uninstaller in Windows Settings

Windows 11 does not provide a supported way for installers to pin a third-party app to the taskbar. The app therefore registers its own running taskbar button and tray icon on startup. To keep a permanent pinned icon, right-click the running taskbar button and choose Pin to taskbar.

The executable embeds the Fireworks logo as its application icon, so the pinned taskbar icon uses the Fireworks logo instead of the generic blue Windows icon.

## Taskbar and tray notes

- The notification-area icon uses the static app icon and opens a right-click menu with Show/Hide, Refresh, and Exit.
- On first run the app marks its own Windows 11 notification icon as promoted so it appears on the taskbar instead of staying in the overflow.
- The taskbar app button belongs to a small host window named **Nexus Usage**.
- Hovering over the taskbar app button shows the detail card above the icon.
- Hover detection works on every monitor's taskbar, and the card is positioned on the same monitor as the hovered button.
- The detail card uses the target monitor's DPI: 546×525 physical pixels at 168 DPI and 390×375 at 120 DPI.
- The taskbar host uses DWM iconic-thumbnail handling and hides the Explorer XAML/Composition windows that Windows 11 shows for the native taskbar preview. Re-shows are suppressed while the card is visible, and the windows are hidden again when hovering ends or a mouse button is pressed. This only runs while the cursor is over the Nexus button and no mouse button is down.
- Choosing Close from the taskbar button context menu ends the visible widget and hides the tray icon, then switches the taskbar button to the static app icon. Click the static taskbar icon to wake the widget and tray icon again. To terminate the resident host completely, choose Exit from the tray icon's right-click menu.
- After Close window enters dormant mode, Windows may activate the same taskbar button immediately. That activation is ignored for 900 ms so the window stays closed. Clicking the static icon later wakes the widget again.
- If the taskbar is full of pinned apps, Windows may hide the running-app button. Pin **NexusUsageWidget** to the taskbar or free one pinned slot to keep it visible.
- If the tray icon is hidden, open the taskbar overflow (`^`) and check for **Nexus Usage**.
- Native hover suppression targets the XAML window used by Windows 11 Explorer. It may need adjustment if a Windows update changes that implementation.

## Colors

The palette was sampled from the Nexus dark-mode page.

| Role | Color |
| --- | --- |
| Page background | `#25111A` |
| Usage card and circular widget | `#421D2F` |
| Selected item and badge background | `#5E1D45` |
| Ring and bar track | `#592740` |
| Normal progress | `#43CF9D` |
| Primary text | `#F9F7F5` |
| Secondary text | `#C9C2C2` |
| Badge text | `#FFC0E7` |
| Warning | `#FFBA50` |
| Limit reached | `#FB2D74` |

## Troubleshooting

- Log file: `%LOCALAPPDATA%\NexusUsageWidget\widget.log`
- Check sign-in and key expiry with `nexus status`.
- If the widget does not appear, make sure the Codex window is in the foreground and the tray icon has been opened.
- Composer detection depends on the current Codex desktop UI Automation structure (`ProseMirror` edit control). A future Codex update may require adjusting the detection logic.

## License and disclaimer

MIT License. See [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).

This project is unofficial and is not affiliated with or endorsed by Fireworks AI. Fireworks, Nexus, and their logos are trademarks of Fireworks AI.
