# Web emulator: the display in a browser

Status: approved and built on 2026-12-28. The page is at https://jadwig2137.github.io/cyd-stats-pc/.

## Why

Friends without the board should be able to click through the display and send ideas. The user wants to try things there too, before anything is flashed. Version 5.5 (smooth lyrics) will use it to compare movements.

## Goals

- A public page shows the display enlarged. A click works like a tap.
- Seven ready-made scenes, the three looks and three sliders show it in different situations.
- **Copy link** saves the current view, so a friend can send exactly that.
- The page always behaves like the firmware, because it is the same code.

Not in scope: data from a real PC, sound, the Wi-Fi view, plugins of the visitor's own, other lyric movements (5.5), and a feedback form. Friends send their link and idea to the user themselves.

It has failed if the page shows something the display would not do, if the display behaves differently after the code was split, or if something has to be installed on the PC.

## 1. The page

```
  CYD Stats                                     Source code on GitHub
  A small display next to a PC. Click it like a touch screen.

  [Desktop] [Gaming] [Music] [Music paused] [Agent needs you]
  [PC locked] [PC off]

  +--------------------------------------+   Look
  |                                      |   (Big type) (Gauges) (Levels)
  |                                      |
  |        the display, enlarged         |   CPU              ----o---- 34%
  |                                      |   GPU              ------o-- 78%
  |                                      |   GPU temperature  -----o--- 67 °C
  |                                      |
  +--------------------------------------+   [Copy link]
  Everything here is made up. Colours look a little different on the
  real display.
```

- On a phone the display fills the width and the controls stand below it.
- The page opens on **Music**, because the lyrics are what the display is watched for most.
- Pixels stay sharp. On a computer the display is enlarged in whole steps.
- A click or a finger counts once, also when it is held. A click counts when it goes down, as on the board. A finger counts when it is lifted, because it may only want to scroll the page. (Changed after the first review: every scroll that began on the display was a tap.)
- When the display is dark, a line below it says `The display is off. Click it to wake it.` When its sleep schedule keeps it dark, a click does not help, and the line says `The display sleeps on its schedule. Choose a scene to wake it.`
- The page texts are English, like the app. Only the display itself needs a pointer; scenes, looks, sliders and the link button also work with the keyboard.
- If the page cannot start, `The display could not start. Reload the page or try a newer browser.` and the picture `docs/looks.png` appear instead.

### Scenes

| Scene | What it shows |
| :--- | :--- |
| Desktop | Home with quiet readings and weather. No music plays. |
| Gaming | Home with high CPU and GPU load. The GPU gets hot enough for a warning. |
| Music | The lyrics of a made-up song: an intro with dots, normal lines, a line on two rows, a marked break and an ending. |
| Music paused | The lyrics with the music just paused. After 10 s the display goes to Home by itself, as in 5.2. |
| Agent needs you | Home with the alert banner. A tap hides it. The Plugins page shows the agent. |
| PC locked | The clock with weather, on a quiet PC without music. A tap shows the open page for 30 s. Because there is no music, the scene cannot show music opening the lyrics. Added with 5.4. |
| PC off | The last data is 20 s old: grey readings and a message. 10 s later the display goes dark. A click wakes it for 30 s. |

- Scenes are alive: a new set of readings arrives every second and varies a little, and the spectrum moves with a made-up rhythm.
- Every scene has something on the Plugins page, but only from plugins that come with the app: **Busiest programs** and **Agents**. The programs and projects in them are made up. (Changed after publishing: three invented plugins looked as if the app had them.)
- Choosing a scene starts it from its beginning. The look and the display's own settings stay. One exception: a sleep schedule that would keep the display dark is switched off, because nothing else on the page could wake it.
- There are two songs. The second has no lyrics and shows the large cover. The songs follow each other, and the playback buttons work.
- Song, artist, cover and lyrics are written for the page. No real names, no real lyrics.
- The clock starts at 14:32 on Monday, 28 December and runs on. The visitor's own time is not used, so a link shows everyone the same.

