# CYD PC Stats v4: Precision Telemetry Instrument Design Specification

## 1. Design Direction & Dial Profile (R-37)

- **Design Read**: Embedded 320x240 ESP32 PC telemetry instrument for desktop builders, in a Precision Telemetry Instrument style, dial ENERGY 2 / RHYTHM 2 / MOTION 1.
- **Dials**:
  - **ENERGY 2 (Balanced)**: Matte instrument surfaces, 1px structural hairlines, crisp tabular numbers, and restrained theme accents reserved for focal readouts, active selection bars, and threshold alerts.
  - **RHYTHM 2 (Consistent with Deliberate Breaks)**: Every screen pairs one dominant focal readout or artwork bay with calm secondary rows or strips rather than repeating identical equal-weight cards.
  - **MOTION 1 (Static / Minimal)**: Immediate page cuts, optional 250 ms numeric smoothing (`approach()`), and zero endless 500 ms alert blink loops. The audio spectrum in the Media lyrics view is the one documented exception (Section 6.4). It is off with `reducedMotion`.
- **Identity Motif**: 1px hairline chassis dividers paired with a 30 px / 20 px / 14 px / 10 px Roboto Condensed tabular hierarchy and flat segmented threshold bars.

---

## 2. Hardware, Rendering & Protocol Contracts

### 2.1 Display & Touch Hardware
- **Panel**: ILI9341 320x240 TFT (`tft.setRotation(1)`, `tft.invertDisplay(true)`), 16-bit RGB565 color space (`uint16_t`).
- **Backlight**: PWM on `TFT_BL` (GPIO 21), `MINBRIGHT = 10`, auto LDR (`LDR_PIN = 34`) or stepped manual `20% / 40% / 60% / 80% / 100%`, idle backlight off (`AUTO_BACKLIGHT_OFF_AFTER_MS = 30000`) and scheduled sleep (`sleepEnabled`, `sleepStart`, `sleepEnd`).
- **Touch**: XPT2046 resistive controller (one action per touch, `60 ms` release debounce). Screen coordinate mapping clamps to display bounds: `x = constrain(map(rawY, 300, 3800, 0, 319), 0, 319)`, `y = constrain(map(rawX, 300, 3800, 0, 239), 0, 239)`. Touch hits on the top header (`y < 28`) are ignored except for waking a dim backlight (`backlightOff`).

### 2.2 Font Assets & Smooth-Font Rendering
Keep `src/ui_fonts.h` unchanged. All four embedded VLW smooth fonts originate from `assets/fonts/RobotoCondensed-wght.ttf` via `tools/generate_fonts.py` (359 glyphs covering Basic Latin, Latin-1, Latin Extended-A / Polish, and romanized Japanese output):

| Enum Role | Embedded VLW Array | Point Size | Weight | Ascent | Descent | Line Height | Cap Height | Digit Advance |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `FONT_SMALL` | `RobotoCondensedRegular10` | 10 px | 400 | 10 px | 3 px | 13 px | 7 px (`y+3..y+10`) | 5 px |
| `FONT_BODY` | `RobotoCondensedRegular14` | 14 px | 400 | 13 px | 4 px | 17 px | 10 px (`y+3..y+13`) | 7 px |
| `FONT_VALUE` | `RobotoCondensedBold20` | 20 px | 700 | 19 px | 5 px | 24 px | 14 px (`y+5..y+19`) | 10 px |
| `FONT_HERO` | `RobotoCondensedBold30` | 30 px | 700 | 28 px | 8 px | 36 px | 22 px (`y+6..y+28`) | 15 px |

**Smooth-Font Invariant**:
- Always render text with `tft.setTextColor(color, localBackground, false)` so `bgfill` stays disabled and edge anti-aliasing blends accurately against the exact local surface (`background`, `panel`, `panelAlt`, `primary`, or `danger`).
- Always erase dynamic transparent text regions with `tft.fillRect(...)` matching `localBackground` before repainting updated text, and fit strings via `fitText()` (UTF-8 aware `...` ellipsis).

### 2.3 Preserved Protocol v2 Contracts
- **Theme API IDs**: `"cyberpunk"`, `"dark_neon"`, `"monochrome"`
- **Home Layout API IDs**: `"balanced"`, `"performance"`, `"media"`
- **Pages**: 4 touch pages (`0`: Home, `1`: Trends, `2`: Media, `3`: Settings with Display / Alerts / Device tabs)
- **Artwork**: Native `112x112` JPEG decoded via `TJpgDec` at scale 1, or at scale 2 for the `56x56` cover in the lyrics view (`MAX_ARTWORK_BYTES = 24 KB`, `X-Artwork-ID`, USB `SERIAL_ARTWORK`)
- **All Telemetry, Weather, Media & Settings Fields**: CPU `%` and temp, GPU `%` and temp (`gpuFan` / `gpuPower` preserved in struct), VRAM `used / total`, Memory `%` and `used / total`, Net `RX / TX`, Disk `R / W`, Weather (`temperature`, `units`, `description`, `weather_code`, `is_day`, `available`), Media (`title`, `artist`, `album`, `source`, `state`, `position_s`, `duration_s`, `artwork_id`), Media actions (`previous`, `play_pause`, `next`), Display settings (`animations`, `reduced_motion`, `brightness_mode`, `manual_brightness`, `trend_seconds`, `alert_thresholds`, `sleep`), Device diagnostics (`transportMode`, `mediaOverUsb`, `WiFi.localIP()`, `WiFi.RSSI()`, `FIRMWARE_VERSION`, `ESP.getFreeHeap()`, OTA status), and all HTTP/USB/NVS keys.
- **v4 Additions (still protocol 2)**: `media.lyrics` (up to 6 `{t, text}` lines), `media.accent` (RGB565 or `null`), and USB frame `SPECTRUM = 12` (32 levels, never answered). Field rules are in `docs/device.md`.

---

## 3. RGB565 Color System & Verified WCAG AA Contrast

All colors below are specified as exact 16-bit RGB565 values (`0xXXXX`) paired with the actual bit-replicated RGB888 hex rendered by the ILI9341 controller (`r=(r5<<3)|(r5>>2)`, `g=(g6<<2)|(g6>>4)`, `b=(b5<<3)|(b5>>2)`). Every pairing was verified with `contrast-check.py`.

