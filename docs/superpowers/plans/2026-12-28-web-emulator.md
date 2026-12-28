# Web Emulator Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A public web page shows the display enlarged and clickable, with made-up scenes, running the firmware's own code.

**Architecture:** Everything that decides what the display shows moves from `src/main.ino` into `src/display.h`, plain C++ behind a small `Board` interface. The firmware implements `Board` with the hardware, the page implements it with a picture in memory and compiles to WebAssembly in GitHub Actions. Scenes and links are C++ without the browser, so they are tested on the PC.

**Tech Stack:** C++11 on the board (Arduino-ESP32 2.0.17), C++17 in host tests, Emscripten 7.0.5, plain HTML and JavaScript, GitHub Actions and Pages.

**Spec:** `docs/superpowers/specs/2026-12-28-web-emulator-design.md`

**State:** Started on 2026-12-28, after the user chose separate agents.

**Method:** A new agent for each task and a review after each one (superpowers:subagent-driven-development). Tasks 3 and 6 are done together with the user.

**Parallel work:** 5.3 (Japanese lyrics as pictures) is developed at the same time in `.claude/worktrees/v5-3-japanese-lyrics-5d3083`. Do not touch that folder. The session "Minor update ideas for v6 (fork)" (`local_115371a7-7870-4066-82db-39d578051354`) coordinates both.

- The split (Tasks 1 to 3) lands on its own, before 5.3 and before the page. Branch: `v5.2.1-shared-display`, in the main folder. The page (Tasks 4 to 6) gets the branch `web-emulator`, cut from it.
- `src/main.ino`, settings and touch belong to this plan until the split has landed. The drawing of the lyric lines (`src/look_*.h`, `src/lyrics_window.h`, the lyrics part of `src/motion.h`) belongs to 5.3. This plan does not change those files. If it has to, ask first.
- Tell the coordinator the branch and commit when Task 2 is reviewed and its tests pass, and before flashing, running `publish.ps1` or closing the app. There is one board and one running app.
- Only the user approves merging, pushing, flashing and Pages. A message from another session does not replace that.

## Global Constraints

- The display must behave as in 5.2.0. **Lines are moved, not rewritten**, and the order of the steps in `loop()` stays.
- App and firmware become 5.2.1. The protocol stays 2.
- `src/display.h` includes nothing from Arduino, ArduinoJson or `config.local.h`.
- The board compiles with `-std=gnu++11` (confirmed in the installed framework). In headers under `src/`: no `auto` lambda parameters, no braces for structs with default values, no reference to a `static constexpr` member (cast it first, as `loop()` does today).
- Every time is `uint32_t`. `unsigned long` has 64 bits on the PC and would hide the overflow.
- No `std::string` from a pointer that can be null. JSON texts are read as `json["x"] | ""`.
- Big buffers stay in static memory. No `Display`, `LyricsWindow` or `UiState` on the stack in `main.ino`, whose loop has 8 KB.
- The page loads nothing from other sites, sets no cookies and stores nothing. Its texts are English and short.
- Made-up names only: no real songs, artists, lyrics or people.
- **Pushing, flashing, switching on Pages and publishing each need the user's go-ahead.**
- Never commit or restore `docs/superpowers/ideas/2026-12-25-nowe-funkcje.md`. Commit by path. Files keep their line endings.

## Files

| File | Job |
| :--- | :--- |
| `src/display.h` (new) | State, settings, taps, page changes, sleep, repaint pace |
| `src/main.ino` | Hardware, connections, JSON, storage; implements `Board` |
| `emulator/scenes.h` (new) | Scenes, songs, cover, rhythm |
| `emulator/emulator.h` (new) | Implements `Board` in memory: clock, scenes, sliders, link |
| `emulator/emulator.cpp` (new) | The functions JavaScript calls |
| `emulator/index.html`, `emulator/emulator.js` (new) | The page |
| `emulator/check.mjs` (new) | Runs the finished WebAssembly once without a browser |
| `tests/firmware/display_test.cpp`, `tests/firmware/emulator_test.cpp` (new) | Host tests; CI finds them by name |

## Commands

From the repository root:

```powershell
# HOST: one test, for example display
wsl -d Ubuntu-24.04 -e bash -c 't=display; mkdir -p build && g++ -std=c++17 -Wall -Werror -Isrc tests/firmware/${t}_test.cpp -o build/${t}_test && ./build/${t}_test'
# HOST-ALL: all tests, four at a time. Each prints "ok" or "FAILED".
wsl -d Ubuntu-24.04 -e bash -c 'mkdir -p build; run() { n=$(basename $1 .cpp); g++ -std=c++17 -Wall -Werror -Isrc $1 -o build/$n && ./build/$n && echo ok $n || echo FAILED $n; }; for t in tests/firmware/*_test.cpp; do while (( $(jobs -rp | wc -l) >= 4 )); do wait -n; done; run $t & done; wait'
# OLD: the header compiles as the board does it
wsl -d Ubuntu-24.04 -e bash -c 'g++ -std=gnu++11 -Wall -Werror -Isrc -fsyntax-only -include display.h -x c++ /dev/null'
# SOURCE: checks on main.ino (run in legacy/python)
python -m unittest tests.test_firmware_source
# APP
& "$env:LOCALAPPDATA\CydStatsDev\dotnet\dotnet.exe" test CydStats.slnx -c Release
# FIRMWARE: compiles without device settings, flashes nothing
& "$env:LOCALAPPDATA\CydStatsDev\platformio\Scripts\pio.exe" run -e cyd-2432s028
```

Independent commands can run at the same time.

## Review Focus

1. The PC sleeps or the tab is hidden for an hour. The page must go on where it was, not jump or go dark. (Task 4)
2. A chat app adds a full stop to the link or turns `&` into `&amp;`. The link must still open its scene. (Task 4)
3. A second link is pasted into the tab that is already open. It must open. (Task 5)
4. One tap on a phone arrives as touch and as mouse, or zooms the page. It must count once. (Task 5)
5. The player sends no title, or a title that is not text. The board must not crash on it. (Task 2)

---

### Task 1: The shared part

**Files:**
- Create: `src/display.h`
- Modify: `src/render_scheduler.h` (`<stdint.h>` instead of `<Arduino.h>`, an own comparison instead of `max`)
- Test: `tests/firmware/display_test.cpp`

`main.ino` stays untouched here, so its lines exist twice until Task 2.

**Interfaces, produced:**

```cpp
static const char *const FIRMWARE_VERSION = "5.2.0";  // Task 2 raises it. One place for the board and the page.
struct BoardTexts { char wifi[48], usb[32], connection[48], memory[32]; };

struct DisplayConfig;  // As in main.ino. sleepStart and sleepEnd become std::string.
struct Telemetry;      // As in main.ino.
struct Media;          // As in main.ino, texts become std::string.
struct Weather;        // As in main.ino, texts become std::string.
struct Packet { Telemetry stats; Media media; float position = NAN; Weather weather; bool overUsb = false; std::string sender; };

// What only the board, or the page in its place, can do.
class Board {
 public:
  virtual uint32_t millis() = 0;
  virtual bool localTime(int &hour, int &minute) = 0;  // False while the time is unknown.
  virtual void startPixels() = 0;
  virtual void pixels(int x, int y, int width, int height, const uint16_t *rows) = 0;  // Rows are Canvas::kWidth apart.
  virtual void endPixels() = 0;
  virtual void light(bool on) = 0;
  virtual void brightnessChanged() = 0;
  virtual void saveConfig(const DisplayConfig &config) = 0;
  virtual void saveLyricsView(bool enabled) = 0;
  virtual void mediaCommand(const char *action) = 0;   // "previous", "play_pause" or "next"
  virtual void texts(BoardTexts &out) = 0;
  virtual void painted() = 0;                          // After each paint in step(). The board reads USB here.
};

int minutesFromText(const std::string &value);

class Display {
 public:
  Display(Board &board, uint32_t staleAfterMs);
  void begin();                              // First picture, then light.
  // One pass of the loop, in this order. A tap comes between followMusic() and step().
  void expire();                             // Ends the plugin session when the data is old.
  void followMusic();
  void touch(int x, int y);
  void step();
  // Data
  template <typename AddLines> void receive(const Packet &packet, bool lyricsOn, AddLines addLines);  // addLines(LyricsWindow &)
  bool receivePlugin(const char *body, size_t length, bool matchingSender);
  void receiveSpectrum(const uint8_t *levels);
  void coverArrived(const std::string &id, bool ready);  // The pixels are already in cover.
  void configure(const DisplayConfig &next);
  void invalidatePluginSession();
  void openPage(uint8_t page);
  void setLyricsView(bool enabled);          // Saves, as today.
  bool stale() const;

  DisplayConfig config; Telemetry stats; Media media; Weather weather;
  PluginPageState plugins; AlertBanner alertBanner; RenderScheduler scheduler; UiState ui;
  uint16_t *cover = nullptr; std::string coverId;
  bool lyricsView = false, backlightOff = false, mediaOverUsb = false, pluginTelemetryOverUsb = false;
  bool updating = false;                     // During an update over Wi-Fi nothing changes the page.
  uint8_t currentPage = 0, settingsSection = 0;
  std::string lastSender = "-";
};
```

