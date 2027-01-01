#pragma once

#include <math.h>
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#include <algorithm>
#include <string>

#include "alert_banner.h"
#include "critical_level.h"
#include "looks.h"
#include "lyric_pictures.h"
#include "lyrics_window.h"
#include "motion.h"
#include "music_follow.h"
#include "music_stage.h"
#include "playback_clock.h"
#include "plugin_page.h"
#include "render_scheduler.h"
#include "spectrum_bars.h"
#include "tile_painter.h"

// Everything that decides what the display shows. The board and the web page both
// use it, so nothing here may depend on Arduino.

static const char *const FIRMWARE_VERSION = "5.6.0";
static const uint32_t AUTO_BACKLIGHT_OFF_AFTER_MS = 30000;
static const uint32_t CLOCK_BACK_AFTER_MS = 30000;  // After the last tap while the PC is locked.
static const uint32_t LYRICS_SEARCH_MS = 9000;  // Lyrics that take longer still replace the cover when they arrive.

struct BoardTexts { char wifi[48], usb[32], connection[48], memory[32]; };
struct LocalTime { int hour, minute, second, weekday, day, month; };  // Weekday 0 = Sunday, month 1 to 12.

struct DisplayConfig {
  Look look = Look::BigType;
  Layout layout = Layout::Balanced;
  bool animations = true;
  bool reducedMotion = false;
  bool autoBrightness = true;
  uint8_t manualBrightness = 70;
  bool sleepEnabled = false;
  std::string sleepStart = "23:00", sleepEnd = "07:00";
  int cpuAlert = 90, gpuAlert = 90, gpuTempAlert = 75, memoryAlert = 90;
  uint16_t trendSeconds = 300;
  bool followMusic = true;
};

struct Telemetry {
  float cpu = NAN, cpuTemp = NAN, memoryPct = NAN;
  float gpu = NAN, gpuTemp = NAN, gpuFan = NAN, gpuPower = NAN;
  float networkRx = NAN, networkTx = NAN, diskRead = NAN, diskWrite = NAN;
  uint64_t memoryUsed = 0, memoryTotal = 0, gpuMemoryUsed = 0, gpuMemoryTotal = 0;
  uint32_t uptime = 0;
};

struct Media {
  std::string title, artist, album, source, state, artworkId;
  bool playing = false, follows = false;  // follows: this source counts as music.
  bool romaji = true;  // Shown under a line in Japanese script.
  float duration = NAN;
  uint16_t accent = 0;  // RGB565 taken from the cover, 0 = none.
  uint32_t receivedAt = 0;
};

struct Weather {
  float temperature = NAN, apparentTemperature = NAN, windKmh = NAN;
  std::string description, units, location;
  int weatherCode = -1;
  bool available = false, isDay = true;
  int rainMinutes = -1;  // Until rain or snow starts, -1 = nothing is announced.
  bool snow = false;

  // The member "precipitation" of the PC. Anything else than it describes announces nothing.
  void announce(int minutes, const char *kind) {
    snow = !strcmp(kind, "snow");
    const bool valid = (snow || !strcmp(kind, "rain")) && minutes >= 0 && minutes <= 60 && minutes % 5 == 0;
    rainMinutes = valid ? minutes : -1;
    snow = valid && snow;
  }
};

// One checked message from the PC. media.playing and media.receivedAt are set by receive().
struct Packet {
  Telemetry stats;
  Media media;
  float position = NAN;
  Weather weather;
  bool overUsb = false;
  bool locked = false;  // The PC shows its lock screen.
  std::string sender;
};

// What only the board, or the page in its place, can do.
class Board {
 public:
  virtual uint32_t millis() = 0;
  virtual bool localTime(LocalTime &out) = 0;  // False while the time is unknown.
  virtual void startPixels() = 0;
  virtual void pixels(int x, int y, int width, int height, const uint16_t *rows) = 0;  // Rows are Canvas::kWidth apart.
  virtual void endPixels() = 0;
  virtual void light(bool on) = 0;
  virtual void brightnessChanged() = 0;
  virtual void saveConfig(const DisplayConfig &config) = 0;
  virtual void saveLyricsView(bool enabled) = 0;
  virtual void mediaCommand(const char *action) = 0;  // "previous", "play_pause" or "next"
  virtual void texts(BoardTexts &out) = 0;            // Runs on every paint. out arrives zeroed.
  virtual void painted() = 0;                         // After each repaint in step(), but not after the one that wakes the light. The board reads USB here.
};

inline int minutesFromText(const std::string &value) {
  if (value.length() != 5 || value[2] != ':') return -1;
  int hour = atoi(value.substr(0, 2).c_str()), minute = atoi(value.substr(3).c_str());
  if (hour < 0 || hour > 23 || minute < 0 || minute > 59) return -1;
  return hour * 60 + minute;
}

