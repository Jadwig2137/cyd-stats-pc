# Verification snapshot

## 5.6.0 (2027-01-02)

Lyric lines glide, rain and snow are announced, the spectrum has the cover colour, and the panel has its own gamma tables. See the [design](superpowers/specs/2027-01-02-v5.6-glide-rain-colours-design.md).

- App tests: **1,113 of 1,113 passed**.
- Firmware host tests: **15 of 15 passed**, 43 firmware source and config tests passed. Firmware build: **SUCCESS**, RAM 109,036 bytes (33.3%), application flash 1,664,997 bytes (84.7%). 3 points of the flash are the price of compiling for speed.
- At rest, the 171 pictures of 5.5.1 differ only in the colour of the bars.
- A separate review with 30,000 random states under ASan and UBSan found no memory error. Its two small findings are fixed. A third stays: the line that leaves at the top can vanish instead of fading if a packet arrives in the first 0.1 s.
- Open-Meteo answered the app's request for four cities in the expected form. None had rain coming, so the announcement was seen only with test data.

**On the board** (2027-01-02), app and firmware 5.6.0 over USB:

- The panel gave the same ID in 50 of 50 readings. The user compared four variants of the colours and finds the chosen one better.
- Automatic brightness in a dark room: 40%, before 29%.
- The first version of the gliding lines stuttered: about 50 ms per frame, about 13 frames per second. Now about 37 ms at most and 11 to 21 ms while words are sung, before about 20 ms. Lowest free memory after the first minutes 106 KB, no CRC errors.

**PENDING on the board**

- [x] The gliding lines look smooth to the user.
- [ ] The same in the other two looks, and with a Japanese song.
- [ ] Real rain or snow: the text on Home and on the clock, and the banner over the lyrics.
- [ ] Which cover tone looks best with the corrected colours.

## 5.5.1 (2027-01-01)

The colour flows through a word instead of changing it at once. The user had tried 5.5.0 on the board: the highlight was right, but the words jumped.

More songs have a highlight. 5.5.0 threw away word times whose line started more than 0.02 s apart in the two texts of one LRCLIB entry. In nine songs of the user's queue, LRCLIB alone had word times for 2 songs before and for 5 after, for example 70 of 70 lines instead of 3.

- App tests: **1,079 of 1,079 passed**.

- Firmware host tests: **15 of 15 passed**, firmware source tests passed. Firmware build: **SUCCESS**, RAM 104,276 bytes (31.8%), application flash 1,601,781 bytes (81.5%).
- All 171 pictures without word times and 1,248 sung lines at rest are the same as in 5.5.0, byte for byte.
- Looked at as an animation in all three looks, from the real drawing code.

**PENDING on the board**

- [x] The flow looks right to the user, also with the fastest song with word times they know.

**On the board** (2027-01-01): app 5.5.1 was built from `062b540`, and firmware 5.5.1 was flashed over USB with the app's own flashing code.

- Two songs with word times, measured while they were sung: **24 to 25** and **22 to 24 frames per second**, the spectrum included.
- Average render 24 ms, longest 46 ms. 5.5.0 had 22 and 52 ms after 36 minutes of music.
- One damaged USB frame, which the board rejected as it should. 5.5.0 had one rejected frame too. Lowest free memory 109 KB.
- `max_loop_gap_ms` was 1,121 from the first seconds after the start and did not grow. 5.5.0 had 855 ms.

## 5.5.0 (2027-01-01)

The current lyric line is coloured word by word, breaks are also found from the end of sung lines, and lyrics are kept on the PC.

- Full C# suite: **989 passed**, 121 of them new.
- Firmware host tests: **15 of 15 passed**, and `display.h` compiles with the board's language version. All 171 earlier pictures of `looks_test` are the same, byte for byte.
- Firmware source tests passed.
- Firmware build: **SUCCESS**, RAM 104,292 bytes (31.8%), application flash 1,600,977 bytes (81.4%).
- The lyrics view was looked at in pictures of all three looks, with a line on one row and on two.
- Waiting words in Levels have a contrast of at least 3.15:1 on every cover colour the app can send.
- The largest telemetry message was read with the board's JSON library on the PC: 5.2 KB of its 12 KB.
- A separate review found ten points. Nine were fixed with tests. The tenth is intended: on a pause the exact position counts, so the last word can turn back.
- The finished code asked the real LRCLIB for three well-known songs, each in under 0.8 s. One had word times for all 37 lines and three breaks that its plain lyrics do not mark. The other two had lyrics without word times. From disk each took under 0.02 s.

**On the board** (2027-01-01): app 5.5.0 was built from `d0ad3e5`, and firmware 5.5.0 was flashed over USB from `COM3` with the app's own flashing code. The board reported 5.5.0 and received data over USB. In the first two minutes, with no lyrics on the screen, a frame took 25 ms on average and 52 ms at most, free memory was about 113 KB with a minimum of 89 KB, and there were no CRC errors. The app asked LRCLIB for the current song, which has no lyrics there, and saved that.

**PENDING on the board**

- [ ] Lowest free memory after an hour with music. With 5.5.0 it was still 89 KB after 36 minutes. That is less than in earlier versions (114 KB just before this flash).
- [x] A song with word times: the highlight fits the singing (said by the user).
- [ ] The same in the other two looks.
- [ ] A song with many short words: `last_render_ms` and `max_loop_gap_ms` in `/status`, touch and spectrum stay as before.
- [ ] A break that the lyrics do not mark shows the spectrum and the dots.
- [ ] A song heard before shows its lyrics at once, also without internet.
- [ ] Skip songs quickly and come back: lyrics and highlight are right.
- [ ] Turn **Synced lyrics** off and save: the folder `lyrics` is gone.
- [ ] GitHub builds the web page, and the scene **Music** shows the highlight.

