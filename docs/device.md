# CYD device guide

## Hardware

- ESP32-2432S028 (CYD)
- ILI9341 320×240 display
- XPT2046 touch controller
- 2.4 GHz Wi-Fi
- CH340/CP210x USB-to-serial connection

The interface is designed for landscape orientation. This board's touch wiring is not the common default SPI mapping; see [PINS.md](../PINS.md) before changing the firmware configuration.

## On-device interface

The bottom bar always provides large Home, Trends, Media, and Settings touch targets. One touch triggers one action; holding a finger on the screen does not repeat it.

### Home

Shows the most important PC readings at a glance. Choose one of three layouts:

- **Balanced** combines CPU (+ CPU temp), GPU (+ GPU temp), VRAM (`used / total`), memory, network/disk activity, weather, and media.
- **Performance** gives the four main hardware readings (CPU, GPU, VRAM, Memory) more space.
- **Media** prioritizes the current track and artwork while retaining compact CPU, GPU, VRAM, and Memory cards.

### Trends

Tap the upper part of the page to switch between 60- and 300-second windows. Tap the graph area to switch between hardware graphs (CPU %, GPU %, dual CPU/GPU temperature, Memory %) and network/disk graphs.

### Media

Shows album artwork, title, artist, album, playback state, and progress. Previous, dynamic `PLAY`/`PAUSE`, and next commands are sent back to the Windows sender.

Japanese hiragana, katakana, and kanji in media metadata are romanized on the PC before transmission. For example, `夜に駆ける` is displayed using Latin letters. This is pronunciation-oriented romanization, not translation.

### Settings

Settings are split into three tabs so every option fits on the screen:

- **Display:** theme, home layout, value smoothing, reduced motion, brightness (`AUTO` or stepped `MANUAL 20%`/`40%`/`60%`/`80%`/`100%`), and trend window (`60`/`300` seconds)
- **Alerts:** CPU, GPU, GPU-temperature, and memory thresholds, plus threshold reset
- **Device:** scheduled sleep, start/end times, active connection (`USB <mode>`, IP and Wi-Fi signal, or `RECONNECTING <mode>`), firmware version, and free heap (`KB // OTA READY`, or `KB // OTA OFF` in `usb_only` mode or when no telemetry token is configured)

On-device changes persist across restarts. Choose **Display → Sync from CYD** in the Windows app to copy them to the PC.

## OTA updates

Over-the-air updates require a telemetry token: it is the password for ArduinoOTA and for ElegantOTA (user `admin`). Firmware built without a token has OTA off: ElegantOTA is not started and ArduinoOTA, which also provides mDNS, is locked with a random password that is never shown. Flash such a board over USB.

## API

The firmware exposes these local-network endpoints:

- `GET /` — basic HTML device version summary
- `GET /status` — firmware, capabilities, IP, RSSI, heap, display config (`display` object), and artwork-decoder/performance diagnostics without secrets
- `POST /api/v2/telemetry` — authenticated (`telemetry_token`) PC, weather, and optional media telemetry
- `PUT /api/v2/display/config` — authenticated (`telemetry_token`) display settings persisted in NVS
- `POST /api/v2/media/artwork` — authenticated (`telemetry_token`) JPEG upload, limited to 24 KB and identified by `X-Artwork-ID`
- `GET /api/v2/media/control` — authenticated (`media_control_token`) media action (`action=previous|play_pause|next`)
- `GET /ir/on_off`, `/ir/timer`, `/ir/fan`, `/ir/cool`, `/ir/temp_up`, `/ir/temp_down` — authenticated (`media_control_token`) NEC IR transmitter triggers

The status response also includes an additive `performance` object containing full/partial redraw counts, render timing, maximum loop gap, minimum observed heap, and serial rejection/CRC counters, plus a `display` object reflecting current NVS/on-device display settings. Existing v2 senders can ignore these objects and remain compatible with v3 firmware.

Artwork is obtained from Windows SMTC, cropped to 112×112, JPEG-encoded, hashed, and sent only when its hash changes or the device cache is missing it.

Telemetry rejects unknown protocol versions, malformed sections, invalid percentages, negative rates, invalid playback states, and impossible media ranges. Missing sensor values are sent as JSON `null`.

USB uses the same protocol-v2 payloads through a binary-safe 921600-baud frame format with a magic header, message type, sequence number, payload length, and CRC32. The USB session supports authenticated capability/status discovery, telemetry, display configuration, JPEG artwork, time synchronization, persisted transport selection, acknowledgements, and touchscreen media commands. Arbitrary serial text is not mixed into this stream.

## Fonts

Roboto Condensed Regular/Bold arrays are committed in `src/ui_fonts.h`, so no SPIFFS/LittleFS font upload is needed. The character set covers Basic Latin, Latin-1, Latin Extended-A, Polish letters, and common punctuation. Japanese text is romanized by the sender because the firmware font intentionally remains a compact Latin font.

The source font and OFL license are in `assets/fonts`. To regenerate the firmware arrays, run the following from the root with Pillow installed.

```powershell
py tools\generate_fonts.py
```