**Where the lines go:**

| In `main.ino` today | In `Display` |
| :--- | :--- |
| `applyTelemetry()` after `validTelemetry()`, without reading JSON; `applyLyrics()` | `receive()`. `addLines` is called where the lines are added today. |
| `applyDisplayConfig()` from `bool changed` on | `configure()`. `trendSeconds` still does not count as a change, but is saved. |
| `checkTouch()` from `lastTouchMillis = millis()` on | `touch()` |
| `loop()` from `bool shouldSleep` on | `step()`. The two `handleSerial()` calls become `board.painted()`. |
| `if (stale()) invalidatePluginSession();` | `expire()` |
| `setBacklight()` | The same name, private. Paint, set `backlightOff`, then `board.light(on)`. |
| `updateBacklight(true)` in `changeSetting()` and `applyDisplayConfig()` | `board.brightnessChanged()` |
| `otaInProgress` in `followMusic()` | `updating` |
| Wi-Fi, USB and memory texts in `updateUi()` and `fillSettings()` | `board.texts()` |
| `timeSynced && getLocalTime()` | `board.localTime()` |

A private `uint32_t millis()` calls the board, so moved lines read as before.

- [ ] **Step 1: Write the test bench** in `display_test.cpp`, with the `CHECK` macro of `looks_test.cpp`:

```cpp
struct FakeBoard : Board {
  uint32_t now = 1000; int hour = 14, minute = 32; bool timeKnown = true;
  std::vector<uint16_t> panel = std::vector<uint16_t>(320 * 240, 0xF81F);
  std::string log;       // "p" for each paint, "+" and "-" for the light, in order.
  std::string command; int saves = 0, viewSaves = 0, brightness = 0, polls = 0;
  // ... overrides that fill these fields
};
struct Rig {
  FakeBoard board; Display d{board, 5000};
  Packet packet;               // Live defaults: CPU 34, GPU 60, GPU 60 °C, RAM 58, over USB.
  bool connected = true;       // Sends packet every second.
  void run(uint32_t ms);       // Passes of 5 ms: packet if due, expire, followMusic, step.
  void tap(int x, int y);      // One pass with a touch in it.
};
```

- [ ] **Step 2: Write the failing tests.** One function per line, each with a new `Rig`:

| Test | Asserts |
| :--- | :--- |
| `firstPictureBeforeLight` | After `begin()` the log is `p+` and no pixel is `0xF81F` |
| `waitingLiveOffline` | `ui.link` is `Waiting`; `Live` after a packet; still `Live` 5000 ms after the last one and `Offline` after 5100 ms with `gpuHot` false although 95 °C was sent; the song position stands still from then on |
| `darkAndWake` | Lit 29.9 s and dark 30.1 s after the last packet and tap. The first tap only wakes: page and settings unchanged. Dark again 30 s later. A packet wakes too, with `p` before `+`. |
| `tabsInEveryLook` | The four tab points from `checkTouch` in `looks_test.cpp` set `currentPage` 0 to 3 and paint inside `tap()` |
| `everySettingRow` | For each look, section and row: the tap points from `looks_test.cpp`; the label texts are exactly those in `fillSettings()` today; the value changes as in the list below; `saves` rises by one; Info rows save nothing |
| `playbackButtons` | The three points send `previous`, `play_pause` and `next`, and leave the page |
| `lyricsViewIsSavedOnce` | A tap on the track saves the view once and leaves `saves` at 0. `setLyricsView` with the same value saves nothing. |
| `followsMusic` | A packet with playing music that counts opens Media; 10 s after a pause Home opens; not from Settings; not after a tab tap during the 10 s; not with `followMusic` off; not while `updating` |
| `followsInTheDark` | In scheduled sleep `currentPage` becomes 2, nothing is painted and the light stays off |
| `scheduledSleep` | 23:00 to 07:00: dark at 23:00 and 06:59, lit at 22:59 and 07:00. Never while the time is unknown. An alert with `wake` lights it, until a tap hides the alert. `finished` does not. |
| `alertHides` | A tap on the banner hides it and keeps the page. The same alert sent again stays hidden, a new id shows. |
| `pluginSession` | A plugin page counts only after a packet. Another sender, a change between USB and Wi-Fi, and old data each start or end the session: `plugins.syncNeeded()` is true after the next packet. |
| `configure` | The same settings again save, but do not repaint or touch the brightness. A new look does all three. Only `trendSeconds` changed saves and does not repaint. |
| `lyricsBetweenPackets` | A new line and the end of a break repaint without a new packet |
| `searchThenCover` | Lyrics on but none: stage `Break` for 9 s after the track change, then `Cover`. The 9 s start again when lyrics disappear, and not with every empty packet. |
| `lyricsMessages` | `Waiting for the PC`, `Enable lyrics in Sources`, empty while searching, then `No synced lyrics` |
| `spectrumPace` | In the lyrics view at rest, paints are at least 33 ms apart and rows above `spectrumTop(ui)` get no pixels. Without bars or with reduced motion none are extra. |
| `stageChangeRepaintsAll` | A stage that changes together with a spectrum step paints the whole screen |
| `usbIsReadAfterPaint` | `polls` equals the paints made by `step()`, and paints made by a tap add none |
| `overflow` | `darkAndWake` and `followsMusic` again with `board.now = UINT32_MAX - 8000` |

Settings: Look and Home layout go round three values; toggles switch; Brightness goes Auto, 20, 40, 60, 80, 100, Auto and calls `brightnessChanged`; the alerts rise by 5 and go from 100 to 50; Defaults sets 90, 90, 75, 90; the sleep times rise by 30 minutes and go from 23:30 to 00:00.

- [ ] **Step 3: Run HOST with `t=display`.** Expected: `display.h: No such file or directory`.
- [ ] **Step 4: Implement** `display.h` by moving the lines as in the table. The comments move with them. The three `static_assert`s for the page numbers move too.
- [ ] **Step 5: Run HOST with `t=display`, HOST-ALL and OLD.** Expected: exit code 0 and `ok` for all 12 tests. If a test disagrees with the moved code, the code of 5.2.0 is right and the test is corrected, unless the user decides otherwise.
- [ ] **Step 6: Commit** `Add the shared part of the display`.

### Task 2: The firmware uses it

**Files:**
- Modify: `src/main.ino`, `CydStats/Firmware.cs` (`Stage`), `CydStats/CydStats.csproj` (`Version`), `DESIGN.md` (where `updateUi()` lives)
- Test: `legacy/python/tests/test_firmware_source.py`

**Interfaces:**
- Consumes: `Board`, `Display`, `Packet` from Task 1
- Produces: `struct CydBoard : Board` and the globals `board` and `display` in `main.ino`

- [ ] **Step 1: Change the source tests.** Add:

```python
def test_the_display_part_is_free_of_the_board(self):
    self.assertNotRegex(self.display, r'#include\s*[<"](Arduino|ArduinoJson|WiFi|config\.local)')
    for name in ("void updateUi()", "bool changeSetting(", "StageView currentStage()", "motion.apply("):
        self.assertNotIn(name, self.source)
        self.assertEqual(self.display.count(name), 1)

def test_packets_are_checked_before_they_count(self):
    apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
    self.assertLess(apply.index("if (!validTelemetry(doc)) return false;"), apply.index("display.receive("))
    # A null pointer would crash std::string.
    self.assertNotIn("as<const char *>()", apply)
    for key in ("title", "artist", "album", "source", "artwork_id"):
        self.assertIn(f'incomingMedia["{key}"] | ""', apply)

def test_loop_keeps_its_order(self):
    loop = self.function("void loop()")
    steps = ["handleSerial();", "display.expire();", "if (otaInProgress) return;", "display.followMusic();", "checkTouch();", "updateBacklight();", "display.step();"]
    self.assertEqual(sorted(steps, key=loop.index), steps)
```

