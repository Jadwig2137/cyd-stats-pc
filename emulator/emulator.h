#pragma once

#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#include <algorithm>
#include <memory>
#include <string>

#include "display.h"
#include "scenes.h"

// The board in memory: it plays the part of the hardware and of the PC for Display.
// Nothing here knows the browser. Keep it in static storage or on the heap, because it
// holds the whole picture.
class Emulator : public Board {
 public:
  Emulator() { start(Scene::Music); }

  // From its beginning. The display's settings stay, the sliders go back. Only a schedule that
  // keeps the display dark is switched off, because nothing else on the page could wake it.
  void start(Scene scene) {
    const SceneData &data = kScenes[(int)scene];
    View view;
    view.scene = scene;
    if (display_) {
      view.config = display_->config;
      if (asleep()) view.config.sleepEnabled = false;
    }
    view.at = data.songAt;
    view.playing = data.playing;
    const uint32_t lead = data.music && !data.playing ? 1000 : 0;  // The display has to hear music before it can pause.
    show(view, lead);
    if (!asleep()) return;
    // It was lit until now, but the schedule includes the time at which a scene starts.
    view.config.sleepEnabled = false;
    show(view, lead);
  }

  // Real time that passed. After a pause of the tab the scene goes on where it was.
  void advance(uint32_t ms) {
    target_ += std::min(ms, (uint32_t)100);
    while (!reached(target_)) pass();
  }

  void tap(int x, int y) {
    const Point point = {x, y};
    pass(&point);
  }

  void setLook(Look look) {
    DisplayConfig next = display_->config;
    next.look = look;
    display_->configure(next);
  }

  // Holds the value until another scene starts. No data arrives in Off.
  void setSlider(Slider slider, float value) {
    if (scene_ != Scene::Off) sliders_[(int)slider] = value > 0 ? std::min(value, 100.0f) : 0;
  }
  float slider(Slider slider) const {
    if (!isnan(sliders_[(int)slider])) return sliders_[(int)slider];
    return slider == Slider::Cpu ? data().cpu : slider == Slider::Gpu ? data().gpu : data().temperature;
  }

  Scene scene() const { return scene_; }
  Display &display() { return *display_; }
  bool dark() const { return display_->backlightOff; }
  // Dark because of its schedule, so a tap does not wake it.
  bool asleep() const {
    const DisplayConfig &config = display_->config;
    const int now = minuteOfDay(), from = minutesFromText(config.sleepStart), to = minutesFromText(config.sleepEnd);
    return dark() && config.sleepEnabled && (from < to ? now >= from && now < to : from > to && (now >= from || now < to));
  }
  // 0.45 at 20% up to 1 at 100% and Auto.
  float brightness() const {
    const DisplayConfig &config = display_->config;
    return config.autoBrightness ? 1 : 0.45f + (config.manualBrightness - 20) * 0.55f / 80;
  }
  const uint16_t *panel() const { return panel_; }  // 320 x 240, RGB565.

  // The current view as text, without the #.
  std::string link() const {
    static const DisplayConfig usual;
    const DisplayConfig &config = display_->config;
    std::string out = std::string("scene=") + data().name;
    const auto add = [&out](const char *name, const std::string &value) { out += std::string("&") + name + "=" + value; };
    const auto addNumber = [&add](const char *name, int value, int start) { if (value != start) add(name, std::to_string(value)); };
    add("t", std::to_string(std::min(sceneMs() / 1000, (uint32_t)kLastSecond)));
    add("page", kPages[display_->currentPage]);
    addNumber("section", display_->settingsSection, 0);
    if (!display_->lyricsView) add("view", "buttons");
    if (config.look != usual.look) add("look", kLooks[(int)config.look]);
    if (config.layout != usual.layout) add("layout", kLayouts[(int)config.layout]);
    if (!config.animations) add("animations", "0");
    if (config.reducedMotion) add("reduced", "1");
    if (!config.autoBrightness) add("brightness", std::to_string(config.manualBrightness));
    if (!config.followMusic) add("follow", "0");
    addNumber("cpu-alert", config.cpuAlert, usual.cpuAlert);
    addNumber("gpu-alert", config.gpuAlert, usual.gpuAlert);
    addNumber("temp-alert", config.gpuTempAlert, usual.gpuTempAlert);
    addNumber("memory-alert", config.memoryAlert, usual.memoryAlert);
    if (config.sleepEnabled) add("sleep", "1");
    if (config.sleepStart != usual.sleepStart) add("sleep-from", config.sleepStart);
    if (config.sleepEnd != usual.sleepEnd) add("sleep-to", config.sleepEnd);
    for (int i = 0; i < kSliders; i++) {
      if (isnan(sliders_[i])) continue;
      char value[16];
      snprintf(value, sizeof(value), "%g", sliders_[i]);
      add(kSliderNames[i], value);
    }
    if (data().music) {
      addNumber("song", song_ + 1, 1);
      addNumber("at", std::min((int)(songMs() / 1000), kSongs[song_].seconds - 1), data().songAt);
      if (playing_ != data().playing) add("playing", playing_ ? "1" : "0");
    }
    const PluginAlert &alert = display_->plugins.snapshot().alert;
    if (alert.present && !display_->alertBanner.active(alert)) add("alert", "hidden");
    // The data is too old for a lit display, so a tap has woken it. The light needs a moment to go off.
    if (scene_ == Scene::Off && !dark() && sceneMs() > AUTO_BACKLIGHT_OFF_AFTER_MS - kOffAgeMs + 100) add("awake", "1");
    // A tap has put the clock of the locked PC away. In the dark that makes no difference.
    if (scene_ == Scene::Locked && !dark() && !display_->clockShown()) add("clock", "hidden");
    return out;
  }

