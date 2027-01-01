# CYD device guide

## Hardware

- ESP32-2432S028 (CYD)
- ILI9341 320×240 display
- XPT2046 touch controller
- 2.4 GHz Wi-Fi
- CH340/CP210x USB-to-serial connection

The interface is designed for landscape orientation. This board's touch wiring is not the common default SPI mapping; see [PINS.md](../PINS.md) before changing the firmware configuration.

## On-device interface

The display has three looks, which you choose in **Settings → Display → Look** or in the Windows app. They show the same information.

![The three looks: Big type, Gauges and Levels](looks.png)

**Big type** and **Gauges** have the Home, Plugins, Media, and Settings tabs at the bottom, where an [alert banner](#alert-banner) can cover them. **Levels** has them on the left edge. One touch triggers one action; holding a finger on the screen does not repeat it.

With **Follow music** on, the display also opens Media when music starts and returns from it to Home when the music has been off for 10 seconds. A tapped tab stays until the music next starts or stops, and Settings is never left, except under the [clock](#clock-while-the-pc-is-locked). The [README](../README.md#follow-music) lists all the rules and what counts as music.

### Home

Shows the most important PC readings at a glance. Choose one of three layouts:

- **Balanced** combines CPU (+ CPU temp), GPU (+ GPU temp), VRAM (`used / total`), memory, network/disk activity, weather, and media.
- **Performance** gives the four main hardware readings (CPU, GPU, VRAM, Memory) more space.
- **Media** prioritizes the current track and artwork while retaining compact CPU, GPU, VRAM, and Memory cards.

### Plugins

Shows pages from plugins that run in the Windows app. They take turns, 15 seconds each by default. The top line shows the page title and its place, such as `2 of 4`. The page has no buttons.

When there is no page, a message says why:

| Message | Meaning |
| --- | --- |
| `Waiting for the PC` | The display has started and has not received any data yet. |
| `Use the latest Windows app` | Data arrives, but no plugin messages. The app is older than 5.0.0. It can also appear for a moment after connecting. |
| `No plugins installed` | No plugin has anything to show. They may also be turned off. |
| `Offline` | The connection was lost while no page was shown. |

When the connection is lost, the last page stays and `Offline` appears at the top.

### Alert banner

A plugin alert shows a banner at the bottom of Home, Media, and Settings, and on the [clock](#clock-while-the-pc-is-locked). Plugins has no banner, and the page of that plugin comes to the front.

| Icon | Meaning |
| --- | --- |
| Warning triangle | Something needs you, such as a coding agent waiting for an answer |
| Clock | The PC is slow |
| Check mark | Something has finished |

Tap the banner to hide it. The same alert does not come back until the display restarts, but a new one does.

An alert can wake the display during scheduled sleep. It goes back to sleep when the alert ends or the connection is lost. While the display is awake for an alert, tap the banner to hide it and let the display sleep again. "Finished" alerts never wake it.

### Media

The page has two views. The display remembers the last one used.

- **Controls** shows album artwork, title, artist, album, source, and progress. Previous, play/pause, and next commands are sent back to the Windows sender. Tap the upper part of the page, above the buttons, to open the lyrics view.
- **Lyrics** shows a smaller cover, title, artist, progress, the previous, current, and next line, and the audio spectrum. Tap the content to return to the controls. In breaks and for songs without lyrics it shows the [music stage](#music-stage).

The lyrics area shows one of these messages when there are no lines:

| Message | Meaning |
| --- | --- |
| `Waiting for the PC` | The display has started and has not received any data yet. |
| `Enable lyrics in Sources` | **Synced lyrics** is off in the Windows app, or the app is older than 4.0.0. |
| `No synced lyrics` | Lyrics are on, but there is no track. A song without lyrics shows the [music stage](#music-stage) instead. |

The rest of the view keeps working. When the connection is lost, the current line stops along with the progress bar.

The spectrum appears only over USB. Its area stays empty over Wi-Fi, when **Audio spectrum** is off, and with reduced motion.

#### Music stage

With **Synced lyrics** on, the lyrics view fills the moments without words.

- **Break:** an intro or an empty lyric line of at least 5 seconds. Since 5.5.0 the app also adds an empty line where a sung line ends long before the next one. A large spectrum takes the place of the three lines, while the cover, title, and progress stay. Three dots above the bars count up: none is lit at the start and one more after each quarter of the break. Before 5.4.1 they were below the bars and went out one by one. The lines return 1 second before the next one. An empty line after the last words shows the spectrum without dots. In Levels, a dot that is not lit is an outline.
- **Song without lyrics:** the cover at its full 112×112 pixels, with title and artist next to it and the progress and spectrum below.
- **Searching:** for up to about 9 seconds after a track change or a restart of the app, the break layout without dots. The cover layout also follows after those 9 seconds when the player reports no position, even if the song has lyrics.

The large bars need USB and **Audio spectrum** on. With **Audio spectrum** off, their space stays empty. Over Wi-Fi and with reduced motion there are no bars: a break shows only the dots, in the middle, and a song without lyrics shows the cover and texts, centred in height. Growing and shrinking takes about 0.4 seconds, or happens at once with **Animations** off. While paused, the layout stays and the bars sink to zero.

With a colourful cover, Big type and Gauges use a colour taken from the cover for the progress and the current line. Levels fills the whole page with it.

Since 5.5.0, a line with word times fills with this colour word by word. Words that are not sung yet are white in Big type, cream in Gauges and a paler ink in Levels.

Japanese hiragana, katakana, and kanji in media metadata are romanized on the PC before transmission. For example, `夜に駆ける` is displayed using Latin letters. The same goes for the romaji of lyrics. This is pronunciation-oriented romanization, not translation.

#### Japanese lyrics

Since 5.3.0, Japanese lines appear in their original script. The current line stands on one row or two with small romaji under it, the previous and next line are smaller. If the romaji needs two rows, the previous line gives up its place. The choice between script, romaji and both is made in the app under **Sources → Japanese lyrics**.

![Japanese lyrics in the three looks](japanese-lyrics.png)

The PC draws these lines. A line whose picture is not there yet appears in romaji, and the picture then comes in like a new line.

### Settings

Settings are split into three tabs so every option fits on the screen:

- **Display:** look, home layout, animations, reduced motion, brightness (`Auto`, `20%`, `40%`, `60%`, `80%` or `100%`; `Auto` never goes below 40%) and follow music
- **Alerts:** CPU, GPU, GPU-temperature, and memory thresholds, plus threshold reset
- **Device:** scheduled sleep, start/end times, active connection (`USB`, IP and Wi-Fi signal, or `Reconnecting`), firmware version, and free memory with the OTA state (`OTA on`, or `OTA off` in `usb_only` mode or when no telemetry token is configured)

**Animations** covers all movement, such as gliding numbers, sliding tabs and rising lyric lines. **Reduced motion** turns it off too and also hides the spectrum, including the large one of the music stage. On Home, a GPU temperature or RAM use far above its limit blinks red. This is a warning, so only **Reduced motion** stops it, and the tile stays red.

On-device changes persist across restarts. Choose **Display → Sync from CYD** in the Windows app to copy them to the PC.

### Clock while the PC is locked

Since 5.4.0, the whole display is a clock with the date and the weather while the PC is locked. Big type has a line under the time that fills within a minute, Gauges a ring that does the same, and Levels two tanks for the hour and the minute.

- The clock lies over the open page. After unlocking you see that page again. It has no tabs.
- A tap shows the page. While the PC is locked every tap counts, also one on a tab, and the clock is back 30 seconds after the last one.
- A tap on an alert banner only hides the banner.
- Lyrics of music that is playing stay. Music that starts under the clock opens the lyrics if **Follow music** is on, also when Settings is the open page.
- There is no clock until the display knows the time. The app sends it when it connects over USB; over Wi-Fi it comes from the time server.
- After 5 seconds without data the page with its message replaces the clock, and after 30 seconds the display goes dark. Scheduled sleep stays dark as well.
- The clock stands still during an update over Wi-Fi.

The app has the switch for it, **Display → Clock while locked**. The display has none.

## OTA updates

Over-the-air updates require a telemetry token: it is the password for ArduinoOTA and for ElegantOTA (user `admin`). Firmware built without a token has OTA off: ElegantOTA is not started and ArduinoOTA, which also provides mDNS, is locked with a random password that is never shown. Flash such a board over USB.

## API

The firmware exposes these local-network endpoints:

- `GET /` — basic HTML device version summary
- `GET /status` — firmware, capabilities, IP, RSSI, heap, display config (`display` object), and artwork-decoder/performance diagnostics without secrets
- `POST /api/v2/telemetry` — authenticated (`telemetry_token`) PC, weather, and optional media telemetry
- `PUT /api/v2/display/config` — authenticated (`telemetry_token`) display settings persisted in NVS
- `POST /api/v2/media/artwork` — authenticated (`telemetry_token`) cover upload identified by `X-Artwork-ID`: `image/jpeg` up to 24 KB, or `image/x-rgb565` with exactly 25,088 bytes
- `POST /api/v2/media/lyric`: authenticated (`telemetry_token`) picture of a lyric line as Base64 in `text/plain`, see [lyric pictures](#lyric-pictures-usb-type-14-and-http)
- `POST /api/v2/plugin`: authenticated (`telemetry_token`) plugin page and alert, limited to 4096 bytes
- `GET /api/v2/media/control` — authenticated (`media_control_token`) media action (`action=previous|play_pause|next`)
- `GET /ir/on_off`, `/ir/timer`, `/ir/fan`, `/ir/cool`, `/ir/temp_up`, `/ir/temp_down` — authenticated (`media_control_token`) NEC IR transmitter triggers

The status response also includes an additive `performance` object containing full/partial redraw counts, render timing, maximum loop gap, minimum observed heap, and serial rejection/CRC counters (from 5.2.0 also `last_spectrum_render_ms` and `max_spectrum_render_ms`, the time for one spectrum frame, which the other render times do not include), plus a `display` object reflecting current NVS/on-device display settings. Existing v2 senders can ignore these objects and remain compatible with v3, v4 and v5 firmware.

Artwork is obtained from Windows SMTC, cropped to 112×112, hashed, and sent only when its hash changes or the device cache is missing it. Firmware 5.1.0 lists `cover_rgb565` in `capabilities` and gets finished RGB565 pixels, row by row, two bytes each with the low byte first. Older firmware gets a JPEG. Over USB both use the artwork frame, and the size of 25,088 bytes marks the pixels.

Telemetry rejects unknown protocol versions, malformed sections, invalid percentages, negative rates, invalid playback states, and impossible media ranges. Missing sensor values are sent as JSON `null`.

USB uses the same protocol-v2 payloads through a binary-safe 921600-baud frame format with a magic header, message type, sequence number, payload length, and CRC32. The USB session supports authenticated capability/status discovery, telemetry, display configuration, JPEG artwork, time synchronization, persisted transport selection, acknowledgements, and touchscreen media commands. Arbitrary serial text is not mixed into this stream.

### Telemetry fields added in 4.0.0

Both fields are optional parts of the `media` section. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `media.lyrics` | Missing or `null`: lyrics are off or the app is older. `[]`: no lyrics for this track. Otherwise up to six objects `{"t": seconds, "text": "..."}` in ascending order of `t`, with no repeated times. An empty `text` is an instrumental break. |
| `media.accent` | Cover colour as an RGB565 number from 1 to 65535, or `null`. |

`media.position_s` is the position at the moment the packet is sent. The app adds `Lyrics offset (ms)` to every `t`, so the display needs no offset setting. The firmware accepts `t` from -10 to 604800 and skips invalid lines without rejecting the packet. It moves between the received lines on its own until the next packet arrives. Lines are timed for normal playback speed; at other speeds they can be slightly off, most of all in the first seconds.

### Fields added in 5.2.0

Both fields are optional. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `media.follow` | `true` when the current source counts as music: every app that is not a browser, or a browser while the track has synced lyrics. Missing or `false`: the display does not follow. |
| `follow_music` | Display setting, `true` or `false`, in `PUT /api/v2/display/config`, in the USB display configuration and in the `display` object of `/status`. If it is missing, the display keeps its saved value. On by default. |

The display follows while `media.state` is `playing` and `media.follow` is `true`.

### Fields added in 5.3.0

All of them are optional. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `media.lyrics[].id` | Whole number from 1 to 4294967295 that stands for the line in Japanese script. Equal lines have the same number. Missing for lines without a picture. |
| `media.romaji` | `false` hides the romaji under a picture. Missing: shown. |
| `lyric_pictures` in the answer to telemetry | The pictures the display is missing. Missing itself when nothing is needed. |

### Field added in 5.4.0

It is at the top level of the telemetry message, not inside `media`. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `locked` | `true` while the PC is locked and **Clock while locked** is on. Missing or `false`: the PC counts as unlocked. |

A change is sent at once, not with the next regular message.

### Field added in 5.5.0

It is optional. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `media.lyrics[].words` | Text such as `"0:0,5:32,8:61"`: for each word the character of `text` where it starts, counted from 0, and the hundredths of a second after `t` when it starts. The first word starts at character 0, characters ascend and times never descend. At most 32 words. Missing: the whole line has one colour. |

The app sends at most 64 words per message, the current line first. The firmware ignores damaged `words` and keeps the line. The largest message takes about 5.2 KB of the 12 KB for its JSON document.

### Lyric pictures (USB type 14 and HTTP)

The display orders pictures in its answer to telemetry, over USB and Wi-Fi:

```json
{"ok":true,"lyric_pictures":{"set":1,"width":296,"size":28,"height":52,"small":16,"center":false,"need":[[3735928559,0],[305419896,1]]}}
```

| Member | Meaning |
| --- | --- |
| `set` | Number of these sizes. It changes with the look. |
| `width` | Widest row in pixels |
| `size`, `height` | Letter size of a current line on one row, and the tallest picture of a current line. Two rows hold letters of up to `height / 2 - 2`. |
| `small` | Letter size of the lines above and below |
| `center` | `true` when two rows are centred on each other |
| `need` | Up to 7 pairs of `id` and kind, the most urgent first. Kind 0 is the current line, kind 1 a line above or below. |

The app answers with one message for each picture, `LYRIC` = 14 over USB or `POST /api/v2/media/lyric` over Wi-Fi. Over Wi-Fi the message is Base64 text, because the web server of the board blocks for seconds when it receives raw bytes. Numbers are little endian:

| Bytes | Content |
| --- | --- |
| 0 to 3 | `id` |
| 4 | `set` |
| 5 | Kind |
| 6 to 7 | Width in pixels |
| 8 | Height in pixels, at most `height`, or `small + 2` for kind 1 |
| from 9 | Rows with 2 bits of coverage per pixel, the first pixel in the highest bits. Each row is padded to a whole byte. |

Every message is answered. The display accepts and ignores a picture that it no longer needs or that belongs to another `set`, and refuses a damaged one. The app sends a refused picture up to three times. It keeps 3 current lines and 4 small ones, always two lines in advance.

### Spectrum frame (USB type 12)

`SPECTRUM` = 12 goes from the app to the display with sequence 0 and exactly 32 bytes, one level (0–255) per band, lowest band first. The display never answers it with ACK or NACK, even before authentication or when the length is wrong. It fades the spectrum out after 500 ms without frames. A damaged frame gets no answer either, but it still counts in `serial_crc_errors`. There is no HTTP equivalent.

### Plugin messages (USB type 13 and HTTP)

`PLUGIN` = 13 over USB and `POST /api/v2/plugin` over Wi-Fi carry the same JSON: one page and one alert, either of which can be `null`. Unlike the spectrum, every message is answered. The display draws what it gets. Rotation, permissions, and the choice of alert are up to the app. See the [plugin format](plugins/format.md) for the fields.

While the display has no plugin content for the current connection, its replies to telemetry include `"plugin_sync": true`, and the app sends the latest message again.

`trend_seconds` in the display settings is left over from the removed Trends page. The firmware still accepts, saves, and reports it so that older apps keep working. It changes nothing on the screen.

### Field added in 5.6.0

It is optional. The protocol version is still 2.

| Field | Value |
| --- | --- |
| `weather.precipitation` | `{"minutes": 25, "kind": "rain"}`: rain or snow (`"snow"`) starts in that many minutes, a multiple of 5 from 0 to 60. 0 means less than 5 minutes. Missing: nothing starts within an hour, or it already falls. The firmware ignores damaged values and keeps the rest of the message. |

### Capabilities and compatibility

Firmware 5.1.0 replaces the three themes with three looks. The `theme` field keeps its values: `cyberpunk` is Big type, `dark_neon` is Gauges and `monochrome` is Levels. The new capability `cover_rgb565` is described under [API](#api). Any mix of 5.0.0 and 5.1.0 works, but the older side shows the old names.

Firmware 5.6.0 announces rain and snow, with no new capability. Older firmware ignores the field, and an older app does not send it.

Firmware 5.5.0 adds lyrics word by word, with no new capability. Older firmware ignores the word times, and an older app does not send them. In both cases the current line has one colour.

Firmware 5.4.0 adds the clock while the PC is locked, with no new capability. A 5.4.0 app with older firmware, or an older app with 5.4.0 firmware, works like the older of the two, without the clock.

Firmware 5.3.0 adds lyrics in Japanese script, with no new capability: the app sends pictures only to a display that orders them. With an older app or older firmware, Japanese lyrics stay in romaji.

Firmware 5.2.0 adds following the music and the music stage, with no new capability. A 5.2.0 app with 5.1.0 firmware works like 5.1.0, because the display ignores the new fields. With a 5.1.0 app and 5.2.0 firmware the music stage works, but the display does not follow the music.

Firmware 5.0.0 adds `plugin_pages` to `capabilities` in `/status` and removes `extended_trends`. The app sends plugin messages only to a display that lists `plugin_pages`.

- **5.0.0 app with older firmware:** the display gets no plugin messages. Everything else works as before.
- **Older app with 5.0.0 firmware:** the Plugins page shows `Use the latest Windows app`.

Firmware 4.0.0 added three entries to `capabilities` in `/status`: `media_lyrics`, `media_accent`, and `audio_spectrum`. The app sends frame 12 only when `/status` in the current USB session lists `audio_spectrum`, so older firmware never receives it.

- **4.0.0 or newer app with 3.0.1 firmware:** the firmware ignores the new telemetry fields and has no lyrics view.
- **3.0.1 app with 4.0.0 or newer firmware:** the lyrics view shows `Enable lyrics in Sources`, the page keeps the theme colours, and there is no spectrum.

## Fonts

Barlow Condensed, Rubik and Archivo glyphs are committed in `src/ui_fonts.h`, so no SPIFFS/LittleFS font upload is needed. The character set covers Basic Latin, Latin-1, Latin Extended-A, Polish letters, and common punctuation. The firmware font intentionally remains a compact Latin font, so the sender romanizes Japanese titles and draws [Japanese lyrics](#japanese-lyrics) itself, with Yu Gothic UI from Windows.

The source font and OFL license are in `assets/fonts`. To regenerate the firmware arrays, run the following from the root with Pillow installed.

```powershell
py tools\generate_fonts.py
```