### Controls

- **Look** does the same as the Look row in the display's settings. Both always agree.
- **Sliders** start at the value of the scene. A slider that was moved holds its value until another scene is chosen. Past the limit in the display's alert settings, the warning appears.
- In **PC off** the sliders do nothing and are greyed out, because no data arrives.
- **Brightness** in the display's settings makes the picture darker. `Auto` is full brightness.

### Copy link

The address holds the scene and its time, the open page and settings section, lyrics or buttons, the look, changed display settings, moved sliders, the song with its position and whether it plays, a hidden alert, and `clock=hidden` while a tap has put the clock of a locked PC away.

- It opens at that moment and then runs on. Movements that were under way are not saved.
- It is readable text after a `#`, for example `#scene=music&look=levels&song=1&at=42`. Browsers do not send that part to the server.
- Unknown names and impossible values are ignored and the default is used. An old link therefore still opens after an update, at least with its scene.
- The button changes to `Copied` for a moment. If copying is not allowed, the address appears in a field to copy by hand.

### Privacy

The page has no cookies, no counters, no forms and no parts from other sites, and it stores nothing in the browser. GitHub hosts it and sees visits like any web host.

## 2. The shared code

### Approaches

The user leaves the technical side to the builder. These were weighed:

1. **Chosen: one shared part.** Everything that decides what the display shows moves from `main.ino` into `src/display.h`, without Arduino. The board and the page both use it. Cost: the firmware is rearranged and needs a check on the board.
2. The whole `main.ino` in the browser, with stand-ins for Wi-Fi, web server, updates, storage and the panel. The firmware stays untouched, but about ten libraries have to be imitated, and any of them can break the page.
3. Share only the drawing and write taps, settings and timing again in JavaScript. The smallest start, but every change has to be made twice, and the page would slowly stop matching.

### The split

| Moves to `src/display.h` | Stays in `main.ino` |
| :--- | :--- |
| Display settings, `changeSetting()`, `fillSettings()` | Saving settings on the board |
| The last readings, music, weather, lyrics, cover and plugin state | Checking and reading the JSON messages, decoding JPEG covers |
| `updateUi()`, `currentStage()`, `paintScreen()` | Sending finished pixels to the panel |
| What a tap does | Reading the touch chip and turning its values into x and y |
| Page changes, following the music, alerts | Playback commands to the PC |
| When to sleep, wake and repaint, and how fast | The light itself and the light sensor |
| | USB, Wi-Fi, web server, updates over Wi-Fi, infrared, `/status` |

`display.h` asks for what only the board has through one small interface: the time since start, the time of day, sending pixels, switching the light, saving settings, a playback command, and the texts for connection and free memory. The page fills in the same interface with a picture in memory and made-up answers.

Rules for the move:

- **Lines are moved, not rewritten.** The order of the steps in `loop()` stays: data, following the music, touch, light, repaint. USB data is still read after each paint.
- The time comes from the interface and not from a parameter, so the moved lines keep reading it at the same places.
- Texts become `std::string` or fixed buffers, because Arduino's `String` does not exist in the page. Limits and shortening stay as they are.
- `render_scheduler.h` loses its Arduino include.
- Big buffers stay in static memory, as today.
- The board's compiler most likely knows only C++11. The rules in the 5.2 plan apply.
- `display.h` is added to the file list in `CydStats/Firmware.cs`, or the app flashes a firmware that does not compile.

### Version

App and firmware become 5.2.1. Nothing about them changes for the user. The number only tells the rearranged firmware from 5.2.0. The protocol stays 2.

## 3. The files of the page

| File | Job |
| :--- | :--- |
| `emulator/emulator.cpp` | Connects `display.h` to the browser: picture, tap, look, sliders, scene, reading and writing the link |
| `emulator/scenes.h` | The scenes and songs as made-up data, given to `display.h` like data from the PC |
| `emulator/index.html`, `emulator.js` | The page and its controls. No framework. |