### 3.1 Palette Cap Compliance (R-29)
- **`cyberpunk` (Matte Slate + Cyan-Amber)**: 1 accent (`primary` Cyan `#31E7FF`), 3 core colors (`secondary`/`warning` Amber `#FFB631`, `good` Mint `#42E79C`, `danger` Coral `#FF657B`), plus neutrals (`background`, `panel`, `panelAlt`, `grid`, `text`, `muted`, `tertiary` pale steel `#C6DBE7`). Eliminates the purple-blue gradient and 6-hue neon border slop of the prior theme.
- **`dark_neon` (True Carbon + Phosphor Mint-Amber)**: 1 accent (`primary`/`good` Phosphor Mint `#39F794`), 2 core colors (`secondary`/`warning` Amber-Orange `#FFAA39`, `danger` Coral `#FF6173`), plus neutrals (`background`, `panel`, `panelAlt`, `grid`, `text`, `muted`, `tertiary` pale ash `#D6E3DE`).
- **`monochrome` (Daylight Matte Paper + Carbon Ink)**: 0% chroma achromatic palette providing a genuine bright-room light theme (`background` Warm Paper `#F7F7EF`, `panel` Stone `#E7E7DE`, `panelAlt` Inset Stone `#D6D7CE`, `grid` Graphite Rule `#73756B`, `text`/`primary`/`good`/`danger` Carbon Ink `#101010`, `secondary` Charcoal `#393831`, `muted`/`tertiary` Slate `#4A4942`, `warning` Deep Charcoal `#292C29`). Active states and alerts invert cleanly (`#F7F7EF` ink on `#101010` fill).

### 3.2 Exact Theme Values (`struct Theme`)

| Role | `cyberpunk` | `dark_neon` | `monochrome` |
| :--- | :--- | :--- | :--- |
| `background` | `0x0862` (`#080C10`) | `0x0841` (`#080808`) | `0xF7BD` (`#F7F7EF`) |
| `panel` | `0x10C4` (`#101821`) | `0x10A3` (`#101418`) | `0xE73B` (`#E7E7DE`) |
| `panelAlt` | `0x1926` (`#182431`) | `0x1904` (`#182021`) | `0xD6B9` (`#D6D7CE`) |
| `primary` | `0x373F` (`#31E7FF`) | `0x3FB2` (`#39F794`) | `0x1082` (`#101010`) |
| `secondary` | `0xFDA6` (`#FFB631`) | `0xFD47` (`#FFAA39`) | `0x39C6` (`#393831`) |
| `tertiary` | `0xC6DC` (`#C6DBE7`) | `0xD71B` (`#D6E3DE`) | `0x4A48` (`#4A4942`) |
| `text` | `0xEFBE` (`#EFF7F7`) | `0xF7DE` (`#F7FBF7`) | `0x1082` (`#101010`) |
| `muted` | `0x9D56` (`#9CAAB5`) | `0x9D35` (`#9CA6AD`) | `0x4A48` (`#4A4942`) |
| `good` | `0x4733` (`#42E79C`) | `0x3FB2` (`#39F794`) | `0x1082` (`#101010`) |
| `warning` | `0xFDA6` (`#FFB631`) | `0xFD47` (`#FFAA39`) | `0x2965` (`#292C29`) |
| `danger` | `0xFB2F` (`#FF657B`) | `0xFB0E` (`#FF6173`) | `0x1082` (`#101010`) |
| `grid` | `0x63B1` (`#63758C`) | `0x636E` (`#636D73`) | `0x73AD` (`#73756B`) |

### 3.3 Verified Contrast Matrix (`contrast-check.py`, RGB565-Quantized)
Thresholds: Normal text (10 px / 14 px) `>= 4.5:1`; Large text (20 px / 30 px) `>= 3.0:1`; Non-text boundaries / rules / chart traces `>= 3.0:1`.

| Pairing (`fg` on `bg`) | `cyberpunk` | `dark_neon` | `monochrome` | Standard & Verdict |
| :--- | :--- | :--- | :--- | :--- |
| `text` on `background` | 18.05:1 | 19.17:1 | 17.67:1 | Normal >= 4.5 (PASS) |
| `text` on `panel` | 16.45:1 | 17.70:1 | 15.30:1 | Normal >= 4.5 (PASS) |
| `text` on `panelAlt` | 14.46:1 | 15.86:1 | 13.11:1 | Normal >= 4.5 (PASS) |
| `muted` on `background` | 8.25:1 | 8.08:1 | 8.40:1 | Normal >= 4.5 (PASS) |
| `muted` on `panel` | 7.52:1 | 7.46:1 | 7.27:1 | Normal >= 4.5 (PASS) |
| `muted` on `panelAlt` | 6.61:1 | 6.68:1 | 6.23:1 | Normal >= 4.5 (PASS) |
| `primary` on `background` | 13.08:1 | 14.22:1 | 17.67:1 | Normal >= 4.5 (PASS) |
| `primary` on `panel` | 11.92:1 | 13.13:1 | 15.30:1 | Normal >= 4.5 (PASS) |
| `primary` on `panelAlt` | 10.49:1 | 11.76:1 | 13.11:1 | Normal >= 4.5 (PASS) |
| `secondary` on `panel` | 10.21:1 | 9.74:1 | 9.46:1 | Normal >= 4.5 (PASS) |
| `tertiary` on `panel` | 12.50:1 | 14.01:1 | 7.27:1 | Normal >= 4.5 (PASS) |
| `good` on `panel` | 11.19:1 | 13.13:1 | 15.30:1 | Normal >= 4.5 (PASS) |
| `warning` on `panel` | 10.21:1 | 9.74:1 | 11.36:1 | Normal >= 4.5 (PASS) |
| `warning` on `panelAlt` | 8.98:1 | 8.73:1 | 9.73:1 | Normal >= 4.5 (PASS) |
| `danger` on `panel` | 6.30:1 | 6.35:1 | 15.30:1 | Normal >= 4.5 (PASS) |
| `danger` on `panelAlt` | 5.54:1 | 5.69:1 | 13.11:1 | Normal >= 4.5 (PASS) |
| `background` on `primary` (inverse badge) | 13.08:1 | 14.22:1 | 17.67:1 | Normal >= 4.5 (PASS) |
| `background` on `danger` (inverse alert/offline) | 6.91:1 | 6.88:1 | 17.67:1 | Normal >= 4.5 (PASS) |
| `grid` on `background` (rule / border) | 4.16:1 | 3.78:1 | 4.35:1 | Non-text >= 3.0 (PASS) |
| `grid` on `panel` (divider / plot frame) | 3.79:1 | 3.49:1 | 3.76:1 | Non-text >= 3.0 (PASS) |
| `grid` on `panelAlt` (tab / active border) | 3.33:1 | 3.13:1 | 3.23:1 | Non-text >= 3.0 (PASS) |

