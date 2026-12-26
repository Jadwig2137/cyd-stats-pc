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

The page has two views. The display remembers the last one used.

- **Controls** (`MEDIA // CONTROL`) shows album artwork, title, artist, album, playback state, and progress. Previous, dynamic `PLAY`/`PAUSE`, and next commands are sent back to the Windows sender. Tap the upper part of the page, above the buttons, to open the lyrics view.
- **Lyrics** (`MEDIA // LYRICS`) shows a smaller cover, title, artist, progress, the previous, current, and next line, and the audio spectrum. Tap the content to return to the controls.

The lyrics area shows one of these messages when there are no lines:

| Message | Meaning |
| --- | --- |
| `Waiting for telemetry` | The display has started and has not received any data yet. |
| `Enable lyrics in Sources` | **Synced lyrics** is off in the Windows app, or the app is older than 4.0.0. |
| `No synced lyrics` | Lyrics are on, but there are none for this track. Appears about 9 seconds after the track changes, because the app may still be searching. |

The rest of the view keeps working. When the connection is lost, the current line stops along with the progress bar.

The spectrum appears only over USB. Its area stays empty over Wi-Fi, when **Audio spectrum** is off, and with reduced motion.

With a colourful cover, the progress bar, cover frame, current line, and spectrum use a colour taken from the cover. The `monochrome` theme ignores it.

Japanese hiragana, katakana, and kanji in media metadata are romanized on the PC before transmission. For example, `夜に駆ける` is displayed using Latin letters. Lyrics are romanized the same way. This is pronunciation-oriented romanization, not translation.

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

The status response also includes an additive `performance` object containing full/partial redraw counts, render timing, maximum loop gap, minimum observed heap, and serial rejection/CRC counters, plus a `display` object reflecting current NVS/on-device display settings. Existing v2 senders can ignore these objects and remain compatible with v3 and v4 firmware.

Artwork is obtained from Windows SMTC, cropped to 112×112, JPEG-encoded, hashed, and sent only when its hash changes or the device cache is missing it.

Telemetry rejects unknown protocol versions, malformed sections, invalid percentages, negative rates, invalid playback states, and impossible media ranges. Missing sensor values are sent as JSON `null`.

USB uses the same protocol-v2 payloads through a binary-safe 921600-baud frame format with a magic header, message type, sequence number, payload length, and CRC32. The USB session supports authenticated capability/status discovery, telemetry, display configuration, JPEG artwork, time synchronization, persisted transport selection, acknowledgements, and touchscreen media commands. Arbitrary serial text is not mixed into this stream.

### Telemetry fields added in 4.0.0

Both fields are optional parts of the `media` section. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `media.lyrics` | Missing or `null`: lyrics are off or the app is older. `[]`: no lyrics for this track. Otherwise up to six objects `{"t": seconds, "text": "..."}` in ascending order of `t`, with no repeated times. An empty `text` is an instrumental break. |
| `media.accent` | Cover colour as an RGB565 number from 1 to 65535, or `null`. |

`media.position_s` is the position at the moment the packet is sent. The app adds `Lyrics offset (ms)` to every `t`, so the display needs no offset setting. The firmware accepts `t` from -10 to 604800 and skips invalid lines without rejecting the packet. It moves between the received lines on its own until the next packet arrives. Lines are timed for normal playback speed; at other speeds they can be slightly off, most of all in the first seconds.

### Spectrum frame (USB type 12)

`SPECTRUM` = 12 goes from the app to the display with sequence 0 and exactly 32 bytes, one level (0–255) per band, lowest band first. The display never answers it with ACK or NACK, even before authentication or when the length is wrong. It fades the spectrum out after 500 ms without frames. A damaged frame gets no answer either, but it still counts in `serial_crc_errors`. There is no HTTP equivalent.

### Capabilities and compatibility

Firmware 4.0.0 adds three entries to `capabilities` in `/status`: `media_lyrics`, `media_accent`, and `audio_spectrum`. The app sends frame 12 only when `/status` in the current USB session lists `audio_spectrum`, so older firmware never receives it.

- **4.0.0 app with 3.0.1 firmware:** the firmware ignores the new telemetry fields and has no lyrics view.
- **3.0.1 app with 4.0.0 firmware:** the lyrics view shows `Enable lyrics in Sources`, the page keeps the theme colours, and there is no spectrum.

## Fonts

Roboto Condensed Regular/Bold arrays are committed in `src/ui_fonts.h`, so no SPIFFS/LittleFS font upload is needed. The character set covers Basic Latin, Latin-1, Latin Extended-A, Polish letters, and common punctuation. Japanese text is romanized by the sender because the firmware font intentionally remains a compact Latin font.

The source font and OFL license are in `assets/fonts`. To regenerate the firmware arrays, run the following from the root with Pillow installed.

```powershell
py tools\generate_fonts.py
```