// music_follow.h numbers the pages like Screen.
static_assert((int)Screen::Home == 0, "music_follow.h expects Home to be page 0");
static_assert((int)Screen::Media == 2, "music_follow.h expects Media to be page 2");
static_assert((int)Screen::Settings == 3, "music_follow.h expects Settings to be page 3");

// Keep this in static storage: it holds the canvas, the plugin page, the lyrics and their pictures.
class Display {
 public:
  Display(Board &board, uint32_t staleAfterMs) : board(board), staleAfterMs(staleAfterMs) {}

  DisplayConfig config;
  Telemetry stats;
  Media media;
  Weather weather;
  PluginPageState plugins;
  AlertBanner alertBanner;
  RenderScheduler scheduler;
  UiState ui;                 // What the panel shows. Its texts and pictures are valid only while painting.
  uint16_t *cover = nullptr;  // The decoded cover, UiState::kCoverSize squared.
  std::string coverId;
  bool lyricsView = false;  // Chosen by touch and kept on the device only.
  bool backlightOff = false, mediaOverUsb = false, pluginTelemetryOverUsb = false;
  bool updating = false;  // During an update over Wi-Fi nothing changes the page.
  uint8_t currentPage = 0, settingsSection = 0;
  std::string lastSender = "-";

  // The first picture, then the light.
  void begin() { setBacklight(true); }

  // One pass of the loop: expire(), followMusic(), a tap if there is one, step().

  // Ends the plugin session when the data is old.
  void expire() {
    if (stale()) invalidatePluginSession();
  }

  // Asked after each packet, before it can wake the light, and on every loop pass.
  void followMusic() {
    if (updating) return;  // Packets still arrive over USB during an update.
    // Music leaves the settings alone because somebody looks at them, but not under the clock.
    const uint8_t open = currentPage == 3 && clockShown() ? 0 : currentPage;
    const int page = musicFollow.update(millis(), !stale(), media.playing && media.follows, open, config.followMusic);
    if (page != MusicFollow::kStay) openPage(page);
  }

  void touch(int x, int y) {
    lastTouchMillis = millis();
    if (backlightOff) {
      if (!sleepDue()) setBacklight(true);
      return;
    }
    const TouchAction action = touchAction(ui, x, y);  // Judged by what the user sees.
    // Every tap puts the clock of a locked PC away, except one that hides the banner over it.
    if (pcLocked && !(ui.lockClock && action.kind == TouchKind::Banner)) { clockAway = true; clockAwayAt = millis(); }
    switch (action.kind) {
      case TouchKind::Page: musicFollow.tabTapped(); setPage(action.index); break;
      case TouchKind::Banner:
        if (ui.banner == &rainAlert) rainUp = false;
        else alertBanner.tap();
        redrawNow();
        break;
      case TouchKind::Previous: motion.press(0, millis()); redrawNow(); board.mediaCommand("previous"); break;
      case TouchKind::PlayPause: motion.press(1, millis()); redrawNow(); board.mediaCommand("play_pause"); break;
      case TouchKind::Next: motion.press(2, millis()); redrawNow(); board.mediaCommand("next"); break;
      case TouchKind::Lyrics: setLyricsView(!lyricsView); redrawNow(); break;
      case TouchKind::Section: settingsSection = action.index; redrawNow(); break;
      case TouchKind::Setting: if (changeSetting(action.index)) { board.saveConfig(config); redrawNow(); } break;
      case TouchKind::Clock: redrawNow(); break;
      case TouchKind::None: break;
    }
  }

