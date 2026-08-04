# CYD PC Stats v3.0

CYD PC Stats turns an ESP32-2432S028 Cheap Yellow Display into a 320×240 touch dashboard for a Windows PC. It shows live hardware usage, network and disk activity, weather, current media, album artwork, and historical trends.

The firmware and Windows sender use protocol v2. Newer features are capability-gated, so older v2 firmware can ignore optional media and display fields.

## Main features

- Four touch pages: Home, Trends, Media, and Settings
- Roboto Condensed smooth fonts embedded in firmware flash
- Cyberpunk, Dark Neon, and Monochrome themes
- Balanced, Performance, and Media home layouts
- CPU, GPU, GPU temperature, memory, network, and disk telemetry
- 60- or 300-second graphs with alert threshold markers
- Windows SMTC media information, controls, progress, and 112×112 artwork
- Automatic Japanese media-title romanization to Latin letters
- Optional Open-Meteo weather data
- Automatic or manual brightness, scheduled sleep, and telemetry timeout
- USB and OTA firmware updates
- Selectable Wi-Fi, USB, or USB-preferred telemetry transport
- Windows control panel plus a standalone packaged sender

Page navigation is immediate; there is no slide transition. The animation option controls short telemetry-value smoothing and alert pulses. Reduced Motion disables those effects.

Version 3 keeps the established interface while replacing routine full-screen refreshes with dirty-region rendering. Telemetry, graphs, media progress, clock, connection state, and alert pulses repaint only the affected screen regions. Full-screen redraws are reserved for boot and deliberate page, theme, layout, or Settings-section changes.

## Hardware

- ESP32-2432S028 (CYD)
- ILI9341 320×240 display
- XPT2046 touch controller
- 2.4 GHz Wi-Fi
- CH340/CP210x USB-to-serial connection

The interface is designed for landscape orientation. This board's touch wiring is not the common default SPI mapping; see [PINS.md](PINS.md) before changing the firmware configuration.

## On-device interface

The bottom bar always provides large Home, Trends, Media, and Settings touch targets.

### Home

Shows the most important PC readings at a glance. Choose one of three layouts:

- **Balanced** combines telemetry, network/disk activity, weather, and media.
- **Performance** gives the four main hardware readings more space.
- **Media** prioritizes the current track and artwork while retaining compact stats.

### Trends

Tap the upper part of the page to switch between 60- and 300-second windows. Tap the graph area to switch between hardware graphs and network/disk graphs.

### Media

Shows album artwork, title, artist, album, playback state, and progress. Previous, play/pause, and next commands are sent back to the Windows sender.

Japanese hiragana, katakana, and kanji in media metadata are romanized on the PC before transmission. For example, `夜に駆ける` is displayed using Latin letters. This is pronunciation-oriented romanization, not translation.

### Settings

Settings are split into three tabs so every option fits on the screen:

- **Display:** theme, home layout, value smoothing, reduced motion, brightness mode, and trend window
- **Alerts:** CPU, GPU, GPU-temperature, and memory thresholds, plus threshold reset
- **Device:** scheduled sleep, start/end times, IP and Wi-Fi signal, firmware version, free memory, and OTA status

Changes made on the device are stored in ESP32 NVS. When the PC sender starts, it pushes the display section from `config/settings.json` to capable firmware, so the PC configuration becomes authoritative again.

## First-time setup

Install Python and create an isolated environment from PowerShell:

```powershell
py -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -m pip install platformio
```

Create the local configuration:

```powershell
.\.venv\Scripts\python.exe config_manager.py
```

This generates two ignored files:

- `config/settings.json` for the Windows programs
- `src/config.local.h` for the firmware

Choose a connection mode in the control panel and enter two different security tokens of at least 16 characters. Wi-Fi details and the CYD IP are required for **Wi-Fi only** and **USB preferred, Wi-Fi backup**, but optional for **USB only**. Do not commit either generated file.

The connection choices are:

- **Wi-Fi only** preserves the original HTTP behavior.
- **USB only** sends all live data over the COM port and turns the CYD Wi-Fi radio off. USB firmware upload remains available, but OTA and `/status` are unavailable.
- **USB preferred, Wi-Fi backup** uses USB whenever the framed serial handshake succeeds, falls back to Wi-Fi after an unplug or transfer failure, and switches back automatically after reconnection.

The app detects common CH340, CH9102, and CP210x bridges. Leave the port at **auto**, or select a specific `COM` port if more than one CYD-like adapter is connected. Existing configurations without a connection section continue in Wi-Fi-only mode.

The default Warsaw/Poland time rule is `CET-1CEST,M3.5.0,M10.5.0/3`, which handles daylight-saving changes automatically. Weather is optional and uses a human-readable location such as `Warsaw, Poland`.