### 3.4 Cover Accent (Media Content Only)
- **Source**: `media.accent`, picked by the Windows app from the album cover. The app lightens the dominant saturated color until it reaches `>= 4.5:1` on the dark theme panels. A colorless cover sends `null`.
- **Applies to**: progress bar fill, artwork frame while playing, center transport button, current lyric line, and spectrum bars on the Media page (`currentPage == 2`), plus the progress bar and artwork frame of the Home `media` layout.
- **Does not apply to**: header, nav bar, `PREV` / `NEXT`, status text, alerts, and everything else. These keep the theme roles.
- **Fallback**: with `null` or a missing field, the progress bar uses `secondary` and the other elements use `primary`.
- **`monochrome` ignores it**: the palette is achromatic and its surfaces are light, so an accent tuned for dark panels would fail contrast.

---

## 4. Layout System, Spacing & Corner Geometry

- **Outer Horizontal Gutter**: `8 px` on both sides (`x = 8..311`, `304 px` active content width).
- **Vertical Structural Bands**:
  - **Top Header**: `y = 0..27` (`28 px` tall; `y = 0..26` fill, `y = 27` full-width `1 px` `colors.grid` hairline).
  - **Content Viewport**: `y = 28..203` (`176 px` tall). Minimum `4 px` breathing gap below header (`y = 32`) and above nav (`y = 200` max bottom).
  - **Bottom Nav Bar**: `y = 204..239` (`36 px` tall; `y = 204` full-width `1 px` `colors.grid` hairline, `y = 205..239` four `80 px` touch targets).
- **Corner Radius Scale (R-11)**:
  - `2 px` subtle chamfer on content panels (`drawRoundRect(..., 2, ...)`), settings tabs, and Media transport buttons.
  - `0 px` sharp rectangles on header, nav bar, header status badges, active alert tags, progress bar tracks, plot frames, spectrum bars, and `112x112` / `56x56` artwork frames.
- **No Decorative Left Stripes**: A `2 px` left edge stripe appears ONLY when an active alert threshold is breached (paired with `! ALERT` tag), never as passive decoration.

---

## 5. RenderScheduler & Dirty-Region Architecture

Keep `RenderScheduler` and all `RenderDirty` flags in `src/render_scheduler.h` intact, with **exactly one** `tft.fillScreen(colors.background)` call inside `redrawFull()`.

| `RenderDirty` Flag | Trigger Condition | Exact Repaint Bounds (`x, y, w, h`) | Clear Rule (`localBackground`) |
| :--- | :--- | :--- | :--- |
| `RENDER_FULL` | Boot, page or Media view switch, theme/layout/settings change, wake | `(0, 0, 320, 240)` | `tft.fillScreen(colors.background)` once |
| `RENDER_HEADER` | Clock minute change, `stale()` transition, boot-to-live, Wi-Fi/USB change | `(0, 0, 320, 27)` via `drawHeaderDynamic()` | `fillRect(0, 0, 320, 27, colors.panel)` (`y=27` hairline untouched) |
| `RENDER_HOME` | Telemetry packet on Home, or stale/boot state change on Home | `(8, 32, 304, 169)` excluding Home-Media artwork | Repaints each Home panel (`colors.panel`) or status banner |
| `RENDER_HOME_METRICS` | 250 ms numeric smoothing tick (`approach()`) on Home | Layout-specific compute bays only (no Weather/Media/I/O repaint) | Fills inside metric bay `colors.panel` before text |
| `RENDER_TRENDS` | 1 Hz sample append while on Trends (`currentPage == 1`) | Plot deck `(8, 63, 304, 137)` | Clears each `32 px` row band `(0, y0, 320, 32)` in `colors.background` |
| `RENDER_MEDIA_ARTWORK` | `media.artworkId` / JPEG cache updated on Media or Home-Media | `(8, 34, 112, 112)` | Fills `(8, 34, 112, 112)` before `TJpgDec` or placeholder |
| `RENDER_MEDIA_DETAILS` | `title` / `artist` / `album` / `source` / `state` change on Media | Right card `(126, 34, 186, 112)` + transport `(8, 154, 304, 44)` | Repaints card `colors.panel` + `drawMediaControls()` |
| `RENDER_MEDIA_PROGRESS` | 1 Hz playback timeline tick while `media.playing && !stale()` | Progress sub-band inside card `(133, 117, 172, 24)` | `fillRect(133, 117, 172, 24, colors.panel)` before bar + timers |
| `RENDER_SETTINGS` | Transport/Wi-Fi/stale flip while on Settings (`currentPage == 3`) | Tabs + 6 rows `(8, 32, 304, 170)` via `drawSettingsContent()` | Clears `(0, 28, 320, 176)` without re-calling `drawHeader()` |
| `RENDER_MEDIA_LYRICS` | Current line, received lines or empty message change in the lyrics view | Only the changed rows: previous `(7, 91, 305, 18)`, current `(7, 111, 305, 50)`, next `(7, 161, 305, 18)` | Clears each changed row in `colors.background` before text |
| `RENDER_MEDIA_FRAME` | Play/pause or accent change on Media or Home-Media | `1 px` artwork frame | Redraws the frame only |
| `RENDER_MEDIA_SPECTRUM` | Accent change in the lyrics view | Visible part of the bars in `(17, 181, 286, 20)` | Recolors the bars. New levels are drawn outside the scheduler, at most every 50 ms |
| `RENDER_NAV` | Alert banner appears, changes or ends | `(0, 204, 320, 36)` via `drawNav()` | Fills the whole band with the banner or the tabs |

The Media flags keep their triggers in the lyrics view but repaint its own bounds:

| `RenderDirty` Flag | Repaint Bounds in the Lyrics View |
| :--- | :--- |
| `RENDER_MEDIA_ARTWORK` | `(8, 32, 56, 56)` |
| `RENDER_MEDIA_DETAILS` | Title and artist `(71, 31, 241, 42)`, then bar and timer |
| `RENDER_MEDIA_PROGRESS` | Bar and timer `(72, 76, 240, 13)` |

**Spectrum bars** repaint inside `(17, 181, 286, 20)`: only the bars whose height changed, at most once every 50 ms. They never trigger a repaint of the lyrics or the header.