  void step() {
    const uint32_t now = millis();
    if (clockAway && now - clockAwayAt >= CLOCK_BACK_AFTER_MS) clockAway = false;
    bool shouldSleep = sleepDue() || autoBacklightExpired(); if (!backlightOff && shouldSleep) setBacklight(false); else if (backlightOff && !shouldSleep && !stale()) setBacklight(true);
    updateRainBanner();
    // The clock, the track position, the age of old data and the Wi-Fi state all change by the second.
    // The clock of a locked PC has a tick of its own below.
    if (now - lastTick >= 1000) { lastTick = now; if (!ui.lockClock) scheduler.request(); }
    // It comes and goes at its moment and shows each second when it begins.
    LocalTime time;
    const bool clock = clockDue() && board.localTime(time);
    if (clock != ui.lockClock || (clock && time.second != ui.second)) scheduler.request();
    // The next line, or a word that starts between two lines.
    const bool newWords = lyricsViewActive() &&
                          (lyrics.select(liveMediaPosition()).current != shownLyric || sungAt(liveMediaPosition()) != ui.sung);
    // A break ends shortly before its line, so no new line announces that. Neither does one announce a dot.
    if (lyricsViewActive()) {
      const StageView view = currentStage();
      if (view.stage != ui.stage || view.dots != ui.dots) scheduler.request();
    }
    // Only Home shows the blinking of a critical reading.
    if (currentPage == 0 && !ui.lockClock && blinkDarkNow() != ui.blinkDark) scheduler.request();
    // While something moves, frames follow each other quickly but leave a third of the time to the rest of the loop.
    // Lines that move take almost all of it, because they are large and do so for less than half a second.
    const uint32_t rest = motion.moving() && motion.onlyLines() ? 5 : scheduler.lastRenderMs / 2;
    const uint32_t pace = inMotion ? std::max((uint32_t)Motion::kFrameMs, scheduler.lastRenderMs + rest) : 80;
    if (!backlightOff && (inMotion || newWords || scheduler.hasPending()) && now - lastDisplayUpdate >= pace) {
      // Moving lines and words need smooth frames, so the rest of the screen waits for a request.
      if (scheduler.hasPending() || !lyricsViewActive() || !motion.onlyLines()) redrawNow();
      else paintScreen(Part::Lyrics);
      board.painted();
    }
    if (millis() - lastSpectrumFade >= 50) { lastSpectrumFade = millis(); spectrum.fade(lastSpectrumFade); }
    // The spectrum repaints only the bottom of the screen, unless the lines above it are moving too.
    const uint32_t spectrumPace = std::max((uint32_t)Motion::kFrameMs, scheduler.lastSpectrumRenderMs * 3 / 2);
    if (lyricsViewActive() && !backlightOff && !inMotion && !config.reducedMotion && millis() - lastSpectrumStep >= spectrumPace && ui.bars) {
      lastSpectrumStep = millis(); paintScreen(Part::Spectrum); board.painted();
    }
  }

  // addLines(LyricsWindow &) adds the lines of the packet. It is called only with lyrics on.
  template <typename AddLines>
  void receive(const Packet &packet, bool lyricsOn, AddLines addLines) {
    bool trackChanged = media.title != packet.media.title || media.artist != packet.media.artist;
    if (trackChanged) trackChangedAt = millis();
    pcLocked = packet.locked;
    if (!pcLocked) clockAway = false;  // The next lock shows the clock at once.
    bool wasStale = stale();
    if (!pluginSessionValid || wasStale || pluginTelemetryOverUsb != packet.overUsb || (!packet.overUsb && lastSender != packet.sender)) {
      plugins.startSession();
      pluginSessionValid = true;
      pluginTelemetryOverUsb = packet.overUsb;
    }
    stats = packet.stats;
    media = packet.media;
    media.playing = media.state == "playing"; media.receivedAt = millis();
    playback.receive(packet.position, media.playing, trackChanged || wasStale, media.receivedAt);
    applyLyrics(lyricsOn, addLines);
    mediaOverUsb = packet.overUsb;
    weather = packet.weather;
    lastStatMillis = millis(); lastSender = packet.sender;
    followMusic();
    scheduler.request();
    if (backlightOff && !sleepDue()) setBacklight(true);
  }

  bool receivePlugin(const char *body, size_t length, bool matchingSender) {
    const bool matchingSession = pluginSessionValid && !stale() && matchingSender;
    if (!plugins.receive(body, length, matchingSession)) return false;
    scheduler.request();
    return true;
  }

  // Every answer to a packet says which pictures of lyrics are missing: the member "lyric_pictures",
  // without a comma. Returns its length, 0 when nothing is missing. size: LyricPictures::kMaxOrder.
  size_t orderPictures(char *out, size_t size) {
    matchPictures();  // The look may have changed since the last paint.
    lyricPictures.want(lyrics, lyrics.select(liveMediaPosition()).current);
    return lyricPictures.order(out, size);
  }

  // False for a damaged picture.
  bool receiveLyric(const uint8_t *data, size_t length) {
    if (!lyricPictures.receive(data, length)) return false;
    scheduler.request();
    return true;
  }

  void receiveSpectrum(const uint8_t *levels) { spectrum.receive(levels, millis()); }

  // The pixels are already in cover, unless ready is false.
  void coverArrived(const std::string &id, bool ready) {
    coverId = id; coverReady = false;
    if (!cover) return;
    coverReady = ready; coverVersion++;
    scheduler.request();
  }