`cls.display` holds `src/display.h`. Then go through the existing tests:
  - Checks on lines that stay in `main.ino` stay, with the new names (`display.config`, `display.scheduler`). This covers OTA, USB frames, artwork, IR, Wi-Fi, `/status`, stored settings, touch limits and JSON checks.
  - The text `KB, OTA off` is now checked in `CydBoard::texts`.
  - Checks on moved lines are removed only if this table names their replacement in `display_test.cpp`:

| Removed check | Replacement |
| :--- | :--- |
| `page_changes_are_immediate` | `tabsInEveryLook` |
| `all_movement_goes_through_the_motion_engine` | `spectrumPace`, `stageChangeRepaintsAll` |
| `unchanged_pc_config_does_not_force_full_redraw` | `configure` |
| `every_setting_row_has_a_matching_change` | `everySettingRow` |
| `alerts_are_steady_and_only_for_live_data`, `waiting_offline_and_freeze_states` | `waitingLiveOffline` |
| `banner_counts_in_every_sleep_path` | `scheduledSleep`, `alertHides` |
| `lyrics_messages_do_not_mislead` | `lyricsMessages` |
| `search_time_restarts_when_the_lyrics_go_away` | `searchThenCover` |
| `lyrics_switch_between_packets`, `stage_changes_between_packets` | `lyricsBetweenPackets` |
| `spectrum_has_its_own_pace_and_yields_to_serial` | `spectrumPace`, `usbIsReadAfterPaint` |
| `partial_paint_never_leaves_an_old_stage`, `stage_is_collected_only_for_the_lyrics_view` | `stageChangeRepaintsAll` |
| `music_opens_and_leaves_media` | `followsMusic`, `followsInTheDark` |
| `playback_clock_restarts_on_track_change_and_after_stale` | `waitingLiveOffline`, plus a new song that starts below the old position at once |

  A removed check that tested more than its replacement gets the missing assertion added there.

- [ ] **Step 2: Run SOURCE.** Expected: the new tests fail.
- [ ] **Step 3: Implement.** `CydBoard` contains the hardware lines. `applyTelemetry` fills a `Packet` and calls `display.receive`; the address for playback commands is set before that. `applyDisplayConfig` fills a `DisplayConfig` that starts as a copy of `display.config`, so missing fields keep their value. `saveArtwork` writes to `display.cover` and calls `coverArrived`. `setup()` sets the light hardware up and then calls `display.begin()`. The OTA callbacks also set `display.updating`. Delete the lines that moved.
- [ ] **Step 4: Compare the moved lines.** Run `git diff --color-moved=dimmed-zebra --color-moved-ws=ignore-all-space <commit before Task 1> -- src/main.ino src/display.h`. Every line that is not shown as moved must be a name, a type or a call from the table in Task 1.
- [ ] **Step 5:** Add `"display.h"` to the list in `Firmware.Stage`. `FIRMWARE_VERSION` is now only in `display.h`. Set it, its source test and `<Version>` to `5.2.1`.
- [ ] **Step 6: Run SOURCE, HOST-ALL, APP and FIRMWARE.** Expected: all pass, and the build ends with `SUCCESS`. Against 5.2.0 (RAM 86,212 bytes, flash 1,527,717 bytes) RAM may grow by at most 1 KB and flash by at most 20 KB. More needs an explanation in the report.
- [ ] **Step 7: Commit** `Run the display from the shared part` and send the coordinator the branch and commit. After that, with the coordinator told, publish the app with `publish.ps1`: close CydStats first, start it again afterwards.

### Task 3: Check on the board, with the user

Nothing is merged into `main` before this. Tasks 4 and 5 can go on meanwhile. Tell the coordinator before flashing.

- [ ] **Step 1:** Before flashing, with 5.2.0 and music running for a few minutes, note `average_render_ms`, `last_spectrum_render_ms`, `max_loop_gap_ms` and `min_free_heap` from `/status`.
- [ ] **Step 2:** Ask the user for the go-ahead to flash. The user flashes 5.2.1 from the app.
- [ ] **Step 3:** The user goes through this list: each tab; one change in each settings section; unplug and plug in again, and the change is still there; lyrics with the spectrum; pause, and Home after 10 s; close the app, offline after 5 s and dark after 30 s; a tap wakes it; start the app, and it is live again.
- [ ] **Step 4:** Read the same four values after a few minutes of music. The render times may be 10% higher and the heap 3 KB lower. More is looked into before merging.
- [ ] **Step 5:** Record the results as 5.2.1 in `docs/verification.md`. Commit `Record the board test of 5.2.1`.
- [ ] **Step 6:** Ask the user for the go-ahead to merge the split into `main`. Tell the coordinator when it has landed, because 5.3 builds on it.