## 5.4.3 (2026-12-28)

A critical GPU temperature (10 degrees above its limit) or RAM use (5 points above) makes its red tile on Home blink twice a second. Nothing else changed.

- Firmware host tests: **15 of 15 passed**. The new one is `critical_level`. The new checks failed before the code was there.
- Firmware source tests: 41 passed. The font asset tests did not run, because this PC has no Pillow. The fonts did not change.
- All 153 earlier pictures of `looks_test` are the same, byte for byte. The red and the normal half of the blink were looked at in all looks and layouts.
- The staging test failed until the app copied the new `critical_level.h`.
- Full C# suite: **868 passed**. Firmware build: **SUCCESS**, RAM 103,492 bytes (31.6%), application flash 1,598,901 bytes (81.3%).
- 5.4.3 was flashed over USB from `COM3` with the app's own flashing code, and the board reported it with 115,024 bytes free.

**PENDING on the board**

- [ ] The blinking itself: set the RAM limit at least 5 points below the current use, or the GPU temperature limit 10 degrees below. Also with **Reduced motion** on, where the tile stays red.

## 5.4.2 (2026-12-28)

The dots in a break count up from none to three until the lines come back (5.4.1), and they stand above the bars instead of below (5.4.2). Nothing else changed.

- Firmware host tests: **14 of 14 passed**. Before each change, the new checks failed as they should. They cover the moment of each dot, also while only the bars are repainted.
- Firmware source tests: 41 passed.
- Looked at in pictures of all three looks: no dot, two dots, three dots, and with a banner.
- Full C# suite: **868 passed**. Firmware build: **SUCCESS**, RAM 103,452 bytes (31.6%), application flash 1,598,745 bytes (81.3%).
- 5.4.2 was flashed over USB, and the board reported it with 116,208 bytes free.

**PENDING on the board**

- [ ] A song with an intro or a marked break: the dots fill from the left, and all three are lit just before the line.

## 5.4.0 (2026-12-28)

Merged as `b73ad82`. All tests ran on the finished code (`9545ae7`), on Windows:

- Full C# suite: **868 passed**.
- Firmware host tests: **14 of 14 passed**.
- Python: 41 firmware source tests and 3 font asset tests passed. The 13 config manager tests passed before the last fixes.
- All 123 pictures of `looks_test` built from the code before 5.4 are the same, byte for byte, with the clock added.
- 1,450 emulator links and 162 pictures of started scenes gave the same pictures and links as before 5.4. This was compared once, before the last fixes.
- The app's lock state was tested with stand-ins for Windows. On the unlocked development PC, Windows answered "unlocked", as its documentation says.
- The clock was looked at in pictures of all three looks: normal, with each kind of banner, with a long date, without weather and around midnight. Nothing overlaps. Long descriptions and alert details end in `...`, as elsewhere.
- Firmware build (`cyd-2432s028`): **SUCCESS**.
  - RAM: 103,452 / 327,680 bytes (31.6%), 40 more than before 5.4.
  - Application flash: 1,598,797 / 1,966,080 bytes (81.3%), 62,668 more. The three digit fonts take 59.6 KB of it.
- The emulator page with a seventh button was looked at in a browser, on the online page with the button added in the tab: one row at 1100 x 620, three rows at 375 and 320 px.

**On GitHub** (`b73ad82`): all five jobs passed, with the WebAssembly build and `emulator/check.mjs`. The scene **PC locked** was then tried on the online page: the clock in all three looks, a tap, the clock back after 30 s, and a link with `clock=hidden`. No errors in the console.

**On the board** (2026-12-28): 5.4.0 was flashed over USB from the app, and the board reported firmware 5.4.0 with 116,964 bytes free. The user locked the PC three times, for 8, 9 and 17 s, and reported that it works. The app's log shows that each lock ended only with the unlock, so Windows does answer "locked" while the PC is locked.

**PENDING on the board**

- [ ] The clock is back 30 s after a tap. The three locks were shorter.
- [ ] Switching to another Windows user and back, and remote desktop.
- [ ] Sleep and wake while locked.
- [ ] Music while locked, and a tab tapped on the lyrics.
- [ ] The clock after a restart of the board in **USB only**, and the cable pulled while locked with Wi-Fi available.
- [ ] An alert while locked.
- [ ] `last_render_ms` with Gauges, whose ring is large.
- [ ] An hour of clock, with `min_free_heap` before and after.

## Web emulator (2026-12-28)

The page and the display share `src/display.h` and the drawing code. The emulator changes nothing in the app or the firmware.

- GitHub built the branch `web-emulator` at `846576c` with Emscripten 7.0.5, and all jobs passed: app, Python, firmware and page. `emulator/check.mjs` ran the finished WebAssembly in all 6 scenes and 3 looks.
- Firmware host tests on Windows: **14 of 14 passed**. The new one is `emulator`.
- That build was then opened in the browser of the Claude app, at 1280 x 860 and 375 x 812:
  - Every scene in every look shows its picture. Some of them were looked at while the bars were still moving.
  - Tabs, settings, pause, next song, and the change between buttons and lyrics follow a click.
  - Sliders follow the mouse and the arrow keys.
  - A link opens the same view, in the same tab and in a new page. Four broken links did no harm.
  - **PC off** goes dark and wakes with a click. A display that sleeps on its schedule wakes with a new scene.
  - About 100 frames per second, no errors from the page, and nothing loaded from other sites.