  void configure(const DisplayConfig &next) {
    bool changed = config.look != next.look || config.layout != next.layout || config.animations != next.animations || config.reducedMotion != next.reducedMotion || config.autoBrightness != next.autoBrightness ||
        config.manualBrightness != next.manualBrightness || config.followMusic != next.followMusic ||
        config.cpuAlert != next.cpuAlert || config.gpuAlert != next.gpuAlert || config.gpuTempAlert != next.gpuTempAlert || config.memoryAlert != next.memoryAlert || config.sleepEnabled != next.sleepEnabled || config.sleepStart != next.sleepStart || config.sleepEnd != next.sleepEnd;
    config = next;
    if (changed) board.brightnessChanged();
    board.saveConfig(config); if (changed) scheduler.request();
  }

  void invalidatePluginSession() {
    if (!pluginSessionValid) return;
    pluginSessionValid = false;
    plugins.markStale();
    scheduler.request();
  }

  // In the dark the page changes without painting, and the light stays off.
  void openPage(uint8_t page) {
    if (backlightOff) currentPage = page;
    else setPage(page);
  }

  void setLyricsView(bool enabled) {
    if (lyricsView == enabled) return;
    lyricsView = enabled;
    board.saveLyricsView(lyricsView);
  }

  bool stale() const { return lastStatMillis == 0 || millis() - lastStatMillis > staleAfterMs; }

  // The clock of a locked PC lies over the open page, which stays as it is.
  bool clockShown() {
    LocalTime time;
    return clockDue() && board.localTime(time);
  }

 private:
  static constexpr uint32_t kRainBannerMs = 10000, kRainAgainMs = 3600000;
  static constexpr int kRainBannerMinutes = 15;

  // Half a blink. Not faster: three flashes a second are the limit for photosensitive epilepsy.
  static constexpr uint32_t kBlinkMs = 250;

  enum LyricsState : uint8_t { LYRICS_OFF, LYRICS_NONE, LYRICS_READY };

  uint32_t millis() const { return board.millis(); }

  // Everything that the clock of a locked PC needs, except the time.
  bool clockDue() const {
    if (!pcLocked || stale()) return false;
    return !clockAway && !(musicFollow.on() && currentPage == 2);
  }

  static std::string clockText(int hour, int minute) {
    return (hour < 10 ? "0" : "") + std::to_string(hour) + ":" + (minute < 10 ? "0" : "") + std::to_string(minute);
  }

  // Reads the time once, so that no part of the clock is a moment ahead of another. ui.lockClock is the
  // decision for the whole paint.
  void fillClock() {
    static const char *const days[] = {"Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"};
    static const char *const months[] = {"January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"};
    LocalTime time;
    if (!board.localTime(time)) {
      const uint32_t now = millis() / 1000;
      strlcpy(ui.clock, clockText((now / 3600) % 24, (now / 60) % 60).c_str(), sizeof(ui.clock));
      return;
    }
    strlcpy(ui.clock, clockText(time.hour, time.minute).c_str(), sizeof(ui.clock));
    ui.lockClock = clockDue();
    if (!ui.lockClock) return;
    ui.second = (uint8_t)time.second;
    strlcpy(ui.weekday, days[time.weekday], sizeof(ui.weekday));
    strlcpy(ui.date, (std::to_string(time.day) + " " + months[time.month - 1]).c_str(), sizeof(ui.date));
  }

  bool autoBacklightExpired() {
    return bothOlderThan(millis(), lastStatMillis, lastTouchMillis, AUTO_BACKLIGHT_OFF_AFTER_MS);
  }

  bool scheduledSleepActive() {
    if (!config.sleepEnabled) return false;
    LocalTime time; if (!board.localTime(time)) return false;
    int now = time.hour * 60 + time.minute, start = minutesFromText(config.sleepStart), end = minutesFromText(config.sleepEnd);
    if (start < 0 || end < 0 || start == end) return false;
    return start < end ? now >= start && now < end : now >= start || now < end;
  }

  // Every sleep and wake decision goes through here, so an urgent alert counts in all of them.
  bool sleepDue() {
    return scheduledSleepActive() && !alertBanner.wakes(plugins.snapshot().alert, pluginSessionValid && !stale());
  }

  // The picture is finished before the light comes on.
  void setBacklight(bool on) {
    if (on) paintScreen();
    backlightOff = !on;
    board.light(on);
  }

  bool pageHasBanner() { return ui.lockClock || currentPage != 1; }
  bool lyricsViewOpen() { return currentPage == 2 && lyricsView; }  // Perhaps under the clock.
  bool lyricsViewActive() { return lyricsViewOpen() && !clockShown(); }