  // Starts a little before the saved moment, so that the display gets there by itself, and
  // opens the saved page last. Otherwise following the music would take it away.
  void open(const char *link) {
    const View view = read(link ? link : "");
    show(view, kLeadMs);
    if (view.hidden && display_->ui.banner) display_->alertBanner.tap();
    if (view.awake && view.scene == Scene::Off && dark()) display_->touch(0, 0);
    if (view.clockHidden && view.scene == Scene::Locked) display_->touch(0, 0);
    display_->settingsSection = view.section;
    if (view.page >= 0) display_->openPage(view.page);
    display_->scheduler.request();
    runTo(now_ + 100);
    target_ = now_;
  }

  // Board
  uint32_t millis() override { return now_; }
  bool localTime(LocalTime &out) override {
    const time_t moment = kFirstDay + kClockStart * 60 + sceneMs() / 1000;
    const tm &parts = *gmtime(&moment);
    out = {parts.tm_hour, parts.tm_min, parts.tm_sec, parts.tm_wday, parts.tm_mday, parts.tm_mon + 1};
    return true;
  }
  void startPixels() override {}
  // The clock runs ahead by the time that the board needs for sending them.
  void pixels(int x, int y, int width, int height, const uint16_t *rows) override {
    for (int j = 0; j < height; j++) memcpy(&panel_[(y + j) * Canvas::kWidth + x], rows + j * Canvas::kWidth, width * sizeof(uint16_t));
    const uint32_t screen = Canvas::kWidth * Canvas::kHeight;
    sending_ += width * height * kScreenMs;
    now_ += sending_ / screen;
    sending_ %= screen;
  }
  void endPixels() override {}
  void light(bool) override {}
  void brightnessChanged() override {}
  void saveConfig(const DisplayConfig &) override {}
  void saveLyricsView(bool) override {}
  void mediaCommand(const char *action) override {
    if (!data().music) return;
    if (!strcmp(action, "play_pause")) play(!playing_, songMs());
    else {
      const bool again = !strcmp(action, "previous") && songMs() > 3000;
      if (!again) song_ = (song_ + 1) % kSongCount;  // With two songs, the previous one is the next one.
      play(playing_, 0);
    }
  }
  void texts(BoardTexts &out) override {
    strcpy(out.wifi, "Wi-Fi: off");
    strcpy(out.usb, "USB: connected");
    strcpy(out.connection, "USB");
    strcpy(out.memory, "126 KB, OTA off");
  }
  void painted() override {}

 private:
  static const uint32_t kPassMs = 5, kPacketMs = 1000, kLevelsMs = 33;
  static const uint32_t kScreenMs = 31;         // Sending a whole screen, from DESIGN.md.
  static const uint32_t kStaleMs = 5000;
  static const uint32_t kSceneStartMs = 60000;  // The scene's time 0 on the clock of the board.
  static const uint32_t kOffAgeMs = 20000;      // How old the last data is when Off starts.
  static const uint32_t kLeadMs = 12000;        // Longer than the display searches for lyrics.
  static const time_t kFirstDay = 1798416000;   // Every scene starts on Monday, 28 December 2026.
  static const int kLastSecond = 3600;
  static const int kSliders = 3;
  static constexpr const char *kPages[] = {"home", "plugins", "media", "settings"};
  static constexpr const char *kLooks[] = {"big-type", "gauges", "levels"};
  static constexpr const char *kLayouts[] = {"balanced", "performance", "media"};
  static constexpr const char *kSliderNames[] = {"cpu", "gpu", "temp"};