### Bug Fixes Addressed by This Spec
1. **Endless 500 ms Alert Blink Loop Removed**: Replace `lastBlinkMillis` 500 ms `blinkState` toggle in `loop()` with steady semantic alert presentation (`!` tag + alert border + `danger` bar and `gpuTemp` highlight when `gpuTemp >= gpuTempAlert`) conforming to MOTION 1 and `reducedMotion`.
2. **Header Overlap & Dynamic Height Parity**: `drawHeaderDynamic()` fills `(0, 0, 320, 27)` and `drawHeader()` draws `y = 27` hairline once; title width caps at `128 px` (`x = 8..135`), leaving `8 px` clearance before centered clock (`x = 137..183`).
3. **Partial `RENDER_SETTINGS` Double-Header Fix**: Split `drawSettings()` (`drawHeader()` + `drawSettingsContent()` + `drawNav()`) from `drawSettingsContent()`, and request `RENDER_SETTINGS` inside `applyTelemetry()` when `wasStale` or `mediaOverUsb` changes so Device connection rows never stick on `RECONNECTING`.
4. **Elapsed Timer & History Freeze on Stale Link**: `drawMediaProgress()` freezes `livePosition` extrapolation when `stale()` is true, and `loop()` skips pushing duplicate flat/NaN samples into `history` while `stale()`.
5. **Monochrome Danger Differentiation**: Previously `monochrome` drew `OFFLINE` and active alerts in white on black (`TFT_WHITE`), identical to nominal text. The new daylight `monochrome` palette uses solid `#101010` inverted fill with `#F7F7EF` text + `!` prefix.
6. **Dual Temp Legend & Threshold Values**: Trends `TEMP` row now shows distinct `C <val>C` and `G <val>C` readouts matching the dual trace colors plus explicit threshold label (`75C`).
7. **Settings Value Width & Sleep Time-Sync Hint**: Value column widens from `160 px` to `188 px` so `"RECONNECTING  usb_preferred"` (174 px) never truncates; `SCHEDULED SLEEP` displays `"ON (WAIT TIME)"` when `sleepEnabled && !timeSynced`.

---

## 6. Page-by-Page Pixel Coordinates & Touch Zones

### 6.1 Global Chrome (`All Pages`)

#### Top Status Header (`y = 0..27`)
- **Surface**: `fillRect(0, 0, 320, 27, colors.panel)` + `drawFastHLine(0, 27, 320, colors.grid)`.
- **Page Title**: `(x=8, y=7, w=128, FONT_BODY, colors.primary, TL_DATUM, colors.panel)`
  - Home: `"CYD // HOME"`
  - Trends: `"TRENDS // 60S"` or `"TRENDS // 300S"`
  - Media: `"MEDIA // CONTROL"` or `"MEDIA // LYRICS"`
  - Settings: `"SETTINGS // DISPLAY"`, `"SETTINGS // ALERTS"`, `"SETTINGS // DEVICE"`
- **Clock**: `(x=160, y=3, w=56, FONT_VALUE, colors.text, TC_DATUM, colors.panel)` (`"HH:MM"`, max width 45 px -> `x=137..183`, leaving `8 px` clearance from title).
- **Link Status Tag**: Sharp rectangle `(x=240, y=5, w=72, h=17)`:
  - **Live (`!stale()`)**: `panelAlt` fill, `1 px` `grid` border, `4x4` square at `(245, 11)` in `colors.good`, text `(253, 7, w=56, FONT_SMALL, colors.text)` reading `"USB LIVE"` when `mediaOverUsb` or `"LAN LIVE"` otherwise.
  - **Booting (`lastStatMillis == 0`)**: `panelAlt` fill, `1 px` `warning` border, text `(276, 7, w=66, FONT_SMALL, colors.warning, TC_DATUM)` reading `"BOOT WAIT"`.
  - **Offline/Stale (`lastStatMillis > 0 && stale()`)**: Solid `colors.danger` fill, text `(276, 7, w=66, FONT_SMALL, colors.background, TC_DATUM)` reading `"! OFFLINE"`.

#### Bottom Navigation Bar (`y = 204..239`, `36 px` tall)
- **Surface**: `drawFastHLine(0, 204, 320, colors.grid)` + `fillRect(0, 205, 320, 35, colors.panel)`. Vertical `1 px` `colors.grid` dividers at `x = 80, 160, 240`, `y = 210..234`.
- **Touch Zones (4x `80x36 px`)**: `y >= 204` selects page `constrain(x / 80, 0, 3)`, unless the alert banner is on the screen.
- **Active Item (`i == currentPage`)**:
  - `cyberpunk` / `dark_neon`: `fillRect(i*80 + 1, 205, 78, 35, colors.panelAlt)` + `fillRect(i*80 + 8, 205, 64, 3, colors.primary)` + label at `(i*80 + 40, 214, 72, FONT_BODY, colors.primary, TC_DATUM, colors.panelAlt)`.
  - `monochrome`: Inverted fill `fillRect(i*80 + 2, 206, 76, 32, colors.primary)` + label in `colors.background` (`#F7F7EF`).
- **Inactive Items**: Label at `(i*80 + 40, 214, 72, FONT_BODY, colors.muted, TC_DATUM, colors.panel)`.

#### Alert Banner (`y = 204..239`, over the tabs)
- **Where**: Home, Media and Settings. The Plugins page keeps its tabs.
- **Surface**: Static solid fill `(0, 204, 320, 36)`: `danger` for `needs_you`, `warning` for `slow`, `good` for `finished`. All ink is `colors.background`.
- **Icon**: `14x14 px` at `(8, 215)`: agent, warning or check. It tells the levels apart in `monochrome`.
- **Title**: `(x=28, y=205, w=284, FONT_VALUE)`, or `y=210` without a detail. **Detail**: `(x=28, y=227, w=284, FONT_SMALL)`. At these positions every glyph in both fonts stays inside `y = 204..239`.
- **Touch**: A tap anywhere on the banner hides that alert and restores the tabs. It never changes the page.

---

### 6.2 Home Page (`currentPage == 0`)

#### Layout 1: `balanced` (`LAYOUT_BALANCED`)
- **Top-Left CPU Focal Bay (`x=8, y=32, w=149, h=75`)**: `panel` fill, `1 px` `grid` border (`danger` border + `2 px` left `danger` bar if `cpuAlertActive()`).
  - Header line: `"CPU LOAD"` (`x=15, y=37, w=82, FONT_SMALL, colors.primary`, replaced by inverted `! CPU ALERT` badge `62x13` if alert active) + CPU temp `tempRightLabel(displayed.cpuTemp)` (`x=150, y=35, w=45, FONT_BODY, colors.text, TR_DATUM`).
  - Focal figure: `number(displayed.cpu) + "%"` (`x=15, y=52, w=134, FONT_HERO, colors.text` or `colors.danger`).
  - Scale bar: `(x=15, y=92, w=134, h=6)`, `colors.background` track, `1 px` `grid` outline, fill in `primary` (or `danger`), `1 px` vertical threshold tick at `cpuAlert%`.