  // Shows the banner once when rain or snow is close, and at most once an hour. It waits while
  // there is no place for it: in the dark, under the clock, on the plugins page and behind an alert.
  void updateRainBanner() {
    const uint32_t now = millis();
    if (rainShown && now - rainShownAt >= kRainAgainMs) rainShown = false;
    const bool alert = alertBanner.active(plugins.snapshot().alert);
    // An alert takes its place, and it does not come back after that.
    if (rainUp && (now - rainShownAt >= kRainBannerMs || stale() || alert)) { rainUp = false; scheduler.request(); }
    if (rainShown || alert || backlightOff || stale() || currentPage == 1 || !weather.available ||
        weather.rainMinutes < 0 || weather.rainMinutes > kRainBannerMinutes || clockShown()) return;
    rainUp = rainShown = true;
    rainShownAt = now;
    rainAlert = PluginAlert();
    rainAlert.present = true;
    rainAlert.level = weather.snow ? PluginAlertLevel::Snow : PluginAlertLevel::Rain;
    strlcpy(rainAlert.title, rainText(weather.snow, weather.rainMinutes), sizeof(rainAlert.title));
    scheduler.request();
  }

  bool artworkReady() { return coverReady && media.artworkId.length() && media.artworkId == coverId; }

  bool cpuAlertActive() { return !isnan(stats.cpu) && stats.cpu >= config.cpuAlert; }
  bool gpuLoadAlertActive() { return !isnan(stats.gpu) && stats.gpu >= config.gpuAlert; }
  bool gpuTempAlertActive() { return !isnan(stats.gpuTemp) && stats.gpuTemp >= config.gpuTempAlert; }
  bool memAlertActive() { return !isnan(stats.memoryPct) && stats.memoryPct >= config.memoryAlert; }
  // Red first, then the normal tile. Both critical readings share one rhythm.
  bool blinkDarkNow() {
    return (gpuHeat.on() || memoryFull.on()) && !config.reducedMotion && (millis() - criticalSince) / kBlinkMs % 2;
  }

  float liveMediaPosition() {
    // Freeze playback extrapolation at the stale boundary and cap at track duration.
    float livePosition = playback.position(!stale() ? (millis() - media.receivedAt) : staleAfterMs);
    if (!isnan(livePosition) && !isnan(media.duration) && media.duration > 0) livePosition = std::min(livePosition, media.duration);
    return livePosition;
  }

  // Bytes of the current line that are sung, 0 without word times.
  size_t sungAt(float position) {
    const int current = lyrics.select(position).current;
    return lyrics.timed(current) ? lyrics.sung(current, position) : 0;
  }

  // The colour is moving through a word. It stands still with the song, so a pause repaints nothing.
  bool wordFlows() const {
    return ui.wordPart < 1 && ui.screen == Screen::Media && ui.lyricsView && !ui.lockClock && ui.playing &&
           ui.link == Link::Live && !(ui.duration > 0 && ui.position >= ui.duration);
  }

  static const char *pluginEmptyMessage(PluginView view) {
    switch (view) {
      case PluginView::Waiting: return "Waiting for the PC";
      case PluginView::NeedsApp: return "Use the latest Windows app";
      case PluginView::Offline: return "Offline";
      default: return "No plugins installed";
    }
  }

  // Takes the place of the current line while there are no lyrics.
  const char *lyricsMessage() {
    if (lastStatMillis == 0) return "Waiting for the PC";
    if (lyricsState == LYRICS_OFF) return "Enable lyrics in Sources";
    // The app also sends an empty list while it is still searching.
    return millis() - trackChangedAt < LYRICS_SEARCH_MS ? "" : "No synced lyrics";
  }

  // What the track and its position call for right now.
  StageView currentStage() {
    const StageInput input = {media.title.length() > 0, lyricsState != LYRICS_OFF, lyricsState == LYRICS_READY,
                              millis() - trackChangedAt < LYRICS_SEARCH_MS};
    return musicStage(input, lyrics.breakAt(liveMediaPosition()));
  }

  // Pictures belong to a look. After a change the lines are romaji until the PC has sent new ones.
  void matchPictures() {
    static_assert((int)Look::BigType == 0 && (int)Look::Gauges == 1 && (int)Look::Levels == 2, "lyric_pictures.h numbers the looks");
    lyricPictures.use((uint8_t)config.look + 1);
  }

  void addSetting(const char *label, const std::string &value, SettingKind kind = SettingKind::Choice, bool on = false) {
    Setting &row = ui.settings[ui.settingCount++];
    row.label = label; row.kind = kind; row.on = on;
    strlcpy(row.value, value.c_str(), sizeof(row.value));
  }
  void addToggle(const char *label, bool on) { addSetting(label, on ? "On" : "Off", SettingKind::Toggle, on); }