- **Copy link** was tried with a stand-in, because this browser blocks the clipboard. Without the clipboard the page shows the link to copy by hand.
- Touch was tried with made-up events, on a preview of the page: scrolling gives no tap, one touch gives exactly one.
- In a hidden tab the browser draws about one picture per second, and the clock of the display slows down with it.

**PENDING**

- [ ] A real phone: tapping, scrolling and **Copy link**.
- [ ] A tab that was hidden for more than a minute.
- [ ] Browsers other than Chromium.

## 5.3.0 (2026-12-28)

Verified on Windows, on a branch, before the board was flashed:

- Full C# suite: **832 passed**, run in three groups at the same time. In an earlier run next to the host tests, `AStuckCaptureIsNotReplacedBeforeItEnds` failed once. It depends on timing, its code is the same as in 5.2.0, and it passed in four runs after that.
- Firmware host tests: **12 of 12 passed**. The new one is `lyric_pictures`.
- Python tests: **104 of 108 passed**, among them the 51 firmware source tests. The other four need the same missing packages as for 5.2.0.
- All 102 screens that existed in 5.2.0 are the same, pixel by pixel.
- The whole path without a board: the app code drew eight made-up lines, the firmware code ordered, received and painted them in all three looks. Nothing stayed missing. The result was checked by eye; [this picture](japanese-lyrics.png) is part of it.
- Firmware build (`cyd-2432s028`) without device settings: **SUCCESS**.
  - RAM: 103,276 / 327,680 bytes (31.5%), 17,064 more than 5.2.0. The free heap should fall by the same amount.
  - Application flash: 1,531,793 / 1,966,080 bytes (77.9%), 4,076 more than 5.2.0.
  - `firmware.bin`: 1,538,368 bytes; SHA-256 `DE5F1F8E003E32A9043D7A373D6E62526F55A7EB78430E8F4C19D00FCFE4B3E0`.

**On the board** (2026-12-28): app and firmware 5.3.0 were built from `d40a85e`, and the firmware was flashed over USB. The user was asked to look at the text size, flicker, jumps in the song, the other looks, and the spectrum and touch, and answered "All good" about a minute after the app had started. `/status` was read right after that:

- Firmware 5.3.0 over USB, Big type, no rejected frames and no CRC errors.
- 114,740 bytes of heap at the lowest. 5.2.0 had 146,944 bytes free after connecting; 17,064 of the difference are the places for the pictures.
- 16 ms for an average frame, 46 ms for the longest, 785 ms for the longest gap in the loop. 5.1.0 had 21 ms and 796 ms.
- **Reduced motion** was on. It hides the spectrum and stops all movement, so this test says nothing about either: not one spectrum frame had been drawn. The app sends pictures between the frames, and that has not been seen on the board.

Second look on the same day, same build, with **Reduced motion** off. The user played music over USB, still in Big type, and called the lyrics view "Smooth now". `/status` was read at 13:19 and then about once a minute until 13:24:

| | 13:19 | 13:24 |
| :--- | ---: | ---: |
| `last_spectrum_render_ms` | 6 | 9, between 7 and 12 in the other readings |
| `max_spectrum_render_ms` | 7 | 14 |
| `average_render_ms` | 17 | 19 |
| `max_loop_gap_ms` | 785 | 785, so no longer gap came with the music |
| `min_free_heap` | 112,612 | 112,612 |
| `serial_crc_errors`, `serial_rejected_frames` | 0 | 0 |

`/status` does not count pictures, and it was not written down whether the song was Japanese. So the numbers do not prove that pictures arrived during these minutes.

- [x] Japanese lyrics in the look in use, Big type: the user is happy with them.
- [x] The lyrics view moves smoothly with the spectrum, in Big type over USB.

**PENDING**: not shown by these short tests.

- [ ] Touch while the spectrum moves, and the spectrum during a song that is certainly Japanese, over USB.
- [ ] A break with the large spectrum.
- [ ] Both scripts are readable in Gauges and Levels too.
- [ ] A Japanese song with quick lines: every line is in Japanese script when it starts, and nothing flickers between the scripts.
- [ ] A seek, a track change and a change of the look during a Japanese song. The pictures are back within about a second.
- [x] A Japanese song over Wi-Fi, in Big type: the user is happy with it. See the board test of the combined version below.
- [ ] The three choices of **Japanese lyrics**.
- [ ] `min_free_heap`, `max_loop_gap_ms`, `last_spectrum_render_ms` and `serial_crc_errors` before and after 30 minutes of music.
- [ ] 5.3.0 app with 5.2.0 firmware, and 5.2.0 app with 5.3.0 firmware.

### Together with the shared display part (5.2.1)

5.2.1 moved everything that decides what the display shows from `main.ino` to `src/display.h`. It was never on a board by itself; 5.3.0 contains it. All results above are from before that. Verified on Windows afterwards:

- An independent review of the merge found nothing lost, and one serious mistake in 5.3: over Wi-Fi every picture would have held up the display for up to 5 s. The web server of the board waits for full blocks when it receives raw bytes, which its source confirms. Pictures now go as Base64 text over Wi-Fi, the way without that wait. The same change removes a way to crash the board with a malformed upload to this route.
- Also from the review: a picture refused because of a transfer error is now sent up to three times.
- Full C# suite: **834 passed**. Two plugin tests with time limits failed while the firmware tests were compiling at the same time, and passed with nothing else running. In an earlier run `SendsOnePictureAtATimeInTheOrderOfTheDisplay` failed for Wi-Fi. The test gave a reply from another thread only 5 ms. A slower reply caused the same failure every time, and the test now waits for the reply itself.
- Firmware host tests: **13 of 13 passed**. `display` now also checks the order of the pictures, a repaint after each one, the live position, a change of the look and hidden romaji. Eight mistakes put into `src/display.h` on purpose were all found. `display` and `lyric_pictures` also pass with memory checks.
- Python tests: **93 of 97 passed**, among them the 40 firmware source tests. The other four need the same missing packages as before.
- All 102 screens of 5.2.0 are the same, and the whole path without a board gives a complete result again.
- Firmware build without device settings: **SUCCESS**. RAM: 103,412 bytes (31.6%). Application flash: 1,536,129 bytes (78.1%). `firmware.bin`: 1,542,704 bytes; SHA-256 `30BE51E0E7C9950AA50DB04C330EA8D426C4A70244006A39AF63C71C4584935D`.