- **Top-Right Secondary Compute Stack (`x=162, y=32, w=150, h=75`)**: `panel` fill, `1 px` `grid` border, two internal `1 px` horizontal `grid` rules at `y = 57` and `y = 82` creating three `24 px` rows (`y0 = 33, 58, 83`):
  - Row 0 (`GPU`): `"GPU"` (`x=169, y=y0+4`), `tempRightLabel(displayed.gpuTemp)` (`x=256, y=y0+4, TR`), `number(displayed.gpu) + "%"` (`x=305, y=y0+2, FONT_BODY, TR`). Micro-bar `(169, y0+18, 136, 4)` in `secondary` (or `danger` + `"!GPU"` tag if `gpuAlertActive()`).
  - Row 1 (`VRAM`): `"VRAM"` (`x=169`), `vramRightLabel()` (`"/8.0G"`, `x=256, TR`), `vramValueLabel()` (`"4.2G"`, `x=305, FONT_BODY, TR`). Micro-bar in `tertiary`.
  - Row 2 (`MEM`): `"MEM"` (`x=169`), used/total GB or `""` (`x=256, TR`), `number(displayed.memoryPct) + "%"` (`x=305, FONT_BODY, TR`). Micro-bar in `tertiary` (or `danger` + `"!MEM"` tag if `memAlertActive()`).
- **Middle I/O Strip (`x=8, y=112, w=304, h=32`)**: `panel` fill, `1 px` `grid` border.
  - Row 0 (`y=113..127`): `"NET"` (`x=15, y=115, FONT_SMALL, primary`), `"RX " + formatRate(stats.networkRx)` (`x=60, y=113, w=120, FONT_BODY`), `"TX " + formatRate(stats.networkTx)` (`x=190, y=113, w=115, FONT_BODY`).
  - Row 1 (`y=128..142`): `"DISK"` (`x=15, y=130, FONT_SMALL, secondary`), `"R " + formatRate(stats.diskRead)` (`x=60, y=128, w=120, FONT_BODY`), `"W " + formatRate(stats.diskWrite)` (`x=190, y=128, w=115, FONT_BODY`).
- **Bottom-Left Weather Bay (`x=8, y=148, w=132, h=53`)**: `panel` fill, `1 px` `grid` border.
  - Icon (`20x20` geometric sun/cloud/rain/snow/storm or crossed-circle when off) at `(14, 160)`.
  - Label `"WEATHER"` (or `"WEATHER // OFF"`) at `(42, 151, w=92, FONT_SMALL, muted)`.
  - Temp `number(weather.temperature, 1) + unit` (or `"--"`) at `(42, 162, w=92, FONT_VALUE, text)`.
  - Description `weather.description` (or `"Enable in Sources"`) at `(15, 184, w=118, FONT_SMALL, muted)`.
- **Bottom-Right Media Summary (`x=146, y=148, w=166, h=53`)**: `panel` fill, `1 px` `grid` border.
  - Top row (`y=151`): `"PLAYING"` (`good`) / `"PAUSED"` (`muted`) / `"MEDIA // IDLE"` (`muted`) at `(153, 151, w=74, FONT_SMALL)` + `media.source` (`x=305, y=151, w=74, FONT_SMALL, muted, TR_DATUM`).
  - Title at `(153, 163, w=152, FONT_BODY, text)` (`"No active track"` when empty).
  - Artist at `(153, 179, w=152, FONT_SMALL, muted)` (`"Play audio on PC"` when empty).
  - Progress bar `(x=153, y=193, w=152, h=4)` in `secondary` (hidden or empty track when no duration).

#### Layout 2: `performance` (`LAYOUT_PERFORMANCE`)
Three-tier vertical hierarchy (`30 px` -> `20 px` -> `14 px`):
- **Tier 1 (`y=32..106`, `75 px` tall)**:
  - CPU Bay (`x=8, y=32, w=149, h=75`): `"CPU LOAD"` + temp `FONT_BODY` top-right + `FONT_HERO` `30 px` value + thresholded `6 px` bar (`y=92`).
  - GPU Bay (`x=163, y=32, w=149, h=75`): `"GPU LOAD"` (or inverted `! GPU ALERT` badge `62x13` when breached) + temp `FONT_BODY` top-right + `FONT_HERO` `30 px` value + thresholded `6 px` bar (`y=92`).
- **Tier 2 (`y=113..161`, `49 px` tall)**:
  - VRAM Bay (`x=8, y=113, w=149, h=49`): `"VRAM"` (`x=15, y=117, FONT_SMALL`), `used / total` (`x=150, y=117, TR_DATUM, FONT_SMALL`), `vramPercent() + "%"` or `vramValueLabel()` (`x=15, y=129, FONT_VALUE` `20 px`), bar `(15, 152, 134, 5)`.
  - MEMORY Bay (`x=163, y=113, w=149, h=49`): `"MEMORY"` (`x=170, y=117, FONT_SMALL`, or `! MEM ALERT` tag), `used / total` (`x=305, y=117, TR_DATUM, FONT_SMALL`), `number(displayed.memoryPct) + "%"` (`x=170, y=129, FONT_VALUE` `20 px`), thresholded bar `(170, 152, 134, 5)`.
- **Tier 3 (`y=168..199`, `32 px` tall)**:
  - Framed I/O Strip (`x=8, y=168, w=304, h=32`), identical tabular columns to Balanced I/O strip (`NET` at `y=169`, `DISK` at `y=184`).

#### Layout 3: `media` (`LAYOUT_MEDIA`)
- **Top-Left Artwork (`x=8, y=34, w=112, h=112`)**: Native `112x112` `drawArtwork(8, 34, 112)` with `1 px` `grid` border (`primary` border when playing). When `!artworkReady()`, renders `panelAlt` surface, concentric vinyl circle emblem, and `"NO ART"` (`FONT_SMALL`, `muted`) at `y=128`.
- **Top-Right Now Playing (`x=126, y=34, w=186, h=112`)**: `panel` fill, `1 px` `grid` border.
  - Status (`y=39`): Playback badge (`"PLAYING"`, `"PAUSED"`, `"IDLE"`) + `media.source` (`x=305, TR_DATUM`).
  - Title (`x=133, y=55, w=172, FONT_VALUE` `20 px`, `text`).
  - Artist (`x=133, y=82, w=172, FONT_BODY` `14 px`, `text`).
  - Album (`x=133, y=100, w=172, FONT_SMALL` `10 px`, `muted`).
  - Progress bar `(133, 120, 172, 5)` + elapsed/duration (`x=133` / `x=305`, `y=129`, `FONT_SMALL`).