  // The rows match changeSetting().
  void fillSettings(const BoardTexts &texts) {
    if (settingsSection == 0) {
      addSetting("Look", config.look == Look::Gauges ? "Gauges" : config.look == Look::Levels ? "Levels" : "Big type");
      addSetting("Home layout", config.layout == Layout::Performance ? "Performance" : config.layout == Layout::Media ? "Media" : "Balanced");
      addToggle("Animations", config.animations);
      addToggle("Reduced motion", config.reducedMotion);
      addSetting("Brightness", config.autoBrightness ? std::string("Auto") : std::to_string(config.manualBrightness) + "%");
      addToggle("Follow music", config.followMusic);
    } else if (settingsSection == 1) {
      addSetting("CPU alert", std::to_string(config.cpuAlert) + "%");
      addSetting("GPU alert", std::to_string(config.gpuAlert) + "%");
      addSetting("GPU temperature", std::to_string(config.gpuTempAlert) + " \xC2\xB0" "C");
      addSetting("RAM alert", std::to_string(config.memoryAlert) + "%");
      addSetting("Defaults", "Reset");
    } else {
      LocalTime time;
      if (config.sleepEnabled && !board.localTime(time)) addSetting("Scheduled sleep", "Waiting for time");
      else addToggle("Scheduled sleep", config.sleepEnabled);
      addSetting("Sleep start", config.sleepStart);
      addSetting("Sleep end", config.sleepEnd);
      addSetting("Connection", texts.connection, SettingKind::Info);
      addSetting("Firmware", FIRMWARE_VERSION, SettingKind::Info);
      addSetting("Free memory", texts.memory, SettingKind::Info);
    }
  }

  // Collects everything the screen shows. The looks read nothing else.
  void updateUi() {
    ui = UiState();
    BoardTexts texts = {};
    board.texts(texts);
    const bool isStale = stale(), isLive = !isStale;
    ui.look = config.look; ui.layout = config.layout; ui.screen = (Screen)currentPage;
    ui.link = lastStatMillis == 0 ? Link::Waiting : isStale ? Link::Offline : Link::Live;
    ui.usb = mediaOverUsb; ui.offlineSeconds = (millis() - lastStatMillis) / 1000;
    fillClock();
    strlcpy(ui.wifiText, texts.wifi, sizeof(ui.wifiText));
    strlcpy(ui.usbText, texts.usb, sizeof(ui.usbText));
    strlcpy(ui.sender, lastSender.c_str(), sizeof(ui.sender));

    ui.cpu = stats.cpu; ui.cpuTemp = stats.cpuTemp; ui.gpu = stats.gpu; ui.gpuTemp = stats.gpuTemp; ui.memory = stats.memoryPct;
    ui.memoryUsed = stats.memoryUsed; ui.memoryTotal = stats.memoryTotal; ui.vramUsed = stats.gpuMemoryUsed; ui.vramTotal = stats.gpuMemoryTotal;
    ui.down = stats.networkRx; ui.up = stats.networkTx; ui.read = stats.diskRead; ui.write = stats.diskWrite;
    ui.cpuAlert = isLive && cpuAlertActive(); ui.gpuAlert = isLive && gpuLoadAlertActive();
    ui.gpuHot = isLive && gpuTempAlertActive(); ui.memoryAlert = isLive && memAlertActive();
    const bool wasCritical = gpuHeat.on() || memoryFull.on();
    ui.gpuCritical = gpuHeat.update(isLive ? stats.gpuTemp : NAN, config.gpuTempAlert);
    ui.memoryCritical = memoryFull.update(isLive ? stats.memoryPct : NAN, config.memoryAlert);
    if (!wasCritical && (ui.gpuCritical || ui.memoryCritical)) criticalSince = millis();
    ui.blinkDark = blinkDarkNow();

    ui.weather = weather.available; ui.day = weather.isDay; ui.fahrenheit = weather.units == "fahrenheit";
    ui.temperature = weather.temperature; ui.weatherCode = weather.weatherCode; ui.weatherText = weather.description.c_str();
    if (isLive && weather.available) { ui.rainMinutes = weather.rainMinutes; ui.snow = weather.snow; }

    ui.title = media.title.c_str(); ui.artist = media.artist.c_str(); ui.album = media.album.c_str(); ui.source = media.source.c_str();
    ui.playing = media.playing; ui.paused = media.state == "paused";
    ui.position = liveMediaPosition(); ui.duration = media.duration; ui.accent = media.accent;
    ui.cover = artworkReady() ? cover : nullptr; ui.coverVersion = coverVersion;

    ui.lyricsView = lyricsView; ui.lyricsMessage = lyricsState != LYRICS_READY;
    const LyricsSelection lines = lyrics.select(ui.position);
    ui.previousLine = lyrics.text(lines.previous); ui.nextLine = lyrics.text(lines.next);
    ui.currentLine = ui.lyricsMessage ? lyricsMessage() : lyrics.text(lines.current);
    matchPictures();
    ui.previousPicture = lyricPictures.find(lyrics.id(lines.previous), LyricPictures::kNeighbour);
    ui.currentPicture = lyricPictures.find(lyrics.id(lines.current), LyricPictures::kCurrent);
    ui.nextPicture = lyricPictures.find(lyrics.id(lines.next), LyricPictures::kNeighbour);
    // While the lines move on: the one that leaves, and the other size of the two that change places.
    ui.currentSmallPicture = lyricPictures.find(lyrics.id(lines.current), LyricPictures::kNeighbour);
    ui.previousLargePicture = lyricPictures.find(lyrics.id(lines.previous), LyricPictures::kCurrent);
    ui.leavingPicture = lyricPictures.find(lyrics.id(lines.previous - 1), LyricPictures::kNeighbour);
    // Its picture may be gone already. Romaji would not do then.
    ui.leavingLine = lyrics.id(lines.previous - 1) && !ui.leavingPicture ? "" : lyrics.text(lines.previous - 1);
    // A line with a picture keeps one colour.
    ui.timedLine = lyrics.timed(lines.current) && !ui.currentPicture;
    ui.sung = sungAt(ui.position);
    ui.litBefore = lyrics.wordStart(lines.current, ui.position);
    // Without animations or with reduced motion a word changes at once.
    if (ui.timedLine && config.animations && !config.reducedMotion) ui.wordPart = lyrics.wordPart(lines.current, ui.position);
    ui.romaji = media.romaji;
    if (isLive && !config.reducedMotion) for (int i = 0; i < SpectrumBars::kBars; i++) ui.spectrum[i] = spectrum.level(i);
    ui.bars = mediaOverUsb && !config.reducedMotion;
    if (lyricsViewOpen() && !ui.lockClock) {
      const StageView view = currentStage();
      ui.stage = view.stage; ui.dots = view.dots;
    }

    const PluginSnapshot &snapshot = plugins.snapshot();
    ui.page = snapshot.page.present ? &snapshot.page : nullptr;
    ui.pluginMessage = pluginEmptyMessage(plugins.view());
    ui.banner = alertBanner.draw(snapshot.alert, pageHasBanner()) ? &snapshot.alert : nullptr;
    // The clock has the text already.
    if (!ui.banner && rainUp && !ui.lockClock && currentPage != 1) ui.banner = &rainAlert;

    ui.section = settingsSection;
    if (currentPage == 3) fillSettings(texts);
    // Under the clock nothing moves, and the page after it starts at rest.
    motion.apply(ui, millis(), config.animations && !config.reducedMotion && !ui.lockClock);
  }