**On the board** (2026-12-28): app and firmware were built from `72f604e` and flashed over USB. The display settings were still there afterwards. The user switched the app to **Wi-Fi**, played a Japanese song with **Reduced motion** off, and wrote that it still works great. `/status` was read five times between 17:25:46 and 17:26:20, in Big type. The first three answers named USB and the last two Wi-Fi, and the app log shows Wi-Fi from 17:24:45 to at least 17:25:10:

- `max_loop_gap_ms`: 792 until 17:26:20, after a Japanese song over Wi-Fi, and 754 before the music. So normal playback with pictures did not stop the loop.
- **One pause of 5.2 s:** at 17:27:13 `max_loop_gap_ms` was 5208, and it stayed there until 17:36:23. The user had been changing the app from USB preferred to Wi-Fi, and says the display needs a moment to catch up then. Two earlier changes to Wi-Fi had caused no such pause. The stale limit of 5 s explains what the screen shows after a change, but not this number, which grows only while the loop itself waits. The cause in the firmware is not proven. Nothing ties it to the lyric pictures.
- `min_free_heap`: 105,224 bytes. The first 5.3.0 had 112,612 over USB. Messages over Wi-Fi need more memory for a moment.
- Average frame 21 ms, longest 48 ms. Spectrum frames up to 12 ms, from the time over USB.
- No CRC errors and no rejected frames.

- [x] A Japanese song over Wi-Fi plays without stopping the display.
- [x] The display settings are kept when the firmware is replaced.

The user was then asked about the tabs, unplugging, the pause and closing the app, and answered "Yes, all fine". The counters of the board ran on from 17:25:46 to 17:36:23, so it was not unplugged in that time.

- [x] Every tab, and a changed setting that is still there after unplugging.
- [x] Follow music: Home comes back after pausing.
- [x] Without the app: offline, then dark. A tap wakes the display.

**PENDING** on the board, with **Reduced motion** off. The first items cover what 5.2.1 moved:

- [ ] An alert banner appears, and a tap hides it.
- [ ] Scheduled sleep.
- [ ] The cause of the pause of 5.2 s.
- [ ] The open items of 5.3.0 above.

The unfinished checks from 5.2.0 and earlier below are still pending too.

## 5.2.0 (2026-12-28)

Verified on Windows, before the board was flashed:

- Full C# suite: **791 passed**.
- Python tests: **102 of 106 passed**, run as in CI with `PYTHONPATH` set to the repository root. The other four need packages that were not installed for this run: `requests` (`test_device_acceptance` does not load), Pillow (`test_font_assets` and `test_sender_protocol` do not load, so their own tests are not in the 106) and the Japanese dictionary (one test fails). The 49 firmware source tests are among those that passed.
- Firmware host tests: **11 of 11 passed**. The new ones are `music_follow` and `music_stage`.
- Firmware build (`cyd-2432s028`) without device settings: **SUCCESS**.
  - RAM: 86,212 / 327,680 bytes (26.3%).
  - Application flash: 1,527,717 / 1,966,080 bytes (77.7%).
  - `firmware.bin`: 1,534,288 bytes; SHA-256 `2E8F61F386C93353C9089622A0E8E2AFF8134F6C6EE11E8D6199366A7152BBCA`.
- `publish.ps1`: all 791 C# tests and the self-test passed. `publish/CydStats.exe` is 104,630,895 bytes, SHA-256 `C1AB1DA3B2A1FB93B245BC66F2244F7F45011B8E473BE986B8A29C799AB5266D`. It was built from `c893464`; no app code changed after it.

**On the board** (2026-12-28): the user flashed 5.2.0 and used it with music. The app reported firmware 5.2.0 with 146,944 bytes free after connecting. The user reported that everything works. They had been asked to look at:

- [x] Media opens with the music, and Home comes back 10 s after a pause.
- [x] A YouTube song with synced lyrics opens Media, an ordinary video does not.

**PENDING**: not asked about, not measured or not certain.

- [ ] Tabs react quickly while the large spectrum moves. This and the next item were ticked at first. Later on 2026-12-28 **Reduced motion** was found switched on, which hides the spectrum, so it is not certain that it was seen.
- [ ] The large spectrum, the dots and the large cover in the look in use.
- [ ] The same over Wi-Fi, and a short pause of 5 s.
- [ ] Open Settings and start music. Settings stays.
- [ ] The music stage in the other two looks.
- [ ] Start music during scheduled sleep. The display stays dark.
- [ ] Drawing time during a break, in each look: restart the board, because the maxima count from its start. Then read `last_spectrum_render_ms`, `max_spectrum_render_ms` and `max_loop_gap_ms` in `/status` before and during the break. On 2026-12-28 firmware 5.1.0 had a 796 ms longest gap and averaged 21 ms for other frames. If touch lags or `serial_crc_errors` rises, first draw the stage every 50 ms instead of 33 ms, then lower the bars.
- [ ] 30 minutes of music. `min_free_heap` stays stable. Firmware 5.1.0 had about 130 KB.
- [ ] 5.2.0 app with 5.1.0 firmware, and 5.1.0 app with 5.2.0 firmware.