- **Bottom Compact Compute Strip (`y=152..199`, `48 px` tall)**: Four compact bays:
  - `CPU`: `(x=8, y=152, w=71, h=48)`
  - `GPU`: `(x=85, y=152, w=71, h=48)`
  - `VRAM`: `(x=162, y=152, w=71, h=48)`
  - `MEM`: `(x=239, y=152, w=73, h=48)`
  - Inside each bay: label (`x+5, y=155, FONT_SMALL`), right sub-value (`x+w-5, y=155, FONT_SMALL, TR_DATUM`), main figure (`x+5, y=168, w=w-10, FONT_VALUE` `20 px`), and `4 px` bar (`x+5, y=191, w=w-10, h=4`). Alert state sets `danger` border and changes label to `"!CPU"` / `"!GPU"` / `"!MEM"`.

---

### 6.3 Trends Page (`currentPage == 1`)

- **Top Segmented Control Band (`y=32..57`, touch zone `y=28..61`, height `34 px`)**:
  - Group Selector: `"COMPUTE"` (`x=8, y=32, w=92, h=26`) and `"NET / DISK"` (`x=103, y=32, w=92, h=26`). Active button uses `panelAlt` fill, `primary` border and text (inverted `primary`/`background` in `monochrome`). Touch `28 <= y <= 61 && x < 200` selects corresponding group directly (`x < 100` -> group 0, `100 <= x < 200` -> group 1). Tapping the chart deck (`62 <= y < 204`) also toggles `trendGroup`. Header hits (`y < 28`) never trigger Trends controls.
  - Time Window Selector: `"60S"` (`x=208, y=32, w=50, h=26`) and `"300S"` (`x=262, y=32, w=50, h=26`). Touch `28 <= y <= 61 && x >= 204` (`x < 260` -> `60`, `x >= 260` -> `300`) sets `displayConfig.trendSeconds` directly and calls `saveDisplayConfig()`.
- **4 Chart Rows (`y0 = 63, 98, 133, 168`, each `32 px` high, `3 px` vertical gap)**:
  - Left Readout Column (`x=8..78`, `70 px` wide):
    - Standard rows (`CPU`, `GPU`, `MEM`, or `NET RX`, `NET TX`, `DISK R`, `DISK W`): label (`x=8, y=y0+1, FONT_SMALL`), threshold limit (`x=78, y=y0+1, FONT_SMALL, muted`, e.g. `"90%"`), current value (`x=8, y=y0+13, FONT_BODY, text`).
    - Dual Temperature row (`TEMP`, `y0=133`): `"TEMP"` (`x=8, y=y0-1, FONT_SMALL, muted`), threshold (`"75C"`, `x=78, y=y0-1, FONT_SMALL, danger`), CPU legend (`"C " + number(cpuTemp) + "C"`, `x=8, y=y0+10, FONT_SMALL, primary`), GPU legend (`"G " + number(gpuTemp) + "C"`, `x=8, y=y0+20, FONT_SMALL, secondary`).
  - Right Plot Frame (`x=84, y=y0, w=228, h=32`): `panel` fill, `1 px` `grid` border, dotted `grid` horizontal midline (`y0 + 16`), dashed `danger` threshold rule (`3 px` dash / `3 px` gap) when threshold applies, and `2 px`-thick trace (`drawLine` + `1 px` Y-offset). On `monochrome`, `cpuTemp` renders `2 px` solid `#101010` and `gpuTemp` renders `1 px` dashed `#4A4942`.

---

### 6.4 Media Page (`currentPage == 2`)

The page has two views. The display remembers the last one used. Header (`y < 28`) and nav (`y >= 204`) touches behave as on every page.

| View | Touch Zone | Action |
| :--- | :--- | :--- |
| Controls | `28 <= y < 150` | Open the lyrics view |
| Controls | `150 <= y < 204` | Transport buttons |
| Lyrics | `28 <= y < 204` | Return to the controls view |

#### View 1: Controls (`"MEDIA // CONTROL"`)
- **Top Left Artwork (`x=8, y=34, w=112, h=112`)**: Native `112x112` JPEG via `drawArtwork(8, 34, 112)`.
- **Top Right Track Card (`x=126, y=34, w=186, h=112`)**: `panel` fill, `1 px` `grid` border.
  - `y=39`: `4x4` live square + `"PLAYING"` / `"PAUSED"` / `"STOPPED"` (`x=141, FONT_SMALL`) + `media.source` (`x=305, TR_DATUM, FONT_SMALL, muted`).
  - `y=55`: Title (`x=133, w=172, FONT_VALUE` `20 px`, `text`).
  - `y=82`: Artist (`x=133, w=172, FONT_BODY` `14 px`, `text`).
  - `y=100`: Album (`x=133, w=172, FONT_SMALL` `10 px`, `muted`).
  - `y=119`: Progress bar (`x=133, y=119, w=172, h=6`) in the cover accent, otherwise `secondary` (or `primary` in `monochrome`).
  - `y=129`: Elapsed `timeText(livePosition)` (`x=133, FONT_SMALL, text`) and Total `timeText(media.duration)` (`x=305, TR_DATUM, FONT_SMALL, muted`).
- **Transport Buttons (`y=154..197`, `44 px` tall, touch zone `y=150..203`)**:
  - `PREV`: `(x=8, y=154, w=96, h=44)` (`touch x < 108`)
  - `PAUSE` / `PLAY`: `(x=112, y=154, w=96, h=44)` (`touch 108 <= x < 212`) with `panelAlt` fill, plus border, label, and `2 px` top bar (`x=124..195, y=154`) in the cover accent, otherwise `primary`.
  - `NEXT`: `(x=216, y=154, w=96, h=44)` (`touch x >= 212`)
  - Button label centered at `(bx + 48, 168, w=84, FONT_BODY, TC_DATUM)`.

#### View 2: Lyrics (`"MEDIA // LYRICS"`)
Text sits directly on `colors.background` between `x = 8` and `x = 311`, with no cards.