  // The rows that a paint covers. The other rows stay as they are.
  enum class Part : uint8_t { Whole, Lyrics, Spectrum };

  // Draws the screen in memory and sends the tiles that changed.
  void paintScreen(Part part = Part::Whole) {
    uint32_t startedAt = millis();
    const Stage before = ui.stage;
    const int8_t dotsBefore = ui.dots;
    const size_t sungBefore = ui.sung;
    const float partBefore = ui.wordPart;
    const bool clockBefore = ui.lockClock;
    updateUi();
    // A part cannot show a new stage or dot, a clock that comes or goes, or anything that moves elsewhere.
    if (ui.stage != before || ui.dots != dotsBefore || ui.lockClock != clockBefore || !motion.onlyLines()) part = Part::Whole;
    // The bottom rows alone cannot show words and lines.
    else if (part == Part::Spectrum && (ui.sung != sungBefore || ui.wordPart != partBefore || motion.moving())) part = Part::Lyrics;
    const int top = part == Part::Whole ? 0 : part == Part::Lyrics ? kLyricsTop : spectrumTop(ui);
    const int bottom = part == Part::Whole ? Canvas::kHeight : spectrumBottom(ui);
    board.startPixels();
    uint32_t sent = painter.paint(canvas, [this](Canvas &c) { drawScreen(c, ui); },
      [this](int x, int y, int width, int height, const uint16_t *pixels) { board.pixels(x, y, width, height, pixels); }, top, bottom);
    board.endPixels();
    if (part == Part::Spectrum) { scheduler.recordSpectrum(millis() - startedAt); return; }
    if (part == Part::Lyrics) lastDisplayUpdate = startedAt;  // Also when a step of the spectrum became this.
    inMotion = motion.moving() || wordFlows();
    shownLyric = lyrics.select(ui.position).current;
    scheduler.record(millis() - startedAt, sent == Canvas::kWidth * Canvas::kHeight);
  }