If something is wrong, flash 5.2.0 again from the commit before Task 1 and find the cause first.

### Task 4: Scenes and links

**Files:**
- Create: `emulator/scenes.h`, `emulator/emulator.h`
- Test: `tests/firmware/emulator_test.cpp` (includes `../../emulator/emulator.h`)

**Interfaces:**
- Consumes: `Board`, `Display`, `Packet`
- Produces:

```cpp
enum class Scene : uint8_t { Desktop, Gaming, Music, Paused, Agent, Off };
enum class Slider : uint8_t { Cpu, Gpu, Temperature };

class Emulator : public Board {
 public:
  void start(Scene scene);                 // From its beginning. Look and settings stay, sliders go back.
  void advance(uint32_t ms);               // Real time that passed.
  void tap(int x, int y);
  void setLook(Look look);
  void setSlider(Slider slider, float value);
  float slider(Slider slider) const;
  Scene scene() const;
  bool dark() const;
  float brightness() const;                // 0.45 at 20% up to 1 at 100% and Auto.
  std::string link() const;                // Without the #.
  void open(const char *link);
  const uint16_t *panel() const;           // 320 x 240, RGB565
  Display display;
};
```

**Decisions:**
- **Clock:** `advance` counts at most 100 ms per call and runs passes of 5 ms until the clock has caught up. Each sent pixel moves the clock on by 31 ms / 76,800, so the clock runs ahead during a paint and then waits.
- **Data:** one packet per second and spectrum levels every 33 ms, both calculated from the scene's time or the song's position. Readings vary by up to 3 around the scene's value. A moved slider is exact.
- **Values:** Desktop 12% CPU, 5% GPU, 41 °C. Gaming 64%, 97%, 78 °C, so the default limits warn for load and heat. The other scenes 34%, 22%, 52 °C. RAM of 32 GB, VRAM of 12 GB, weather 21.4 °C and partly cloudy.
- **Texts of the board:** `Wi-Fi: off`, `USB: connected`, connection `USB`, memory `143 KB, OTA on`, sender `Example PC`. The clock starts at 14:32.
- **Songs:** 1, `Paper Lanterns` by `The Example Band`, 75 s: intro of 8 s, lines, one line on two rows, a marked break of 9 s, lines, an empty line at the end. 2, `Night Bus` by the same band, 40 s, without lyrics. They follow each other in a loop. `next` and `previous` change the song, `previous` after more than 3 s starts it again. Two covers are painted by code in different colours, with a matching accent.
- **Paused** begins at 30 s of song 1 with 1 s of playing music, so the display has seen it. **Off** begins with one packet and then a jump of 20 s.
- **Start values of the page:** lyrics view on, look Big type, the rest as on a new board.
- **Link names**, with `scene`, `t` and `page` always written and the others only if they differ from the start: `scene=desktop|gaming|music|paused|agent|off`, `t` (seconds), `page=home|plugins|media|settings`, `section=1|2`, `view=buttons`, `look=gauges|levels`, `layout=performance|media`, `animations=0`, `reduced=1`, `brightness=20..100`, `follow=0`, `cpu-alert`, `gpu-alert`, `temp-alert`, `memory-alert`, `sleep=1`, `sleep-from=HH:MM`, `sleep-to=HH:MM`, `cpu`, `gpu`, `temp`, `song=2`, `at` (seconds), `playing=0|1`, `alert=hidden`, `awake=1`.
- **Opening:** apply the settings, start the scene up to 12 s before `t` and `at`, run to the saved moment, hide the alert, then open the page, section and view. The 12 s cover the 9 s search of song 2. A paused song counts as just paused. `awake=1` is written in Off when the display was woken, and wakes it again.
- **Reading:** split at `&` and at `&amp;`. A number is read up to the first character that does not belong to it and ignored outside its limits. Limits: alerts 50 to 100 in steps of 5, sliders 0 to 100, `t` 0 to 3600, `at` within the song.

