# CYD Stats v4

CYD Stats turns an ESP32-2432S028 Cheap Yellow Display into a 320×240 Windows PC dashboard. The .NET 10 WPF app sends hardware readings, media, album artwork, synced lyrics and weather over USB or Wi-Fi using protocol 2.

## What changed in v4

- **Synced lyrics.** The Media page on the display has a second view with the previous, current and next line. [Lyrics](#lyrics) are off by default because they come from an online service.
- **Audio spectrum.** The lyrics view shows 32 frequency bands of the sound Windows is playing. The [spectrum](#audio-spectrum) works over USB only.
- **Cover colour.** The Media page takes its [accent colour](#cover-colour) from the album cover.
- **More accurate position.** The app sends the playback position at the moment of sending. Before, it could be about 2 seconds behind.

Still true since v3:

- The C# app is the primary Windows client. The [Python client](legacy/python/README.md) remains under `legacy/python/`.
- One sender runs per Windows session. It can [start in the tray at sign-in](#start-in-the-tray-at-windows-sign-in).
- CPU temperature monitoring is built in, with an [optional Windows service](#cpu-temperature) for systems that require administrator access.

## Build and launch

Use Windows x64 (Windows 10 build 19041 or newer), PowerShell and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Exit any running CYD Stats tray app and stop the Python sender before continuing. From the repository root, run

```powershell
.\publish.ps1
.\publish\CydStats.exe
```

The script runs the tests, publishes the dashboard and optional CPU service, then runs an offline self-test. Both executables include the .NET runtime. If you already have the published files, open `CydStats.exe` directly.

### Upgrading an existing installation

| Previous client | What to do |
| --- | --- |
| Python | Disable the [old startup shortcut](#start-in-the-tray-at-windows-sign-in). Leave `config/settings.json` in the repository root for the first launch, or select **Preferences → Import settings**. |
| v3 | Exit v3 from the tray, then launch the new `publish\CydStats.exe`. If v3 is still running, opening v4 only restores the v3 window. |
| v3 under `v3-c#\` | As above, but launch `publish\CydStats.exe` from the new location. If you use Windows startup, confirm **Preferences → Start minimized with Windows** is checked and click **Save settings** to register the new path. |

V4 replaces v3 in place. The data folder `%LOCALAPPDATA%\CydStats\v3`, the startup entry `CYD Stats v3` and the CPU service keep their names on purpose, so settings, tokens, startup and an installed service carry over without migration.

The new screen features need the 4.0.0 firmware. [Flash it](#storage-and-firmware) from the v4 app, because the v3 app does not stage the new source files. Mixed versions still work without the new features:

| App | Firmware | Result |
| --- | --- | --- |
| 4.0.0 | 3.0.1 | Works like 3.0.1. The display has no lyrics view, spectrum or cover colour. |
| 3.0.1 | 4.0.0 | Works like 3.0.1. The lyrics view opens but only shows `Enable lyrics in Sources`, with no spectrum or cover colour. |

## First launch

1. In **Connection**, review the imported settings or enter the device details. Keep the existing firmware tokens. Generating new tokens requires a matching firmware update via USB.
2. Select **USB preferred**, **USB only** or **Wi-Fi** to match your setup.
3. If this is a new board, follow the [device guide](docs/device.md) and [flash the firmware over USB](#storage-and-firmware). Skip this step for a board already running compatible firmware. The [music view](#music-view) needs 4.0.0.
4. Choose **Check device** to inspect protocol, firmware, heap, Wi-Fi signal and screen status. Wi-Fi status is public. A successful status request alone does not verify the telemetry token.
5. Choose **Start sender** to save the current form and send telemetry. **Stop sender** releases the connection. Local CPU, GPU, memory, disk and network sampling continues while the dashboard is visible.
6. On **Display**, choose **Sync from CYD** to pull the device’s settings, or **Apply to CYD** to send the current display form. Both persist only the display section. **Save settings** stores the complete form locally. It does not push display changes. Profile exports contain display preferences only.

## Start in the tray at Windows sign-in

CYD Stats runs one dashboard per Windows user and sign-in session. Opening `CydStats.exe` again restores the existing window, including from the tray, and leaves the sender running or stopped as it was. A second `--tray` launch exits quietly. The CPU reader and offline self-test run independently of the dashboard.

Choose **Preferences → Start minimized with Windows** and **Save settings**. At the next sign-in, Windows runs the saved executable with `--tray`. The app hides the dashboard and starts telemetry using the saved connection and tokens. Double-click the tray icon to restore the dashboard. Closing the window exits the app. **Hide in the notification area when minimized** controls manual minimization separately.

The sign-in command belongs to the current Windows user. It is stored as **CYD Stats v3** in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. If you move the executable, open it from its new folder and save Preferences again. The CPU service operates separately and does not launch the sender.

When migrating from Python, move any `send_stats.exe.lnk` shortcut out of the user's Startup folder (`shell:startup`) before enabling startup in v4. A convenient backup location is `%LOCALAPPDATA%\CydStats\v3\DisabledStartup`. To switch back, clear **Start minimized with Windows**, save, exit the app and restore the old shortcut. Keep only one sender enabled to avoid competing for the serial port.

To test without signing out, exit the app, then run `& '.\publish\CydStats.exe' --tray` from this directory. The dashboard should remain hidden. Restore it from the tray and verify the active transport and **Stop sender** button. On Wi-Fi-enabled boards, check that `/status` reports `stale: false` and the expected `active_transport`.

## Music view

On the display, open **Media** and tap the upper part of the page to open the lyrics view. Tap its content to return to the playback buttons. The display remembers the choice. The settings below are in the **Music** group under **Sources**. **Save settings** applies them and restarts a running sender.

### Lyrics

**Synced lyrics** is off by default. When it is on, the app sends the title, artist, album and duration of each track to [lrclib.net](https://lrclib.net), in the original spelling. The request also carries a User-Agent that names only the app and its version, `CydStats/<version>`. A track is whatever the current Windows media session reports, which can include videos in a browser. Tracks longer than one hour are not looked up. The app sends the display only a few lines around the current position. Lyrics work over USB and Wi-Fi.

Japanese lines are romanized on the PC, like titles. Lyrics in a script the display font does not cover, such as Korean or Cyrillic, count as missing. So do Chinese lyrics.

When LRCLIB does not know the exact title, artist and album, the app searches again without extras such as `(feat. …)` and with the first artist only. It accepts a result only if the title, artist and kind of version match and the length differs by at most 3 seconds.

Lyrics can still be missing or badly timed. **Lyrics offset (ms)** corrects the timing from -5000 to 5000. A positive value shows lines later, which helps with Bluetooth headphones because they play sound with a delay.

### Audio spectrum

**Audio spectrum** is on by default. The app analyses the sound of the output that the player uses, even if it is not the default one, as with SteelSeries Sonar. If it cannot recognise the player, it takes the default output, or the loudest one when the default is silent. Other sounds on the same output also move the bars. The analysis is local: the app sends 32 levels to the display, never audio. It listens only while music plays and a display connected over USB supports the spectrum, and stops about 5 seconds later. It works over USB only. Over Wi-Fi the area stays empty because HTTP is too slow for it. **Reduced motion** hides the spectrum.

### Cover colour

The app picks the dominant saturated colour of the cover and lightens it until it is readable on the dark themes. The Media page uses it for the progress bar, cover frame, play/pause button, current lyric line and spectrum. The **Media** layout on Home uses it for the progress bar and cover frame. A colourless cover keeps the theme colours, and the `monochrome` theme ignores the cover colour.

## Device and data sources

**NET RX / TX** measures bytes received and sent on the Windows internet adapter, including local traffic. If Windows has no internet profile, the app prefers an active adapter with a gateway, then the first active non-loopback adapter. It counts only one interface to avoid counting VPN traffic twice. A dash can appear while a new baseline is established or an invalid sample is discarded.

The dashboard and firmware use binary units. Earlier firmware labels MiB/s as MB/s. For example, 8 MiB/s equals 8,388,608 bytes/s or about 67.1 Mbit/s. **DISK** uses separate storage counters.

- **Wi-Fi** uses the configured host with a `cyd-pc-stats.local` fallback. Discovery queries that mDNS name. **USB preferred** probes known CH340, CH9102 and CP210x bridges or the selected port and returns to USB when available. **USB only** never sends telemetry via HTTP. Choose **Enable Wi-Fi over USB** to switch a USB-only display back to Wi-Fi.
- USB uses 921600 baud, CYD2 framing with CRC32 and a token handshake. Opening a session configures the selected mode and synchronizes time. Some boards reboot when the port opens.
- Media uses Windows System Media Transport Controls. The active player must expose a Windows media session. Japanese readings use the bundled Lucene.NET Kuromoji dictionary. Transliterations can differ from the Python app. Covers are cropped to 112 × 112 JPEG and sent separately. Lyrics come from LRCLIB [when enabled](#lyrics).
- With Wi-Fi enabled and a media token configured, the sender accepts authenticated playback commands on `/media/command` at TCP 8765. Optional `media.command_bind` (IP address) and `media.command_port` settings override the defaults. Allow the application through Windows Firewall on the trusted private network if needed. The firmware uses plain HTTP, so use a trusted network.
- NVIDIA graphics readings come from the first NVML device. CPU temperature comes from the embedded LibreHardwareMonitor library. Optional external readings use HTTP followed by WMI. Missing sensor readings appear as dashes. Weather uses Open-Meteo when enabled and sends the configured city to its geocoding service.
- The display preview summarizes layout and local readings. It is not a screenshot of the CYD. **Activity** shows the current session’s diagnostics.

## CPU temperature

The app opens only CPU hardware in the embedded [LibreHardwareMonitor library](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor). No separate monitor application is required. The built-in reader prefers package or Tctl/Tdie readings and ignores zero values returned when hardware access is unavailable.

For automatic CPU readings on machines requiring [PawnIO](https://pawnio.eu/), install the optional CPU service once. Run the following from the published folder as the Windows user who will run the app. Approve the Windows administrator prompt for setup.

```powershell
.\CydStats.CpuService.exe --install
```

Setup copies only the reader to `%ProgramFiles%\CYD Stats CPU` and registers `CydStatsCpu` for automatic startup under LocalSystem. It opens the CPU sensor only while a client is connected. The service sends one temperature per second through a local read-only pipe restricted to the installing account and SYSTEM. It does not open a network port or load the desktop configuration. Only one dashboard can use the pipe at a time.

The app connects on launch and retries after a disconnect. **Sources → Built-in CPU temperature** shows **automatic service** when connected. No approval is needed on routine launches. The dashboard and sender still run with normal permissions. **Start minimized with Windows** is a separate preference.

To uninstall, close the app and run `.\CydStats.CpuService.exe --remove` from the published folder. Approve the removal prompt. To upgrade the service, remove it before installing the new release. Replacing the desktop app alone does not update the installed service.

Without the service, the app first tries direct access. **Enable for this session** remains available for a one-time elevated reader that exits when the app closes.

The HTTP/WMI checkbox controls only external sensors. A valid built-in reading takes priority. Activity records the first acknowledged packet containing a built-in reading on each connection. This confirms packet acceptance, not the physical pixels on the display.

## Storage and firmware

Settings live in `%LOCALAPPDATA%\CydStats\v3\settings.json`. Wi-Fi credentials and tokens are stored in plaintext. Keep settings, staged firmware and binaries containing these values private. If the app cannot load `settings.json`, it keeps a copy next to it as `settings.invalid-*.json`; these copies also contain the passwords and tokens. Build firmware with the app version from the same release, because an older app does not stage newer firmware files.

Firmware actions require PlatformIO. The app checks the repository’s `.venv\Scripts`, then `%LOCALAPPDATA%\CydStatsDev\platformio\Scripts`, then PATH. A standalone executable outside the repository prompts for the folder containing `platformio.ini`. The initial build downloads toolchain packages into `%USERPROFILE%\.pio-cyd3`.

The app copies current firmware sources into `%LOCALAPPDATA%\CydStats\v3\firmware`, generates a temporary header there and removes it after the command. The source tree and Python header stay untouched. **Build** only compiles. **Flash USB** requires an explicit COM port. **Flash OTA** requires the currently installed telemetry token and running OTA firmware. Use USB for the initial flash, token changes or a board without a working OTA listener. Keep the app open during flashing.

## Development

Open [CydStats.slnx](CydStats.slnx) to work on the [desktop app](CydStats/), [CPU service](CpuService/) and [tests](CydStats.Tests/). The [ESP32 firmware](src/) uses [PlatformIO](platformio.ini). See the [pin map](PINS.md) and [display design](DESIGN.md).

To run the tests and launch the dashboard from source, exit the tray app and run

```powershell
dotnet test CydStats.slnx -c Release
dotnet run --project CydStats
```

The [publish script](publish.ps1) checks for a user-local SDK under `%LOCALAPPDATA%\CydStatsDev\dotnet` before using `dotnet` from PATH. It leaves service installation to the user. Git ignores the generated `publish/` directory.

With the service installed and the app closed, verify three live measurements using `dotnet test CydStats.slnx -p:DefineConstants=VERIFY_SERVICE --filter LiveServiceReturnsValidCpuReadings`.

To exercise the real PlatformIO staging path with test settings and no upload, run

```powershell
dotnet test CydStats.slnx -p:DefineConstants=VERIFY_PLATFORMIO --filter CompileStagedFirmwareWithoutFlashing
```

The integration test writes to the same staging folder as the app. Do not run it during a firmware operation. Its test binary contains no real device settings and should not be flashed.

## Hardware acceptance

Run these checks on a real board and record the results in the [verification snapshot](docs/verification.md).

General:

- Check a live status and telemetry update on each transport, then switch between USB and Wi-Fi.
- Unplug and reconnect a separately powered board.
- Check the playback buttons and cover changes.
- Check brightness, alert thresholds, sleep schedules and both trend windows.
- Confirm that syncing preserves unrelated draft fields.
- Check OTA separately on a bench unit before relying on wireless upgrades.

Music view:

- Switch between the two Media views by touch. Restart the board and confirm the choice is kept.
- Play a Japanese and a Polish track. Lines change in time with the music, also after seeking and pausing.
- Change **Lyrics offset (ms)** and confirm that a positive value shows lines later.
- Play a track without lyrics, skip quickly through several tracks and disconnect the internet. The rest of the view keeps working.
- With lyrics off, confirm the view shows `Enable lyrics in Sources`.
- Play music on an output that is not the Windows default and confirm that the spectrum moves. Switch the output during playback.
- Over USB, the spectrum is smooth while touch and readings work normally. Over Wi-Fi, the rest of the view works without it. With reduced motion, it is hidden.
- Compare a colourful cover, a grey cover and the `monochrome` theme.
- Press RESET and unplug USB during playback. Data returns without any clicks.
- Pause the music for a minute and run `powercfg /requests` as administrator. CYD Stats must not hold an audio stream open.
- Play for 30 minutes over USB. In `/status`, `min_free_heap` stays stable and `serial_crc_errors` does not rise.

Compatibility:

- Run the 4.0.0 app with the 3.0.1 firmware, then the 3.0.1 app with the 4.0.0 firmware.
