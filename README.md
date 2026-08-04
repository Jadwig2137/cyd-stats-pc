# CYD PC Stats v2.4

Windows telemetry, media, weather, and controls for the ESP32-2432S028 Cheap Yellow Display. The 320×240 touch UI uses embedded Roboto Condensed smooth fonts, three themes, three home layouts, album artwork, animated telemetry, eight trend series, and runtime configuration persisted on the device.

## Hardware

- ESP32-2432S028 with ILI9341 display and XPT2046 touch controller
- 2.4 GHz Wi-Fi
- Pin assignments: [PINS.md](PINS.md)

The UI is fixed to 320×240 landscape orientation. Touch uses CLK/IO25, MOSI/IO32, CS/IO33, IRQ/IO36, and MISO/IO39 rather than the common SPI defaults.

## Interface

The bottom navigation opens four screens:

1. **Home** — CPU, GPU, GPU temperature, memory, network, disk, weather, and media. Balanced, Performance, and Media layouts are available.
2. **Trends** — switchable CPU/GPU/temperature/memory and network/disk groups with 60- or 300-second windows and alert threshold markers.
3. **Media** — 112×112 artwork, live progress, and previous/play-pause/next controls.
4. **Settings** — on-device theme, layout, animation, brightness, trend-window, and sleep controls.

Cyberpunk is the default theme. Dark Neon and Monochrome can be selected on the device or in the Windows control panel. Roboto Condensed includes Basic Latin, Latin-1, Latin Extended-A, Polish glyphs, and common punctuation. The default TFT font remains available for boot and recovery messages.

## Configuration

Secrets are never tracked. Configure the project with:

```powershell
.\.venv\Scripts\python.exe config_manager.py
```

This writes ignored `config/settings.json` and `src/config.local.h`. Two different tokens of at least 16 characters are required. The local settings also contain:

The Warsaw preset uses the POSIX `CET-1CEST,M3.5.0,M10.5.0/3` rule so daylight-saving changes occur automatically; Manual mode continues to use explicit GMT/daylight offsets.

```json
{
  "display": {
    "theme": "cyberpunk",
    "layout": "balanced",
    "animations": true,
    "reduced_motion": false,
    "brightness_mode": "auto",
    "alert_thresholds": {
      "cpu_percent": 90,
      "gpu_percent": 90,
      "gpu_temperature_c": 75,
      "memory_percent": 90
    },
    "sleep": {"enabled": false, "start": "23:00", "end": "07:00"}
  }
}
```

The PC sender pushes display settings only when the device advertises the `display_config` capability. Accepted settings are persisted in ESP32 NVS. Direct changes made on the device remain active until **Save config** explicitly pushes PC settings again.

## Install, test, and build

Create an isolated environment and install everything:

```powershell
py -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m pip install platformio
```

Run all host checks and build firmware:

```powershell
.\scripts\verify.ps1
```

Equivalent individual commands:

```powershell
.\.venv\Scripts\python.exe -m py_compile config_manager.py pc_app.py send_stats.py tools\generate_fonts.py
.\.venv\Scripts\python.exe -m unittest discover -s tests -p "test_*.py" -v
$env:PLATFORMIO_CORE_DIR = "$PWD\.pio-core"
.\.venv\Scripts\platformio.exe run -e cyd-2432s028
```

Build and run the Windows sender:

```powershell
.\.venv\Scripts\python.exe pc_app.py
.\.venv\Scripts\python.exe send_stats.py
.\.venv\Scripts\python.exe -m PyInstaller --clean send_stats.spec
```

The packaged sender is `dist\send_stats.exe`; its log is `dist\esp32_stats.log`. Source changes do not affect that executable until it is rebuilt.

Upload firmware over USB or OTA:

```powershell
$env:PLATFORMIO_CORE_DIR = "$PWD\.pio-core"
.\.venv\Scripts\platformio.exe run -e cyd-2432s028 -t upload
.\.venv\Scripts\platformio.exe run -e cyd-2432s028-ota -t upload --upload-port 192.168.1.22
```

## Protocol and optional capabilities

Telemetry remains protocol version 2 at authenticated `POST /api/v2/telemetry`. Unsupported numeric values are JSON `null`. The firmware rejects unknown versions, invalid sections, percentages outside 0–100, negative counters/rates, invalid media states, and impossible media ranges before updating the freshness timer.

Optional v2 additions are backward compatible:

- `PUT /api/v2/display/config` — authenticated display configuration, persisted in NVS.
- `POST /api/v2/media/artwork` — authenticated JPEG body, maximum 24 KB, identified by `X-Artwork-ID`.
- `media.artwork_id` — associates telemetry with the cached artwork.
- `GET /status` — firmware, protocol, capabilities, IP, RSSI, heap, brightness, and LDR diagnostics without secrets.

The sender checks `/status` before using optional endpoints. Artwork is extracted from Windows SMTC, cropped to 112×112, JPEG encoded, hashed, and transmitted only when it changes. Media commands return to the sender-advertised host, port, and path rather than a hardcoded address.

## Font assets

`assets/fonts/RobotoCondensed-wght.ttf` and its `OFL.txt` license come from Google Fonts. Regenerate the four TFT_eSPI VLW flash arrays with:

```powershell
.\.venv\Scripts\python.exe tools\generate_fonts.py
```

The generated `src/ui_fonts.h` is committed so firmware builds do not require Processing, a filesystem image, or a separate font upload.

## Physical acceptance checklist

A successful build does not prove hardware behavior. After flashing, verify:

```powershell
.\.venv\Scripts\python.exe scripts\device_acceptance.py
```

- every page, layout, and theme with long English, Polish, and Western European text;
- all touch targets and both trend groups/windows;
- artwork changes, absent artwork, and malformed/oversized artwork rejection;
- media controls against a real Windows SMTC session;
- smooth transitions, 250 ms value interpolation, reduced motion, and absence of visible flicker;
- auto/manual brightness, scheduled sleep, 5-second stale state, 30-second backlight shutdown, and wake on valid telemetry;
- Wi-Fi reconnect, OTA, diagnostics, and sender restart behavior.

Keep the device and sender on a trusted LAN. The authenticated API uses plain HTTP, not TLS.