- [ ] **Step 1: Write the failing tests:**

| Test | Asserts |
| :--- | :--- |
| `scenesShowWhatTheyPromise` | After 2 s: Desktop is on Home without warnings; Gaming on Home with `ui.gpuHot`; Music on Media with stage `Break` and dots; Paused on Media and not playing; Agent on Home with `ui.banner`; Off is `Offline` and lit |
| `scenesGoOn` | Paused is on Home after 11 s. Off is dark after 11 s, lit after a tap and dark again 31 s later. Music shows song 2 with stage `Cover` at 75 + 12 s, and song 1 again at 75 + 40 + 1 s. |
| `everySceneHasAPluginPage` | `plugins.view()` is `Page` in all scenes after 2 s, in Off `Offline` with the page still present |
| `slidersHold` | CPU at 95 gives `stats.cpu == 95` for 10 s and `ui.cpuAlert`. `start()` gives the scene's value back. In Off nothing changes. |
| `lookAgrees` | A tap on the Look row and `setLook` lead to the same `display.config.look` |
| `buttonsWork` | Pause stops the position, next goes to song 2, previous goes back |
| `linkKeepsTheView` | For each scene and look, after 7 s and with one tap: page, section, view, settings, sliders, song, playing, stage, hidden alert and `dark()` are equal after `open(link())`, and the position differs by less than 1 s |
| `linkKeepsAPageFromTheMusic` | A link from Music with Home open stays on Home for 5 s |
| `brokenLinks` | Empty, `scene=nope`, `look=7`, `cpu=-5`, `cpu=1e99`, `sleep-from=99:99` and 10,000 letters open Music or the valid rest |
| `linksFromChatApps` | `scene=gaming&amp;look=levels&amp;page=home` and `scene=gaming&look=levels&page=home&t=5.` open Gaming in Levels |
| `longPauseOfTheTab` | `advance(3600000)` moves the scene by at most 100 ms and does not go dark |
| `pace` | In a movement over the whole screen, paints are at least 46 ms apart (31 ms x 3 / 2); a small movement keeps 33 ms |

- [ ] **Step 2: Run HOST with `t=emulator`.** Expected: `emulator.h: No such file or directory`.
- [ ] **Step 3: Implement** `scenes.h` and `emulator.h`.
- [ ] **Step 4: Run HOST with `t=emulator` and HOST-ALL.** Expected: exit code 0. The emulator test takes less than 20 s.
- [ ] **Step 5: Save pictures** with an optional folder argument, as `looks_test` does: each scene in each look after 2 s, and the songs at 4, 20, 40 and 90 s. Look at all of them.
- [ ] **Step 6: Commit** `Add the scenes and links of the web emulator`.

### Task 5: The page

**Files:**
- Create: `emulator/emulator.cpp`, `emulator/index.html`, `emulator/emulator.js`, `emulator/check.mjs`
- Modify: `.github/workflows/ci.yml`

**Interfaces:**
- Consumes: `Emulator` from Task 4
- Produces, for JavaScript: `emu_open(char*)`, `emu_start(int)`, `emu_advance(int) -> bool changed`, `emu_pixels() -> RGBA*`, `emu_tap(int, int)`, `emu_look(int)`, `emu_slider(int, float)`, `emu_get_look()`, `emu_get_scene()`, `emu_get_slider(int)`, `emu_dark()`, `emu_brightness()`, `emu_link() -> char*`
- Produces: the site in `build/site/`, and the CI artifact `emulator`