The unfinished checks from 5.1.0 and earlier below are still pending too.

## 5.1.0 (2026-12-27)

Verified on Windows, without a board and without starting the app window by hand:

- Full C# suite: **765 passed**.
- Sound output list on the development PC: 7 outputs, 2 of them marked as playing, in 0.4 s.
- Spectrum on the development PC with real music: SteelSeries Sonar Media at -48 dB, the speakers behind it and the automatic choice all fill the bars, with average peaks of 185 to 194 out of 255.
- Python tests: **114 of 116 passed**. The other two need the `requests` package and the Japanese dictionary, which were not installed for this run. They do not cover the display.
- Firmware host tests: **9 of 9 passed**. The new one, `looks`, draws 25 states in each of the three looks. After every change the partial update gave the same picture as a full redraw. The same holds for 400 random jumps, some in the middle of a movement, and every movement ends on the resting picture.
- All screens were rendered on the PC by the firmware code and checked by eye.
- Firmware build (`cyd-2432s028`) without device settings: **SUCCESS**.
  - RAM: 86,188 / 327,680 bytes (26.3%). The decoded cover takes another 25,088 bytes of heap.
  - Application flash: 1,524,365 / 1,966,080 bytes (77.5%).
  - `firmware.bin`: 1,530,944 bytes; SHA-256 `7BC41507EE3D44ACBF8F24B9DAB8E0C4C4BA3F811F278B4FE146ACB91D127313`.
- Only 3 of the 86 sources of the IR library are compiled now. The IR functions in the firmware kept their names and sizes. Sending was not tried with a real device. The firmware also builds from a folder with only the files that the app copies.
- `publish.ps1` with its self-test: **exit code 0**. `publish/CydStats.exe`: 104,626,799 bytes; SHA-256 `4184E550B5DE84AF3FBFC4885B37E25B0512D4093DCEEB0785AD24552C46BC5A`.

On a real board, before the animations were added, the user saw no flicker.

**PENDING** on a real board. None of these has a result yet:

- [ ] Animations: smooth and without flicker in each look, most of all a new track in Levels. Touch, lyrics and the spectrum keep working meanwhile.
- [ ] Spectrum with an output chosen under **Spectrum sound**: the bars move with the music on the display.
- [ ] **Animations** off and **Reduced motion** on each stop all movement.
- [ ] Drawing time: `average_render_ms` and `max_render_ms` in `/status`, in each look. An older version averaged 62 ms (see the note further down).
- [ ] Colours, readability and viewing angle of each look, most of all the bright Levels.
- [ ] Touch: every tab, playback button, settings section and row in each look, and the banner.
- [ ] The cover: right colours, a new cover on each track, both sizes. Soft gradients without bands. Which cover tone looks closest to the original. Over USB and Wi-Fi.
- [ ] Heap: 30 minutes with music. `min_free_heap` stays stable and `serial_crc_errors` does not rise.
- [ ] Starting and waking show a finished picture, without a flash of old or random pixels.
- [ ] 5.1.0 app with 5.0.0 firmware, and 5.0.0 app with 5.1.0 firmware.

## 5.0.0 (2026-12-26)

Verified on Windows, without a board and without starting the app window by hand:

- Full C# suite: **753 passed**. It includes the plugin package tests, the exchange rate sample and the example from the author guide, installed from files and run in the real helper process with a fake web server.
- Python host and firmware source tests: **124 passed**.
- Firmware host tests: **8 of 8 passed** (`alert_banner`, `lyrics_window`, `playback_clock`, `plugin_http`, `plugin_page`, `spectrum_bars`, `text_fit`, `touch_gate`).
- Firmware build (`cyd-2432s028`) without device settings: **SUCCESS**.
  - RAM: 64,512 / 327,680 bytes (19.7%).
  - Application flash: 1,372,837 / 1,966,080 bytes (69.8%).
  - `firmware.bin`: 1,379,408 bytes; SHA-256 `06CE344CE8E906E97026C603F10D66B0A50D119D21793E6D998C4316119EC595`.
- Author guide: its steps were followed once through the plugin code, without the app window. The folder and the `.cydplugin` file made with its PowerShell commands both installed and ran.
- Exchange rate sample against the live Frankfurter service: it showed the current rate and a chart of 24 values.
- OpenCode adapter tests: **8 passed** with Node 24 and with Bun.
- `publish.ps1` with its self-test: **exit code 0**. `publish/CydStats.exe`: 104,622,703 bytes; SHA-256 `6B86D5C270AD6194D6EA9CC2876C7199FB48BA8F89DD71402A62536DAD27E5E7`.

**PENDING** on a real board. None of these has a result yet:

- [ ] Alert banner: all three levels in all three themes, on Home, Media and Settings, with and without a detail line.
- [ ] Tapping the banner near its edges and corners, including just above it. It hides once and never changes the page. The tabs work again after that.
- [ ] Waking: an urgent alert lights the display during scheduled sleep on every page. It sleeps again after a tap, after the alert ends and after the connection is lost. A finished alert does not wake it.
- [ ] Plugins page: every row type, color and icon in all three themes, and all four empty messages.
- [ ] Plugins page after the connection is lost: the last page stays, the header shows `! OFFLINE`, and the page updates again after reconnecting.
- [ ] Sending over USB and over Wi-Fi, and switching between them during an alert.
- [ ] Wi-Fi: the 38-byte empty message gets its answer within 1500 ms. Also lengths of 4096 and 4097 bytes, an interrupted request, and an alert that times out and is then cleared.
- [ ] An unchanged alert comes back after a 10 s gap in the data on the same connection.
- [ ] Plugin rotation while music plays: lyrics and spectrum stay smooth over USB.
- [ ] Heap: run for 30 minutes with rotation and music. `min_free_heap` stays stable and `serial_crc_errors` does not rise.
- [ ] Closing the app during an alert.
- [ ] 5.0.0 app with 4.0.0 firmware, and 4.0.0 app with 5.0.0 firmware.