| Element | Position | Style |
| :--- | :--- | :--- |
| Artwork | `drawArtwork(8, 32, 56)` | `56x56`, `1 px` frame in the cover accent or `primary` while playing, otherwise `grid` |
| Title | `(x=72, y=32, w=240)` | `FONT_VALUE`, `text` |
| Artist | `(x=72, y=56, w=240)` | `FONT_BODY`, `muted` |
| Progress bar | `(x=72, y=80, w=160, h=5)` | Cover accent or theme color |
| Time (`1:12 / 4:21`) | `(x=311, y=76, w=75)` | `FONT_SMALL`, `muted`, `TR_DATUM` |
| Previous line | `(x=8, y=92, w=304)` | `FONT_BODY`, `muted` |
| Current line | One row at `(x=8, y=124, w=304)`, two rows at `y=112` and `y=136` | `FONT_VALUE`, cover accent or `primary`, at most 2 rows, the second ends in `...` when cut |
| Empty message | `(x=8, y=124, w=304)` | `FONT_VALUE`, `muted`: `Waiting for telemetry`, `Enable lyrics in Sources` or `No synced lyrics` |
| Next line | `(x=8, y=162, w=304)` | `FONT_BODY`, `muted` |
| Spectrum | `y=181..200`, 32 bars, `7 px` wide every `9 px` from `x=17` (last bar ends at `x=302`) | Cover accent or `primary` |

- **Line selection**: the firmware picks the line from the live position between telemetry packets. The time offset is already in the received `t` values. An empty line is an instrumental break and stays blank.
- **Live position** (`src/playback_clock.h`, also used by the progress bar): while a track plays, a packet ahead of the running position applies at once. A packet behind it counts as late and is ignored until five in a row agree; then the position waits instead of stepping back. Seeks of `1 s` or more, track changes, pause, resume, and recovery from stale apply at once.
- **Empty messages**: `Waiting for telemetry` shows from boot until the first valid packet. `Enable lyrics in Sources` means the packets carry no lyrics field. `No synced lyrics` appears only when the list is still empty `9 s` after the title or artist changed; until then the row stays blank, because the app sends an empty list while it is searching. Lines that arrive earlier show at once.
- **Spectrum (exception to MOTION 1)**: the bars move continuously because they show a live signal, like a level meter, and not decoration. The exception is limited to this `20 px` band.
  - Shown only while frames arrive over USB. The bars fade out after 500 ms without a frame. Over Wi-Fi the band stays empty and nothing else moves into it.
  - Hidden when `reducedMotion` is on. The rest of the view does not change.

---

### 6.5 Settings Page (`currentPage == 3`)

- **3 Section Tabs (`y=32..59`, `28 px` tall, touch band `y=28..62` = `35 px`)**:
  - `"DISPLAY"` (`x=8, w=98`), `"ALERTS"` (`x=110, w=100`), `"DEVICE"` (`x=214, w=98`).
  - Touch mapping: `settingsSection = constrain(x / 106, 0, 2)`.
  - Active tab uses `panelAlt` fill, `primary` border, `2 px` top `primary` accent strip, and `primary` text (`inverted` in `monochrome`).
- **6 Settings Rows (`y = 65 + i * 23`, row height `22 px`, `1 px` `grid` hairline between rows `0..4`, full width `x=8..311` = `304 px`)**:
  - Touch band: `y >= 63 && y <= 203`, `row = constrain((y - 63) / 23, 0, 5)`.
  - Alternating matte surface (`i % 2 ? panelAlt : panel`).
  - Left label (`x=14, y=ry+5, w=130, FONT_SMALL`): `primary` for editable rows, `muted` for read-only rows.
  - Right value (`x=305, y=ry+3, w=188, FONT_BODY, TR_DATUM`): `text` (`colors.text`), with trailing `"  >"` chevron on editable rows to separate interactive controls from read-only telemetry.
  - **Tab 0 (`DISPLAY`)**: `THEME`, `HOME LAYOUT`, `VALUE SMOOTHING`, `REDUCED MOTION`, `BRIGHTNESS`, `TREND WINDOW`.
  - **Tab 1 (`ALERTS`)**: `CPU ALERT`, `GPU ALERT`, `GPU TEMP ALERT`, `MEMORY ALERT`, `ALERT STYLE` (`"STEADY + TAG"`, read-only), `RESET THRESHOLDS` (`"TAP TO RESET"`).
  - **Tab 2 (`DEVICE`)**: `SCHEDULED SLEEP` (`"ON"` / `"OFF"` / `"ON (WAIT TIME)"` when `!timeSynced`), `SLEEP START`, `SLEEP END`, `CONNECTION` (read-only), `FIRMWARE` (read-only), `MEMORY / UPDATE` (read-only).

---

## 7. Complete UI State Matrix (R-27 & MOTION 1)

| State | Trigger | Header Tag | Visual Presentation | Cause & Next Action Shown |
| :--- | :--- | :--- | :--- | :--- |
| **Loading / Booting** | `lastStatMillis == 0` | `"BOOT WAIT"` (`warning` outline) | Home replaces blank cards with `(8, 32, 304, 108)` readiness card (`Link Ready` in `FONT_HERO`), plus live Wi-Fi IP / USB listener state. Trends shows `"COLLECTING SAMPLES"` inside plot deck. | States active link (`Wi-Fi IP` or `USB: Listening`) and `"Launch CydStats.exe on PC"`. |
| **Empty Weather** | `!weather.available` | Unchanged | Weather bay shows crossed-circle emblem, `"WEATHER // OFF"`, `"--"`. | `"Enable in Sources"` inside Weather bay. |
| **Empty Media / Art** | `!media.title.length()` or `!artworkReady()` | Unchanged | Media bay shows `"MEDIA // IDLE"`, `"No active track"`. `112x112` box draws disc emblem + `"NO ART"`. | `"Play audio on PC to sync"` inside Media card. |
| **Lyrics Off** | Lyrics view, `media.lyrics` missing or `null` | Unchanged | Lyrics band shows the message instead of lines. Cover, title, progress, and spectrum still work. | `"Enable lyrics in Sources"`. |
| **No Lyrics** | Lyrics view, `media.lyrics == []` | Unchanged | Same layout as Lyrics Off. | `"No synced lyrics"`. |
| **Missing Sensor** | `isnan(cpuTemp)` / `isnan(gpu)` / `gpuMemoryTotal == 0` | Unchanged | Numeric readout renders `"--"` or `"--C"`, bar at `0%` (never fake `0%` or `0C`). | Clear `"--"` token matches protocol missing-sensor contract. |
| **Offline / Stale** | `lastStatMillis > 0 && stale()` | Solid `"! OFFLINE"` (`danger` fill) | Home shows `38 px` inverted banner at `(8, 32, 304, 38)` above muted last-known compute values (`LAST CPU`, `GPU`, `VRAM`, `MEM`) and `LAST SENDER` + `TIMEOUT > 5.0s`. Media freezes elapsed position and the current lyric line. | `"! TELEMETRY STALE (<age>S AGO)"` + `"Check CYD Stats or USB/Wi-Fi link"`. |
| **Active Alert** | `cpuAlertActive()` / `gpuAlertActive()` / `memAlertActive()` | Live tag preserved | **Steady non-blinking state**: `1 px` `danger` card border, `2 px` `danger` left edge stripe, inverted `! CPU ALERT` / `! GPU ALERT` / `! MEM ALERT` tag, and `danger` value/bar exceeding threshold tick. | Exact breached metric + `!` badge + threshold tick on bar (never color-only, no 500 ms loop). |