- Scenes and links are C++ without anything from the browser, so the existing kind of PC test can run them.
- Pages for Plugins go through the real parser as JSON.
- Varying readings and the rhythm are calculated from the scene's time, never at random. Otherwise a link could not bring them back.
- The page is built without `src/config.local.h`, which holds the Wi-Fi password and tokens of a real board.
- After a link is read, the scene starts first and the saved page is opened afterwards. Otherwise following the music would take the page away.
- In a hidden browser tab the time stands still, so nobody comes back to a dark display.
- **Speed:** a computer paints much faster than the board, so movements would look smoother than they are. The page therefore counts about 31 ms for a full screen of pixels, the value from `DESIGN.md`, and less for a part. The firmware's own rules then choose the same pace. This is an estimate: the time for drawing in memory is missing in it.

### Room for 5.5

Nothing for other lyric movements is built now. It fits in later like this: a movement gets a number in the shared code, the page shows a choice next to Look, and the link gets one more name. The **Music** scene already has the hard cases: one and two rows, a break and the ending.

## 4. Building and publishing

- `.github/workflows/ci.yml` gets a job that compiles the page with a fixed version of Emscripten, in its official container. It runs for every push and keeps the finished page as a download, so it can be looked at before it is public.
- A second job publishes that page to GitHub Pages. It runs only for `main`, and only if the page and the firmware tests are fine. The desktop tests do not hold it back.
- Only the publishing job gets the right to publish.
- The address will be `https://jadwig2137.github.io/cyd-stats-pc/`.
- Pages has to be switched on once in the repository, with GitHub Actions as the source. **This, every push and flashing the board each need the user's go-ahead.**
- The licence texts of the three display fonts and Roboto Condensed are published with the page, because it contains their letters. Those of Emscripten and musl are too, because it contains their code. A link at the bottom of the page leads to all of them.

## 5. Order

1. Split the code and test it on the PC.
2. Check it on the board, once, with the user.
3. Build the page and look at it as a download.
4. Switch on Pages and publish.

The page can be built while step 2 waits. Nothing is merged into `main` before the board check.

## Checks

On the PC and in GitHub Actions:

- A new `tests/firmware/display_test.cpp` runs the shared part with a made-up clock: every tap in every look, every settings row, following the music, offline after 5 s, dark after 30 s, waking, scheduled sleep with and without an urgent alert, and the overflow of the time since start.
- The text checks in `legacy/python/tests/test_firmware_source.py` that concern moved lines become real tests in `display_test.cpp`. The others stay. No check is dropped without a replacement.
- The existing firmware tests stay as they are and pass.
- A test for scenes and links: every scene in every look, a link written and read again gives the same view apart from unfinished movements, and broken links open the default.
- The finished page runs once without a browser: every scene paints a picture.
- The firmware compiles for the board. Program size and static memory are compared with 5.2.0.

By eye, before publishing: the page on a computer and in a phone-sized window, with every scene and look.

On the board, about 10 minutes: each tab, one change per settings section and a restart that keeps it, lyrics with the spectrum, pause and return to Home, the PC app closed until the display goes dark, and a tap to wake it. `average_render_ms`, `max_loop_gap_ms` and `min_free_heap` in `/status` are compared with 5.2.0.

## Risks

- **The split breaks something small.** That is the main risk. It is covered by moving lines unchanged, the new tests and the board check. 5.2.0 can be flashed again at any time.
- **Colours.** The panel shows medium tones brighter than a monitor. The page says so and does not imitate it.

## Left to the builder

The colours and spacing of the page, the exact form of the interface and the link, the words of the made-up songs, the numbers in the scenes, and the README text.

## Not decided here

The repository has no licence. The page does not need one, but without it nobody may reuse the code. That is the user's choice.
