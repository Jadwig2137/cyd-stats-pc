# Display design (v5.6)

The display has three looks. They show the same pages, data and settings, and differ in everything visual. The code in `src/look_*.h` holds the exact coordinates; this document holds the rules behind them.

![The three looks: Home, Lyrics and Plugins](docs/looks.png)

| Look | Idea | Font | Navigation |
| :--- | :--- | :--- | :--- |
| **Big type** | Black screen, very large white numbers. Colour appears only for a warning, a plugin role or the cover. | Barlow Condensed | Text tabs at the bottom |
| **Gauges** | Dark green instrument panel with ring gauges and rounded cards | Rubik | Icon tabs at the bottom |
| **Levels** | Bright screen. Each reading fills a column like a tank. | Archivo | Icon tabs on the left edge |

## Rules for all looks

- **Only a critical reading blinks, and pages change at once.** Its tile on Home switches between red and normal twice a second, and its label stays. With **Reduced motion** it stays red. Everything else moves inside a page, never the page itself. See [Movement](#movement).
- **A warning is never colour alone.** The label changes too: `CPU high`, `GPU high`, `GPU hot`, `RAM high`, and for a critical reading `GPU hot!` and `RAM full`.
- **Old data looks old.** Without a connection the readings on Home turn grey and a red message says how old they are. Media and Plugins show `Offline`.
- **Unknown is `--`**, never zero.
- **Text is cut with `...`**, never squeezed or run into its neighbour. A track title and the current lyric line may use two lines and a smaller size first.
- **Text contrast is at least 4.5:1.** See the table below.
- Rates are in bytes per second and in units of 1024: `310 K`, `4.2 M`.

## Pages

| Page | Contents |
| :--- | :--- |
| Home, `balanced` | CPU and GPU with temperature, VRAM, RAM, network, disk; weather and track where there is room |
| Home, `performance` | The four readings with equal weight, then download, upload, disk read and disk write |
| Home, `media` | Cover, track and progress, then the four readings in a small form |
| Plugins | Title, place in the rotation, up to eight rows. Rows grow to fill the page when there are few. |
| Media | 112x112 cover, track, progress, previous / play / next |
| Lyrics | 56x56 cover, track, progress, previous / current / next line, spectrum. Japanese lines in their own script, see [below](#japanese-lyrics). In breaks and for songs without lyrics, the music stage. |
| Settings | Display, Alerts and Device sections with 5 or 6 rows |
| Clock | Not a page: it lies over the open one while the PC is locked, see [below](#clock-while-locked) |

A plugin alert covers the tabs in Big type and Gauges. In Levels it covers the bottom of the content, because the tabs are on the left and stay usable; the content above it moves up. The Plugins page never shows the banner. The clock does, also when Plugins lies under it.

## Colours

Colours are written as RGB888 in the code and rounded to RGB565 at compile time.

| Role | Big type | Gauges | Levels |
| :--- | :--- | :--- | :--- |
| Background | `#000000` | `#0F2421` | `#FFFDF7` |
| Surface | none | `#1B3A35` | `#ECE8DC` |
| Text | `#FFFFFF` | `#FBF3DF` | `#14161B` |
| Secondary text | `#A3A3A3` | `#A9C4BB` | `#565A66` |
| Active tab | white rule | `#FBF3DF` pill | `#FFD84A` block |
| Warning reading | `#FF5A40` fill, black text | `#4A2622` card, `#FF8F7F` ring | `#D9230F` fill, white text |

Lowest contrasts, calculated from the RGB565 values:

| Pair | Contrast |
| :--- | :--- |
| Big type: black on the red fill | 6.76:1 |
| Big type: accent `#FFC64F` on black | 13.52:1 |
| Gauges: secondary text on a card | 7.08:1 |
| Gauges: coral on a card | 5.71:1 |
| Levels: ink on the CPU column | 7.77:1 |
| Levels: white on the red fill | 4.87:1 |
| Levels: green plugin text on paper | 5.40:1 |

**Cover colour.** The Windows app picks `media.accent` from the cover and lightens it until it reaches 4.5:1 on the surfaces in `CoverColor.cs`. Big type and Gauges use it for progress, the current line and the spectrum. Levels uses it as the background of Media with ink text on top, and the spectrum is a dark shade of it, the colour of waiting words. Without it each look uses its own yellow or apricot.

**The panel.** `tft.init()` loads gamma tables for an ILI9341. The board used here has another controller, which misreads them and showed medium tones too bright until 5.6. `correctGamma()` in `src/main.ino` asks the panel for its ID (command `0x04`). An ILI9341 answers 0 and is left alone. Any other panel gets its own tables back: gamma curve 2, a pause of 120 ms, then curve 1.

## Fonts and icons

`tools/generate_fonts.py` draws all glyphs and icons into `src/ui_fonts.h` as 4-bit coverage. The fonts are Barlow Condensed, Rubik and Archivo, all under the OFL. A few rare letters that a font lacks come from Roboto Condensed. The character set is Basic Latin, Latin-1, Latin Extended-A and common punctuation. The largest sizes hold digits only.

Digits have equal widths, so a changing number does not move its neighbours. The small sizes of Rubik are the exception: its `1` is so narrow that equal widths tear numbers apart.

## Clock while locked

The clock is not a page. It lies over the open one, so nothing has to be remembered: when it goes, that page is there. `Display::clockShown()` decides when, and each look draws its own `lockClock`.

| | Big type | Gauges | Levels |
| :--- | :--- | :--- | :--- |
| Time | Very large digits | Digits in a ring | Large digits next to two tanks |
| Moves with | A line that fills within a minute | The ring, within a minute | The tanks: hour of the day and minute of the hour |
| With an alert | Banner at the bottom | Smaller, higher ring above the banner | The banner takes the place of the date |

- 24 hours and English names. Without weather its place stays empty. Without a known time there is no clock.
- No tabs, because it is for looking at. Only the clock and its banner can be touched.
- The line and the ring are readings, not effects: they also move with **Animations** off or **Reduced motion**. Page and clock change at once.
- In Big type and Gauges a second repaints at most 1/40 of the screen, except at the full minute.

## Japanese lyrics

![Japanese lyrics in the three looks](docs/japanese-lyrics.png)

The PC draws these lines as pictures with 4 shades of coverage, bold for the current line. The display colours them like text.

| | Big type | Gauges | Levels |
| :--- | :--- | :--- | :--- |
| Rows of the screen for all lines | 66 to 179 | 62 to 171 | 66 to 169 |
| Current line, one row | 24 to 28 px | 23 to 28 px | 23 to 28 px |
| Current line, two rows | up to 24 px | up to 23 px | up to 23 px |
| Lines above and below | 16 px | 15 px | 15 px |
| Romaji | 16 px, on two rows 13 px | 13 px | 13 px |

- The lines stay together and are centred in their rows of the screen. In Gauges the card grows with the current line.
- Romaji uses the text colour, so it stands apart from the accent colour of the line.
- Long romaji takes two rows and the place of the previous line. It is never dropped to save space.
- `ScriptLayout` in `src/ui_state.h` holds the rules, each look only its numbers.

## Lyrics word by word

![A line half sung in the three looks](docs/word-highlight.png)

| Look | Waiting words | Sung words and the current one |
| :--- | :--- | :--- |
| Big type | White | Cover colour |
| Gauges | Cream | Cover colour |
| Levels | Ink mixed with the ground, at least 3:1 on every cover colour | Ink |

- The lit colour flows through a word with a soft edge of 14 px. LRCLIB has only the start of each word, so the flow lasts until the next one starts, at most 0.7 s.
- The flow depends on the position in the song and not on `Motion`. A seek or a pause is therefore right by itself.
- A line without word times looks as before, all in the lit colour.
- `sungText()` in `src/ui_state.h` holds the rule, each look only its colours.

## Movement

| What changes | What moves | Time |
| :--- | :--- | :--- |
| New readings on Home | Numbers, bars, rings and columns glide to the new value | 0.7 s |
| Home or a plugin page opens | Bars and rings fill up. The numbers are right from the start. | 0.7 s |
| Tab, settings section, toggle | The mark slides over | 0.26 s |
| Next lyric line | The lines move up like one sheet, see [below](#from-line-to-line) | 0.45 s |
| Lyrics after a seek or a break, or a picture that arrives late | All three lines rise into place, a picture together with its romaji | 0.38 s |
| A word of the current line is sung | The lit colour flows through it from left to right. The highlight itself is a reading: with **Animations** off or **Reduced motion** it stays, and words change at once. | until the next word, at most 0.7 s |
| New track | Title and artist rise, the cover fades in, the cover colour blends over, the progress bar runs back | 0.35 to 0.5 s |
| Alert | The banner slides in and out | 0.26 s |
| Playback button | It lights up and fades | 0.35 s |
| Spectrum | Bars rise quickly and fall more slowly | always |
| Critical GPU temperature or RAM on Home | The tile is red for 0.25 s and normal for 0.25 s, without a transition | always |
| Music stage | The bars grow or shrink and the lyric lines fade. To or from the large cover, the title and cover also come in as for a new track. | 0.4 s, with the large cover up to 0.5 s |

Every movement starts fast and slows down. A page never slides, because sending the whole screen takes about 31 ms on this panel and the movement would stutter.

`src/motion.h` adds temporary offsets to `UiState` after `updateUi()` has collected it. All offsets are zero at rest, so a finished movement leaves exactly the picture that a screen without movement shows. Positions depend on the time and not on the number of frames. Frames are at least 33 ms apart and leave a third of the time to the rest of the program. Moving lyric lines leave it only 5 ms per frame, for less than half a second.

**Animations** off stops all of this except the blinking, which is a warning. **Reduced motion** also stops the blinking and hides the spectrum.

### From line to line

When the song moves on by one line, the next line travels to the middle and grows to the large font. The current one travels up and shrinks, the one above it leaves, and a new one comes in from below.

- Words keep lighting up on the way.
- A moving line is drawn from both fonts, stretched to the same size. The small one fades into the large one in the first half of the way, so neither end jumps.
- If the large line has two rows, its first row is the beginning of the small one. The second row fades in below it.
- A Japanese line grows as a picture, and its romaji fades in.
- `LineGlide` in `src/ui_state.h` holds the rules, each look only its places and colours. `Motion` decides when: the new current line has to be the old next one.

## Drawing without flicker

Nothing is ever erased on the panel.

1. `updateUi()` in `src/display.h` collects everything the screen shows into one `UiState`.
2. The look draws the whole screen in memory, in eight bands of 320x30 pixels (`src/canvas.h`).
3. `src/tile_painter.h` hashes every 16x10 pixel tile and sends only the tiles that differ from the last sent picture.

There are no regions to clear and no page-specific redraw rules. A request to repaint that changes nothing sends nothing, so `src/display.h` simply asks for a repaint every second and after every event.

Measured on the PC with test data, share of the screen's pixels sent:

| Event | Big type | Gauges | Levels |
| :--- | :--- | :--- | :--- |
| New readings on Home, average frame | 9% | 7% | 10% |
| Tab mark, toggle or section, average frame | up to 4% | up to 6% | up to 4% |
| Next lyric line, average frame | 24% | 26% | 30% |
| New track in Media, average frame | 20% | 23% | 51% |
| One second passes in Lyrics | under 1% | under 1% | under 1% |

Spectrum frames of the lyrics view and the [music stage](docs/device.md#music-stage), measured the same way with synthetic levels, not real music:

| Average frame | Big type | Gauges | Levels |
| :--- | :--- | :--- | :--- |
| Lyrics | 5% | 5% | 9% |
| Break | 12% | 8% | 13% |
| Large cover | 9% | 8% | 12% |

While lyric lines move or a word is sung, only the rows between the track and the tabs are drawn, in 5 of the 8 bands (6 in Levels). The track and the tabs follow with the repaint of the next second. About 1% of the pixels are sent per frame of a word without the spectrum, 5 to 8% with it.

Measured on the board on 2027-01-02, one frame of moving lines with all bars changing: 18 to 32 ms, of which 8 to 17 ms for drawing and 8 to 16 ms for sending. Before these measures it was 28 to 49 ms.

A break also draws more in memory: 6 of the 8 bands per frame, against 2 or 3 with the lyric lines. The time this takes on the board has not been measured; `/status` reports it as `last_spectrum_render_ms`. Spectrum frames keep the same pace as movements.

A new track costs the most in Levels because the cover colour is its background. At rest, repaints are at least 80 ms apart.

Memory: 19 KB for the band, 2 KB for the hashes, 25 KB for the decoded cover and 17 KB for the pictures of Japanese lines. The app sends the cover as finished pixels, already mixed from the colours of the panel. Lyrics shows it at half size, where each pixel is the mean of four and is rounded in a fixed 2x2 pattern.

## Board and web page

The [web page](https://jadwig2137.github.io/cyd-stats-pc/) shows the display in a browser. It does not imitate the screens: it compiles the same C++ to WebAssembly.

| Part | Job |
| :--- | :--- |
| `Display` in `src/display.h` | Holds the settings, readings, music, weather, lyrics, cover and plugin state. Decides what a tap does, which page is open, when to sleep and when to repaint, and draws with the looks. |
| `Board` in `src/display.h` | What `Display` asks of the hardware: the time since start and the time of day, sending pixels, the light, saving settings, playback commands and the texts about connection and memory. |
| `src/main.ino` | The firmware. Implements `Board` with the hardware, reads touch, USB and Wi-Fi, checks the JSON messages, decodes covers and hands the results to `Display`. |
| `emulator/emulator.h` | Implements `Board` in memory and plays the PC: a clock, a picture of the panel, the sliders and the link. |
| `emulator/scenes.h` | The made-up scenes, songs and rhythm. |
| `emulator/emulator.cpp` | The functions that JavaScript calls: the picture, taps and the controls. |
| `emulator/index.html`, `emulator.css`, `emulator.js`, `icon.svg` | The page itself. |
| `emulator/licences.html` | Lists the licences of the fonts and of the code that Emscripten adds. CI copies the texts. |
| `emulator/check.mjs` | Runs the finished WebAssembly once in Node, without a browser. |

`display.h` includes nothing from Arduino, so a change to what the display shows is made once. One pass of the loop is the same on both: `expire()`, `followMusic()`, `touch()` if there is a tap, then `step()`.

Where the page differs from the board:

- Its data goes to `Display` already read. Plugin pages still pass through the firmware's parser, but the reading of the other messages and the decoding of JPEG covers are not part of the page.
- A computer paints much faster than the board. The page's clock therefore counts 31 ms for each full screen of pixels sent, so the display picks about the same pace. This is an estimate: the time for drawing in memory is missing.
- The clock starts at 14:32 and readings and rhythm are calculated from the scene's time, never at random. A copied link can therefore bring a view back. Movements under way are not saved.
- It shows no Japanese lyrics. The Windows app draws those lines as pictures, and the page has no such pictures.
- In a hidden tab the time stands still.
- A finger counts when it is lifted, not when it touches. Scrolling the page from the display is therefore not a tap.
- Colours differ a little, because the panel shows medium tones brighter than a monitor.

`tests/firmware/display_test.cpp` runs `Display` with a made-up clock, and `tests/firmware/emulator_test.cpp` runs the scenes and links. Neither needs a board or a browser. GitHub Actions also runs `emulator/check.mjs` on the finished WebAssembly: every scene in every look, the order of the colours, and each function that the page calls.

## Protocol

The looks keep the ids of the v5.0 themes, so any mix of app and firmware versions works:

| `theme` in the protocol | Look |
| :--- | :--- |
| `cyberpunk` | Big type |
| `dark_neon` | Gauges |
| `monochrome` | Levels |

## Checking a change

`tests/firmware/looks_test.cpp` draws every look, page, layout and state on the PC. It checks that a partial update always ends in the same picture as a full redraw, and that every touch target does what it shows. With a folder as its argument it also saves all screens as PPM images.