  void redrawNow() {
    scheduler.take();
    lastDisplayUpdate = millis(); paintScreen();
  }
  void setPage(uint8_t page) {
    if (page == currentPage) return;
    currentPage = page; redrawNow();
  }

  static int nextPercentThreshold(int value) { value += 5; return value > 100 ? 50 : value; }
  static std::string addMinutes(const std::string &value, int increment) {
    int minutes = minutesFromText(value); if (minutes < 0) minutes = 0;
    minutes = (minutes + increment + 1440) % 1440;
    int hour = minutes / 60, minute = minutes % 60;
    return (hour < 10 ? "0" : "") + std::to_string(hour) + ":" + (minute < 10 ? "0" : "") + std::to_string(minute);
  }

  bool changeSetting(uint8_t row) {
    if (settingsSection == 0) {
      if (row == 0) config.look = (Look)(((int)config.look + 1) % 3);
      else if (row == 1) config.layout = (Layout)(((int)config.layout + 1) % 3);
      else if (row == 2) config.animations = !config.animations;
      else if (row == 3) config.reducedMotion = !config.reducedMotion;
      else if (row == 4) {
        if (config.autoBrightness) { config.autoBrightness = false; config.manualBrightness = 20; }
        else if (config.manualBrightness < 40) config.manualBrightness = 40;
        else if (config.manualBrightness < 60) config.manualBrightness = 60;
        else if (config.manualBrightness < 80) config.manualBrightness = 80;
        else if (config.manualBrightness < 100) config.manualBrightness = 100;
        else config.autoBrightness = true;
        board.brightnessChanged();
      }
      else config.followMusic = !config.followMusic;
    } else if (settingsSection == 1) {
      if (row == 0) config.cpuAlert = nextPercentThreshold(config.cpuAlert);
      else if (row == 1) config.gpuAlert = nextPercentThreshold(config.gpuAlert);
      else if (row == 2) { config.gpuTempAlert += 5; if (config.gpuTempAlert > 100) config.gpuTempAlert = 50; }
      else if (row == 3) config.memoryAlert = nextPercentThreshold(config.memoryAlert);
      else { config.cpuAlert = 90; config.gpuAlert = 90; config.gpuTempAlert = 75; config.memoryAlert = 90; }
    } else {
      if (row == 0) config.sleepEnabled = !config.sleepEnabled;
      else if (row == 1) config.sleepStart = addMinutes(config.sleepStart, 30);
      else if (row == 2) config.sleepEnd = addMinutes(config.sleepEnd, 30);
      else return false;
    }
    return true;
  }

  // Lines that cannot be used are skipped; they never reject the packet.
  template <typename AddLines>
  void applyLyrics(bool lyricsOn, AddLines addLines) {
    const LyricsState before = lyricsState;
    lyrics.clear();
    if (!lyricsOn) { lyricsState = LYRICS_OFF; return; }
    addLines(lyrics);
    lyricsState = lyrics.count() ? LYRICS_READY : LYRICS_NONE;
    // A restarted app searches again for the same track.
    if (lyricsState == LYRICS_NONE && before != LYRICS_NONE) trackChangedAt = millis();
  }

  Board &board;
  const uint32_t staleAfterMs;
  PlaybackClock playback;
  LyricsState lyricsState = LYRICS_OFF;
  uint32_t trackChangedAt = 0;
  LyricsWindow lyrics;
  LyricPictures lyricPictures;
  SpectrumBars spectrum;
  MusicFollow musicFollow;
  PluginAlert rainAlert{};     // The banner about rain or snow,
  uint32_t rainShownAt = 0;    // which came at this moment.
  bool rainUp = false, rainShown = false;  // rainShown: less than an hour ago.
  bool pcLocked = false;       // Said by the last message.
  bool clockAway = false;      // A tap keeps the clock away, and
  uint32_t clockAwayAt = 0;    // this was the last one.
  bool pluginSessionValid = false;
  bool coverReady = false;
  uint32_t coverVersion = 0;
  uint32_t lastStatMillis = 0;
  uint32_t lastTick = 0, lastDisplayUpdate = 0, lastTouchMillis = 0;
  uint32_t lastSpectrumStep = 0, lastSpectrumFade = 0;
  Canvas canvas;
  TilePainter painter;
  Motion motion;
  CriticalLevel gpuHeat{10, 3, 1000}, memoryFull{5, 2, 98};
  uint32_t criticalSince = 0;  // When the first of them began.
  bool inMotion = false;  // Something above the spectrum has not reached its place yet.
  int8_t shownLyric = -1;
};
