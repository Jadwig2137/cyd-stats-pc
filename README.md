# CYD Stats v3

CYD Stats turns an ESP32-2432S028 Cheap Yellow Display into a 320×240 Windows PC dashboard. The .NET 10 WPF app sends hardware readings, media, album artwork and weather over USB or Wi-Fi using protocol 2.

Open [CydStats.slnx](CydStats.slnx) or run `.\publish.ps1` from the repository root. The [desktop app](CydStats/), [CPU service](CpuService/) and [tests](CydStats.Tests/) share the solution. The [ESP32 firmware](src/) uses [PlatformIO](platformio.ini). See the [device guide](docs/device.md), [pin map](PINS.md) and [display design](DESIGN.md).

**Upgrading from the previous layout** — Exit the old tray app before launching `publish\CydStats.exe`. V3 keeps its existing settings and installed CPU service. If Windows startup was enabled, save Preferences from the new location to update the path. The [legacy Python client](legacy/python/README.md) remains available as a fallback.

## First launch

1. Run `publish\CydStats.exe`. The self-contained build includes the .NET runtime. Build it with `./publish.ps1` from PowerShell if the executable is absent.
2. On first launch inside the repository, v3 copies settings from `config/settings.json` if present. Otherwise use **Preferences → Import settings** or fill in **Connection**. Keep the existing firmware tokens. Generating new tokens requires a matching firmware update via USB.
3. Stop the Python sender before starting v3. Both clients use the same serial port and Wi-Fi media callback port.
4. Choose **Check device** to inspect protocol, firmware, heap, Wi-Fi signal and screen status. Wi-Fi status is public. A successful status request alone does not verify the telemetry token.
5. Choose **Start sender** to save the current form and send telemetry. **Stop sender** releases the connection. Local CPU, GPU, memory, disk and network sampling continues while the dashboard is visible.
6. On **Display**, choose **Sync from CYD** to pull the device’s settings, or **Apply to CYD** to send the current display form. Both persist only the display section. **Save settings** stores the complete form locally. It does not push display changes. Profile exports contain display preferences only.

## Start in the tray at Windows sign-in

V3 runs one dashboard per Windows user and sign-in session. Opening `CydStats.exe` again restores the existing window, including from the tray, and leaves the sender running or stopped as it was. A second `--tray` launch exits quietly. The CPU reader and offline self-test run independently of the dashboard.

Choose **Preferences → Start minimized with Windows** and **Save settings**. At the next sign-in, Windows runs the saved executable with `--tray`. V3 hides the dashboard and starts telemetry using the saved connection and tokens. Double-click the tray icon to restore the dashboard. Closing the window exits the app. **Hide in the notification area when minimized** controls manual minimization separately.

The sign-in command belongs to the current Windows user. It is stored as **CYD Stats v3** in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. If you move the executable, open it from its new folder and save Preferences again. The CPU service operates separately and does not launch the sender.

When migrating from Python, move any `send_stats.exe.lnk` shortcut out of the user's Startup folder (`shell:startup`) before enabling v3. A convenient backup location is `%LOCALAPPDATA%\CydStats\v3\DisabledStartup`. To switch back, clear **Start minimized with Windows**, save, exit v3 and restore the old shortcut. Keep only one sender enabled to avoid competing for the serial port.

To test without signing out, exit v3, then run `& '.\publish\CydStats.exe' --tray` from this directory. The dashboard should remain hidden. Restore it from the tray and verify the active transport and **Stop sender** button. On Wi-Fi-enabled boards, check that `/status` reports `stale: false` and the expected `active_transport`.

## Device and data sources

- **Wi-Fi** uses the configured host with a `cyd-pc-stats.local` fallback. Discovery queries that mDNS name. **USB preferred** probes known CH340, CH9102 and CP210x bridges or the selected port and returns to USB when available. **USB only** never sends telemetry via HTTP. Choose **Enable Wi-Fi over USB** to switch a USB-only display back to Wi-Fi.
- USB uses 921600 baud, CYD2 framing with CRC32 and a token handshake. Opening a session configures the selected mode and synchronizes time. Some boards reboot when the port opens.
- Media uses Windows System Media Transport Controls. The active player must expose a Windows media session. Japanese readings use the bundled Lucene.NET Kuromoji dictionary. Transliterations can differ from the Python app. Covers are cropped to 112 × 112 JPEG and sent separately.
- With Wi-Fi enabled and a media token configured, the sender accepts authenticated playback commands on `/media/command` at TCP 8765. Optional `media.command_bind` (IP address) and `media.command_port` settings override the defaults. Allow the application through Windows Firewall on the trusted private network if needed. The firmware uses plain HTTP, so use a trusted network.
- NVIDIA graphics readings come from the first NVML device. CPU temperature comes from the embedded LibreHardwareMonitor library. Optional external readings use HTTP followed by WMI. Missing sensor readings appear as dashes. Weather uses Open-Meteo when enabled and sends the configured city to its geocoding service.
- The display preview summarizes layout and local readings. It is not a screenshot of the CYD. **Activity** shows the current session’s diagnostics.

