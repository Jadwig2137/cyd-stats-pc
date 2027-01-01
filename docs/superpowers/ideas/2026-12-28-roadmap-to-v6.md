# Roadmap from 5.2 to v6

Written on 2026-12-28. 5.2, the web emulator, 5.3 and 5.4 are built, the rest is not. The versions are planned first, and each one gets its own design and plan before any code.

| Version | Theme | State |
| :--- | :--- | :--- |
| 5.2 | Follow the music | Built and merged on 2026-12-28: [v5.2 design](../specs/2026-12-27-v5.2-follow-music-design.md) |
| Web emulator | The display in a browser, for friends and ideas | Built on 2026-12-28 and [online](https://jadwig2137.github.io/cyd-stats-pc/): [design](../specs/2026-12-28-web-emulator-design.md). It is not a firmware version. |
| 5.3 | Japanese lyrics in the original script | Built as 5.3.0, merged and pushed to `main` on 2026-12-28, with some checks on the board open: [v5.3 design](../specs/2026-12-28-v5.3-japanese-lyrics-design.md) |
| 5.4 | Clock while the PC is locked | Built as 5.4.0 on 2026-12-28, locking tried on the board: [v5.4 design](../specs/2026-12-28-v5.4-lock-clock-design.md) |
| 5.5 | Lyrics word by word, better breaks, lyrics kept on disk | Built as 5.5.0 and 5.5.1 on 2027-01-01, tried on the board: [v5.5 design](../specs/2026-12-28-v5.5-word-highlight-design.md) |
| 5.6 | Smooth lyrics, rain and snow, spectrum in the cover colour, panel colours | Built as 5.6.0 on 2027-01-02, tried on the board: [v5.6 design](../specs/2027-01-02-v5.6-glide-rain-colours-design.md) |
| v6 | Plugins with touch and pictures | Outline only |

The display stands under the monitor. It is mostly watched, not touched.

## Before 5.2

Finish the open 5.1.0 checks on the board in `docs/verification.md`: animations, touch, covers and 30 minutes of music.

## Web emulator

A public web page at https://jadwig2137.github.io/cyd-stats-pc/ shows the display to someone who has never seen a CYD. Friends can click through it and send ideas.

**What it does:**

- The display, enlarged. A click works like a tap: tabs, lyrics, settings and the alert bar.
- Seven scenes: desktop, gaming, music with lyrics, music paused, an agent needs you, a locked PC (since 5.4), PC off.
- Next to it the three looks, and sliders for CPU, GPU and GPU temperature.
- **Copy link** saves the current view, so a friend can send exactly that.
- All data is made up, also the songs, the covers and the lyrics. Nothing comes from the PC, and the page collects nothing from visitors.

**How:** everything that decides what the display shows moved from `main.ino` to `src/display.h`. The firmware and the page both use it, and the page is compiled to WebAssembly, so it matches the display. See [Board and web page](../../../DESIGN.md#board-and-web-page). The move got the version number 5.2.1, was not released on its own and is part of 5.3.0.

**Hosting:** the repository is public since 2026-12-28, so GitHub Pages hosts the page. GitHub Actions builds it and publishes it from `main`.

**Limits:** colours differ a little, because the panel shows medium tones brighter than a monitor. The pace of movements is an estimate of the board's.

**Not in it:** data from a real PC, sound, the Wi-Fi view, plugins of the visitor's own and a feedback form.

**Open:** the repository has no licence, so nobody may reuse the code. That is the user's choice.

## 5.3: Japanese lyrics

Lines appear in the original script, with small romaji under the current line.

**How:** the PC draws each line and sends it as a small picture with 4 shades per pixel. The display colours it like normal text. A font on the display is not possible: about 7,000 characters at 28 px need about 1.6 MB, and about 0.43 MB of the program storage is free.

**Memory test on 2026-12-28:**

- The board had about 130 KB of free heap with firmware 5.1.0, connected over USB with Wi-Fi on. It fell by about 1 KB during quick status requests and came back after a pause, so that was no leak.
- One row of 28 px text takes 2,368 bytes. A line on two rows takes 4,736.
- The worst case is about 13 KB: the current and the next line on two rows each, plus a small previous and next line. That is half of a cover, which takes 25 KB.
- Three made-up lines drawn at display size on the PC were easy to read at 28 px and 20 px. One row holds about 12 characters at 28 px and about 17 at 20 px.
- Romaji is longer than the original. Under a line on two rows it did not fit on one row.
- Real pictures on the board were not part of this test. They came later with 5.3.0: see [the verification snapshot](../../verification.md) for what was seen and what is still open.

**Rules so far:**

- If a picture is missing or does not arrive in time, the romaji line is shown as today.
- Titles and artists stay in romaji at first.
- Asking Apple's Japanese catalogue for original titles is not planned. The user decided against sending titles to Apple on 2026-12-28.

**Decided on 2026-12-28:** the app chooses between both scripts, the original and romaji. Romaji that is too long takes two rows and the place of the previous line.

## 5.4: clock while the PC is locked

| Event | What the display does |
| :--- | :--- |
| The PC is locked | Shows a full-screen clock with date and weather. |
| The PC is unlocked | Goes back to the page that was open before. |
| Music plays while the PC is locked | The lyrics stay. The clock comes once the music has stopped, after the same 10 s as in 5.2. |
| Music starts while the clock is shown | Opens the lyrics, if **Follow music** is on. |
| An alert arrives | Shows its banner over the clock. |
| Scheduled sleep | Dark, as today. |
| No data from the PC for 30 s | Dark, as today. |

- The clock stays on until the PC is unlocked. There is no time limit.
- Being away without locking the PC changes nothing, because the clock could cover the stats while someone only reads or watches.
- The app reports the lock to the display.
- A setting turns the clock off.

**Decided with the design:** each look has its own clock, and a tap shows the open page for 30 s. See the [design](../specs/2026-12-28-v5.4-lock-clock-design.md). Open checks are in [the verification snapshot](../../verification.md).

## 5.6: smooth lyrics

This was planned as 5.5. The number went to the word highlight. It was built with 5.6.0, and the text below is the idea from before.

The lines still jump from one to the next. They should move and change smoothly.

**Update on 2026-12-28:** when the user reported the jumping, **Reduced motion** was probably on, which turns off all movement. After switching it off, the user called the lyrics view smooth. This version is therefore optional polish, with the next line gliding into the middle. Decide after some days of use.

**Why they jump today:** the display only moves the new text a little.

- The old lines disappear at once. The new ones appear 18 to 36 px below their place and rise in 0.38 s.
- The next line does not travel to the middle. It vanishes at the bottom and appears again in the middle, larger and in another colour.
- A line on two rows is taller than one on a single row, so the lines around it change their place at the same moment.

**Idea:** the lyrics scroll like one sheet. The next line moves up into the middle and takes on its colour on the way, the old one moves up and fades. Breaks and the music stage join in without a cut.

**Open:**

- The fonts have fixed sizes, so a line cannot simply grow. Either the size changes during a short fade, or all lines have the same size and only the colour changes.
- Highlighting word by word came with 5.5.0. LRCLIB has the times for some songs.
- The time a frame takes. All frames together averaged 21 ms with firmware 5.1.0, and a scroll redraws more of the screen. First measure it on the board.
- The Japanese lines of 5.3 are pictures and have to move the same way.

The web emulator helps here: movements can be tried and compared in the browser before anything is flashed.

## v6: plugins that do more

- Plugins get touch, pictures and simple animation. Today they have text, numbers, bars and charts.
- A list of checked plugins that can be installed from the app.
- Before that, the plugin process gets fewer rights in Windows, and the security is reviewed again.
- Volume mixer, shortcut buttons, focus timer and mascot then become plugins instead of firmware features.

This is several projects. The order is: rights and security, touch, pictures, list of plugins.

## Fits into any version

- Encrypt the Wi-Fi password and the tokens in `settings.json` with DPAPI. Today they are plain text. The file can then no longer be moved to another Windows account.

## Not planned

| Idea | Why not |
| :--- | :--- |
| Light on the back of the board | The board stands under the monitor, so it cannot be seen. |
| Windows notifications for alerts | Not needed. |
| Session highs and lows | Not needed. |
| AMD and Intel graphics cards | Useful, but needs a PC with such a card for testing. |
| Game FPS | The app has no source for it. |