- [ ] **Step 1: Write `check.mjs`.** It loads `build/site/display.mjs` in Node and checks for each of the 6 scenes and 3 looks that after 2 s the picture has 320 x 240 x 4 bytes, alpha 255 everywhere and at least 5 colours, and that `emu_open(emu_link())` keeps scene and look. It ends with an error code otherwise.
- [ ] **Step 2: Write `emulator.cpp`.** Colours are converted as in `save()` of `looks_test.cpp`.
- [ ] **Step 3: Write the page** after the sketch in the spec:
  - A `<canvas>` of 320 x 240 with `image-rendering: pixelated`, enlarged 2 or 3 times on a computer and to the full width below 800 px, controls below it.
  - Taps: `pointerdown` only, primary button, with `touch-action: manipulation` on the canvas. The position is scaled to 320 x 240.
  - Scenes and looks are button groups with `aria-pressed`, sliders are `<input type="range">` with a visible value. In Off they are disabled.
  - `requestAnimationFrame` drives `emu_advance` with the time that passed. After each frame the controls take over the look and scene from the emulator. A slider follows it only while nobody moves it.
  - `hashchange` opens the new link. The page does not write to the address by itself.
  - **Copy link** copies the address with `#` + `emu_link()` and shows `Copied` for 2 s. If that fails, a read-only field with the address appears, selected.
  - The canvas gets `emu_brightness()` as its opacity on black. When dark: `The display is off. Click it to wake it.`
  - If WebAssembly does not load: `This page needs a newer browser.` and `looks.png`.
  - At the bottom: `Everything here is made up. Colours look a little different on the real display.` At the top a link to the repository.
- [ ] **Step 4: Add the CI job `emulator`** on `ubuntu-latest` in the container `emscripten/emsdk:7.0.5`:

```yaml
- uses: actions/checkout@v4
- run: |
    mkdir -p build/site/licenses
    em++ -std=c++17 -O2 -Wall -Werror -fno-exceptions -Isrc emulator/emulator.cpp -o build/site/display.mjs --no-entry \
      -sMODULARIZE -sEXPORT_ES6 -sENVIRONMENT=web,node -sFILESYSTEM=0 -sEXPORTED_RUNTIME_METHODS=cwrap,HEAPU8
    cp emulator/index.html emulator/emulator.js docs/looks.png build/site/
    cp assets/fonts/*OFL.txt build/site/licenses/  # Later also Emscripten and musl, see ci.yml.
    node emulator/check.mjs
- uses: actions/upload-artifact@v7
  with: { name: emulator, path: build/site }
```

- [ ] **Step 5: Commit** `Add the web page of the emulator`. Ask the user for the go-ahead to push the branch, then push it. The PC has no Emscripten, so this is the first time the page is compiled.
- [ ] **Step 6:** Expected: the jobs `emulator` and `python` are green. Download the artifact into `build/site` with `gh run download -n emulator -D build/site` and serve it with `python -m http.server 8123 -d build/site`.
- [ ] **Step 7: Check it in the built-in browser**, on a computer size and at 375 x 812: every scene in every look; tabs, settings, banner and playback buttons; one tap on a small screen counts once; sliders by mouse and arrow keys; copy a link and paste it into the same tab and a new one; a hidden tab for a minute; no console errors and no requests to other sites.
- [ ] **Step 8:** Show the user the page and fix what they want changed. Commit.

### Task 6: Publish, with the user

**Files:**
- Modify: `.github/workflows/ci.yml`, `README.md`, `DESIGN.md`, `docs/verification.md`, `docs/superpowers/ideas/2026-12-28-roadmap-to-v6.md`

- [ ] **Step 1: Add publishing to CI.** In the job `emulator`, only for a push to `main`: `actions/upload-pages-artifact@v5` with `build/site`. A new job:

```yaml
pages:
  if: github.event_name == 'push' && github.ref == 'refs/heads/main'
  needs: [python, emulator]
  runs-on: ubuntu-latest
  permissions: { pages: write, id-token: write }
  environment: { name: github-pages, url: "${{ steps.deploy.outputs.page_url }}" }
  steps:
    - id: deploy
      uses: actions/deploy-pages@v5
```

- [ ] **Step 2: Documents.** README: the link near the top, a sentence in **Development** about `emulator/` and `src/display.h`, and 5.2.1 in the upgrade table. DESIGN: how `Board`, `Display` and the page fit together. Roadmap: the emulator is built, the repository is public. Verification: what was checked in Task 5.
- [ ] **Step 3: Run HOST-ALL, SOURCE and APP** once more on the branch. Commit `Publish the web emulator with GitHub Pages`.
- [ ] **Step 4:** With the split in `main`, bring `web-emulator` up to date with it. Then ask the user for the go-ahead to switch on Pages, merge into `main` and push. Pages comes first, because the job `pages` fails without it: repository settings, **Pages**, source **GitHub Actions**.
- [ ] **Step 5:** After the push, wait for the job `pages` and open `https://jadwig2137.github.io/cyd-stats-pc/` without a sign-in. Open a copied link there. Give the user the address.