**PENDING** in real use on the PC:

- [ ] The Plugins page in the running app: install from a file and from a folder, update, settings, order, turning off, removing and the rotation time.
- [ ] Connect and Disconnect for Claude Code and OpenCode: the file is the one shown, the backup matches the earlier file, and other settings stay.
- [ ] Real Claude Code and OpenCode sessions: permission request, answer, finish, failure and interruption.
- [ ] Both tools work normally while CYD Stats is closed.
- [ ] Claude Code running inside OpenCode does not show up twice.
- [ ] The slow PC alert under a real load, and the cost of reading usage per program.

The unfinished checks from 4.0.0 below are still pending too.

## 4.0.0 (2026-12-25)

Verified on Windows, without a board:

- Full C# suite: **386 passed**.
- Python host and firmware source tests: **116 passed**.
- Firmware host tests: **5 of 5 passed** (`touch_gate`, `lyrics_window`, `playback_clock`, `spectrum_bars`, `text_fit`).
- Firmware build (`cyd-2432s028`): **SUCCESS**.
  - RAM: 69,656 / 327,680 bytes (21.3%).
  - Application flash: 1,366,793 / 1,966,080 bytes (69.5%).
  - `.pio/build/cyd-2432s028/firmware.bin`: 1,373,376 bytes; SHA-256 `59172F0918772B6418CD4796F5BB8BEE3FA651884A3D03913691FA20CE3229E2`.
- `publish.ps1`: succeeded, including the self-test. One test was added after that run; the app code is the same.
  - `publish/CydStats.exe`: 103,346,508 bytes; SHA-256 `F4C7A52727D8A319776B52554B4DB980DA43E91C2009BF671FA019919D4A5EFE`.
- Lyrics lookup against the live LRCLIB service with 38 real tracks: synced lyrics for **34**, compared with 22 before the search was added. Three of the rest have no matching synced entry and one is in Chinese.
- Live audio, real player and sender with a simulated USB display: music on a SteelSeries Sonar output that is not the Windows default gave 199 non-zero spectrum frames out of 200. The version that listened only to the default output gave none.
- Simulated lyrics timing, real app and firmware logic on the PC: median 40 ms and worst 80 ms late without network jitter; median 100 ms and worst 280 ms with 0-400 ms jitter.

First run on the board by the owner: no spectrum, and lyrics missing for most tracks. Both were faults of the PC app and are fixed as described above. The firmware is unchanged. With the fixed app, the owner confirmed that the spectrum and lyrics work on the board.

Known limit: some Japanese tracks have no lyrics, because LRCLIB does not have them or the player reports the title in romaji.

Pending: the rest of the music view and compatibility lists under "Hardware acceptance" in the README.

## 3.0.1 (2026-12-25)

Verified on Linux, without a board:

- Python host and firmware source tests: **102 passed** (`unittest discover -s tests -p "test_*.py"` from `legacy/python`).
- C# tests that need neither WPF nor Win32: **38 passed**.
- `dotnet build CydStats.slnx -c Release -p:EnableWindowsTargeting=true`: succeeded with 0 warnings and 0 errors.
- Touch gate host test (`tests/firmware/touch_gate_test.cpp`): passed.
- Firmware build (`cyd-2432s028`): **SUCCESS**.
  - RAM: 67,296 / 327,680 bytes (20.5%).
  - Application flash: 1,361,869 / 1,966,080 bytes (69.3%).
  - `.pio/build/cyd-2432s028/firmware.bin`: 1,368,448 bytes; SHA-256 `4949083B6F167AF47F13602352507908CFB8901516B871CEA4CE4CBD65A41196`.

Full C# suite on Windows (GitHub Actions, commit 55524e8): **44 passed**, including `WindowTests`, `DesktopInstanceTests`, `LiveWindowsSample` and `CoverIsSmall`.

Board acceptance on a CYD-2432S028 with firmware 3.0.1 built from 55524e8, checked by the owner on 2026-12-25:

- Press RESET on the CYD while data is being sent over USB; data returns without any clicks, in `usb_only`: passed.
- The same in `usb_preferred`: passed.
- Hold Play/Pause for 2 s; the state changes once: passed.
- Hold a settings row for 2 s; the value changes once: passed.
- Tap a sleep-time row several times quickly; each tap changes the value once: passed.
- Quick single touches are detected on every page: passed.
- OTA with the correct token works: passed.

## Phase 2 host, firmware & EXE verification (2026-11-28)

Verified on 2026-11-28 via `.\scripts\verify.ps1` and `.\dist\send_stats.exe --self-test` using Python 3.14.8, PlatformIO Core 6.2.0, Espressif32 7.0.1, Arduino-ESP32 2.0.17, TFT_eSPI 2.5.43, ElegantOTA 3.1.7, ArduinoJson 6.21.6, IRremoteESP8266 2.9.0, and TJpg_Decoder 1.1.0:

- `py_compile` passed for `config_manager.py`, `device_transport.py`, `pc_app.py`, `send_stats.py`, `scripts\device_acceptance.py`, `scripts\usb_acceptance.py`, and `tools\generate_fonts.py`.
- Host unit tests: **87 tests passed** (`unittest discover -s tests -p "test_*.py" -v`, `0.512s`, `OK`), adding Phase 2 coverage for trimmed NEC-only `IRremoteESP8266`, `top_processes` removal, VRAM & CPU/GPU temp Home cards + dual-temp Trends, stepped manual brightness, dynamic `PLAY`/`PAUSE`, `OTA OFF`, `/status` `display` export, LHM HTTP/WMI parsing + 15 s backoff + NVML/LHM merge + `GPUtil` 30 s cooldown, non-clobbering `.display_sync.json` sync, `Sync from CYD`, and `cyd-pc-stats.local` mDNS fallback.
- Firmware build (`cyd-2432s028`): **SUCCESS** (`9.27s`).
  - RAM: 67,312 / 327,680 bytes (20.5%).
  - Application flash: 1,350,433 / 1,966,080 bytes (68.7%).
  - `.pio/build/cyd-2432s028/firmware.bin`: 1,357,008 bytes; SHA-256 `F1D7670D75CF9CCA07CA7D76464A8DB78C974C95530DEF17711019ABD3D9A9E9`.
- Packaged sender (`dist\send_stats.exe`): `38,362,191` bytes; SHA-256 `D4F2819DDEA2CBD5BF2A6A11F79F7A9D84C8C22E42B9BF5A1B6F35D7F45DDB51`; `.\dist\send_stats.exe --self-test` exited `0`.
- Pending after Phase 2 edits: physical CYD flashing + `scripts\device_acceptance.py` / `scripts\usb_acceptance.py` and live Windows `NPSMSvc`/SMTC + LHM hardware soak verification.

## Phase 1 host & firmware build verification (2026-11-28)

Verified on 2026-11-28 via `.\scripts\verify.ps1` using Python 3.14.8 (fallback because `.venv` points to an absent interpreter), PlatformIO Core 6.2.0, Espressif32 7.0.1, Arduino-ESP32 2.0.17, TFT_eSPI 2.5.43, ElegantOTA 3.1.7, ArduinoJson 6.21.6, IRremoteESP8266 2.9.0, and TJpg_Decoder 1.1.0:

- `py_compile` passed for `config_manager.py`, `device_transport.py`, `pc_app.py`, `send_stats.py`, `scripts\device_acceptance.py`, `scripts\usb_acceptance.py`, and `tools\generate_fonts.py`.
- Host unit tests: **77 tests passed** (`unittest discover -s tests -p "test_*.py" -v`, `0.493s`, `OK`), covering config validation/escaping/atomic save, framed USB transport resync/retry/NACKs, control panel commands/worker lifecycle, firmware source & `render_scheduler.h` guards, VLW font structure parity, SMTC status/timeline/thumbnail cleanup, process CPU sampling retention, and text normalization.
- Firmware build (`cyd-2432s028`): **SUCCESS** (`10.41s`).
  - RAM: 66,144 / 327,680 bytes (20.2%).
  - Application flash: 1,372,109 / 1,966,080 bytes (69.8%).
  - `.pio/build/cyd-2432s028/firmware.bin`: 1,378,688 bytes; SHA-256 `9CFE1DC83E58C811DE0FC64B373592A75A7DE0F33D996C6F8DFDF051F730967C`.
- Pending after these edits: physical CYD flashing + `scripts\device_acceptance.py` / `scripts\usb_acceptance.py`, live Windows `NPSMSvc`/SMTC soak test, and rebuilding `dist\send_stats.exe` with PyInstaller (current `dist\send_stats.exe` on disk is from an earlier build).

## Historical snapshot (2026-08-04)

Verified on 2026-08-04 with Python 3.12.13, PlatformIO Core 6.1.19, Espressif32 7.0.1, Arduino-ESP32 2.0.17, and TFT_eSPI 2.5.43.

### V3 performance refactor

Source verification on 2026-08-04 passed 44 host tests and the `cyd-2432s028` firmware build. The compatible v3 firmware replaces routine full-screen refreshes with page/widget dirty regions, separates the render scheduler into `src/render_scheduler.h`, and adds render, loop, heap, and serial-error diagnostics to `/status` and framed USB status responses.

- RAM: 66,160 / 327,680 bytes (20.2%).
- Application flash: 1,371,985 / 1,966,080 bytes (69.8%).
- `.pio/build/cyd-2432s028/firmware.bin`: 1,378,560 bytes; SHA-256 `8C1AC8D4D5CE18D0B30C65643FF1D34CFCF4CF21C68F268BBD2DB1BBB6083C2A`.

The source guards prove that normal telemetry, graph, media-progress, clock, and alert scheduling cannot call the full-screen redraw path. Firmware 3.0.0 was then flashed over CH340 `COM7`; esptool verified every written region and hard-reset the ESP32. Live framed-USB acceptance passed status discovery, saved USB-only mode, display configuration, telemetry, and artwork with the new diagnostic schema.

After a short normal-sender run with the final artifact, live USB status was fresh and reported 1 full redraw versus 41 partial redraws, a 48 ms latest render, 62 ms average render time, 166 ms maximum render time including the boot page draw, 238,900 bytes minimum observed heap, and zero rejected or CRC-failed serial frames. The packaged sender was restored and reconnected on `COM7`. Human confirmation of visible flicker reduction and a longer heap-stability soak remain pending.

### Host (v2.5 / earlier)