## CPU temperature

V3 opens only CPU hardware in the embedded [LibreHardwareMonitor library](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor). No separate monitor application is required. The built-in reader prefers package or Tctl/Tdie readings and ignores zero values returned when hardware access is unavailable.

For automatic CPU readings on machines requiring [PawnIO](https://pawnio.eu/), install the optional CPU service once. Run the following from the published folder as the Windows user who will run v3. Approve the Windows administrator prompt for setup.

```powershell
.\CydStats.CpuService.exe --install
```

Setup copies only the reader to `%ProgramFiles%\CYD Stats CPU` and registers `CydStatsCpu` for automatic startup under LocalSystem. It opens the CPU sensor only while a client is connected. The service sends one temperature per second through a local read-only pipe restricted to the installing account and SYSTEM. It does not open a network port or load the desktop configuration. Only one dashboard can use the pipe at a time.

V3 connects on launch and retries after a disconnect. **Sources → Built-in CPU temperature** shows **automatic service** when connected. No approval is needed on routine launches. The dashboard and sender still run with normal permissions. **Start minimized with Windows** is a separate preference.

To uninstall, close v3 and run `.\CydStats.CpuService.exe --remove` from the published folder. Approve the removal prompt. To upgrade the service, remove it before installing the new release. Replacing the desktop app alone does not update the installed service.

Without the service, v3 first tries direct access. **Enable for this session** remains available for a one-time elevated reader that exits when v3 closes.

The HTTP/WMI checkbox controls only external sensors. A valid built-in reading takes priority. Activity records the first acknowledged packet containing a built-in reading on each connection. This confirms packet acceptance, not the physical pixels on the display.

## Storage and firmware

Settings live in `%LOCALAPPDATA%\CydStats\v3\settings.json`. Wi-Fi credentials and tokens are stored in plaintext. Keep settings, staged firmware and binaries containing these values private.

Firmware actions require PlatformIO. V3 checks the repository’s `.venv\Scripts`, then `%LOCALAPPDATA%\CydStatsDev\platformio\Scripts`, then PATH. A standalone executable outside the repository prompts for the folder containing `platformio.ini`. The initial build downloads toolchain packages into `%USERPROFILE%\.pio-cyd3`.

The app copies current firmware sources into `%LOCALAPPDATA%\CydStats\v3\firmware`, generates a temporary header there and removes it after the command. The source tree and Python header stay untouched. **Build** only compiles. **Flash USB** requires an explicit COM port. **Flash OTA** requires the currently installed telemetry token and running OTA firmware. Use USB for the initial flash, token changes or a board without a working OTA listener. Keep the app open during flashing.

## Development

Use Windows 10 build 19041 or newer, the .NET 10 SDK and PowerShell. From this directory run

```powershell
dotnet test CydStats.slnx -c Release
dotnet run --project CydStats
.\publish.ps1
```

The publish script also looks for a user-local SDK under `%LOCALAPPDATA%\CydStatsDev\dotnet`. It runs the tests, publishes separate single-file Windows x64 executables for the dashboard and optional service, and runs the dashboard's offline `--self-test`. It does not install the service. Build output is ignored by Git.

With the service installed and v3 closed, verify three live measurements using `dotnet test CydStats.slnx -p:DefineConstants=VERIFY_SERVICE --filter LiveServiceReturnsValidCpuReadings`.

To exercise the real PlatformIO staging path with test settings and no upload, run

```powershell
dotnet test CydStats.slnx -p:DefineConstants=VERIFY_PLATFORMIO --filter CompileStagedFirmwareWithoutFlashing
```

The integration test writes to the same staging folder as the app. Do not run it during a firmware operation. Its test binary contains no real device settings and should not be flashed.

## Hardware acceptance

Verify a live status and telemetry update on each transport, switch between USB and Wi-Fi, unplug and reconnect a separately powered board, and check media playback buttons and cover changes. Verify brightness, alert thresholds, sleep schedules and both trend windows. Confirm that syncing preserves unrelated draft fields. Check OTA separately on a bench unit before relying on wireless upgrades.