An example display section is:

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
    "sleep": {
      "enabled": false,
      "start": "23:00",
      "end": "07:00"
    }
  }
}
```

The corresponding connection section is:

```json
"connection": {
  "mode": "usb_preferred",
  "serial_port": "auto"
}
```

See [config/settings.example.json](config/settings.example.json) for the complete structure.

## Run the Windows software

Open the control panel:

```powershell
.\.venv\Scripts\python.exe pc_app.py
```

Or run only the sender:

```powershell
.\.venv\Scripts\python.exe send_stats.py
```

Build the standalone Windows executable with:

```powershell
.\.venv\Scripts\python.exe -m PyInstaller --clean send_stats.spec
```

The result is `dist\send_stats.exe`. Source changes do not affect this executable until it is rebuilt. Runtime messages are written to `esp32_stats.log` beside the launched sender.

The executable includes the Japanese romanization dictionaries; keep the generated EXE intact rather than copying files out of its temporary runtime directory.

## Build and upload firmware

Run the complete host verification and firmware build:

```powershell
.\scripts\verify.ps1
```

The equivalent individual commands are:

```powershell
.\.venv\Scripts\python.exe -m py_compile config_manager.py pc_app.py send_stats.py tools\generate_fonts.py
.\.venv\Scripts\python.exe -m unittest discover -s tests -p "test_*.py" -v
$env:PLATFORMIO_CORE_DIR = "$PWD\.pio-core"
.\.venv\Scripts\platformio.exe run -e cyd-2432s028
```

Upload over USB (change `COM7` if Windows assigns another port):

```powershell
$env:PLATFORMIO_CORE_DIR = "$PWD\.pio-core"
.\.venv\Scripts\platformio.exe run -e cyd-2432s028 -t upload --upload-port COM7
```

After the first USB flash, OTA upload is also available:

```powershell
$env:PLATFORMIO_CORE_DIR = "$PWD\.pio-core"
.\.venv\Scripts\platformio.exe run -e cyd-2432s028-ota -t upload --upload-port 192.168.1.22
```

## API

The firmware exposes these local-network endpoints:

- `POST /api/v2/telemetry` — authenticated PC, weather, and optional media telemetry
- `PUT /api/v2/display/config` — authenticated display settings persisted in NVS
- `POST /api/v2/media/artwork` — authenticated JPEG upload, limited to 24 KB and identified by `X-Artwork-ID`
- `GET /status` — firmware, capabilities, IP, RSSI, heap, display, and artwork-decoder diagnostics without secrets

The status response also includes an additive `performance` object containing full/partial redraw counts, render timing, maximum loop gap, minimum observed heap, and serial rejection/CRC counters. Existing v2 senders can ignore this object and remain compatible with v3 firmware.

The sender checks `/status` before using optional endpoints. Artwork is obtained from Windows SMTC, cropped to 112×112, JPEG-encoded, hashed, and sent only when its hash changes or the device cache is missing it.

Telemetry rejects unknown protocol versions, malformed sections, invalid percentages, negative rates, invalid playback states, and impossible media ranges. Missing sensor values are sent as JSON `null`.

USB uses the same protocol-v2 payloads through a binary-safe 921600-baud frame format with a magic header, message type, sequence number, payload length, and CRC32. The USB session supports authenticated capability/status discovery, telemetry, display configuration, JPEG artwork, time synchronization, persisted transport selection, acknowledgements, and touchscreen media commands. Arbitrary serial text is not mixed into this stream.

## Fonts

Roboto Condensed Regular/Bold arrays are committed in `src/ui_fonts.h`, so no SPIFFS/LittleFS font upload is needed. The character set covers Basic Latin, Latin-1, Latin Extended-A, Polish letters, and common punctuation. Japanese text is romanized by the sender because the firmware font intentionally remains a compact Latin font.

The source font and OFL license are in `assets/fonts`. Regenerate the firmware arrays with:

```powershell
.\.venv\Scripts\python.exe tools\generate_fonts.py
```

## Hardware verification

A successful source build does not prove physical display behavior. With the sender running and the CYD flashed, run:

```powershell
.\.venv\Scripts\python.exe scripts\device_acceptance.py
```

Then manually check the four pages, all themes and layouts, long Polish and Japanese media titles, artwork changes, media controls, both trend windows, brightness, scheduled sleep/wake, Wi-Fi recovery, and OTA. Touch should stay responsive and the screen should not show full-screen flicker.

For USB hardware acceptance, first select a USB-capable mode and save it in `pc_app.py`, then run:

```powershell
.\.venv\Scripts\python.exe scripts\usb_acceptance.py
```

After that passes, run the normal sender and verify touchscreen Previous, Play/Pause, and Next. For **USB preferred**, unplug USB while the CYD remains powered to verify Wi-Fi fallback, then reconnect it and confirm the log returns to USB. For **USB only**, `/status` should be unreachable and the Device page should report USB with Wi-Fi disabled.

Current build and device evidence is recorded in [docs/verification.md](docs/verification.md).

## Security

Keep the display and sender on a trusted LAN. API requests use bearer tokens but plain HTTP, not TLS; the USB session also authenticates its initial handshake with the telemetry token. Configuration files containing Wi-Fi credentials and tokens are ignored by Git and must remain private.
