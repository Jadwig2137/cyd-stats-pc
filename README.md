# CYD PC Stats Monitor

Real-time Windows CPU, GPU, memory, network, disk, media, and optional weather telemetry for an
ESP32-2432S028 Cheap Yellow Display (CYD). The display is a four-page,
touch-driven console rather than a single static dashboard.

## Hardware

- ESP32-2432S028 with ILI9341 320x240 TFT
- XPT2046 resistive touch controller
- 2.4 GHz Wi-Fi network (the ESP32 does not support 5 GHz)

The authoritative touch wiring is in [`PINS.md`](PINS.md): CLK/IO25,
MOSI/IO32, CS/IO33, IRQ/IO36, and MISO/IO39. Do not substitute the common
SPI defaults; CYD variants frequently differ.

## Display

The four pages are navigated with large corner touch buttons:

1. **Dashboard** — large CPU, GPU, GPU temperature, and memory values, alert
   colors, PC/Wi-Fi status, and update age.
2. **Graphs** — five minutes of rolling one-second CPU, GPU, temperature,
   memory, network, and disk trends where those sensors are available.
3. **Media** — title, artist, album, source application, playback state, real
   position/duration progress, and previous/play-pause/next controls.
4. **System** — IP address, Wi-Fi RSSI, sender status, uptime, firmware and
   protocol versions, brightness, and sensor availability.

The dashboard can also show current weather from Open-Meteo. Configure the
feature and city or postal code in the PC control panel; it does not require an API
key. Weather failure is treated as an unavailable optional value.

In the weather section, enable the feature, enter a city or postal code,
choose Celsius or Fahrenheit, and set a refresh interval of at least five
minutes. Open-Meteo resolves the location automatically; the default is
Warsaw, Poland.

Optional telemetry is rendered as unavailable; it must never make the whole
screen invalid. If no telemetry arrives for 5 seconds, the dashboard marks the
PC offline and greys out stale values. If no telemetry arrives for 30 seconds,
the backlight turns off and wakes when valid telemetry returns. Hardware-only checks still require
touching the actual panel and observing the display after flashing firmware.

## Configuration and credentials

Never put Wi-Fi credentials or request tokens in tracked source files. The
supported workflow is:

1. Run the interactive configuration helper:

   ```powershell
   python config_manager.py
   ```

   It writes `config/settings.json` and the ignored `src/config.local.h`.
   Use `python config_manager.py --show` to inspect redacted settings or
   `python config_manager.py --validate` to validate them.
2. Alternatively, copy `config/settings.example.json` to
   `config/settings.json` manually and fill in `wifi.ssid`, `wifi.password`, and two different random tokens of at
   least 16 characters: `security.telemetry_token` and
   `security.media_control_token`.
3. Set the CYD address in `esp32.ip` if it is not the documented default.
4. Run the PC control panel's **Save config** action, or call
   `config_manager.save_settings(...)`. This writes ignored
   `src/config.local.h` and `config/settings.json`.

To build the silent sender executable, build the project spec so the WinRT
media modules and lazy-loaded hardware dependencies are included:

```powershell
python -m PyInstaller --clean send_stats.spec
```

Run `dist\send_stats.exe`. Its log is written beside the executable as
`esp32_stats.log`.
5. Build and flash the firmware.

The example file intentionally contains empty secrets, and the configuration
manager rejects empty secrets before generating firmware configuration. A
legacy firmware build may contain a compiled fallback; that fallback is unsafe
and is not a supported configuration path. Flash a build using
`src/config.local.h` and rotate any credential that was previously committed or
used in a fallback.

`config/settings.json`, `src/config.local.h`, logs, and build output are ignored
by Git. Do not paste their contents into bug reports.

## Install and run

Install the Windows sender dependencies:

```powershell
python -m pip install -r requirements.txt
```

Build and upload the firmware:

```powershell
platformio run -e cyd-2432s028
platformio run -e cyd-2432s028 -t upload
```

Run the sender:

```powershell
python send_stats.py
```

The sender collects CPU and memory with `psutil`, GPU data with NVML/GPUtil
when available, and media sessions through Windows SMTC. Missing GPU, network,
disk, temperature, or media fields are represented as unavailable rather than
as misleading zeroes.

## Versioned protocol

The sender and firmware exchange JSON using protocol version `2` at
`/api/v2/telemetry`. The receiver must validate the version, reject malformed
payloads, and update its stale-data timer only after a valid payload.

The telemetry envelope contains:

```json
{
  "version": 2,
  "sent_at": "2026-07-18T20:00:00Z",
  "uptime_ms": 123456,
  "system": {
    "cpu_percent": 42.0,
    "cpu_temperature_c": null,
    "memory_percent": 61.0,
    "memory_used_bytes": 1048576,
    "memory_total_bytes": 16777216,
    "network_rx_bytes_per_sec": null,
    "network_tx_bytes_per_sec": null,
    "disk_read_bytes_per_sec": null,
    "disk_write_bytes_per_sec": null
  },
  "gpu": {
    "utilization_percent": 76.0,
    "temperature_c": 64.0,
    "memory_used_bytes": null,
    "memory_total_bytes": null,
    "fan_percent": null,
    "power_watts": null
  },
  "media": {
    "title": "Song title",
    "artist": "Artist",
    "album": "Album",
    "source": "Spotify",
    "state": "playing",
    "position_ms": 134000,
    "duration_ms": 240000
  }
}
```

Numeric values may be `null` when unsupported. Media `state` is one of
`playing`, `paused`, `stopped`, or `none`; position and duration may be `null`.
The receiver clamps display percentages and rejects negative counters,
impossible media ranges, unknown protocol versions, and non-object sections.

## Media controls

Media actions are sent through the authenticated local command endpoint using
the separate `security.media_control_token`:

```json
{"version": 2, "action": "play_pause", "token": "..."}
```

Supported actions are `previous`, `play_pause`, and `next`. The command handler
must use constant-time token comparison, reject missing/incorrect tokens with
HTTP 401, reject unknown actions with HTTP 400, and never expose the token in
logs or display output. Control requests are best-effort: Windows media
sessions may not expose every action.

## API and diagnostics

The versioned API is the integration contract. Legacy `/stats`, `/music`, and
`/status` endpoints may remain temporarily for migration but must not be used by
new senders. The device web page and status response should expose the device,
firmware, and protocol versions without exposing secrets.

Useful checks:

```powershell
python -m unittest discover -s tests -p "test_*.py" -v
python -m py_compile config_manager.py
```

For a hardware check, flash the firmware, confirm all five touch pins respond,
visit each page, disconnect the sender for more than 5 seconds, restore it, and
exercise media controls with a real Windows media session. The PlatformIO
build cannot verify touch calibration, TFT rendering, Wi-Fi RSSI, or Windows
SMTC behavior by itself.

## Project structure

```text
config/settings.example.json  Safe configuration template
config_manager.py             Local settings and config.local.h generation
pc_app.py                     Windows setup/control panel
send_stats.py                 Windows telemetry sender
src/main.ino                  ESP32 firmware
PINS.md                       CYD pin reference
tests/                        Host-side contract and unit tests
```

## Security notes

- Use a dedicated Wi-Fi network or VLAN where practical.
- Keep the ESP32 and sender on a trusted LAN; plain HTTP is not TLS.
- Use separate high-entropy telemetry and media-control tokens.
- Rotate credentials after sharing logs, firmware binaries, or old source.
- Treat any firmware compiled without `config.local.h` as compromised until
  rebuilt with fresh credentials.