---

## 8. R-31 Design Decision Rationale Log

1. **Matte surfaces over neon glow**: Eliminates optical halation on the 2.8-inch TN/IPS ILI9341 panel and reserves contrast for data.
2. **RGB565 quantization & contrast-check verification**: Guarantees every small 10 px / 14 px label meets >= 4.5:1 AA and every boundary/trace meets >= 3.0:1 on real 16-bit hardware.
3. **Daylight paper Monochrome theme**: Provides a zero-chroma bright-desk mode alongside dark themes without sacrificing status distinction.
4. **Activating `FONT_HERO` (30 px Bold)**: Establishes one unmistakable focal readout per screen instead of four competing 20 px cards.
5. **R-29 palette restraint**: Cuts 6-hue rainbow card borders down to neutrals plus one deliberate accent and 2-3 semantic colors per theme.
6. **1 px hairline dividers in secondary compute stack and Settings**: Separates dense telemetry rows cleanly without consuming vertical pixels on redundant box padding.
7. **36 px bottom nav & 44 px media buttons**: Prevents resistive-touch mis-taps on primary page navigation and playback controls within the 240 px height budget.
8. **Steady semantic alert tags (no 500 ms blink loop)**: Complies with MOTION 1 and `reducedMotion` while ensuring alerts stay visible to color-blind users and in Monochrome.
9. **Separate Boot-Wait vs Offline-Stale screens**: Prevents fresh power-on boots from falsely reading as connection failures and preserves last-known values after link loss.
10. **Threshold tick mark on progress bars & explicit `C` / `G` dual-temp legend**: Turns bars and multi-trace plots into self-explanatory instrument scales with explicit threshold targets.
11. **Two Media views instead of a fifth page**: Keeps four `80 px` nav targets and uses the area above the transport buttons, which had no touch action.
12. **20 px current line between 14 px `muted` neighbours**: Makes the current line readable from a distance while the previous and next lines give context.
13. **Cover accent limited to media elements**: Ties the page to the track without recoloring navigation, status, or alerts.
14. **Spectrum as the only continuous motion**: Shows live data, stays in one `20 px` band, and has an off state (`reducedMotion`).

---

## 9. Antislop Delivery Gate & Mockup Verification

### 9.1 Antislop Delivery Gate (Mode 1 During)
- **R-02 PASS**: Zero em dashes (U+2014) anywhere in `DESIGN.md` or UI copy.
- **R-03 / Touch Ergonomics PASS**: Zero horizontal overflow or clipped labels across 320x240 layouts; 36 px nav bar, 44 px media buttons, 28 px tabs, and 304x23 px full-width settings rows verified on 2x renders.
- **R-17 / R-38 PASS**: All telemetry metrics, thresholds, and network/build labels map strictly to real protocol fields or explicit `"--"` / `"NO ART"` / `"No active track"` placeholders.
- **R-24 / R-26 PASS**: Every nav tab, Settings row chevron, Trends segmented control, and Media transport button maps to an implemented firmware handler; read-only Device/Alert rows omit interactive chevrons.
- **R-25 PASS**: All text and non-text UI boundaries verified via `contrast-check.py` against exact RGB565-quantized hex values across all 3 themes (`>= 5.54:1` text, `>= 3.13:1` boundaries). The cover accent changes per track, so it is not in this matrix. The app enforces its `>= 4.5:1` limit (Section 3.4).
- **R-27 PASS**: Complete Booting/Loading, Empty (Weather/Media/Art/Sensor), Offline/Stale (with cause + next action), and Steady Active Alert states specified.
- **R-29 / R-01 PASS**: Each theme uses neutrals + 1 deliberate accent + <= 3 semantic colors. The cover accent colors only the media elements in Section 3.4. Zero blue-purple gradient or glow slop.
- **R-19 / Dial Compliance PASS**: ENERGY 2 / RHYTHM 2 / MOTION 1 enforced; endless 500 ms blink loop removed in favor of steady semantic alert markers. The spectrum is the documented exception (Section 6.4).
- **R-31 PASS**: One-line visual reasons documented in Section 8 for every major layout, color, type, spacing, and state decision.
- **R-35 PASS (Static Spec + Mockups)**: All 8 2x-scaled (640x480) mockups rendered from exact RGB565 colors and `RobotoCondensed-wght.ttf` metrics and visually inspected for alignment, spacing, and clipping. They predate v4, so the lyrics view has no mockup.

### 9.2 Verified 2x (640x480) Mockup Previews
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_balanced_cyberpunk.png | Home Balanced layout in Cyberpunk theme with focal CPU readout
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_performance_dark_neon.png | Home Performance layout in Dark Neon with active GPU alert
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_home_media_monochrome.png | Home Media layout in Monochrome paper theme with 112x112 art
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_media_control_cyberpunk.png | Media Control page in Cyberpunk with 44px transport buttons
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_trends_cyberpunk.png | Trends page in Cyberpunk with dual temperature trace legend
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_settings_dark_neon.png | Settings Display tab in Dark Neon with 28px tabs
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_loading_boot_cyberpunk.png | Booting link-ready state with empty weather and idle media
Screenshot: C:\Users\jadwig\.gemini\antigravity\brain\7cacb6f7-6621-4924-9938-479e97333e99\mockup_offline_stale_monochrome.png | Offline stale state in Monochrome showing cause and last readings