  struct Point { int x, y; };

  // What a link holds. The values here are those of a page without a link.
  struct View {
    Scene scene = Scene::Music;
    DisplayConfig config;
    int seconds = 0, page = -1, section = 0;  // Page -1: the one that the scene opens.
    bool lyricsView = true, hidden = false, awake = false, clockHidden = false;
    float sliders[kSliders] = {NAN, NAN, NAN};
    int song = 0, at = 0;
    bool playing = true;
  };

  const SceneData &data() const { return kScenes[(int)scene_]; }
  bool reached(uint32_t moment) const { return (int32_t)(now_ - moment) >= 0; }
  uint32_t sceneMs() const { return now_ < kSceneStartMs ? 0 : now_ - kSceneStartMs; }
  int minuteOfDay() const { return (int)((kClockStart + sceneMs() / 60000) % 1440); }
  uint32_t songMs() const { return playing_ ? songFrom_ + (now_ - songSince_) : songFrom_; }

  void play(bool playing, uint32_t from) {
    playing_ = playing;
    songFrom_ = from;
    songSince_ = now_;
    packetDue_ = true;  // The app reports such a change at once.
  }

  // Runs up to the moment that is described by view, starting at most lead ms earlier.
  void show(const View &view, uint32_t lead) {
    const uint32_t moment = kSceneStartMs + view.seconds * 1000;
    scene_ = view.scene;
    display_.reset(new Display(*this, kStaleMs));
    display_->config = view.config;
    display_->lyricsView = view.lyricsView;
    display_->cover = cover_;
    std::fill(sliders_, sliders_ + kSliders, NAN);
    for (int i = 0; i < kSliders; i++) if (!isnan(view.sliders[i])) setSlider((Slider)i, view.sliders[i]);

    // A second is enough for the banner and for a song with lyrics.
    const bool searches = data().music && !kSongs[view.song].lineCount;
    lead = std::min(lead, searches ? kLeadMs : 1000);
    if (data().music) lead = std::min(lead, (uint32_t)view.at * 1000);
    // The first picture takes kScreenMs, so the last data of Off is exactly kOffAgeMs old.
    now_ = scene_ == Scene::Off ? kSceneStartMs - kOffAgeMs - kScreenMs : moment - lead;
    song_ = view.song;
    play(data().music, view.at * 1000 - (data().music ? lead : 0));
    nextPacket_ = nextLevels_ = now_;
    display_->begin();
    if (scene_ == Scene::Off) {
      sendPacket();
      sendPlugins();
      now_ = moment - lead;
    }
    runTo(moment);
    if (data().music && !view.playing) {
      play(false, view.at * 1000);
      pass();
    }
    // These scenes show the music also when the display does not follow it by itself.
    if (data().music) display_->openPage((uint8_t)Screen::Media);
    target_ = now_;
  }

  // The last pass starts at the moment or later.
  void runTo(uint32_t moment) {
    while (!reached(moment)) pass();
    pass();
  }

  // One pass of the board's loop.
  void pass(const Point *tapped = nullptr) {
    if (scene_ != Scene::Off) receive();
    display_->expire();
    display_->followMusic();
    if (tapped) display_->touch(tapped->x, tapped->y);
    display_->step();
    now_ += kPassMs;
  }

  // What the PC sends.
  void receive() {
    const uint32_t length = kSongs[song_].seconds * 1000;
    if (playing_ && songMs() >= length) {
      song_ = (song_ + 1) % kSongCount;
      play(true, songMs() - length);
    }
    const bool regular = reached(nextPacket_);
    if (regular) nextPacket_ += kPacketMs;
    if (regular || packetDue_) sendPacket();
    if (display_->plugins.syncNeeded()) sendPlugins();
    if (playing_ && reached(nextLevels_)) {
      nextLevels_ += ((now_ - nextLevels_) / kLevelsMs + 1) * kLevelsMs;
      uint8_t levels[SpectrumBars::kBars];
      soundLevels(kSongs[song_], songMs() / 1000.0f, levels);
      display_->receiveSpectrum(levels);
    }
  }