Current source verification for the v2.5 transport work on 2026-08-04: Python compilation passed, 40 host tests passed, and the `cyd-2432s028` firmware build succeeded. The final build used 66,072 bytes RAM (20.2%) and 1,368,249 bytes application flash (69.6%).

- `.pio/build/cyd-2432s028/firmware.bin`: 1,374,832 bytes; SHA-256 `A6FD7B9D24FC49677FB361E3D272FEF680F3405D6770E23FF50E4641F2D4909F`.

The new checks cover configuration migration and conditional Wi-Fi requirements, serial framing and CRC rejection, USB-only no-fallback behavior, USB-preferred HTTP fallback, prevention of duplicate HTTP telemetry after a successful USB send, manual upload-port selection, and firmware source guards for the framed parser and Wi-Fi-independent dashboard loop.

- The updated CustomTkinter control panel remained alive through hidden GUI initialization with the new mode and COM-port controls.
- The rebuilt `dist/send_stats.exe` is 21,455,383 bytes with SHA-256 `D099DC4625C30A911A05C33AEA51DCBCA881738B4C909271BFEABE4ACE94641B`. It launched successfully as the expected PyInstaller parent/child pair and logged its Wi-Fi-only mode plus a successful one-time USB mode-control handshake on `COM7`.

- `scripts/verify.ps1`: 28 tests passed, including byte-for-byte regeneration of every committed font array and guards for the required Espressif32 platform version, native-size Media-layout artwork, late Wi-Fi HTTP startup, transparent smooth-font rendering, immediate page changes, clearing dynamic text regions, binary-safe artwork streaming, artwork resend after cache loss, complete Settings-section coverage, and Japanese romanization with the real dictionary.
- Python compilation passed for the configuration manager, control panel, sender, and font generator.
- The real CustomTkinter control panel remained alive through GUI initialization and was then closed by the smoke test.
- The packaged sender includes the complete `pykakasi` data set; archive inspection found the 9,751,048-byte kanji dictionary, and the rebuilt sender restarted successfully.
- `dist/send_stats.exe`: 21,371,128 bytes; SHA-256 `5DEEDF2269AC8F045BDA966873890C21716E8674484C3924CC202C5693B9CAE0`.

### Firmware (v2.4 / v2.5)

- Environment: `cyd-2432s028`.
- `platformio.ini` pins Espressif32 7.0.1 / Arduino-ESP32 2.0.17 because the binary-safe artwork endpoint uses `WebServer::raw()` and `HTTPRaw`, which are unavailable in Espressif32 6.5.0 / Arduino-ESP32 2.0.14.
- RAM: 66,016 / 327,680 bytes (20.1%).
- Application flash: 1,362,533 / 1,966,080 bytes (69.3%).
- `.pio/build/cyd-2432s028/firmware.bin`: 1,369,120 bytes; SHA-256 `C2904A224E8A9685E41B46E800668B3FCBE6890639374A44601B9D7DE890F0FC`.

### Physical CYD (v2.4 / v2.5)

Firmware 2.5.0 was flashed over the CH340 bridge on `COM7`; esptool verified every written region and hard-reset the ESP32. Live framed-serial acceptance then proved authentication, capability/status discovery, persisted mode changes, PC time synchronization, display configuration, telemetry, and binary JPEG artwork. The first artwork attempt exposed UART-buffer overflow; after increasing the RX buffer and adding partial-frame timeout recovery, the complete acceptance script passed and the device was restored to the saved Wi-Fi-only mode.

Live USB-only acceptance reported `wifi_enabled: false`, an empty IP address, and an unreachable HTTP endpoint. Switching back to Wi-Fi-only over the still-active serial control channel also succeeded. The user confirmed that touchscreen-generated Previous/Play/Pause/Next commands work over USB. Physical cable-unplug fallback/switchback remains in the README checklist for setups where the CYD can stay separately powered.

- Flashed firmware 2.4.1 over CH340 `COM7`; esptool verified the SHA digest of every written region and hard-reset the ESP32.
- Boot diagnostics confirmed Wi-Fi at `192.168.1.22` and successful HTTP-server startup.
- Live `/status` reported firmware 2.4.1, fresh telemetry, approximately 201 KB free heap, and all four optional capabilities.
- Authenticated endpoint acceptance passed for authorization, malformed telemetry, invalid display settings, oversized/wrong-type artwork, valid 112x112 JPEG caching, valid display persistence, and Polish UTF-8 telemetry with a matching artwork ID.
- After photo-based hardware feedback, the display was reflashed with local-surface smooth-font antialiasing and synchronous page changes. Page-slide animation was removed by user preference, telemetry interpolation can no longer cancel a destination redraw, and Performance/Media dynamic text regions are cleared before transparent text is repainted.
- Live artwork diagnostics proved the complete current-track path: sender uploaded a 2,667-byte JPEG, firmware retained all 2,667 bytes through the raw binary endpoint, decoded it as 112x112 with `JDR_OK`, and rendered 49 blocks. The sender now compares its artwork hash with the device cache and resends after a firmware reboot.
- The on-device Settings page now has Display, Alerts, and Device sections exposing theme/layout/value smoothing/reduced motion/brightness/trend window, four editable thresholds, scheduled sleep with editable times, network diagnostics, firmware version, free heap, and OTA readiness.
- The Media-focused Home layout now renders artwork at its native 112x112 size instead of triggering TJpg_Decoder's half-scale 56x56 output; the four stat cards were tightened below it to preserve the navigation clearance.

These checks prove the host code, packaged dependency set, flashed firmware, network reachability, and live API behavior. Human visual inspection of every theme/layout, touch calibration, live Windows media artwork, backlight response, sleep/wake, animation quality, and OTA remains in the physical checklist in the README.
