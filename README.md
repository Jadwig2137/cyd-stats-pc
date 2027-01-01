# CYD Stats v5

CYD Stats turns an ESP32-2432S028 Cheap Yellow Display into a 320×240 Windows PC dashboard. The .NET 10 WPF app sends hardware readings, media, album artwork, synced lyrics, weather and plugin pages over USB or Wi-Fi using protocol 2.

**[Try the display in your browser](https://jadwig2137.github.io/cyd-stats-pc/).** The page shows it enlarged and clickable, with made-up data, and runs the same display code as the firmware.

## What changed in v5

New in 5.6:

- **Lyrics glide from line to line.** The next line grows on its way to the middle instead of appearing there.
- **Rain and snow in time.** With weather on, the display says [when it starts to rain or snow](#rain-and-snow) within the next hour.
- **Spectrum in the cover colour.** The bars match the album cover, like the progress bar.
- **Better colours.** On boards whose panel showed medium tones too bright, all colours are now closer to a monitor.

New in 5.5:

- **Lyrics word by word.** The current line fills with colour as it is sung, for songs whose [word times](#word-by-word) LRCLIB knows.
- **More breaks.** The large spectrum also appears in breaks that the lyrics do not mark.
- **Lyrics kept on this PC.** Known songs show their lyrics at once, also without internet. See [Lyrics](#lyrics).

![A line half sung in the three looks](docs/word-highlight.png)

New in 5.4:

- **Clock while locked.** While the PC is locked, the display shows a large clock with the date and the weather. [Clock while locked](#clock-while-locked) is on by default.

New in 5.3:

- **Japanese lyrics in the original script.** Lines appear in kana and kanji, with small romaji under the current one. [Japanese lyrics](#japanese-lyrics) can also show only one of the two.

![Japanese lyrics in the three looks](docs/japanese-lyrics.png)

New in 5.2:

- **Follow music.** The display opens Media when music plays and goes back to Home when it stops. [Follow music](#follow-music) is on by default.
- **Music stage.** With [synced lyrics](#lyrics) on, instrumental breaks show a large spectrum and songs without lyrics show a large cover.

New in 5.1:

- **Three looks.** The display is redesigned from scratch. Choose **Big type**, **Gauges** or **Levels** in its settings or under **Display → Look** in the app.
- **No flicker.** The display draws each screen in memory and sends only the parts that changed. Nothing is erased first.
- **Better covers.** The app sends finished pixels instead of a compressed picture, with the shades between the display's colours. [Cover tone](#cover-quality) sets how dark the medium tones are.
- **Choose the sound for the spectrum.** [Spectrum sound](#audio-spectrum) sets the output when the app picks the wrong one.
- **Smooth animations.** Readings glide, lyric lines rise, and tabs, toggles and alerts slide. Turn them off with **Animations** in the display settings.

![The three looks: Home, Lyrics and Plugins](docs/looks.png)

New in 5.0:

- **Plugins.** Small programs on the PC add [pages and alerts](#plugins) to the display. You can write your own.
- **Two built-in plugins.** One shows what your coding agents are doing, the other names the program that is slowing the PC.
- **Alert banner.** Plugin alerts show a banner on the other pages. Urgent ones can wake a sleeping display.
- **Trends is gone.** The Plugins page takes its place, and the **Trend window** setting was removed.

Added in v4:

- **Synced lyrics.** The Media page on the display has a second view with the previous, current and next line. [Lyrics](#lyrics) are off by default because they come from an online service.
- **Audio spectrum.** The lyrics view shows 32 frequency bands of the sound Windows is playing. The [spectrum](#audio-spectrum) works over USB only.
- **Cover colour.** The Media page takes its [accent colour](#cover-colour) from the album cover.
- **More accurate position.** The app sends the playback position at the moment of sending. Before, it could be about 2 seconds behind.

Still true since v3:

- The C# app is the primary Windows client. The [Python client](legacy/python/README.md) remains under `legacy/python/`.
- One sender runs per Windows session. It can [start in the tray at sign-in](#start-in-the-tray-at-windows-sign-in).
- CPU temperature monitoring is built in, with an [optional Windows service](#cpu-temperature) for systems that require administrator access.

## Build and launch

Use Windows x64 (Windows 10 build 19041 or newer), PowerShell and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Exit any running CYD Stats tray app and stop the Python sender before continuing. From the repository root, run

```powershell
.\publish.ps1
.\publish\CydStats.exe
```

The script runs the tests, publishes the dashboard and optional CPU service, then runs an offline self-test. Both executables include the .NET runtime. If you already have the published files, open `CydStats.exe` directly.

### Upgrading an existing installation

| Previous client | What to do |
| --- | --- |
| Python | Disable the [old startup shortcut](#start-in-the-tray-at-windows-sign-in). Leave `config/settings.json` in the repository root for the first launch, or select **Preferences → Import settings**. |
| v3 or v4 | Exit the old version from the tray, then launch the new `publish\CydStats.exe`. If the old version is still running, opening v5 only restores its window. |
| v3 under `v3-c#\` | As above, but launch `publish\CydStats.exe` from the new location. If you use Windows startup, confirm **Preferences → Start minimized with Windows** is checked and click **Save settings** to register the new path. |

V5 replaces v3 and v4 in place. The data folder `%LOCALAPPDATA%\CydStats\v3`, the startup entry `CYD Stats v3` and the CPU service keep their names on purpose, so settings, tokens, startup and an installed service carry over without migration.

The Plugins page needs the 5.0.0 firmware, following the music and the music stage need 5.2.0, Japanese script needs 5.3.0, the clock while locked needs 5.4.0, lyrics word by word need 5.5.0, and everything new in 5.6 needs 5.6.0. [Flash it](#storage-and-firmware) from the app of the same release, because older apps do not stage the new source files. There is no 5.2.1 release: its changes, a rearrangement of the display code, are part of 5.3.0. Mixed versions still work, but may lack the new features:

5.5.1 only makes the colour flow through the words instead of changing them at once. 5.4.1 and 5.4.2 change only the [dots in a break](#lyrics), and 5.4.3 only makes a critical GPU temperature or RAM use blink on Home. Each needs its firmware.

| App | Firmware | Result |
| --- | --- | --- |
| 5.6.0 | 5.5.0 | Works like 5.5.1. Rain is not announced. |
| 5.5.0 | 5.6.0 | Lines glide, and the spectrum and colours are the new ones. Rain is not announced. |
| 5.5.0 | 5.4.0 | Lyrics are kept on the PC and more breaks are found. Lines are not coloured word by word. |
| 5.4.0 | 5.5.0 | Works like 5.4.0. |
| 5.4.0 | 5.3.0 | Works like 5.3.0. There is no clock. |
| 5.3.0 | 5.4.0 | Works like 5.3.0. There is no clock. |
| 5.3.0 | 5.2.0 | Works like 5.2.0. Japanese lyrics stay in romaji. |
| 5.2.0 | 5.3.0 | Works like 5.2.0. Japanese lyrics stay in romaji. |
| 5.2.0 | 5.1.0 | Works like 5.1.0. The display ignores the new fields. |
| 5.1.0 | 5.2.0 | The music stage works. The display does not follow the music. |
| 5.1.0 | 5.0.0 | Works, with the old themes: Big type is `cyberpunk`, Gauges is `dark_neon` and Levels is `monochrome`. |
| 5.0.0 | 5.1.0 | Works, with the new looks. The app shows the old theme names. |
| 5.0.0 | 4.0.0 | Works like 4.0.0. Plugins run on the PC, but the display never shows them. |
| 5.0.0 | 3.0.1 | As above, and the display has no lyrics view, spectrum or cover colour. |
| 4.0.0 | 5.0.0 | Works like 4.0.0. The Plugins page only shows `Use the latest Windows app`. |
| 3.0.1 | 5.0.0 | As above. The lyrics view opens but only shows `Enable lyrics in Sources`, with no spectrum or cover colour. |

## First launch

1. In **Connection**, review the imported settings or enter the device details. Keep the existing firmware tokens. Generating new tokens requires a matching firmware update via USB.
2. Select **USB preferred**, **USB only** or **Wi-Fi** to match your setup.
3. If this is a new board, follow the [device guide](docs/device.md) and [flash the firmware over USB](#storage-and-firmware). Skip this step for a board already running compatible firmware. The [music view](#music-view) needs 4.0.0, [plugins](#plugins) need 5.0.0, [following the music](#follow-music) needs 5.2.0, [Japanese script](#japanese-lyrics) needs 5.3.0, the [clock](#clock-while-locked) needs 5.4.0 and [lyrics word by word](#word-by-word) need 5.5.0.
4. Choose **Check device** to inspect protocol, firmware, heap, Wi-Fi signal and screen status. Wi-Fi status is public. A successful status request alone does not verify the telemetry token.
5. Choose **Start sender** to save the current form and send telemetry. **Stop sender** releases the connection. Local CPU, GPU, memory, disk and network sampling continues while the dashboard is visible.
6. On **Display**, choose **Sync from CYD** to pull the device’s settings, or **Apply to CYD** to send the current display form. Both persist only the display section. **Save settings** stores the complete form locally. It does not push display changes. Profile exports contain display preferences only.

## Start in the tray at Windows sign-in

CYD Stats runs one dashboard per Windows user and sign-in session. Opening `CydStats.exe` again restores the existing window, including from the tray, and leaves the sender running or stopped as it was. A second `--tray` launch exits quietly. The CPU reader and offline self-test run independently of the dashboard.

Choose **Preferences → Start minimized with Windows** and **Save settings**. At the next sign-in, Windows runs the saved executable with `--tray`. The app hides the dashboard and starts telemetry using the saved connection and tokens. Double-click the tray icon to restore the dashboard. Closing the window exits the app. **Hide in the notification area when minimized** controls manual minimization separately.

The sign-in command belongs to the current Windows user. It is stored as **CYD Stats v3** in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. If you move the executable, open it from its new folder and save Preferences again. The CPU service operates separately and does not launch the sender.

When migrating from Python, move any `send_stats.exe.lnk` shortcut out of the user's Startup folder (`shell:startup`) before enabling startup in v5. A convenient backup location is `%LOCALAPPDATA%\CydStats\v3\DisabledStartup`. To switch back, clear **Start minimized with Windows**, save, exit the app and restore the old shortcut. Keep only one sender enabled to avoid competing for the serial port.

To test without signing out, exit the app, then run `& '.\publish\CydStats.exe' --tray` from this directory. The dashboard should remain hidden. Restore it from the tray and verify the active transport and **Stop sender** button. On Wi-Fi-enabled boards, check that `/status` reports `stale: false` and the expected `active_transport`.

## Music view

On the display, open **Media** and tap the upper part of the page to open the lyrics view. Tap its content to return to the playback buttons. The display remembers the choice. Except for **Follow music**, the settings below are in the **Music** group under **Sources**. **Save settings** applies them and restarts a running sender.

### Follow music

The display opens Media when music plays and leaves it when the music stops.

| When | What the display does |
| --- | --- |
| Music starts | Opens Media in the view used last, lyrics or buttons. Music that already plays when the display starts or first gets data counts too. |
| Music has been off for 10 seconds | Goes from Media to Home. Plugins and Settings stay open. |
| Music is off for less than 10 seconds, as between two tracks | Nothing. |
| You tap a tab | That page stays until the music next starts or stops. A tap during the 10 seconds also cancels the return to Home. |
| Settings is open | It stays open, except under the [clock](#clock-while-locked). A start during that time is skipped. |
| The connection to the PC is lost | Nothing. The 10 seconds start again when data returns. |
| Scheduled sleep | The page may change, but the display stays dark. |

The playback buttons and the switch between buttons and lyrics are not tabs. If you pause on the display, it still goes to Home after 10 seconds.

Music is on while something plays and its source counts:

- **Any app that is not a browser** always counts, video players included. So does a source the app does not know.
- **A browser** counts only while synced lyrics are loaded for the current track. A song on YouTube opens Media once its lyrics are found, which can take a few seconds. An ordinary video does not. With **Synced lyrics** off, browsers never count.

The browsers are Chrome, Edge, Firefox, Opera, Brave and Vivaldi, including web apps installed from them. When a browser video takes over from a music app, the display goes from Media to Home after 10 seconds.

**Follow music** is on by default. Change it on the display in **Settings → Display**. You can also change it in the app under **Display**, then choose **Apply to CYD**. If you turn it on while music plays, it waits for the next start.

### Lyrics

**Synced lyrics** is off by default. When it is on, the app sends the title, artist, album and duration of each track to [lrclib.net](https://lrclib.net), in the original spelling. The request also carries a User-Agent that names only the app and its version, `CydStats/<version>`. A track is whatever the current Windows media session reports, which can include videos in a browser. Tracks longer than one hour are not looked up. The app sends the display only a few lines around the current position. Lyrics work over USB and Wi-Fi.

Titles and artists are romanized on the PC. Japanese lines are shown [in their own script](#japanese-lyrics). Lyrics in a script the display font does not cover, such as Korean or Cyrillic, count as missing. So do Chinese lyrics.

When LRCLIB does not know the exact title, artist and album, the app searches again without extras such as `(feat. …)` and with the first artist only. It accepts a result only if the title, artist and kind of version match and the length differs by at most 3 seconds. If the first answer has lyrics but no word times, it searches once more for an entry of the same song with them, whose length differs by at most 1 second.

The app keeps the answers in the folder `lyrics` next to `settings.json`, for up to 30 days and at most 500 songs. Known songs then need no request and work without internet. File names and contents hold neither title nor artist, but the lyrics themselves show what you listened to. Turning **Synced lyrics** off and saving deletes them. When LRCLIB has no lyrics, the app asks again after 10 minutes, and after that once a day.

Lyrics can still be missing or badly timed. **Lyrics offset (ms)** corrects the timing from -5000 to 5000. A positive value shows lines later, which helps with Bluetooth headphones because they play sound with a delay.

With **Synced lyrics** on, the lyrics view has a music stage for the moments without words:

- **Breaks.** An intro or an instrumental break of at least 5 seconds, marked in the lyrics or found from the end of the last sung line, shows a large spectrum in place of the three lines. Three dots above it count up to the next line: none is lit at the start, one more after each quarter, and all three just before the lines come back. In Levels, a dot that is not lit is an outline. The lines come back 1 second before the next one is sung. An empty line after the last words shows the spectrum without dots. Some songs do not mark their breaks, and then the last line stays.
- **Songs without lyrics.** The display shows the cover at its full size, with the title and artist next to it and the progress and spectrum below. While the app is still searching, up to about 9 seconds, you see the break layout without dots. If lyrics arrive later, the normal view comes back. You also see this layout after those 9 seconds when the player reports no position, because no line can be picked.

The large spectrum needs USB and **Audio spectrum** on. With **Audio spectrum** off, the space for the bars stays empty. Over Wi-Fi and with **Reduced motion** there are no bars: a break shows only the dots, and a song without lyrics shows the cover and texts. While the music is paused, the bars sink to zero. A tap still opens the playback buttons.

### Word by word

Words that are not sung yet are white, or cream in Gauges. When a word is sung, the cover colour flows through it from left to right. In Levels, whose background is the cover colour, waiting words are paler. With **Reduced motion** or **Animations** off, a word changes its colour at once.

The whole line has one colour, as before 5.5, when LRCLIB has no word times for it, when it has fewer than 3 words or more than 32, and in Japanese script. How exact the highlight is depends on LRCLIB and on the position that the player reports. **Lyrics offset (ms)** moves the words too.

### Japanese lyrics

The display has no Japanese font. The app draws each line on the PC and sends it as a small picture, which the display colours like its own text. This works over USB and Wi-Fi.

Choose under **Sources → Japanese lyrics**:

| Choice | What the display shows |
| --- | --- |
| `Original with romaji` | The current line in Japanese script with small romaji under it, and the lines above and below it in Japanese script. This is the default. |
| `Original only` | The same without romaji. |
| `Romaji only` | All lines in romaji, as before 5.3. |

- A long line takes two rows, broken between words. If it still does not fit, it ends in `…`.
- Romaji that does not fit on one row takes two. The previous line disappears while that line is shown.
- Lines without Japanese characters look as before.
- Right after a seek or a change of the look you may see romaji for a moment, until the pictures arrive.
- The romaji comes from a dictionary. Names and unusual readings can be wrong, and rare characters appear as `?`.

### Audio spectrum

**Audio spectrum** is on by default. The app analyses the sound of the output that the player uses, even if it is not the default one, as with SteelSeries Sonar. If it cannot recognise the player, it takes the default output, or the loudest one when the default is silent. That can go wrong with virtual mixers.

If the bars stay empty, play some music, open **Sources → Spectrum sound** and choose the output marked `playing now`, then **Save settings**. The app then always listens to that output. While it is unplugged, the app chooses by itself again. When the output stays silent for 15 seconds of music, **Activity** says so.

The bars do not depend on the volume. The app makes up for quiet music within a few seconds, which matters for Sonar because its outputs pass the music on at their own volume. A muted output stays empty.

Other sounds on the same output also move the bars. The analysis is local: the app sends 32 levels to the display, never audio. It listens only while music plays and a display connected over USB supports the spectrum, and stops about 5 seconds later. It works over USB only, because HTTP is too slow for it. Over Wi-Fi the area under the lyrics stays empty. **Reduced motion** hides the spectrum. The [music stage](#lyrics) has no bars over Wi-Fi, with **Reduced motion** or with **Audio spectrum** off.

### Cover colour

The app picks the dominant saturated colour of the cover and lightens it until it is readable. Big type and Gauges use it for the progress, the current lyric line and the spectrum, on Media and in the **Media** layout of Home. Levels uses it as the background. With a colourless cover each look uses its own colour.

### Cover quality

The app shrinks a cover to the 112×112 pixels of the display and mixes its 65,536 colours finely, so soft gradients stay soft. It sends the result uncompressed, over USB and Wi-Fi. Firmware before 5.1.0 gets a JPEG instead.

Some displays show medium tones too bright. Firmware 5.6 corrects that for the whole screen, so covers that now look too dark need a weaker cover tone. **Sources → Cover tone on the display** corrects this for covers: `natural` changes nothing, `deep` is the default and `deepest` is the strongest. Choose **Save settings** to see the change.

## Rain and snow

With **Sources → Weather** on, the display says when rain or snow starts within the next hour, for example `Rain in 25 min`. The text stands next to the weather, on the clock of a locked PC and where the chosen look and layout of Home show the weather. From 15 minutes before the start, a banner also appears once for 10 seconds, over the lyrics too. Tap it to hide it. It never wakes a dark display.

The forecast comes from Open-Meteo in steps of 15 minutes, so the minutes are rounded to 5. In Central Europe and North America the steps are real, elsewhere Open-Meteo derives them from hourly values. Nothing is announced while it already rains. It needs the 5.6.0 app and firmware.

## Clock while locked

While the PC is locked, the whole display is a clock with the date and the weather, drawn in the chosen look. When you unlock the PC, the open page is back.

| When | What the display does |
| --- | --- |
| The PC is locked | Shows the clock. Switching to another Windows user counts as locked. Work over remote desktop counts as unlocked. |
| Music plays on Media | The lyrics stay. The clock comes once the music has been off for 10 seconds. |
| Music starts while the clock is shown | Opens the lyrics, if **Follow music** is on. |
| An alert arrives | Shows its banner over the clock. Tap the banner to hide it. |
| You tap the clock | Shows the open page. Every tap while the PC is locked counts, and the clock is back 30 seconds after the last one. |
| Scheduled sleep | Dark. |
| The connection to the PC is lost | After 5 seconds the page and its message replace the clock, after 30 seconds the display goes dark. |

Turn it off with **Display → Clock while locked** in the app, then **Save settings**. It needs the 5.4.0 app and firmware. If the clock goes away while the PC is still locked, **Activity** says why the app changed the state.

## Plugins

A plugin is a small JavaScript program that runs on the PC and describes what the display should draw. Open **Plugins** in the app to manage them:

- **Install from file** takes a `.cydplugin` file. **Install from folder** takes a folder with `manifest.json` and `main.js`. Before installing, the app shows what the plugin may read, which websites it may use and whether it may wake the display.
- Each plugin has a switch, **Move up** and **Move down** for its place in the rotation, and **Details** with its permissions and settings.
- **Remove** deletes the plugin with its settings, keys and stored data. The built-in plugins can only be turned off.
- **Rotation** sets how long each page stays, from 5 to 300 seconds. The default is 15.

On the display, plugins take turns on the **Plugins** page. Plugins with nothing to show are skipped. An urgent plugin keeps its page in front until its alert ends.

### Alerts

On Home, Media and Settings an alert appears as a banner at the bottom. Tap it to hide it. The Plugins page never shows it, but the [clock](#clock-while-locked) does. When there are several alerts, "needs you" comes first, then "slow PC", then "finished". Finished alerts disappear after 5 minutes, those of coding agents after 30 seconds. A failed run stays for 5 minutes.

Urgent alerts can wake the display during scheduled sleep. The built-in plugins may do this. Other plugins need a permission that you see before installing. Finished alerts never wake it.

### Built-in plugins

- **Agent status** shows the projects in which Claude Code or OpenCode is working, waits for you or has ended. The plugin gets only the project folder name, the status and the time. What the tools send to the app is described below.
- **What is slowing the PC** shows the programs that use the most CPU, GPU and memory. After more than 30 seconds over an alert limit of the display it raises an alert and names the likely program if one stands out. Then it stays quiet for 10 minutes.

### Connecting Claude Code and OpenCode

Under **Plugins → Agent status**, choose **Connect** for each tool you use. The app shows the exact file first and changes nothing until you agree.

| Tool | File | Change |
| --- | --- | --- |
| Claude Code | `settings.json` in `%USERPROFILE%\.claude`, or in the folder set in `CLAUDE_CONFIG_DIR` | Adds HTTP hooks for 9 events. Your other settings and hooks stay. |
| OpenCode | `plugins\cyd-stats\index.ts` in `%USERPROFILE%\.config\opencode`, or in the `opencode` folder under `XDG_CONFIG_HOME` | Adds this one file. Your settings and other plugins stay. |

If the file already exists, the app first copies it to a backup in the same folder, named `settings.json.cydstats-<random>.bak` or `index.ts.cydstats-<random>.bak`. Without an earlier `settings.json` the backup contains only `{}`. To undo the change, choose **Disconnect**. It removes only what CYD Stats added. For OpenCode that is the whole file, which is moved to a backup. To go back to the exact earlier file, close the tool and put the backup in its place. If that file already had a connection to CYD Stats, choose **Connect** again. Old backups are not deleted. The app refuses to change a file or folder that is a symbolic link or junction.

The file and its backups contain a private key for this PC. Do not share them or add them to a repository. Once neither tool is connected after a **Disconnect**, the app makes a new key and the one in old backups stops working.

The tools report to `127.0.0.1:8766`, which other computers cannot reach. Claude Code sends whole events, which can include prompts and tool contents. CYD Stats keeps the session and subagent numbers, folder name, status and time, and drops the rest at once. OpenCode sends only the folder name, session number, status and time. CYD Stats never answers permission requests for you. Both tools continue when nothing answers at this address. The app receives updates only while **Agent status** is on.

While CYD Stats is closed or **Agent status** is off, another program on this PC could use this address instead. It would receive what the tools send, including the key and, from Claude Code, whole events. Claude Code can also [act on the answer](https://code.claude.com/docs/en/hooks#http-response-handling), for example allow or deny a permission request. The OpenCode plugin ignores the content of answers. Choose **Disconnect** when you do not use this, and do not connect Claude Code on a PC you share with others.

### What plugins can and cannot do

A plugin can show a page, raise alerts, keep a little data of its own and use what you approved: PC readings, program names and usage, agent status, the current track, and listed websites over HTTPS.

It cannot open files, start programs, use Windows directly or see your Wi-Fi password and tokens. It cannot reach addresses in your home network, control music or react to touch. A plugin that fails is stopped and tried again after 30 seconds. After 3 failures in a row it stays off until you turn it on.

**Install only plugins you trust.** Plugins run in a separate process with limits on time and memory, but the sandbox is meant for plugins you chose to trust, not for hostile code. It has not had an independent security review. A plugin that can read data and use a website can send that data there. The app does not check who wrote a plugin, and there is no plugin store or review.

To write your own, follow the [author guide](docs/plugins/guide.md) or start from the [exchange rate sample](examples/plugins/exchange-rate/).

## Device and data sources

**NET RX / TX** measures bytes received and sent on the Windows internet adapter, including local traffic. If Windows has no internet profile, the app prefers an active adapter with a gateway, then the first active non-loopback adapter. It counts only one interface to avoid counting VPN traffic twice. A dash can appear while a new baseline is established or an invalid sample is discarded.

The dashboard and firmware use binary units. Earlier firmware labels MiB/s as MB/s. For example, 8 MiB/s equals 8,388,608 bytes/s or about 67.1 Mbit/s. **DISK** uses separate storage counters.

- **Wi-Fi** uses the configured host with a `cyd-pc-stats.local` fallback. Discovery queries that mDNS name. **USB preferred** probes known CH340, CH9102 and CP210x bridges or the selected port and returns to USB when available. **USB only** never sends telemetry via HTTP. Choose **Enable Wi-Fi over USB** to switch a USB-only display back to Wi-Fi.
- USB uses 921600 baud, CYD2 framing with CRC32 and a token handshake. Opening a session configures the selected mode and synchronizes time. Some boards reboot when the port opens.
- Media uses Windows System Media Transport Controls. The active player must expose a Windows media session. Japanese readings use the bundled Lucene.NET Kuromoji dictionary. Transliterations can differ from the Python app. Covers are cropped to 112 × 112 JPEG and sent separately. Lyrics come from LRCLIB [when enabled](#lyrics).
- With Wi-Fi enabled and a media token configured, the sender accepts authenticated playback commands on `/media/command` at TCP 8765. Optional `media.command_bind` (IP address) and `media.command_port` settings override the defaults. Allow the application through Windows Firewall on the trusted private network if needed. The firmware uses plain HTTP, so use a trusted network.
- NVIDIA graphics readings come from the first NVML device. CPU temperature comes from the embedded LibreHardwareMonitor library. Optional external readings use HTTP followed by WMI. Missing sensor readings appear as dashes. Weather uses Open-Meteo when enabled and sends the configured city to its geocoding service.
- The display preview summarizes layout and local readings. It is not a screenshot of the CYD. **Activity** shows the current session’s diagnostics.

## CPU temperature

The app opens only CPU hardware in the embedded [LibreHardwareMonitor library](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor). No separate monitor application is required. The built-in reader prefers package or Tctl/Tdie readings and ignores zero values returned when hardware access is unavailable.

For automatic CPU readings on machines requiring [PawnIO](https://pawnio.eu/), install the optional CPU service once. Run the following from the published folder as the Windows user who will run the app. Approve the Windows administrator prompt for setup.

```powershell
.\CydStats.CpuService.exe --install
```

Setup copies only the reader to `%ProgramFiles%\CYD Stats CPU` and registers `CydStatsCpu` for automatic startup under LocalSystem. It opens the CPU sensor only while a client is connected. The service sends one temperature per second through a local read-only pipe restricted to the installing account and SYSTEM. It does not open a network port or load the desktop configuration. Only one dashboard can use the pipe at a time.

The app connects on launch and retries after a disconnect. **Sources → Built-in CPU temperature** shows **automatic service** when connected. No approval is needed on routine launches. The dashboard and sender still run with normal permissions. **Start minimized with Windows** is a separate preference.

To uninstall, close the app and run `.\CydStats.CpuService.exe --remove` from the published folder. Approve the removal prompt. To upgrade the service, remove it before installing the new release. Replacing the desktop app alone does not update the installed service.

Without the service, the app first tries direct access. **Enable for this session** remains available for a one-time elevated reader that exits when the app closes.

The HTTP/WMI checkbox controls only external sensors. A valid built-in reading takes priority. Activity records the first acknowledged packet containing a built-in reading on each connection. This confirms packet acceptance, not the physical pixels on the display.

## Storage and firmware

Settings live in `%LOCALAPPDATA%\CydStats\v3\settings.json`. Wi-Fi credentials and tokens are stored in plaintext. Keep settings, staged firmware and binaries containing these values private. Plugins and their data are in the `plugins` folder next to it. Keys you save for plugins and the key for coding agents are encrypted for your Windows account. If the app cannot load `settings.json`, it keeps a copy next to it as `settings.invalid-*.json`; these copies also contain the passwords and tokens. Build firmware with the app version from the same release, because an older app does not stage newer firmware files.

Firmware actions require PlatformIO. The app checks the repository’s `.venv\Scripts`, then `%LOCALAPPDATA%\CydStatsDev\platformio\Scripts`, then PATH. A standalone executable outside the repository prompts for the folder containing `platformio.ini`. The initial build downloads toolchain packages into `%USERPROFILE%\.pio-cyd3`.

The app copies current firmware sources into `%LOCALAPPDATA%\CydStats\v3\firmware`, generates a temporary header there and removes it after the command. The source tree and Python header stay untouched. **Build** only compiles. **Flash USB** requires an explicit COM port. **Flash OTA** requires the currently installed telemetry token and running OTA firmware. Use USB for the initial flash, token changes or a board without a working OTA listener. Keep the app open during flashing.

## Development

Open [CydStats.slnx](CydStats.slnx) to work on the [desktop app](CydStats/), [CPU service](CpuService/), [tests](CydStats.Tests/) and [sample plugin](examples/plugins/). The [ESP32 firmware](src/) uses [PlatformIO](platformio.ini). See the [pin map](PINS.md), [display design](DESIGN.md) and [plugin format](docs/plugins/format.md).

Everything that decides what the display shows is in [src/display.h](src/display.h), plain C++ without Arduino. The firmware and the [web page](https://jadwig2137.github.io/cyd-stats-pc/) both use it. The page is in [emulator/](emulator/), with its made-up scenes and songs in [scenes.h](emulator/scenes.h). GitHub Actions compiles it to WebAssembly and publishes it from `main`, so a change to the display reaches the page too. See [Board and web page](DESIGN.md#board-and-web-page).

To run the tests and launch the dashboard from source, exit the tray app and run

```powershell
dotnet test CydStats.slnx -c Release
dotnet run --project CydStats
```

The [publish script](publish.ps1) checks for a user-local SDK under `%LOCALAPPDATA%\CydStatsDev\dotnet` before using `dotnet` from PATH. It leaves service installation to the user. Git ignores the generated `publish/` directory.

With the service installed and the app closed, verify three live measurements using `dotnet test CydStats.slnx -p:DefineConstants=VERIFY_SERVICE --filter LiveServiceReturnsValidCpuReadings`.

To exercise the real PlatformIO staging path with test settings and no upload, run

```powershell
dotnet test CydStats.slnx -p:DefineConstants=VERIFY_PLATFORMIO --filter CompileStagedFirmwareWithoutFlashing
```

The integration test writes to the same staging folder as the app. Do not run it during a firmware operation. Its test binary contains no real device settings and should not be flashed.

## Hardware acceptance

Run these checks on a real board and record the results in the [verification snapshot](docs/verification.md).

General:

- Check a live status and telemetry update on each transport, then switch between USB and Wi-Fi.
- Unplug and reconnect a separately powered board.
- Check the playback buttons and cover changes.
- Check brightness, alert thresholds and sleep schedules.
- Confirm that syncing preserves unrelated draft fields.
- Check OTA separately on a bench unit before relying on wireless upgrades.

Music view:

- Switch between the two Media views by touch. Restart the board and confirm the choice is kept.
- Play a Japanese and a Polish track. Lines change in time with the music, also after seeking and pausing.
- Play Japanese songs, also a fast one, in all three looks. The current line is in Japanese script with romaji under it, and both are readable from where you sit. No line flickers between the scripts.
- During a Japanese song, seek, skip tracks and change the look on the display. The pictures come back within about a second.
- Repeat a Japanese song over Wi-Fi, and with each choice of **Japanese lyrics**.
- Change **Lyrics offset (ms)** and confirm that a positive value shows lines later.
- Play a track without lyrics, skip quickly through several tracks and disconnect the internet. The rest of the view keeps working.
- With lyrics off, confirm the view shows `Enable lyrics in Sources`.
- Play music on an output that is not the Windows default and confirm that the spectrum moves. Switch the output during playback.
- Over USB, the spectrum is smooth while touch and readings work normally. Over Wi-Fi, the rest of the view works without it. With reduced motion, it is hidden.
- Compare a colourful cover and a grey cover in all three looks.
- Press RESET and unplug USB during playback. Data returns without any clicks.
- Pause the music for a minute and run `powercfg /requests` as administrator. CYD Stats must not hold an audio stream open.
- Play for 30 minutes over USB. In `/status`, `min_free_heap` stays stable and `serial_crc_errors` does not rise.

Lyrics word by word:

- Go through the pending 5.5.0 list in the [verification snapshot](docs/verification.md).

Clock while locked:

- Go through the pending 5.4.0 list in the [verification snapshot](docs/verification.md).

Following the music and the music stage:

- Pause for 5 seconds, then for 15 seconds, resume, skip tracks and tap tabs in between, over USB and then Wi-Fi. The display moves as described under [Follow music](#follow-music).
- Open **Settings** and start music. Settings stays open.
- In your browser, play a YouTube song with lyrics and then an ordinary video. The song opens Media, the video does not. Read the source on Media: it names the browser.
- In all three looks, play a song with a long intro, one with a marked break and one without lyrics.
- Start music during scheduled sleep. The display stays dark.
- In each look, restart the board, then read `last_spectrum_render_ms`, `max_spectrum_render_ms` and `max_loop_gap_ms` in `/status` before and during a break. The maxima count from the start of the board. Touch keeps working and `serial_crc_errors` does not rise.

Plugins and coding agents:

- Go through the pending 5.1.0 and 5.0.0 lists in the [verification snapshot](docs/verification.md).

Compatibility:

- Run the 5.0.0 app with the 4.0.0 firmware, then the 4.0.0 app with the 5.0.0 firmware. Repeat with 3.0.1.
- Run the 5.5.0 app with the 5.4.0 firmware, then the 5.4.0 app with the 5.5.0 firmware. Lines have one colour.
- Run the 5.4.0 app with the 5.3.0 firmware, then the 5.3.0 app with the 5.4.0 firmware. There is no clock.
- Run the 5.3.0 app with the 5.2.0 firmware, then the 5.2.0 app with the 5.3.0 firmware. Japanese lyrics are in romaji.
- Run the 5.2.0 app with the 5.1.0 firmware, then the 5.1.0 app with the 5.2.0 firmware.