  // A slider that was moved is exact, everything else varies a little.
  float reading(Slider slider) const {
    const int i = (int)slider;
    if (!isnan(sliders_[i])) return sliders_[i];
    return std::max(0.0f, std::min(100.0f, this->slider(slider) + wobble(sceneMs() / 1000, i)));
  }

  void sendPacket() {
    packetDue_ = false;
    const uint32_t second = sceneMs() / 1000;
    const auto bytesPerSecond = [second](float megabytes, int kind) { return megabytes * 1048576 * (1 + wobble(second, kind) / 6); };
    Packet packet;
    packet.overUsb = true;
    packet.sender = "Example PC";
    packet.locked = scene_ == Scene::Locked;
    packet.weather = sceneWeather();
    if (scene_ == Scene::Locked) packet.weather.rainMinutes = 25;  // The clock of the locked PC announces rain.
    Telemetry &stats = packet.stats;
    stats.cpu = reading(Slider::Cpu);
    stats.cpuTemp = 38 + stats.cpu * 0.35f;
    stats.gpu = reading(Slider::Gpu);
    stats.gpuTemp = reading(Slider::Temperature);
    stats.memoryPct = data().memory + wobble(second, 3) / 5;
    stats.memoryTotal = kMemoryBytes;
    stats.memoryUsed = (uint64_t)((float)(kMemoryBytes / 100) * stats.memoryPct);
    stats.gpuMemoryTotal = kVideoMemoryBytes;
    stats.gpuMemoryUsed = (uint64_t)((float)(kVideoMemoryBytes / 100) * (data().videoMemory + wobble(second, 4) / 5));
    stats.networkRx = bytesPerSecond(data().down, 5);
    stats.networkTx = bytesPerSecond(data().up, 6);
    stats.diskRead = bytesPerSecond(data().read, 7);
    stats.diskWrite = bytesPerSecond(data().write, 8);
    stats.uptime = second;

    const Song &song = kSongs[song_];
    packet.media.state = "none";
    if (data().music) {
      packet.media.title = song.title;
      packet.media.artist = kArtist;
      packet.media.album = song.album;
      packet.media.source = kPlayer;
      packet.media.state = playing_ ? "playing" : "paused";
      packet.media.artworkId = song.coverId;
      packet.media.follows = true;
      packet.media.duration = song.seconds;
      packet.media.accent = song.accent;
      packet.position = songMs() / 1000.0f;
    }
    // Lyrics are switched on. The app sends the lines around the position, starting one before the current one.
    display_->receive(packet, true, [&](LyricsWindow &window) {
      if (!data().music) return;
      int next = 0;
      while (next < song.lineCount && song.lines[next].at <= packet.position) next++;
      for (int i = std::max(0, next - 2); i < song.lineCount; i++) {
        const SongLine &line = song.lines[i];
        char words[LyricsWindow::kMaxWords * 12];
        const float gap = i + 1 < song.lineCount ? song.lines[i + 1].at - line.at : 4;
        if (!window.add(line.at, line.text, 0, wordTimes(line.text, gap, words, sizeof(words)))) break;
      }
    });
    if (data().music && display_->coverId != song.coverId) {
      if (coverSong_ != song_) paintCover(song_, cover_);
      coverSong_ = song_;
      display_->coverArrived(song.coverId, true);
    }
  }

  void sendPlugins() { display_->receivePlugin(data().plugins, strlen(data().plugins), true); }

  // The number at the start of a text. What follows it does not count, because chat apps
  // add a full stop. False when there is none or when it is outside the limits.
  static bool number(const std::string &text, float least, float most, float &out) {
    char *end;
    const double value = strtod(text.c_str(), &end);
    if (end == text.c_str() || !(value >= least && value <= most)) return false;
    out = (float)value;
    return true;
  }
  static void whole(const std::string &text, int least, int most, int &out) {
    float value;
    if (number(text, least, most, value)) out = (int)value;
  }
  static void alertLimit(const std::string &text, int &out) {
    float value;
    if (number(text, 50, 100, value) && fmodf(value, 5) == 0) out = (int)value;
  }
  static void yesNo(const std::string &text, bool &out) {
    if (text[0] == '0' || text[0] == '1') out = text[0] == '1';
  }
  static void timeOfDay(const std::string &text, std::string &out) {
    const std::string time = text.substr(0, 5);
    for (size_t i = 0; i < time.size(); i++) if (i != 2 && !(time[i] >= '0' && time[i] <= '9')) return;
    if (minutesFromText(time) >= 0) out = time;
  }
  // The word at the start of a text, again without a full stop.
  static std::string word(const std::string &text) {
    size_t length = 0;
    while ((text[length] >= 'a' && text[length] <= 'z') || text[length] == '-') length++;
    return text.substr(0, length);
  }
  // The place of that word in a list. Another word changes nothing.
  template <typename Choice, int Count>
  static void choose(const std::string &text, const char *const (&words)[Count], Choice &out) {
    for (int i = 0; i < Count; i++) if (word(text) == words[i]) out = (Choice)i;
  }

  // Names that are not known and values that are not possible are ignored.
  static View read(const std::string &link) {
    View view;
    int at = -1, playing = -1;
    for (size_t start = 0; start < link.size();) {
      const size_t end = std::min(link.find('&', start), link.size());
      const std::string part = link.substr(start, end - start);
      start = end + 1;
      if (link.compare(end, 5, "&amp;") == 0) start = end + 5;
      const size_t equals = part.find('=');
      if (equals != std::string::npos) readPart(view, at, playing, part.substr(0, equals), part.substr(equals + 1));
    }
    // What these mean depends on the scene and the song.
    const SceneData &data = kScenes[(int)view.scene];
    view.at = at >= 0 && at < kSongs[view.song].seconds ? at : data.songAt;
    view.playing = playing >= 0 ? playing : data.playing;
    return view;
  }

  static void readPart(View &view, int &at, int &playing, const std::string &name, const std::string &value) {
    DisplayConfig &config = view.config;
    if (name == "scene") {
      for (int i = 0; i < kSceneCount; i++) if (word(value) == kScenes[i].name) view.scene = (Scene)i;
    }
    else if (name == "t") whole(value, 0, kLastSecond, view.seconds);
    else if (name == "page") choose(value, kPages, view.page);
    else if (name == "section") whole(value, 0, 2, view.section);
    else if (name == "view") view.lyricsView = word(value) != "buttons";
    else if (name == "look") choose(value, kLooks, config.look);
    else if (name == "layout") choose(value, kLayouts, config.layout);
    else if (name == "animations") yesNo(value, config.animations);
    else if (name == "reduced") yesNo(value, config.reducedMotion);
    else if (name == "brightness") {
      int percent = 0;
      whole(value, 20, 100, percent);
      if (percent) {
        config.autoBrightness = false;
        config.manualBrightness = (uint8_t)percent;
      }
    }
    else if (name == "follow") yesNo(value, config.followMusic);
    else if (name == "cpu-alert") alertLimit(value, config.cpuAlert);
    else if (name == "gpu-alert") alertLimit(value, config.gpuAlert);
    else if (name == "temp-alert") alertLimit(value, config.gpuTempAlert);
    else if (name == "memory-alert") alertLimit(value, config.memoryAlert);
    else if (name == "sleep") yesNo(value, config.sleepEnabled);
    else if (name == "sleep-from") timeOfDay(value, config.sleepStart);
    else if (name == "sleep-to") timeOfDay(value, config.sleepEnd);
    else if (name == "song") {
      int song = 1;
      whole(value, 1, kSongCount, song);
      view.song = song - 1;
    }
    else if (name == "at") whole(value, 0, kLastSecond, at);
    else if (name == "playing") whole(value, 0, 1, playing);
    else if (name == "alert") view.hidden = word(value) == "hidden";
    else if (name == "awake") yesNo(value, view.awake);
    else if (name == "clock") view.clockHidden = word(value) == "hidden";
    else {
      for (int i = 0; i < kSliders; i++) if (name == kSliderNames[i]) number(value, 0, 100, view.sliders[i]);
    }
  }

  std::unique_ptr<Display> display_;
  Scene scene_ = Scene::Music;
  float sliders_[kSliders] = {NAN, NAN, NAN};  // NAN: not moved.
  uint32_t now_ = 0;      // The clock of the board.
  uint32_t target_ = 0;   // Where it should be. A paint runs ahead of it.
  uint32_t sending_ = 0;  // The part of a millisecond that sent pixels still have to add, in 1/76800.
  uint32_t nextPacket_ = 0, nextLevels_ = 0;
  bool packetDue_ = false;
  int song_ = 0;
  bool playing_ = false;
  uint32_t songFrom_ = 0, songSince_ = 0;  // Its position in ms, and since when it plays from there.
  int coverSong_ = -1;  // Whose cover is painted below.
  uint16_t cover_[UiState::kCoverSize * UiState::kCoverSize] = {};
  uint16_t panel_[Canvas::kWidth * Canvas::kHeight] = {};
};
