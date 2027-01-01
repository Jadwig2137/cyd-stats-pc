#include <stdio.h>
#include <stdlib.h>

#include <functional>
#include <string>
#include <utility>
#include <vector>

#include "display.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

typedef std::vector<uint16_t> Panel;
static const Look looks[] = {Look::BigType, Look::Gauges, Look::Levels};
static const uint32_t kNearOverflow = UINT32_MAX - 8000;

struct FakeBoard : Board {
  uint32_t now = 1000;
  int hour = 14, minute = 32, second = 20, weekday = 1, day = 28, month = 12;
  bool timeKnown = true;
  bool timeComes = false;  // It arrives in the middle of every paint: unknown when a paint first asks, then known.
  bool asked = true;
  Panel panel = Panel(320 * 240, 0xF81F);
  std::string log;  // "p" for each paint, "+" and "-" for the light, in order.
  std::string command;
  int saves = 0, viewSaves = 0, brightness = 0, polls = 0;
  DisplayConfig saved;
  bool savedView = false;
  std::vector<uint32_t> paintedAt;
  int firstRow = 240;    // The highest row that got pixels.
  uint32_t paintMs = 0;  // How long sending a picture takes.
  uint32_t textsMs = 0;  // How long collecting its texts takes.

  uint32_t millis() override { return now; }
  bool localTime(LocalTime &out) override {
    const bool first = !asked;
    asked = true;
    if (!timeKnown || (timeComes && first)) return false;
    out = {hour, minute, second, weekday, day, month};
    return true;
  }
  void startPixels() override {
    log += 'p';
    paintedAt.push_back(now);
  }
  void pixels(int x, int y, int width, int height, const uint16_t *rows) override {
    CHECK(x >= 0 && y >= 0 && x + width <= 320 && y + height <= 240);
    for (int j = 0; j < height; j++) memcpy(&panel[(y + j) * 320 + x], rows + j * Canvas::kWidth, width * 2);
    if (y < firstRow) firstRow = y;
  }
  void endPixels() override { now += paintMs; }
  void light(bool on) override { log += on ? '+' : '-'; }
  void brightnessChanged() override { brightness++; }
  void saveConfig(const DisplayConfig &config) override {
    saves++;
    saved = config;
  }
  void saveLyricsView(bool enabled) override {
    viewSaves++;
    savedView = enabled;
  }
  void mediaCommand(const char *action) override { command = action; }
  void texts(BoardTexts &out) override {
    strcpy(out.wifi, "Wi-Fi: 192.168.1.20");
    strcpy(out.usb, "USB: connected");
    strcpy(out.connection, "192.168.1.20, -58 dBm");
    strcpy(out.memory, "214 KB, OTA off");
    now += textsMs;
    asked = false;
  }
  void painted() override { polls++; }
  int paints() const { return (int)paintedAt.size(); }
};

struct Rig {
  FakeBoard board;
  Display d{board, 5000};
  Packet packet;
  std::vector<std::pair<float, std::string>> lines;
  std::vector<uint32_t> ids;  // The pictures of the lines, 0 or missing = none.
  std::vector<std::string> words;  // Their word times, missing = none.
  bool lyricsOn = false;
  bool connected = true;  // Sends packet every second.
  uint32_t lastPacket = 0;
  int stepPaints = 0, touchPaints = 0;

  explicit Rig(uint32_t start = 1000) {
    board.now = start;
    packet.stats.cpu = 34;
    packet.stats.gpu = 60;
    packet.stats.gpuTemp = 60;
    packet.stats.memoryPct = 58;
    packet.media.state = "none";
    packet.overUsb = true;
    packet.sender = "USB";
    d.begin();
  }

  void send() {
    sent_ = true;
    lastPacket = board.now;
    d.receive(packet, lyricsOn, [&](LyricsWindow &window) {
      for (size_t i = 0; i < lines.size(); i++) window.add(lines[i].first, lines[i].second.c_str(), i < ids.size() ? ids[i] : 0, i < words.size() ? words[i].c_str() : nullptr);
    });
  }
  // One pass of the loop with 5 ms after it.
  void pass(const std::function<void()> &touch = nullptr) {
    if (connected && (!sent_ || board.now - lastPacket >= 1000)) send();
    d.expire();
    d.followMusic();
    if (touch) touch();
    const int before = board.paints();
    d.step();
    stepPaints += board.paints() - before;
    board.now += 5;
  }
  void run(uint32_t ms) {
    for (uint32_t i = 0; i < ms / 5; i++) pass();
  }
  // Runs until ms after the last packet, without another one.
  void silentFor(uint32_t ms) {
    connected = false;
    while (board.now - lastPacket < ms) pass();
  }
  void tap(int x, int y) {
    pass([&] {
      const int before = board.paints();
      d.touch(x, y);
      touchPaints = board.paints() - before;
    });
  }

  // The tap points of looks_test.cpp.
  bool levels() const { return d.ui.look == Look::Levels; }
  void tapTab(int i) { levels() ? tap(20, 53 + i * 46) : tap(40 + i * 80, 222); }
  void tapSection(int i) { tap(levels() ? 93 + i * 91 : d.ui.look == Look::Gauges ? 59 + i * 101 : 30 + i * 78, 18); }
  void tapRow(int row) {
    const bool gauges = d.ui.look == Look::Gauges, five = d.ui.settingCount == 5;
    const int top = levels() ? 38 : gauges ? 40 : 35;
    const int height = five ? (levels() ? 40 : gauges ? 32 : 33) : (levels() ? 33 : gauges ? 26 : 28);
    tap(200, top + height / 2 + row * height);
  }
  void tapTrack() { tap(200, 60); }

  void setLook(Look look) {
    DisplayConfig next = d.config;
    next.look = look;
    d.configure(next);
    run(100);
    CHECK(d.ui.look == look);
  }
  void setClock(int hour, int minute) {
    board.hour = hour;
    board.minute = minute;
    run(50);
  }
  void playMusic(const char *title = "Paper Boats") {
    packet.media.title = title;
    packet.media.artist = "The Examples";
    packet.media.state = "playing";
    packet.media.follows = true;
    packet.media.duration = 240;
    packet.position = 10;
  }
  bool plugin(const std::string &body, bool matchingSender = true) { return d.receivePlugin(body.data(), body.size(), matchingSender); }
  bool dark() const { return d.backlightOff; }
  bool logEnds(const std::string &end) const {
    return board.log.size() >= end.size() && !board.log.compare(board.log.size() - end.size(), end.size(), end);
  }

 private:
  bool sent_ = false;
};

static const char *const kPage = R"({"version":2,"page":{"id":"test","title":"Test","position":1,"count":1,"rows":[{"type":"text","text":"Text"}]},"alert":null})";

static std::string alertBody(unsigned id, const char *level, bool wake) {
  char text[200];
  snprintf(text, sizeof(text), R"({"version":2,"page":null,"alert":{"id":"%032x","slot":3,"level":"%s","title":"Title","wake":%s}})", id, level, wake ? "true" : "false");
  return text;
}

// What the panel must show for this state, drawn from nothing.
static Panel whole(const UiState &s) {
  static Canvas canvas;
  TilePainter painter;
  Panel panel(320 * 240, 0);
  painter.paint(canvas, [&](Canvas &c) { drawScreen(c, s); },
    [&](int x, int y, int width, int height, const uint16_t *pixels) {
      for (int j = 0; j < height; j++) memcpy(&panel[(y + j) * 320 + x], pixels + j * Canvas::kWidth, width * 2);
    });
  return panel;
}

static void firstPictureBeforeLight() {
  Rig r;
  CHECK(r.board.log == "p+" && !r.dark());
  for (uint16_t pixel : r.board.panel) CHECK(pixel != 0xF81F);
}

static void waitingLiveOffline() {
  Rig r;
  r.connected = false;
  r.run(1500);
  CHECK(r.d.ui.link == Link::Waiting && r.d.stale());
  r.playMusic();
  r.packet.stats.gpuTemp = 95;
  r.connected = true;
  r.run(200);
  CHECK(r.d.ui.link == Link::Live && r.d.ui.gpuHot && !r.d.ui.cpuAlert);
  r.silentFor(5000);
  CHECK(!r.d.stale());
  r.pass();  // Exactly 5000 ms after the packet.
  CHECK(r.d.ui.link == Link::Live && r.d.ui.gpuHot);
  r.silentFor(5100);
  CHECK(r.d.stale() && r.d.ui.link == Link::Offline && !r.d.ui.gpuHot && r.d.ui.gpuTemp == 95);
  const float stopped = r.d.ui.position;
  CHECK(fabsf(stopped - 15) < 0.01f);
  const int paints = r.board.paints();
  r.run(3000);
  CHECK(r.board.paints() > paints && r.d.ui.position == stopped && r.d.ui.offlineSeconds >= 7);

  {  // The alert flags stay on, also while the tile blinks, and end with the live data.
    Rig hot;
    hot.packet.stats.cpu = hot.packet.stats.gpu = hot.packet.stats.gpuTemp = hot.packet.stats.memoryPct = 95;
    hot.packet.stats.cpuTemp = 61;
    hot.run(1500);
    for (int i = 0; i < 600; i++) {
      hot.pass();
      CHECK(hot.d.ui.cpuAlert && hot.d.ui.gpuAlert && hot.d.ui.gpuHot && hot.d.ui.memoryAlert);
    }
    hot.silentFor(5100);
    CHECK(!hot.d.ui.cpuAlert && !hot.d.ui.gpuAlert && !hot.d.ui.gpuHot && !hot.d.ui.memoryAlert);
    CHECK(hot.d.ui.cpu == 95 && hot.d.ui.cpuTemp == 61 && hot.d.ui.gpu == 95 && hot.d.ui.memory == 95);
  }

  // The position right after a second packet. from: its position, passed: the time since the first one at 100 s.
  const auto positionAfter = [](const char *title, const char *artist, float from, uint32_t passed) {
    Rig song;
    song.playMusic("First Song");
    song.packet.position = 100;
    song.connected = false;
    song.send();
    song.silentFor(passed);
    song.packet.media.title = title;
    song.packet.media.artist = artist;
    song.packet.position = from;
    song.send();
    song.run(100);
    return song.d.ui.position;
  };
  const auto near = [](float position, float expected) { return position >= expected && position < expected + 0.15f; };
  // A late packet of the same song does not move the position back,
  CHECK(near(positionAfter("First Song", "The Examples", 100.5f, 900), 100.9f));
  // but another song and the first packet after a silence count at once.
  CHECK(near(positionAfter("Second Song", "The Examples", 100.5f, 900), 100.5f));
  CHECK(near(positionAfter("First Song", "Another Band", 100.5f, 900), 100.5f));
  CHECK(near(positionAfter("Second Song", "The Examples", 2, 900), 2));
  CHECK(near(positionAfter("First Song", "The Examples", 104.8f, 5200), 104.8f));
}

static void darkAndWake(uint32_t start = 1000) {
  Rig r(start);
  r.run(1000);
  r.tapTab(3);
  CHECK(r.d.currentPage == 3);
  r.connected = false;
  r.send();  // The last packet comes after the last tap.
  r.silentFor(29900);
  CHECK(!r.dark());
  r.silentFor(30100);
  CHECK(r.dark() && r.logEnds("-"));

  const uint32_t tapped = r.board.now;
  r.tapRow(2);
  CHECK(!r.dark() && r.logEnds("-p+"));
  CHECK(r.d.currentPage == 3 && r.d.config.animations && r.board.saves == 0);
  r.run(29900 - (r.board.now - tapped));
  CHECK(!r.dark());
  r.run(200);
  CHECK(r.dark());
  r.tapTab(0);
  CHECK(!r.dark() && r.d.currentPage == 3);

  r.run(30100);
  CHECK(r.dark());
  const std::string before = r.board.log;
  r.run(2000);
  CHECK(r.board.log == before);  // Nothing is painted in the dark.
  r.send();
  CHECK(!r.dark() && r.board.log == before + "p+");
}

static void tabsInEveryLook() {
  for (Look look : looks) {
    Rig r;
    r.setLook(look);
    for (int page : {1, 2, 3, 0}) {
      r.tapTab(page);
      CHECK(r.d.currentPage == page && r.touchPaints == 1 && r.d.ui.screen == (Screen)page);
    }
    r.tapTab(0);  // Already there.
    CHECK(r.d.currentPage == 0 && r.touchPaints == 0);
  }
  // The repaint of a tap answers a waiting request and starts the pause before the next one.
  Rig r;
  r.d.config.animations = false;
  r.connected = false;
  r.send();
  r.run(300);
  r.d.scheduler.request();
  r.tapTab(1);
  CHECK(r.touchPaints == 1 && !r.d.scheduler.hasPending());
  const int paints = r.board.paints();
  r.d.scheduler.request();
  r.run(70);
  CHECK(r.board.paints() == paints);
  r.run(20);
  CHECK(r.board.paints() == paints + 1);
}

struct Row {
  const char *label;
  SettingKind kind;
  std::vector<std::string> values;  // The first one is there before any tap.
};

// The values that follow each other, once round and back to the start.
static std::vector<std::string> alertValues(int start, const char *unit) {
  std::vector<std::string> values;
  int value = start;
  do {
    values.push_back(std::to_string(value) + unit);
    value = value == 100 ? 50 : value + 5;
  } while (value != start);
  values.push_back(values[0]);
  return values;
}

static std::vector<std::vector<Row>> settingRows(Look look) {
  const std::string names[] = {"Big type", "Gauges", "Levels"};
  std::vector<std::string> lookValues;
  for (int i = 0; i < 4; i++) lookValues.push_back(names[((int)look + i) % 3]);
  const SettingKind choice = SettingKind::Choice, toggle = SettingKind::Toggle, info = SettingKind::Info;
  return {
    {{"Look", choice, lookValues},
     {"Home layout", choice, {"Balanced", "Performance", "Media", "Balanced"}},
     {"Animations", toggle, {"On", "Off", "On"}},
     {"Reduced motion", toggle, {"Off", "On", "Off"}},
     {"Brightness", choice, {"Auto", "20%", "40%", "60%", "80%", "100%", "Auto", "20%"}},
     {"Follow music", toggle, {"On", "Off", "On"}}},
    {{"CPU alert", choice, alertValues(90, "%")},
     {"GPU alert", choice, alertValues(90, "%")},
     {"GPU temperature", choice, alertValues(75, " \xC2\xB0" "C")},
     {"RAM alert", choice, alertValues(90, "%")},
     {"Defaults", choice, {"Reset", "Reset"}}},
    {{"Scheduled sleep", toggle, {"Off", "On", "Off"}},
     {"Sleep start", choice, {"23:00", "23:30", "00:00", "00:30"}},
     {"Sleep end", choice, {"07:00", "07:30", "08:00"}},
     {"Connection", info, {"192.168.1.20, -58 dBm"}},
     {"Firmware", info, {FIRMWARE_VERSION}},
     {"Free memory", info, {"214 KB, OTA off"}}}};
}

static void everySettingRow() {
  for (Look look : looks) {
    const auto sections = settingRows(look);
    for (int section = 0; section < 3; section++) for (int index = 0; index < (int)sections[section].size(); index++) {
      const Row &row = sections[section][index];
      Rig r;
      r.setLook(look);
      r.tapTab(3);
      r.tapSection(section);
      CHECK(r.d.settingsSection == section && r.d.ui.section == section && r.touchPaints == 1);
      CHECK(r.d.ui.settingCount == (int)sections[section].size());
      for (int i = 0; i < r.d.ui.settingCount; i++) CHECK(!strcmp(r.d.ui.settings[i].label, sections[section][i].label));
      const Setting &shown = r.d.ui.settings[index];
      CHECK(shown.value == row.values[0] && shown.kind == row.kind);
      const int saves = r.board.saves, brightness = r.board.brightness;
      if (row.kind == SettingKind::Info) {
        r.tapRow(index);
        CHECK(r.touchPaints == 0 && r.board.saves == saves && shown.value == row.values[0]);
        continue;
      }
      for (int i = 1; i < (int)row.values.size(); i++) {
        r.tapRow(index);
        CHECK(shown.value == row.values[i] && r.touchPaints == 1);
        CHECK(row.kind != SettingKind::Toggle || shown.on == (row.values[i] == "On"));
        CHECK(r.board.saves == saves + i);
        CHECK(r.board.brightness == brightness + (!strcmp(row.label, "Brightness") ? i : 0));
        // The other rows keep their values.
        for (int other = 0; other < r.d.ui.settingCount; other++) CHECK(other == index || r.d.ui.settings[other].value == sections[section][other].values[0]);
      }
    }
  }

  Rig r;
  r.tapTab(3);
  r.tapSection(1);
  for (int row = 0; row < 4; row++) r.tapRow(row);
  CHECK(r.d.config.cpuAlert == 95 && r.d.config.gpuAlert == 95 && r.d.config.gpuTempAlert == 80 && r.d.config.memoryAlert == 95);
  r.tapRow(4);
  for (const DisplayConfig *config : {&r.d.config, &r.board.saved}) CHECK(config->cpuAlert == 90 && config->gpuAlert == 90 && config->gpuTempAlert == 75 && config->memoryAlert == 90);
  CHECK(r.board.saves == 5);
  // The firmware saves what the row shows.
  r.tapSection(2);
  r.tapRow(1);
  CHECK(r.board.saved.sleepStart == "23:30" && !r.board.saved.sleepEnabled);
  // Sleep cannot start before the time is known.
  r.board.timeKnown = false;
  r.tapRow(0);
  CHECK(r.board.saved.sleepEnabled && !strcmp(r.d.ui.settings[0].value, "Waiting for time") && r.d.ui.settings[0].kind == SettingKind::Choice);
}

static void playbackButtons() {
  for (Look look : looks) {
    Rig r;
    r.playMusic();
    r.setLook(look);
    CHECK(r.d.currentPage == 2);
    const int saves = r.board.saves;
    const bool levels = look == Look::Levels;
    r.tap(levels ? 82 : 53, 175);
    CHECK(r.board.command == "previous" && r.touchPaints == 1 && r.d.ui.pressedButton == 0 && r.d.ui.press > 0);
    r.tap(levels ? 150 : 160, 175);
    CHECK(r.board.command == "play_pause" && r.touchPaints == 1 && r.d.ui.pressedButton == 1);
    r.tap(levels ? 218 : 267, 175);
    CHECK(r.board.command == "next" && r.touchPaints == 1 && r.d.ui.pressedButton == 2);
    CHECK(r.d.currentPage == 2 && !r.d.lyricsView && r.board.saves == saves && r.board.viewSaves == 0);
  }
}

static void lyricsViewIsSavedOnce() {
  Rig r;
  r.run(100);
  r.tapTab(2);
  r.tapTrack();
  CHECK(r.d.lyricsView && r.d.ui.lyricsView && r.board.savedView && r.board.viewSaves == 1 && r.board.saves == 0);
  r.d.setLyricsView(true);
  CHECK(r.board.viewSaves == 1);
  r.tapTrack();
  CHECK(!r.d.lyricsView && !r.board.savedView && r.board.viewSaves == 2 && r.board.saves == 0);
}

static void followsMusic(uint32_t start = 1000) {
  const auto playing = [](Rig &r) {
    r.run(500);
    CHECK(r.d.currentPage == 0);
    r.playMusic();
    r.run(1100);
  };
  // Pauses with the next packet and returns when that was.
  const auto pause = [](Rig &r) {
    r.packet.media.state = "paused";
    r.connected = true;
    r.send();
    return r.board.now;
  };
  const auto until = [](Rig &r, uint32_t from, uint32_t ms) { while (r.board.now - from < ms) r.pass(); };
  {
    Rig r(start);
    playing(r);
    CHECK(r.d.currentPage == 2 && r.d.ui.screen == Screen::Media);
    const uint32_t paused = pause(r);
    until(r, paused, 9900);
    CHECK(r.d.currentPage == 2 && r.d.ui.paused);
    until(r, paused, 10100);
    CHECK(r.d.currentPage == 0 && r.d.ui.screen == Screen::Home);
  }
  {  // Something else that plays, like a video.
    Rig r(start);
    r.playMusic();
    r.packet.media.follows = false;
    r.run(1100);
    CHECK(r.d.currentPage == 0);
  }
  {
    Rig r(start);
    r.d.openPage(3);
    r.playMusic();
    r.run(1100);
    CHECK(r.d.currentPage == 3);
  }
  {
    Rig r(start);
    playing(r);
    const uint32_t paused = pause(r);
    until(r, paused, 3000);
    r.tapTab(2);
    until(r, paused, 11000);
    CHECK(r.d.currentPage == 2);
  }
  {  // Only a tab is a choice of page.
    Rig r(start);
    playing(r);
    const uint32_t paused = pause(r);
    until(r, paused, 3000);
    r.tap(160, 175);
    CHECK(r.board.command == "play_pause");
    until(r, paused, 10100);
    CHECK(r.d.currentPage == 0);
  }
  {  // Old data says nothing about the music.
    Rig r(start);
    playing(r);
    pause(r);
    r.silentFor(12000);
    CHECK(r.d.currentPage == 2);
  }
  {
    Rig r(start);
    r.d.config.followMusic = false;
    playing(r);
    CHECK(r.d.currentPage == 0);
    r.tapTab(2);
    const uint32_t paused = pause(r);
    until(r, paused, 11000);
    CHECK(r.d.currentPage == 2);
  }
  {
    Rig r(start);
    r.d.updating = true;
    playing(r);
    CHECK(r.d.currentPage == 0);
    r.d.updating = false;
    r.pass();
    CHECK(r.d.currentPage == 2);
  }
}

static void followsInTheDark() {
  Rig r;
  r.d.config.sleepEnabled = true;
  r.setClock(23, 30);
  CHECK(r.dark());
  const std::string before = r.board.log;
  r.playMusic();
  r.run(2000);
  CHECK(r.d.currentPage == 2 && r.dark() && r.board.log == before);
  r.setClock(7, 0);
  CHECK(!r.dark() && r.d.ui.screen == Screen::Media);

  // A packet that lights the screen shows the right page at once.
  Rig woken;
  woken.connected = false;
  woken.send();
  woken.silentFor(30100);
  CHECK(woken.dark() && woken.d.currentPage == 0);
  const std::string dark = woken.board.log;
  woken.playMusic();
  woken.send();
  CHECK(woken.board.log == dark + "p+" && woken.d.ui.screen == Screen::Media);
}

static void scheduledSleep() {
  Rig r;
  r.d.config.sleepEnabled = true;
  r.setClock(22, 59);
  CHECK(!r.dark());
  r.setClock(23, 0);
  CHECK(r.dark() && r.logEnds("-"));
  r.setClock(6, 59);
  CHECK(r.dark());
  const std::string before = r.board.log;
  r.tapTab(1);  // A tap does not wake it either.
  CHECK(r.dark() && r.d.currentPage == 0 && r.board.log == before);
  r.setClock(7, 0);
  CHECK(!r.dark() && r.board.log.find("-p+") != std::string::npos);

  r.setClock(23, 0);
  CHECK(r.dark());
  r.board.timeKnown = false;
  r.run(50);
  CHECK(!r.dark());
  r.board.timeKnown = true;
  r.run(50);
  CHECK(r.dark());

  // A range inside one day.
  r.d.config.sleepStart = "13:00";
  r.d.config.sleepEnd = "15:00";
  r.setClock(12, 59);
  CHECK(!r.dark());
  r.setClock(13, 0);
  CHECK(r.dark());

  CHECK(r.plugin(alertBody(1, "finished", false)));
  r.run(50);
  CHECK(r.dark());
  CHECK(r.plugin(alertBody(2, "slow", false)));
  r.run(50);
  CHECK(r.dark());
  CHECK(r.plugin(alertBody(3, "needs_you", true)));
  r.run(300);
  CHECK(!r.dark() && r.d.ui.banner);
  r.tap(200, 222);
  CHECK(r.dark() && r.d.currentPage == 0);

  // A tap and a packet ask for the alert too, not only the next pass.
  CHECK(r.plugin(alertBody(4, "needs_you", true)) && r.dark());
  r.d.touch(200, 222);
  CHECK(!r.dark() && r.d.ui.banner);
  r.tap(200, 222);
  CHECK(r.dark());
  CHECK(r.plugin(alertBody(5, "needs_you", true)) && r.dark());
  r.send();
  CHECK(!r.dark() && r.d.ui.banner);
  r.silentFor(4900);
  CHECK(!r.dark());
  r.silentFor(5100);  // An old alert keeps nobody awake.
  CHECK(r.dark());
}

static void alertHides() {
  for (Look look : looks) {
    Rig r;
    r.setLook(look);
    CHECK(r.plugin(alertBody(1, "needs_you", true)));
    r.run(400);
    CHECK(r.d.ui.banner && !strcmp(r.d.ui.banner->title, "Title"));
    r.tap(200, 222);
    CHECK(!r.d.ui.banner && r.touchPaints == 1 && r.d.currentPage == 0);
    CHECK(r.plugin(alertBody(1, "needs_you", true)));
    r.run(400);
    CHECK(!r.d.ui.banner);
    CHECK(r.plugin(alertBody(2, "needs_you", true)));
    r.run(400);
    CHECK(r.d.ui.banner);
    // The plugin page shows the plugins themselves.
    r.d.openPage(1);
    CHECK(!r.d.ui.banner);
  }
}

static void pluginSession() {
  Rig r;
  r.connected = false;
  CHECK(r.plugin(kPage));  // Valid, but not counted yet.
  CHECK(!r.d.plugins.syncNeeded() && r.d.plugins.view() == PluginView::Waiting);
  const auto synced = [&] {
    CHECK(r.d.plugins.syncNeeded() && r.d.plugins.view() == PluginView::NeedsApp);
    CHECK(r.plugin(kPage));
    CHECK(!r.d.plugins.syncNeeded() && r.d.plugins.view() == PluginView::Page);
    r.run(100);
    r.send();
    CHECK(!r.d.plugins.syncNeeded());  // The same session goes on.
  };
  r.send();
  CHECK(r.d.pluginTelemetryOverUsb && r.d.mediaOverUsb && r.d.lastSender == "USB");
  CHECK(r.plugin(kPage, false));  // From somebody else.
  synced();

  r.packet.overUsb = false;
  r.packet.sender = "192.168.1.30";
  r.send();
  CHECK(!r.d.pluginTelemetryOverUsb && !r.d.mediaOverUsb && r.d.lastSender == "192.168.1.30");
  synced();
  r.packet.sender = "192.168.1.31";
  r.send();
  synced();
  r.packet.overUsb = true;
  r.send();
  synced();

  r.d.openPage(1);
  CHECK(r.d.ui.page && !strcmp(r.d.ui.page->title, "Test"));
  r.silentFor(5100);
  CHECK(r.d.plugins.view() == PluginView::Offline && !strcmp(r.d.ui.pluginMessage, "Offline"));
  r.send();
  synced();

  r.d.invalidatePluginSession();
  CHECK(r.d.plugins.view() == PluginView::Offline);
  r.send();
  synced();
}

static void coverBelongsToItsTrack() {
  static uint16_t pixels[UiState::kCoverSize * UiState::kCoverSize];
  Rig r;
  r.playMusic();
  r.packet.media.artworkId = "first";
  r.d.coverArrived("first", true);  // No memory for a cover.
  r.run(200);
  CHECK(!r.d.ui.cover && r.d.coverId == "first");
  r.d.cover = pixels;
  r.d.coverArrived("first", true);
  r.run(100);
  CHECK(r.d.ui.cover == pixels);
  const uint32_t version = r.d.ui.coverVersion;
  r.packet.media.artworkId = "second";
  r.run(1100);
  CHECK(!r.d.ui.cover);
  r.d.coverArrived("second", false);  // It could not be decoded.
  r.run(100);
  CHECK(!r.d.ui.cover);
  r.d.coverArrived("second", true);
  r.run(100);
  CHECK(r.d.ui.cover == pixels && r.d.ui.coverVersion == version + 2);
}

static void configure() {
  Rig r;
  r.run(200);
  CHECK(!r.d.scheduler.hasPending());
  DisplayConfig next = r.d.config;
  r.d.configure(next);
  CHECK(r.board.saves == 1 && r.board.brightness == 0 && !r.d.scheduler.hasPending());
  next.trendSeconds = 60;
  r.d.configure(next);
  CHECK(r.d.config.trendSeconds == 60 && r.board.saved.trendSeconds == 60);
  CHECK(r.board.saves == 2 && r.board.brightness == 0 && !r.d.scheduler.hasPending());
  next.look = Look::Gauges;
  r.d.configure(next);
  CHECK(r.board.saves == 3 && r.board.brightness == 1 && r.d.scheduler.hasPending());
  r.run(100);
  CHECK(r.d.ui.look == Look::Gauges && r.board.saved.look == Look::Gauges);

  // Each of the other settings counts as a change.
  const std::vector<std::function<void(DisplayConfig &)>> changes = {
    [](DisplayConfig &c) { c.layout = Layout::Media; }, [](DisplayConfig &c) { c.animations = false; },
    [](DisplayConfig &c) { c.reducedMotion = true; }, [](DisplayConfig &c) { c.autoBrightness = false; },
    [](DisplayConfig &c) { c.manualBrightness = 55; }, [](DisplayConfig &c) { c.followMusic = false; },
    [](DisplayConfig &c) { c.cpuAlert = 80; }, [](DisplayConfig &c) { c.gpuAlert = 80; },
    [](DisplayConfig &c) { c.gpuTempAlert = 80; }, [](DisplayConfig &c) { c.memoryAlert = 80; },
    [](DisplayConfig &c) { c.sleepEnabled = true; }, [](DisplayConfig &c) { c.sleepStart = "22:00"; },
    [](DisplayConfig &c) { c.sleepEnd = "06:00"; }};
  for (const auto &change : changes) {
    r.d.scheduler.take();
    const int brightness = r.board.brightness;
    change(next);
    r.d.configure(next);
    CHECK(r.d.scheduler.hasPending() && r.board.brightness == brightness + 1);
    r.d.scheduler.take();
    r.d.configure(next);
    CHECK(!r.d.scheduler.hasPending() && r.board.brightness == brightness + 1);
  }
}

// Opens the lyrics view on a page at rest that repaints only when it has a reason.
static void openLyrics(Rig &r) {
  r.packet.media.title = "Paper Boats";
  r.lyricsOn = true;
  r.d.setLyricsView(true);
  r.d.openPage(2);
}

static void lyricsBetweenPackets() {
  {
    Rig r;
    r.d.config.animations = false;  // Otherwise the movement repaints too,
    r.packet.overUsb = false;       // and over USB the spectrum.
    r.playMusic();
    r.lines = {{0, "One"}, {11.35f, "Two"}, {11.85f, "Three"}, {12.3f, "Four"}};
    openLyrics(r);
    r.connected = false;
    r.send();
    const uint32_t start = r.board.now;
    r.run(200);
    CHECK(!strcmp(r.d.ui.currentLine, "One") && !strcmp(r.d.ui.nextLine, "Two"));
    // Three changes within a second: the repaint of each second cannot explain them all.
    for (const auto &change : std::vector<std::pair<uint32_t, const char *>>{{1350, "Two"}, {1850, "Three"}, {2300, "Four"}}) {
      while (r.board.now - start < change.first - 10) r.pass();
      CHECK(strcmp(r.d.ui.currentLine, change.second));
      r.run(100);
      CHECK(!strcmp(r.d.ui.currentLine, change.second));
    }
  }
  // A break ends a second before its line. Two moments, because of the repaint of each second.
  for (float next : {12.4f, 12.9f}) {
    Rig r;
    r.d.config.animations = false;
    r.packet.overUsb = false;
    r.playMusic();
    r.lines = {{0, ""}, {next, "First"}};
    openLyrics(r);
    r.connected = false;
    r.send();
    const uint32_t start = r.board.now, end = (uint32_t)((next - 1 - 10) * 1000);
    r.run(200);
    CHECK(r.d.ui.stage == Stage::Break && r.d.ui.dots == 3);
    while (r.board.now - start < end - 10) r.pass();
    CHECK(r.d.ui.stage == Stage::Break);
    r.run(100);
    CHECK(r.d.ui.stage == Stage::None && !strcmp(r.d.ui.nextLine, "First"));
  }
}

static void searchThenCover() {
  Rig r;
  r.run(3000);
  r.playMusic();
  openLyrics(r);
  r.send();
  const auto searches = [&] {
    const uint32_t start = r.board.now;
    while (r.board.now - start < 8900) {  // Eight empty packets.
      r.pass();
      CHECK(r.board.now - start < 200 || r.d.ui.stage == Stage::Break);
    }
    r.run(300);
    CHECK(r.d.ui.stage == Stage::Cover);
    r.run(3000);
    CHECK(r.d.ui.stage == Stage::Cover);
  };
  searches();
  r.packet.media.title = "Second Song";
  r.send();
  searches();
  r.packet.media.artist = "Another Band";
  r.send();
  searches();
  r.lines = {{0, "One"}};
  r.send();
  r.run(200);
  CHECK(r.d.ui.stage == Stage::None && !strcmp(r.d.ui.currentLine, "One"));
  r.lines.clear();  // The app restarted and searches again.
  r.send();
  searches();
  // On another page nothing takes the place of the lyrics.
  r.d.openPage(0);
  CHECK(r.d.ui.stage == Stage::None);
}

static void lyricsMessages() {
  Rig r;
  r.connected = false;
  openLyrics(r);
  r.run(100);
  CHECK(r.d.ui.lyricsMessage && !strcmp(r.d.ui.currentLine, "Waiting for the PC"));
  r.connected = true;
  r.lyricsOn = false;
  r.run(200);
  CHECK(r.d.ui.lyricsMessage && !strcmp(r.d.ui.currentLine, "Enable lyrics in Sources"));
  r.lyricsOn = true;
  r.send();
  r.run(8900);
  CHECK(r.d.ui.lyricsMessage && !strcmp(r.d.ui.currentLine, ""));
  r.run(300);
  CHECK(r.d.ui.lyricsMessage && !strcmp(r.d.ui.currentLine, "No synced lyrics"));
}

// Opens the lyrics view with sound and waits until the lines rest and the repaint of the second is over.
static void openSpectrum(Rig &r) {
  r.playMusic();
  r.lines = {{0, "One"}, {100, "Two"}};
  openLyrics(r);
  r.run(2000);
  r.connected = false;
  r.send();
  r.run(100);
  const uint32_t passes = r.d.scheduler.renderPasses;
  while (r.d.scheduler.renderPasses == passes) r.pass();
}

// New levels all the time.
static void playSound(Rig &r, uint32_t ms) {
  uint8_t levels[SpectrumBars::kBars];
  const uint32_t start = r.board.now;
  for (uint32_t i = 0; r.board.now - start < ms; i++) {
    for (int bar = 0; bar < SpectrumBars::kBars; bar++) levels[bar] = (uint8_t)(i * 37 + bar * 73);
    r.d.receiveSpectrum(levels);
    r.pass();
  }
}

static void spectrumPace() {
  for (Look look : looks) for (uint32_t paintMs : {0, 40}) {
    Rig r;
    r.d.config.look = look;
    openSpectrum(r);
    CHECK(r.d.ui.stage == Stage::None && r.d.ui.bars);
    r.board.paintMs = paintMs;
    playSound(r, 100);
    r.board.firstRow = 240;
    r.board.paintedAt.clear();
    const uint32_t passes = r.d.scheduler.renderPasses;
    playSound(r, 700);
    CHECK(r.d.scheduler.renderPasses == passes);  // No other repaint.
    CHECK(r.board.paints() >= (paintMs ? 10 : 18));
    // Drawing that takes long leaves a third of the time to the rest of the loop.
    for (int i = 1; i < r.board.paints(); i++) CHECK(r.board.paintedAt[i] - r.board.paintedAt[i - 1] >= (paintMs ? 60 : 33));
    // Whole tiles are sent, so the first one can begin a little above.
    CHECK(r.board.firstRow < 240 && r.board.firstRow >= spectrumTop(r.d.ui) / TilePainter::kTileHeight * TilePainter::kTileHeight);
  }
  for (bool overUsb : {false, true}) {
    Rig r;
    r.packet.overUsb = overUsb;
    r.d.config.reducedMotion = overUsb;
    openSpectrum(r);
    CHECK(!r.d.ui.bars);
    const int before = r.board.paints();
    playSound(r, 800);
    CHECK(r.board.paints() == before);
    r.d.scheduler.request();
    playSound(r, 100);
    CHECK(r.board.paints() > before);
    for (uint8_t level : r.d.ui.spectrum) CHECK(!overUsb || level == 0);  // Reduced motion hides the levels too.
  }

  {  // Reduced motion ends the steps at once, not only with the repaint that removes the bars.
    Rig r;
    openSpectrum(r);
    r.d.scheduler.request();
    const uint32_t passes = r.d.scheduler.renderPasses;
    while (r.d.scheduler.renderPasses == passes) playSound(r, 5);
    DisplayConfig next = r.d.config;
    next.reducedMotion = true;
    r.d.configure(next);
    CHECK(r.d.ui.bars);
    const int paints = r.board.paints();
    playSound(r, 60);
    CHECK(r.board.paints() == paints && r.d.ui.bars);
    playSound(r, 40);
    CHECK(r.board.paints() == paints + 1 && !r.d.ui.bars);
  }

  {  // Sound paints nothing in the dark.
    Rig r;
    openSpectrum(r);
    r.connected = true;
    r.d.config.sleepEnabled = true;
    r.setClock(23, 30);
    CHECK(r.dark() && r.d.currentPage == 2 && r.d.ui.bars);
    const std::string log = r.board.log;
    r.board.firstRow = 240;
    playSound(r, 2000);
    CHECK(r.dark() && !r.d.stale() && r.board.log == log && r.board.firstRow == 240);
  }

  {  // While a new line moves, every paint is a whole one.
    Rig r;
    openSpectrum(r);
    r.lines = {{0, "One"}, {11, "Two"}};
    r.send();
    const uint32_t start = r.board.now;
    int moving = 0;
    while (r.board.now - start < 1800) {
      const bool before = r.d.ui.lineLag > 0;
      const int paints = r.board.paints();
      const uint32_t passes = r.d.scheduler.renderPasses;
      playSound(r, 5);
      if (!before || !(r.d.ui.lineLag > 0)) continue;
      CHECK(r.board.paints() - paints == (int)(r.d.scheduler.renderPasses - passes));
      moving += r.board.paints() - paints;
    }
    CHECK(moving >= 5 && !strcmp(r.d.ui.currentLine, "Two") && r.d.ui.lineLag == 0);
  }

  {  // Levels without readings from the PC are not shown.
    Rig r;
    openSpectrum(r);
    const auto loudest = [&] { return *std::max_element(r.d.ui.spectrum, r.d.ui.spectrum + SpectrumBars::kBars); };
    playSound(r, 500);
    CHECK(loudest() > 0);
    playSound(r, 8000);
    CHECK(r.d.stale() && loudest() == 0);
  }

  // A movement repaints quickly until it is over. Without animations or with reduced motion there is none.
  for (int mode = 0; mode < 3; mode++) {
    Rig r;
    r.d.config.animations = mode != 1;
    r.d.config.reducedMotion = mode == 2;
    r.connected = false;
    r.send();
    r.run(1500);
    r.board.paintedAt.clear();
    r.tapTab(1);
    CHECK(r.touchPaints == 1 && (r.d.ui.screenLag != 0) == (mode == 0));
    r.run(200);
    CHECK(mode ? r.board.paints() <= 2 : r.board.paints() >= 5);  // One may be the repaint of the second.
    for (int i = 1; i < r.board.paints(); i++) CHECK(r.board.paintedAt[i] - r.board.paintedAt[i - 1] >= 33);
    r.run(1000);
    r.board.paintedAt.clear();
    r.run(500);
    CHECK(r.board.paints() <= 1 && r.d.ui.screenLag == 0);
  }

  // A step of the spectrum that meets a new line repaints all lines if they move. Otherwise the line gets its own repaint.
  // late: the line changes only after the step has looked for a new one.
  for (bool animations : {true, false}) for (bool late : {false, true}) {
    Rig r;
    r.d.config.animations = animations;
    openSpectrum(r);
    r.lines = {{0, "One"}, {11.35f, "Two"}};
    r.send();
    const uint32_t start = r.board.now;
    while (r.board.now - start < 1310) playSound(r, 5);
    r.d.scheduler.request();
    uint32_t passes = r.d.scheduler.renderPasses;
    while (r.d.scheduler.renderPasses == passes) playSound(r, 5);
    const uint32_t repainted = r.board.now;
    passes = r.d.scheduler.renderPasses;
    r.board.textsMs = late ? 40 : 0;
    while (strcmp(r.d.ui.currentLine, "Two")) playSound(r, 5);
    r.board.textsMs = 0;
    CHECK(r.d.scheduler.renderPasses == passes + animations);
    const uint32_t shown = r.board.now;
    while (r.d.scheduler.renderPasses == passes && r.board.now - repainted < 500) playSound(r, 5);
    CHECK(r.board.now - shown <= 10 || (!animations && r.board.now - repainted <= 85));
    CHECK(r.board.panel == whole(r.d.ui));
  }
}

// Frames of moving lines and words leave the track and the tabs alone, but never the lines half drawn.
static void movingLinesRepaintTheirRows() {
  for (Look look : {Look::BigType, Look::Gauges, Look::Levels}) for (bool words : {true, false}) {
    Rig r;
    r.d.config.look = look;
    openSpectrum(r);
    r.lines = {{0, "Zero"}, {10.5f, "One two three"}, {11.3f, "Four five six"}, {12.1f, "Seven"}, {20, "Last"}};
    if (words) r.words = {"", "0:0,4:20,8:50", "0:0,5:20,10:50", "", ""};
    r.send();
    playSound(r, 300);
    int partial = 0, whole_ = 0;
    const uint32_t start = r.board.now;
    while (r.board.now - start < 3000) {
      const int before = r.board.paints();
      r.board.firstRow = 240;
      playSound(r, 5);
      if (r.board.paints() == before || !(r.d.ui.lineGlide > 0)) continue;
      (r.board.firstRow >= 60 ? partial : whole_)++;
      const Panel now = whole(r.d.ui);
      const int bottom = look == Look::Levels ? 240 : 210;
      CHECK(!memcmp(&r.board.panel[60 * 320], &now[60 * 320], (bottom - 60) * 320 * 2));
    }
    CHECK(partial > 15 && whole_ <= 6);
    // The seconds of the track go on meanwhile, and nothing stays behind.
    r.d.scheduler.request();
    const uint32_t passes = r.d.scheduler.renderPasses;
    while (r.d.scheduler.renderPasses == passes) playSound(r, 5);
    CHECK(r.board.panel == whole(r.d.ui));
  }
}

// The dots are above the part that the spectrum repaints. A new one shows at its moment, not at the next tick.
static void dotsComeAtOnce() {
  for (bool overUsb : {true, false}) for (float next : {24.0f, 25.3f}) {
    Rig r;
    r.d.config.animations = false;
    r.packet.overUsb = overUsb;
    r.playMusic();
    r.lines = {{0, ""}, {next, "First"}};
    openLyrics(r);
    r.connected = false;
    r.send();
    const uint32_t start = r.board.now;
    playSound(r, 300);
    CHECK(r.d.ui.stage == Stage::Break && r.d.ui.dots == 1 && r.d.ui.bars == overUsb);
    while (r.d.ui.dots == 1 && r.board.now - start < 4000) playSound(r, 5);
    CHECK(r.d.ui.dots == 2 && r.board.panel == whole(r.d.ui));
    const float due = (next - 1) / 2;
    CHECK(r.d.ui.position >= due && r.d.ui.position < due + 0.1f);
  }
}

static void stageChangeRepaintsAll() {
  Rig r;
  r.playMusic();
  r.lines = {{0, ""}, {14, "First"}};
  openLyrics(r);
  r.connected = false;
  r.send();
  const uint32_t start = r.board.now;
  while (r.board.now - start < 2960) playSound(r, 5);  // The break ends after 3000 ms.
  r.d.scheduler.request();
  const uint32_t passes = r.d.scheduler.renderPasses;
  while (r.d.scheduler.renderPasses == passes) playSound(r, 5);
  const uint32_t repainted = r.board.now;
  CHECK(r.d.ui.stage == Stage::Break);
  r.board.firstRow = 240;
  while (r.d.ui.stage == Stage::Break) playSound(r, 5);
  // Too early for the next normal repaint, so this was a step of the spectrum.
  CHECK(r.board.paintedAt.back() - repainted < 70);
  CHECK(r.board.firstRow < spectrumTop(r.d.ui));
  CHECK(r.d.scheduler.renderPasses == passes + 2);
  CHECK(r.board.panel == whole(r.d.ui));

  // Only the lyrics view has stages.
  Rig other;
  other.playMusic();
  other.lines = {{0, ""}, {60, "First"}};
  openLyrics(other);
  other.run(200);
  CHECK(other.d.ui.stage == Stage::Break && other.d.ui.dots == 0);
  other.tapTrack();
  CHECK(!other.d.lyricsView && other.d.ui.stage == Stage::None && other.d.ui.dots == StageView::kNoDots);
  other.tapTrack();
  CHECK(other.d.ui.stage == Stage::Break);
  other.tapTab(0);
  CHECK(other.d.lyricsView && other.d.ui.stage == Stage::None && other.d.ui.dots == StageView::kNoDots);
}

static void usbIsReadAfterPaint() {
  Rig r;
  openSpectrum(r);
  CHECK(r.stepPaints > 0 && r.board.polls == r.stepPaints);
  const int before = r.board.polls;
  playSound(r, 500);
  CHECK(r.board.polls > before + 10 && r.board.polls == r.stepPaints);
  r.tap(160, 175);
  CHECK(r.touchPaints == 1 && r.board.polls == r.stepPaints);
}

// A picture as the PC sends it: every pixel has the same strength, 0 to 3.
static std::string lyricPicture(uint32_t id, int set, int kind, int width, int height, int strength = 3) {
  std::string body;
  for (int i = 0; i < 4; i++) body += (char)(id >> 8 * i);
  body += (char)set;
  body += (char)kind;
  body += (char)width;
  body += (char)(width >> 8);
  body += (char)height;
  return body + std::string((width + 3) / 4 * height, (char)(strength * 0x55));
}
static bool give(Rig &r, const std::string &body) { return r.d.receiveLyric((const uint8_t *)body.data(), body.size()); }
static std::string ordered(Rig &r) {
  char text[LyricPictures::kMaxOrder];
  const size_t length = r.d.orderPictures(text, sizeof(text));
  CHECK(length == strlen(text));
  return text;
}
static bool has(const std::string &text, const char *part) { return text.find(part) != std::string::npos; }

// Four lines, the second one is sung. The position does not move.
static void openScript(Rig &r) {
  r.playMusic();
  r.packet.media.state = "paused";
  r.lines = {{0, "Hitotsu"}, {8, "Futatsu"}, {60, "Mittsu"}, {70, "Yottsu"}};
  r.ids = {11, 12, 13, 14};
  openLyrics(r);
  r.run(1500);
  CHECK(r.d.ui.stage == Stage::None && !strcmp(r.d.ui.currentLine, "Futatsu"));
}

// The rig with a playing track whose first line has three words, at 0, 3 and 6 s.
static void openWords(Rig &r) {
  r.playMusic();
  r.packet.position = 0;
  r.lines = {{0, "aaa bbb ccc"}, {100, "Two"}};
  r.words = {"0:0,4:300,8:600"};
  openLyrics(r);
  r.connected = false;
  r.send();
}

// The rows below the track and above the tabs. The others wait for the repaint of the second.
static bool lyricRowsRight(const Rig &r) {
  const Panel now = whole(r.d.ui);
  return !memcmp(&r.board.panel[60 * 320], &now[60 * 320], 150 * 320 * 2);
}

static void wordsLightUp() {
  // Without the spectrum: the word comes between the repaints of the seconds and then flows.
  for (Look look : looks) for (int mode = 0; mode < 3; mode++) {
    Rig r;
    r.d.config.look = look;
    r.d.config.animations = mode != 1;
    r.d.config.reducedMotion = mode == 2;
    r.packet.overUsb = false;
    openWords(r);
    const uint32_t start = r.board.now;
    r.run(2900);
    CHECK(r.d.ui.timedLine && r.d.ui.sung == 4 && r.d.ui.wordPart == 1);
    while (r.d.ui.sung == 4 && r.board.now - start < 3500) r.pass();
    CHECK(r.d.ui.sung == 8 && r.d.ui.litBefore == 4 && r.d.ui.position >= 3 && r.d.ui.position < 3.09f);
    // Animations off or reduced motion: the first frame is final.
    CHECK((r.d.ui.wordPart < 1) == (mode == 0));
    CHECK(lyricRowsRight(r));
    r.board.paintedAt.clear();
    float last = r.d.ui.wordPart;
    for (int i = 0; i < 160; i++) {
      r.pass();
      CHECK(r.d.ui.wordPart >= last && lyricRowsRight(r));
      last = r.d.ui.wordPart;
    }
    CHECK(r.d.ui.wordPart == 1);
    // 0.7 s of frames as in any movement.
    CHECK(mode ? r.board.paints() <= 2 : r.board.paints() >= 12);
    for (int i = 1; i < r.board.paints(); i++) CHECK(r.board.paintedAt[i] - r.board.paintedAt[i - 1] >= 33);
    r.board.paintedAt.clear();
    r.run(1000);
    CHECK(r.board.paints() <= 2);  // At rest between the words.
    r.packet.position = 6.9f;
    r.send();
    r.run(900);
    CHECK(r.d.ui.sung == 11 && r.d.ui.wordPart == 1 && lyricRowsRight(r));
  }

  // A word that starts during a step of the spectrum is drawn, and no step leaves it half done.
  for (bool animations : {true, false}) {
    Rig r;
    r.d.config.animations = animations;
    openWords(r);
    const uint32_t start = r.board.now;
    while (r.board.now - start < 2960) playSound(r, 5);
    r.d.scheduler.request();
    const uint32_t passes = r.d.scheduler.renderPasses;
    while (r.d.scheduler.renderPasses == passes) playSound(r, 5);
    const uint32_t repainted = r.board.now;
    CHECK(r.d.ui.bars && r.d.ui.sung == 4);
    r.board.firstRow = 240;
    while (r.d.ui.sung == 4) playSound(r, 5);
    // Too early for the next normal repaint, so this was a step of the spectrum, and it sent the line.
    CHECK(r.board.paintedAt.back() - repainted < 75);
    CHECK(r.board.firstRow < spectrumTop(r.d.ui));
    CHECK(lyricRowsRight(r));
    for (int i = 0; i < 180; i++) {
      playSound(r, 5);
      // The rows of the lyric lines. The time above them may wait for the next full paint.
      const Panel due = whole(r.d.ui);
      CHECK(std::equal(due.begin() + 66 * 320, due.begin() + 170 * 320, r.board.panel.begin() + 66 * 320));
    }
    CHECK(r.d.ui.wordPart == 1);
    // Afterwards the spectrum goes on in the bottom of the screen alone.
    r.d.scheduler.request();
    playSound(r, 100);
    r.board.firstRow = 240;
    const uint32_t full = r.d.scheduler.renderPasses;
    playSound(r, 300);
    CHECK(r.d.scheduler.renderPasses == full && r.board.firstRow >= spectrumTop(r.d.ui) / 10 * 10);
  }

  // Paused inside a word the picture stands still, and so does a word when the data or the track ends in it.
  for (int how = 0; how < 3; how++) for (bool sound : {false, true}) {
    Rig r;
    r.packet.overUsb = sound;
    openWords(r);
    r.words = {"0:0,4:480,8:600"};
    if (how == 2) r.packet.media.duration = 5;
    r.send();
    r.run(1000);
    if (how != 1) {  // 1: the packets stop. 0: paused. 2: the track ends while they come.
      if (how == 0) r.packet.media.state = "paused";
      r.packet.position = how == 0 ? 5 : 5.5f;
      r.connected = true;
      r.send();
    }
    r.run(6000);
    CHECK(r.d.ui.timedLine && r.d.ui.sung == 8 && r.d.ui.wordPart > 0.1f && r.d.ui.wordPart < 0.5f);
    const float part = r.d.ui.wordPart;
    r.board.paintedAt.clear();
    const uint32_t passes = r.d.scheduler.renderPasses;
    if (sound && how == 0) playSound(r, 2000);
    else r.run(2000);
    CHECK(r.d.scheduler.renderPasses - passes <= 5);  // The repaints of the seconds and packets.
    CHECK(r.d.ui.wordPart == part && lyricRowsRight(r));
  }

  // A packet slightly behind does not darken a word, a real seek takes the flow back.
  {
    Rig r;
    openWords(r);
    r.run(3100);
    CHECK(r.d.ui.sung == 8);
    r.packet.position = 2.6f;
    r.send();
    float last = r.d.ui.wordPart;
    for (int i = 0; i < 100; i++) {
      r.pass();
      CHECK(r.d.ui.sung == 8 && r.d.ui.wordPart >= last);
      last = r.d.ui.wordPart;
    }
    r.packet.position = 6.2f;
    r.send();
    r.run(100);
    CHECK(r.d.ui.sung == 11 && r.d.ui.wordPart > 0.3f && r.d.ui.wordPart < 0.6f);
    r.packet.position = 6.05f;  // A packet behind the last one is a seek back, also within the word.
    r.send();
    r.run(50);
    CHECK(r.d.ui.sung == 11 && r.d.ui.wordPart < 0.3f && lyricRowsRight(r));
    r.packet.position = 0.5f;  // A real seek does.
    r.send();
    r.run(100);
    CHECK(r.d.ui.sung == 4 && r.d.ui.litBefore == 0 && r.d.ui.wordPart > 0.5f && lyricRowsRight(r));
  }

  // Lines without word times, messages and lines with a picture stay as they were.
  {
    Rig r;
    openWords(r);
    r.words.clear();
    r.send();
    r.run(200);
    CHECK(!r.d.ui.timedLine && r.d.ui.sung == 0 && r.d.ui.wordPart == 1);
    r.words = {"0:0,4:300,8:600"};
    r.ids = {12, 13};
    r.send();
    CHECK(has(ordered(r), "[12,") && give(r, lyricPicture(12, 1, 0, 200, 28)));
    r.run(200);
    CHECK(r.d.ui.currentPicture && !r.d.ui.timedLine && r.d.ui.wordPart == 1);
    r.lines.clear();
    r.send();
    r.run(200);
    CHECK(r.d.ui.lyricsMessage && !r.d.ui.timedLine);
  }
}

static void picturesAreOrderedAndShown() {
  Rig r;
  CHECK(ordered(r).empty());
  openScript(r);
  CHECK(!r.d.ui.previousPicture && !r.d.ui.currentPicture && !r.d.ui.nextPicture && r.d.ui.romaji);
  // The current line first, then the next, the previous and the ones after.
  CHECK(ordered(r) == "\"lyric_pictures\":{\"set\":1,\"width\":296,\"size\":28,\"height\":52,\"small\":16,\"center\":false,"
                      "\"need\":[[12,0],[13,0],[13,1],[11,1],[12,1],[14,0],[14,1]]}");

  // A picture is shown right after it came, without waiting for the next packet.
  const Panel romaji = r.board.panel;
  r.connected = false;
  const uint32_t passes = r.d.scheduler.renderPasses;
  CHECK(give(r, lyricPicture(12, 1, 0, 200, 28)));
  r.run(100);
  CHECK(r.d.scheduler.renderPasses > passes && r.d.ui.currentPicture && r.d.ui.currentPicture->width == 200);
  CHECK(!r.d.ui.previousPicture && !r.d.ui.nextPicture);
  CHECK(give(r, lyricPicture(11, 1, 1, 90, 16)) && give(r, lyricPicture(13, 1, 1, 110, 16)));
  r.run(600);
  CHECK(r.d.ui.previousPicture && r.d.ui.previousPicture->width == 90);
  CHECK(r.d.ui.nextPicture && r.d.ui.nextPicture->width == 110);
  CHECK(r.board.panel != romaji && r.board.panel == whole(r.d.ui));
  CHECK(has(ordered(r), "\"need\":[[13,0],[12,1],[14,0],[14,1]]}"));

  // A damaged one changes nothing. One nobody asked for is no error.
  const uint32_t before = r.d.scheduler.renderPasses;
  std::string damaged = lyricPicture(13, 1, 0, 200, 28);
  damaged.pop_back();
  CHECK(!give(r, damaged) && !give(r, "") && r.d.scheduler.renderPasses == before);
  CHECK(give(r, lyricPicture(99, 1, 0, 200, 28)) && !has(ordered(r), "[99,"));

  // Everything there: nothing to order.
  CHECK(give(r, lyricPicture(13, 1, 0, 200, 28)) && give(r, lyricPicture(12, 1, 1, 90, 16)));
  CHECK(give(r, lyricPicture(14, 1, 0, 200, 28)) && give(r, lyricPicture(14, 1, 1, 90, 16)));
  CHECK(ordered(r).empty());

  // The app without Japanese lyrics sends no ids, and the pictures go.
  r.ids.clear();
  r.connected = true;
  r.run(1500);
  CHECK(ordered(r).empty() && !r.d.ui.currentPicture && !r.d.ui.previousPicture && !r.d.ui.nextPicture);
}

// Three pictures within half a second: the repaint of each second cannot explain them all.
static void everyPictureRepaints() {
  Rig r;
  r.d.config.animations = false;  // Otherwise the movement repaints too,
  r.packet.overUsb = false;       // and over USB the spectrum.
  openScript(r);
  ordered(r);
  r.connected = false;
  const std::pair<std::string, const Picture *UiState::*> pictures[] = {
    {lyricPicture(12, 1, 0, 200, 28), &UiState::currentPicture},
    {lyricPicture(13, 1, 1, 110, 16), &UiState::nextPicture},
    {lyricPicture(11, 1, 1, 90, 16), &UiState::previousPicture},
  };
  for (const auto &picture : pictures) {
    CHECK(give(r, picture.first) && !(r.d.ui.*picture.second));
    r.run(150);
    CHECK(r.d.ui.*picture.second && r.board.panel == whole(r.d.ui));
  }
}

static void picturesFollowTheSong() {
  Rig r;
  r.playMusic();
  r.lines = {{0, "Hitotsu"}, {8, "Futatsu"}, {14, "Mittsu"}, {40, "Yottsu"}};
  r.ids = {11, 12, 13, 14};
  openLyrics(r);
  r.run(100);
  ordered(r);
  CHECK(give(r, lyricPicture(12, 1, 0, 200, 28)) && give(r, lyricPicture(13, 1, 0, 120, 28)));
  r.connected = false;  // The line changes between two packets.
  r.run(200);
  CHECK(r.d.ui.currentPicture && r.d.ui.currentPicture->width == 200);
  while (r.board.now - r.lastPacket < 4300) r.pass();
  CHECK(!strcmp(r.d.ui.currentLine, "Mittsu") && r.d.ui.currentPicture && r.d.ui.currentPicture->width == 120);
  // The order follows the live position too.
  CHECK(has(ordered(r), "\"need\":[[14,0],[14,1],[12,1],[13,1]]}"));

  // Also in the dark, where nothing is painted: the lines are there when the light comes on.
  Rig night;
  night.playMusic();
  night.lines = r.lines;
  night.ids = r.ids;
  openLyrics(night);
  night.run(100);
  night.d.config.sleepEnabled = true;
  night.setClock(23, 30);
  CHECK(night.dark() && !strcmp(night.d.ui.currentLine, "Futatsu"));
  night.packet.position = 20;
  night.run(1500);
  CHECK(night.dark() && !strcmp(night.d.ui.currentLine, "Futatsu"));
  CHECK(has(ordered(night), "\"need\":[[13,0],") && give(night, lyricPicture(13, 1, 0, 120, 28)));
  night.setClock(12, 0);
  CHECK(!night.dark() && night.d.ui.currentPicture && night.d.ui.currentPicture->width == 120);
}

// When the song moves on by one line, the lines glide, with pictures of both sizes for the two that change places.
static void linesGlide() {
  for (Look look : looks) {
    Rig r;
    r.d.config.look = look;
    r.playMusic();  // At 10 s.
    r.packet.overUsb = false;  // Otherwise the spectrum repaints the bottom alone between two whole paints.
    r.lines = {{0, "kimi"}, {11, "sora"}, {12.5f, "umi"}, {40, "yama"}};
    r.ids = {11, 12, 13, 14};
    openLyrics(r);
    const int set = (int)look + 1;
    // One order and its answers, as after a packet. The next would come a second later.
    const auto fill = [&] {
      ordered(r);
      for (uint32_t id : {11u, 12u, 13u, 14u}) {
        give(r, lyricPicture(id, set, 0, 120, 28));
        give(r, lyricPicture(id, set, 1, 90, 15));
      }
    };
    r.run(50);
    fill();
    r.connected = false;  // The song runs on between two packets, which would set it back.
    const auto until = [&](const char *line) {
      for (int i = 0; i < 2000 && strcmp(r.d.ui.currentLine, line); i++) {
        r.run(5);
      }
      CHECK(!strcmp(r.d.ui.currentLine, line));
    };
    until("sora");
    until("umi");
    CHECK(r.d.ui.lineGlide > 0.8f && !strcmp(r.d.ui.previousLine, "sora") && !strcmp(r.d.ui.leavingLine, "kimi"));
    CHECK(r.d.ui.currentSmallPicture && r.d.ui.previousLargePicture && LineGlide::possible(r.d.ui));
    const uint32_t start = r.board.now;
    const int paints = r.board.paints();
    r.run(600);
    CHECK(r.d.ui.lineGlide == 0 && r.board.paints() - paints >= 8 && r.board.now - start == 600);
    // At rest the screen is the plain one.
    CHECK(r.board.panel == whole(r.d.ui));
  }
}

static void picturesBelongToALook() {
  static const char *const starts[] = {"{\"set\":1,\"width\":296,", "{\"set\":2,\"width\":284,", "{\"set\":3,\"width\":256,"};
  Rig r;
  openScript(r);
  for (int i = 0; i < 3; i++) {
    r.setLook(looks[i]);
    // The order fits the new look at once, and the old sizes never reach the screen.
    CHECK(has(ordered(r), starts[i]) && has(ordered(r), "[[12,0],"));
    CHECK(!r.d.ui.currentPicture);
    CHECK(give(r, lyricPicture(12, (i + 1) % 3 + 1, 0, 200, 28)));  // For another look.
    r.run(600);
    CHECK(!r.d.ui.currentPicture);
    CHECK(give(r, lyricPicture(12, i + 1, 0, 200, 28)));
    r.run(600);
    CHECK(r.d.ui.currentPicture && r.board.panel == whole(r.d.ui));
  }
  // Ordered right after the change, before anything was painted.
  DisplayConfig next = r.d.config;
  next.look = Look::BigType;
  r.d.configure(next);
  CHECK(r.d.ui.look == Look::Levels && has(ordered(r), starts[0]));
}

static void romajiCanBeHidden() {
  Rig r;
  openScript(r);
  ordered(r);
  CHECK(give(r, lyricPicture(12, 1, 0, 200, 28)));
  r.run(600);
  const Panel both = r.board.panel;
  r.packet.media.romaji = false;
  r.run(1500);
  CHECK(!r.d.ui.romaji && r.d.ui.currentPicture && r.board.panel != both && r.board.panel == whole(r.d.ui));
  // An older app does not send it, which means yes.
  CHECK(Media().romaji);
}

static void setLocked(Rig &r, bool locked) {
  r.packet.locked = locked;
  r.send();
  r.run(100);
}

// What the panel shows, which is also what the rules say. Only a whole picture counts.
static bool clockThere(Rig &r) {
  CHECK(r.d.clockShown() == r.d.ui.lockClock);
  CHECK(r.board.panel == whole(r.d.ui));
  return r.d.ui.lockClock;
}

// Runs until the clock is gone. That takes no more than 100 ms.
static void clockLeaves(Rig &r) {
  for (int i = 0; i < 20 && r.d.ui.lockClock; i++) r.pass();
  CHECK(!r.d.ui.lockClock);
}

static void until(Rig &r, uint32_t from, uint32_t ms) {
  while (r.board.now - from < ms) r.pass();
}

static bool still(const UiState &s) {
  return s.screenLag == 0 && s.sectionLag == 0 && s.vramLag == 0 && s.partLag == 0 && s.empty == 0 && s.titleLag == 0 && s.lineLag == 0 && s.lineGlide == 0 &&
         s.stageLag == 0 && s.bannerLag == 0 && s.coverFade == 0 && s.press == 0 && !s.leavingBanner;
}

static void clockWhileLocked() {
  for (Look look : looks) for (uint8_t page = 0; page < 4; page++) {
    Rig r;
    r.setLook(look);
    r.d.openPage(page);
    r.run(1000);
    CHECK(!clockThere(r));
    r.packet.stats.cpu = 80;  // A movement that is under way ends with the page.
    setLocked(r, true);
    CHECK(clockThere(r) && r.d.currentPage == page && still(r.d.ui));
    CHECK(!strcmp(r.d.ui.clock, "14:32") && r.d.ui.second == 20 && !strcmp(r.d.ui.weekday, "Monday") && !strcmp(r.d.ui.date, "28 December"));
    r.run(60000);
    CHECK(clockThere(r));

    // The page comes back at once and at rest, although its numbers have changed.
    r.packet.stats.cpu = 10;
    r.packet.locked = false;
    r.send();
    clockLeaves(r);
    CHECK(still(r.d.ui) && r.d.ui.cpu == 10);
    CHECK(!clockThere(r) && r.d.currentPage == page && r.board.saves == 1);
  }
  CHECK(!Packet().locked);  // Older apps do not send it.

  // The light comes on with the clock already there.
  Rig r;
  r.d.config.sleepEnabled = true;
  r.setClock(23, 30);
  setLocked(r, true);
  CHECK(r.dark() && r.logEnds("-"));
  const std::string before = r.board.log;
  r.tap(160, 100);
  CHECK(r.dark());
  r.board.hour = 7;
  while (r.dark()) r.pass();
  CHECK(r.board.log.compare(0, before.size() + 2, before + "p+") == 0 && r.d.ui.lockClock);
  CHECK(clockThere(r));
}

static void clockFollowsTheTime() {
  struct Moment { int hour, minute, second, weekday, day, month; const char *clock, *name, *date; };
  static const Moment moments[] = {
    {23, 59, 59, 4, 31, 12, "23:59", "Thursday", "31 December"}, {0, 0, 0, 5, 1, 1, "00:00", "Friday", "1 January"},
    {23, 59, 59, 3, 30, 9, "23:59", "Wednesday", "30 September"}, {0, 0, 0, 4, 1, 10, "00:00", "Thursday", "1 October"},
    {23, 59, 59, 0, 28, 2, "23:59", "Sunday", "28 February"}, {0, 0, 0, 1, 1, 3, "00:00", "Monday", "1 March"},
    {9, 5, 7, 2, 7, 4, "09:05", "Tuesday", "7 April"}, {9, 5, 7, 6, 7, 5, "09:05", "Saturday", "7 May"},
    {1, 2, 3, 1, 7, 6, "01:02", "Monday", "7 June"}, {1, 2, 3, 1, 7, 7, "01:02", "Monday", "7 July"},
    {1, 2, 3, 1, 7, 8, "01:02", "Monday", "7 August"}, {1, 2, 3, 1, 7, 11, "01:02", "Monday", "7 November"}};
  for (Look look : looks) {
    Rig r;
    r.setLook(look);
    setLocked(r, true);
    for (const Moment &moment : moments) {
      r.board.hour = moment.hour; r.board.minute = moment.minute; r.board.second = moment.second;
      r.board.weekday = moment.weekday; r.board.day = moment.day; r.board.month = moment.month;
      r.run(1100);
      CHECK(clockThere(r) && !strcmp(r.d.ui.clock, moment.clock) && r.d.ui.second == moment.second);
      CHECK(!strcmp(r.d.ui.weekday, moment.name) && !strcmp(r.d.ui.date, moment.date));
    }
  }
  // Each second comes when it begins, not with the next packet or the next look at everything.
  Rig r;
  r.connected = false;
  setLocked(r, true);
  for (int i = 0; i < 8; i++) {
    r.board.second++;
    r.run(100);
    CHECK(clockThere(r) && r.d.ui.second == r.board.second);
  }
}

// Without the time there is no clock, and never a wrong one.
static void clockNeedsTheTime() {
  Rig r;
  r.board.timeKnown = false;
  setLocked(r, true);
  r.run(3000);
  CHECK(!clockThere(r) && r.d.ui.screen == Screen::Home);
  r.board.timeKnown = true;
  r.run(100);
  CHECK(clockThere(r) && !strcmp(r.d.ui.clock, "14:32"));
  r.board.timeKnown = false;
  r.run(100);
  CHECK(!clockThere(r));
}

// Every message carries the state, so a lost one only delays the change.
static void clockSurvivesLostMessages() {
  Rig r;
  setLocked(r, true);
  CHECK(clockThere(r));
  r.connected = false;
  r.run(2500);  // The PC was unlocked, but nobody heard it.
  CHECK(clockThere(r));
  setLocked(r, false);
  CHECK(!clockThere(r));
}

static void clockGoesWithTheData() {
  for (Look look : looks) {
    Rig r;
    r.setLook(look);
    setLocked(r, true);
    r.silentFor(4900);
    CHECK(clockThere(r));
    r.silentFor(5200);
    CHECK(!clockThere(r) && r.d.ui.link == Link::Offline && r.d.ui.screen == Screen::Home);
    r.silentFor(29900);
    CHECK(!clockThere(r) && !r.dark());
    r.silentFor(30100);
    CHECK(r.dark());
    // A tap in the dark only wakes it. That is no tap on the clock.
    r.tap(160, 100);
    CHECK(!r.dark() && !r.d.ui.lockClock);
    r.connected = true;
    r.run(200);
    CHECK(clockThere(r));
  }
}

static void clockAndMusic() {
  const auto pause = [](Rig &r) {
    r.packet.media.state = "paused";
    r.send();
    return r.board.now;
  };
  for (bool follow : {true, false}) {  // Lyrics that are there stay until the music has been off for 10 s.
    Rig r;
    r.d.config.followMusic = follow;
    r.d.setLyricsView(true);
    r.playMusic();
    r.d.openPage(2);
    r.run(1500);
    setLocked(r, true);
    r.run(3000);
    CHECK(!r.d.clockShown() && !r.d.ui.lockClock && r.d.currentPage == 2);
    uint32_t paused = pause(r);  // Between two songs.
    until(r, paused, 9000);
    r.packet.media.state = "playing";
    r.send();
    r.run(5000);
    CHECK(!r.d.clockShown() && !r.d.ui.lockClock);
    paused = pause(r);
    until(r, paused, 9900);
    CHECK(!r.d.clockShown() && !r.d.ui.lockClock);
    until(r, paused, 10200);
    CHECK(clockThere(r) && still(r.d.ui) && r.d.currentPage == (follow ? 0 : 2));
    setLocked(r, false);
    CHECK(!clockThere(r) && r.d.currentPage == (follow ? 0 : 2));
  }
  for (bool follow : {true, false}) for (uint8_t page : {0, 1, 3}) {  // Music starts under the clock.
    Rig r;
    r.d.config.followMusic = follow;
    r.d.openPage(page);
    setLocked(r, true);
    CHECK(clockThere(r));
    r.playMusic();
    r.send();
    if (follow) clockLeaves(r);
    CHECK(still(r.d.ui));
    r.run(1000);
    CHECK(r.d.ui.lockClock == !follow && r.d.currentPage == (follow ? 2 : page));
    if (!follow) continue;
    until(r, pause(r), 10200);
    CHECK(clockThere(r) && r.d.currentPage == 0);
  }
  {  // Somebody who looks at the settings keeps them.
    Rig r;
    r.d.openPage(3);
    setLocked(r, true);
    r.tap(160, 100);
    r.playMusic();
    r.run(2000);
    CHECK(!clockThere(r) && r.d.currentPage == 3);
  }
  {  // Music on another page does not hold the clock off,
    Rig r;
    r.playMusic();
    r.run(1500);
    r.tapTab(0);
    setLocked(r, true);
    CHECK(clockThere(r) && r.d.currentPage == 0);
  }
  {  // and neither does something else that plays, like a video.
    Rig r;
    r.playMusic();
    r.packet.media.follows = false;
    r.d.openPage(2);
    r.run(1500);
    setLocked(r, true);
    CHECK(clockThere(r) && r.d.currentPage == 2);
  }
}

static void alertOverTheClock() {
  for (Look look : looks) for (uint8_t page = 0; page < 4; page++) {
    Rig r;
    r.setLook(look);
    r.d.openPage(page);
    setLocked(r, true);
    CHECK(r.plugin(alertBody(1, "needs_you", true)));
    r.run(100);
    CHECK(clockThere(r) && r.d.ui.banner && still(r.d.ui));
    r.tap(200, 222);
    CHECK(clockThere(r) && !r.d.ui.banner && r.touchPaints == 1 && r.d.currentPage == page);
    r.run(2000);
    CHECK(clockThere(r) && !r.d.ui.banner);
    CHECK(r.plugin(alertBody(2, "finished", false)));
    r.run(100);
    CHECK(clockThere(r) && r.d.ui.banner);
    r.tap(200, 100);  // Next to it is the clock.
    CHECK(!clockThere(r) && (page == 1) == !r.d.ui.banner && still(r.d.ui));
  }
  // An urgent one lights a sleeping display, and the clock is there too.
  Rig r;
  r.d.config.sleepEnabled = true;
  r.setClock(23, 30);
  setLocked(r, true);
  CHECK(r.dark() && r.plugin(alertBody(3, "needs_you", true)));
  r.run(100);
  CHECK(!r.dark() && clockThere(r) && r.d.ui.banner);
  r.tap(200, 222);
  CHECK(r.dark());
}

static void tapOnTheClock(uint32_t start = 1000) {
  for (Look look : looks) for (uint8_t page = 0; page < 4; page++) {
    // Places of tabs, sections, setting rows and playback buttons.
    for (const auto &place : std::vector<std::pair<int, int>>{{20, 53}, {20, 100}, {20, 145}, {20, 191}, {40, 222}, {120, 222}, {200, 222}, {280, 222}, {200, 18}, {200, 60}, {200, 110}, {160, 175}, {280, 175}}) {
      Rig r(start);
      r.setLook(look);
      r.d.openPage(page);
      setLocked(r, true);
      const int saves = r.board.saves;
      r.tap(place.first, place.second);
      CHECK(!clockThere(r) && r.touchPaints == 1 && still(r.d.ui));
      CHECK(r.d.currentPage == page && r.d.settingsSection == 0 && !r.d.lyricsView && r.board.saves == saves && r.board.viewSaves == 0 && r.board.command.empty());
    }
  }
  Rig r(start);
  setLocked(r, true);
  uint32_t tapped = r.board.now;
  r.tap(160, 100);
  until(r, tapped, 29900);
  CHECK(!clockThere(r));
  until(r, tapped, 30200);
  CHECK(clockThere(r));

  // Every tap on the page starts the 30 s again, also one that does nothing there.
  r.tap(160, 100);
  r.run(20000);
  r.tapTab(1);
  CHECK(!clockThere(r) && r.d.currentPage == 1);
  r.run(20000);
  tapped = r.board.now;
  r.tap(160, 100);
  until(r, tapped, 29900);
  CHECK(!clockThere(r) && r.d.currentPage == 1);
  until(r, tapped, 30200);
  CHECK(clockThere(r) && r.d.currentPage == 1);

  // A tap from before the lock does not hold the clock off, nor does one from the lock before.
  r.tap(160, 100);
  setLocked(r, false);
  r.tapTab(0);
  setLocked(r, true);
  CHECK(clockThere(r));

  // The same when the PC is unlocked already and only the picture is still that of the clock.
  r.packet.locked = false;
  r.send();
  CHECK(r.d.ui.lockClock);
  r.d.touch(160, 100);
  CHECK(!clockThere(r) && r.d.currentPage == 0);
  setLocked(r, true);
  CHECK(clockThere(r));
}

// Every tap on a page counts while the PC is locked, not only those after a tap on the clock.
static void tapsWhileLocked(uint32_t start = 1000) {
  const auto playing = [](Rig &r, Look look, bool lyricsView) {
    r.setLook(look);
    r.d.setLyricsView(lyricsView);
    r.playMusic();
    r.run(1500);
    CHECK(r.d.currentPage == 2);
  };
  const auto clockAfter = [](Rig &r, uint32_t tapped, uint8_t page) {
    until(r, tapped, 29900);
    CHECK(!clockThere(r) && r.d.currentPage == page);
    until(r, tapped, 30200);
    CHECK(clockThere(r) && r.d.currentPage == page);
  };
  for (Look look : looks) {
    {  // A tab on the lyrics shows its page.
      Rig r(start);
      playing(r, look, true);
      setLocked(r, true);
      r.run(40000);
      const uint32_t tapped = r.board.now;
      r.tapTab(0);
      CHECK(!clockThere(r) && r.d.currentPage == 0 && r.d.ui.screen == Screen::Home);
      clockAfter(r, tapped, 0);
    }
    {  // A playback button too, so the music is off for 10 s before the 30 s are over.
      Rig r(start);
      playing(r, look, false);
      setLocked(r, true);
      const uint32_t tapped = r.board.now;
      r.tap(look == Look::Levels ? 150 : 160, 175);
      CHECK(r.board.command == "play_pause");
      r.packet.media.state = "paused";
      r.send();
      until(r, tapped, 10300);
      CHECK(!clockThere(r) && r.d.currentPage == 0);
      clockAfter(r, tapped, 0);
    }
    {  // One from before the lock does not.
      Rig r(start);
      playing(r, look, false);
      r.tap(look == Look::Levels ? 150 : 160, 175);
      setLocked(r, true);
      r.packet.media.state = "paused";
      r.send();
      const uint32_t paused = r.board.now;
      until(r, paused, 10200);
      CHECK(clockThere(r) && r.d.currentPage == 0);
    }
    {  // A banner on a page is a part of it. One over the clock is not, so the clock stays.
      Rig r(start);
      r.setLook(look);
      setLocked(r, true);
      CHECK(r.plugin(alertBody(1, "needs_you", true)));
      r.run(100);
      r.tap(200, 222);
      CHECK(clockThere(r) && !r.d.ui.banner);
      r.tap(160, 100);
      CHECK(r.plugin(alertBody(2, "needs_you", true)));
      r.run(20000);
      const uint32_t tapped = r.board.now;
      r.tap(200, 222);
      CHECK(!clockThere(r) && !r.d.alertBanner.active(r.d.plugins.snapshot().alert));
      clockAfter(r, tapped, 0);
    }
  }
}

// The clock is painted when a second begins and when a packet comes, not a third time.
static void clockPaintsOnlyWhatIsNew() {
  Rig r;
  r.d.config.animations = false;
  setLocked(r, true);
  r.connected = false;
  r.send();
  r.run(200);
  const int before = r.board.paints();
  for (int i = 0; i < 4; i++) {
    r.board.second++;
    r.run(1000);
    CHECK(clockThere(r) && r.d.ui.second == r.board.second);
  }
  CHECK(r.board.paints() == before + 4);
  // Under a page every second counts again, from the first one on.
  r.connected = true;
  setLocked(r, false);
  r.connected = false;
  CHECK(!clockThere(r));
  for (int i = 0; i < 4; i++) {
    const int paints = r.board.paints();
    r.run(1100);
    CHECK(r.board.paints() > paints);
  }
}

// A paint asks once whether the clock is there. Otherwise the time that arrives meanwhile takes the stage off the lyrics.
static void oneDecisionPerPaint() {
  Rig r;
  r.d.config.followMusic = false;
  r.playMusic();
  r.packet.media.follows = false;
  openLyrics(r);
  r.run(12000);
  CHECK(r.d.ui.stage == Stage::Cover);
  r.board.timeKnown = false;
  setLocked(r, true);
  CHECK(!clockThere(r) && r.d.ui.stage == Stage::Cover);
  r.board.timeKnown = r.board.timeComes = true;
  const uint32_t passes = r.d.scheduler.renderPasses;
  while (r.d.scheduler.renderPasses == passes) r.pass();
  CHECK(!r.d.ui.lockClock && r.d.ui.stage == Stage::Cover);
  r.board.timeComes = false;
  r.run(100);
  CHECK(clockThere(r) && r.d.ui.stage == Stage::None);
}

// Tapping the clock shortly before millis() overflows.
static void tapNearOverflow() {
  for (uint32_t before : {1u, 5000u, 29995u, 30000u}) {
    Rig r(UINT32_MAX - 40000);
    setLocked(r, true);
    while (UINT32_MAX - r.board.now > before) r.pass();
    CHECK(clockThere(r));
    const uint32_t tapped = r.board.now;
    r.tap(160, 100);
    until(r, tapped, 29900);
    CHECK(!clockThere(r));
    until(r, tapped, 30200);
    CHECK(clockThere(r));
    // After 49.7 days the same numbers come again.
    r.board.now = tapped + 5000;
    r.send();
    r.run(100);
    CHECK(clockThere(r));
  }
}

// The spectrum repaints the bottom of the lyrics view, but never under the clock.
static void noSpectrumUnderTheClock() {
  for (Look look : looks) {
    Rig r;
    r.d.config.look = look;
    r.d.config.followMusic = false;
    openSpectrum(r);
    r.packet.media.follows = false;  // Not music any more, so after 10 s the clock may cover the lyrics.
    r.connected = true;
    r.run(12000);
    r.connected = false;
    setLocked(r, true);
    CHECK(clockThere(r) && r.d.currentPage == 2 && r.d.lyricsView && r.d.ui.stage == Stage::None);
    const uint32_t spectra = r.d.scheduler.maxSpectrumRenderMs;
    const uint32_t passes = r.d.scheduler.renderPasses;
    const int paints = r.board.paints();
    r.board.paintMs = 3;
    playSound(r, 3000);
    CHECK(r.board.paints() - paints == (int)(r.d.scheduler.renderPasses - passes));
    CHECK(clockThere(r) && r.d.scheduler.maxSpectrumRenderMs == spectra);
    // When the clock goes, no pass may leave half of it behind. Right after a paint the spectrum comes first.
    const uint32_t painted = r.d.scheduler.renderPasses;
    r.board.second++;
    while (r.d.scheduler.renderPasses == painted) r.pass();
    CHECK(clockThere(r));
    r.packet.locked = false;
    r.send();
    for (int i = 0; i < 20 && r.d.ui.lockClock; i++) playSound(r, 5);
    CHECK(!r.d.ui.lockClock && r.board.panel == whole(r.d.ui) && r.d.ui.bars);
    playSound(r, 500);
    CHECK(r.d.scheduler.maxSpectrumRenderMs > spectra);
  }
}

static void overflow() {
  darkAndWake(kNearOverflow);
  followsMusic(kNearOverflow);
  tapOnTheClock(kNearOverflow);
  tapsWhileLocked(kNearOverflow);
  tapNearOverflow();
}

// Only a critical GPU temperature or memory use blinks, and only on Home.
static void criticalBlinks() {
  const auto criticalRig = [](Rig &r, float gpuTemp, float memory) {
    r.packet.stats.gpuTemp = gpuTemp;
    r.packet.stats.memoryPct = memory;
    r.run(1500);
  };
  // Runs for 5 s and checks the times at which the tile changes.
  const auto blinksEvenly = [](Rig &r) {
    std::vector<uint32_t> changes;
    bool dark = r.d.ui.blinkDark;
    for (int i = 0; i < 1000; i++) {
      r.pass();
      CHECK(r.d.ui.gpuHot == r.d.ui.gpuCritical && r.d.ui.memoryAlert == r.d.ui.memoryCritical);
      if (r.d.ui.blinkDark != dark) changes.push_back(r.board.now);
      dark = r.d.ui.blinkDark;
      CHECK(r.d.ui.gpuFill() == (r.d.ui.gpuCritical && !dark) && r.d.ui.memoryFill() == (r.d.ui.memoryCritical && !dark));
    }
    CHECK(changes.size() >= 19 && changes.size() <= 21);
    for (size_t i = 1; i < changes.size(); i++) CHECK(changes[i] - changes[i - 1] >= 170 && changes[i] - changes[i - 1] <= 330);
  };

  {  // The first level stays red.
    Rig r;
    criticalRig(r, 84, 58);
    for (int i = 0; i < 600; i++) {
      r.pass();
      CHECK(r.d.ui.gpuHot && !r.d.ui.gpuCritical && !r.d.ui.blinkDark && r.d.ui.gpuFill());
    }
    CHECK(!strcmp(r.d.ui.gpuName(), "GPU hot"));
  }
  {  // The second level blinks although no number changes, and starts with red.
    Rig r;
    r.run(1500);
    r.packet.stats.gpuTemp = 90;
    while (!r.d.ui.gpuCritical) r.pass();
    CHECK(!r.d.ui.blinkDark && r.d.ui.gpuFill());
    r.run(1500);
    blinksEvenly(r);
    CHECK(r.d.ui.gpuCritical && !r.d.ui.memoryCritical && !strcmp(r.d.ui.gpuName(), "GPU hot!"));
    r.silentFor(5100);
    CHECK(!r.d.ui.gpuCritical && !r.d.ui.blinkDark && !r.d.ui.gpuFill());
  }
  {
    Rig r;
    criticalRig(r, 60, 96);
    blinksEvenly(r);
    CHECK(r.d.ui.memoryCritical && !r.d.ui.gpuCritical && !r.d.ui.gpuFill() && !strcmp(r.d.ui.memoryName(), "RAM full"));
  }
  {  // The second one joins the rhythm of the first.
    Rig r;
    criticalRig(r, 90, 58);
    r.packet.stats.memoryPct = 96;
    r.run(1500);
    blinksEvenly(r);
    CHECK(r.d.ui.gpuCritical && r.d.ui.memoryCritical);
  }
  {  // Full load is normal in a game.
    Rig r;
    r.packet.stats.cpu = r.packet.stats.gpu = 100;
    r.run(1500);
    for (int i = 0; i < 600; i++) {
      r.pass();
      CHECK(!r.d.ui.gpuCritical && !r.d.ui.memoryCritical && !r.d.ui.blinkDark && r.d.ui.gpuFill());
    }
    CHECK(!strcmp(r.d.ui.cpuName(), "CPU high") && !strcmp(r.d.ui.gpuName(), "GPU high"));
  }
  {
    Rig r;
    r.d.config.reducedMotion = true;
    criticalRig(r, 90, 58);
    for (int i = 0; i < 600; i++) {
      r.pass();
      CHECK(r.d.ui.gpuCritical && !r.d.ui.blinkDark && r.d.ui.gpuFill());
    }
    CHECK(!strcmp(r.d.ui.gpuName(), "GPU hot!"));
  }
  {  // A warning is not decoration.
    Rig r;
    r.d.config.animations = false;
    criticalRig(r, 90, 58);
    blinksEvenly(r);
  }
  {  // Other pages are not painted more often.
    int paints[2];
    for (int hot = 0; hot < 2; hot++) {
      Rig r;
      criticalRig(r, hot ? 90 : 50, 58);
      r.d.openPage(2);
      r.run(1500);
      const int before = r.board.paints();
      r.run(5000);
      paints[hot] = r.board.paints() - before;
      CHECK(r.d.ui.screen == Screen::Media && r.d.ui.gpuCritical == (hot == 1));
    }
    CHECK(paints[0] == paints[1]);
  }
}

// Rain or snow that starts within the hour.
static void forecast(Rig &r, int minutes, bool snow = false) {
  r.packet.weather.available = true;
  r.packet.weather.temperature = 21.4f;
  r.packet.weather.weatherCode = 2;
  r.packet.weather.rainMinutes = minutes;
  r.packet.weather.snow = snow;
  r.send();
}
static bool rainBanner(const Rig &r) {
  return r.d.ui.banner && (r.d.ui.banner->level == PluginAlertLevel::Rain || r.d.ui.banner->level == PluginAlertLevel::Snow);
}
static const uint32_t kHour = 3600000;
// Time goes by without a pass in between: the loop would take long to run through an hour.
static void later(Rig &r, uint32_t ms) {
  r.board.now += ms;
  r.send();
  r.run(100);
}

static void rainWords() {
  CHECK(!strcmp(rainText(false, 0), "Rain soon") && !strcmp(rainText(true, 0), "Snow soon"));
  CHECK(!strcmp(rainText(false, 5), "Rain in 5 min") && !strcmp(rainText(false, 60), "Rain in 60 min"));
  CHECK(!strcmp(rainText(true, 25), "Snow in 25 min"));

  Weather w;
  CHECK(w.rainMinutes == -1 && !w.snow);
  for (int minutes : {0, 5, 25, 60}) {
    w.announce(minutes, "rain");
    CHECK(w.rainMinutes == minutes && !w.snow);
  }
  w.announce(15, "snow");
  CHECK(w.rainMinutes == 15 && w.snow);
  for (int minutes : {-1, -5, 1, 7, 61, 65, 100000}) {
    w.announce(minutes, "rain");
    CHECK(w.rainMinutes == -1 && !w.snow);
  }
  for (const char *kind : {"", "hail", "Rain", "rain "}) {
    w.announce(25, kind);
    CHECK(w.rainMinutes == -1 && !w.snow);
  }
  // The plugins cannot send these levels.
  Rig r;
  CHECK(!r.plugin(alertBody(1, "rain", false)) && !r.plugin(alertBody(1, "snow", false)));
}

static void rainIsAnnounced() {
  Rig r;
  r.run(1500);
  CHECK(r.d.ui.rainMinutes == -1 && !r.d.ui.banner);  // An old app sends none.
  forecast(r, 25, true);
  r.run(100);
  CHECK(r.d.ui.rainMinutes == 25 && r.d.ui.snow && !r.d.ui.banner);
  r.packet.weather.available = false;
  r.send();
  r.run(2000);
  CHECK(r.d.ui.rainMinutes == -1 && !r.d.ui.banner);
  forecast(r, 10);
  r.run(100);
  CHECK(r.d.ui.rainMinutes == 10 && rainBanner(r));
  r.silentFor(5100);
  CHECK(r.d.ui.link == Link::Offline && r.d.ui.rainMinutes == -1 && !r.d.ui.banner);
}

static void rainBannerOnce(uint32_t start) {
  for (Look look : looks) {
    Rig r(start);
    r.setLook(look);
    forecast(r, 20);
    r.run(2000);
    CHECK(!r.d.ui.banner);
    forecast(r, 15);
    const uint32_t shown = r.board.now;
    r.run(1000);
    CHECK(rainBanner(r) && r.d.ui.banner->level == PluginAlertLevel::Rain && r.d.ui.banner->present);
    CHECK(!strcmp(r.d.ui.banner->title, "Rain in 15 min") && !r.d.ui.banner->detail[0] && r.d.ui.bannerLag == 0);
    CHECK(r.board.panel == whole(r.d.ui));
    forecast(r, 10);
    r.run(100);
    CHECK(rainBanner(r) && !strcmp(r.d.ui.banner->title, "Rain in 15 min") && r.d.ui.rainMinutes == 10);
    until(r, shown, 9900);
    CHECK(rainBanner(r));
    until(r, shown, 10100);
    // It slides out with its text.
    CHECK(!r.d.ui.banner && r.d.ui.leavingBanner && !strcmp(r.d.ui.leavingBanner->title, "Rain in 15 min"));
    r.run(600);
    CHECK(!r.d.ui.leavingBanner && r.board.panel == whole(r.d.ui));

    // A forecast that comes and goes does not bring it back within the hour.
    for (int minutes : {-1, 10, -1, 20, 15, 0}) {
      forecast(r, minutes);
      r.run(1500);
      CHECK(!r.d.ui.banner);
    }
    later(r, kHour - 30000 - (r.board.now - shown));
    CHECK(!r.d.ui.banner);
    later(r, 31000);
    CHECK(rainBanner(r) && !strcmp(r.d.ui.banner->title, "Rain soon"));
  }
  Rig r(start);
  forecast(r, 5, true);
  r.run(100);
  CHECK(rainBanner(r) && r.d.ui.banner->level == PluginAlertLevel::Snow && !strcmp(r.d.ui.banner->title, "Snow in 5 min"));
  CHECK(alertIcon(PluginAlertLevel::Snow) == Icon::Snow && alertIcon(PluginAlertLevel::Rain) == Icon::Rain);
}

static void rainBannerTapped() {
  for (Look look : looks) for (bool lyricsView : {false, true}) {
    Rig r;
    r.setLook(look);
    r.d.setLyricsView(lyricsView);
    r.playMusic();
    r.run(1500);
    CHECK(r.d.currentPage == 2);
    forecast(r, 10);
    r.run(600);
    CHECK(rainBanner(r));
    const int saves = r.board.viewSaves;
    r.tap(200, 222);
    CHECK(!r.d.ui.banner && r.touchPaints == 1 && r.d.currentPage == 2 && r.d.lyricsView == lyricsView);
    CHECK(r.board.command.empty() && r.board.viewSaves == saves);
    r.run(12000);
    CHECK(!r.d.ui.banner);
  }
}

static void rainBannerAndAlerts() {
  {  // An alert is there first. The rain waits until it is gone.
    Rig r;
    r.run(100);
    CHECK(r.plugin(alertBody(1, "needs_you", false)));
    forecast(r, 15);
    r.run(20000);
    CHECK(r.d.ui.banner && !rainBanner(r));
    r.tap(200, 222);
    r.run(600);
    CHECK(rainBanner(r) && !r.d.alertBanner.active(r.d.plugins.snapshot().alert));
    r.tap(200, 222);
    r.run(600);
    CHECK(!r.d.ui.banner && !r.d.alertBanner.active(r.d.plugins.snapshot().alert));
  }
  {  // The alert takes the place of the rain, which is over with that.
    Rig r;
    forecast(r, 15);
    r.run(2000);
    CHECK(rainBanner(r));
    CHECK(r.plugin(alertBody(2, "needs_you", false)));
    r.run(600);
    CHECK(r.d.ui.banner && !rainBanner(r));
    r.tap(200, 222);
    r.run(2000);
    CHECK(!r.d.ui.banner);
  }
  {  // A tap before the alert is painted is meant for the rain.
    Rig r;
    forecast(r, 15);
    r.run(2000);
    CHECK(r.plugin(alertBody(3, "needs_you", false)));
    CHECK(rainBanner(r));
    r.d.touch(200, 222);
    CHECK(r.d.alertBanner.active(r.d.plugins.snapshot().alert));
    r.run(600);
    CHECK(r.d.ui.banner && !rainBanner(r));
  }
}

static void rainBannerWaits() {
  {  // Not in the dark, and it neither wakes the display nor comes up long after.
    Rig r;
    r.d.config.sleepEnabled = true;
    r.setClock(23, 30);
    CHECK(r.dark());
    const std::string log = r.board.log;
    forecast(r, 10);
    r.run(3000);
    CHECK(r.dark() && r.board.log == log);
    forecast(r, -1);
    later(r, 2 * kHour);
    r.setClock(8, 0);
    r.run(2000);
    CHECK(!r.dark() && !r.d.ui.banner);
    forecast(r, 10);
    r.run(100);
    CHECK(rainBanner(r));
  }
  {  // The clock of a locked PC has the text already.
    Rig r;
    setLocked(r, true);
    forecast(r, 10);
    r.run(3000);
    CHECK(clockThere(r) && !r.d.ui.banner && r.d.ui.rainMinutes == 10);
    setLocked(r, false);
    r.run(100);
    CHECK(rainBanner(r));
  }
  {  // The plugins page shows no banner.
    Rig r;
    r.d.openPage(1);
    forecast(r, 10);
    r.run(20000);
    CHECK(!r.d.ui.banner);
    r.tapTab(0);
    r.run(600);
    CHECK(rainBanner(r));
    r.tapTab(1);
    CHECK(!r.d.ui.banner);
  }
}

int main() {
  rainWords();
  rainIsAnnounced();
  rainBannerOnce(1);  // Right after boot.
  rainBannerOnce(1000);
  rainBannerOnce(UINT32_MAX - 5000);
  rainBannerOnce(UINT32_MAX - kHour);
  rainBannerTapped();
  rainBannerAndAlerts();
  rainBannerWaits();
  firstPictureBeforeLight();
  waitingLiveOffline();
  criticalBlinks();
  darkAndWake();
  tabsInEveryLook();
  everySettingRow();
  playbackButtons();
  lyricsViewIsSavedOnce();
  followsMusic();
  followsInTheDark();
  scheduledSleep();
  alertHides();
  pluginSession();
  coverBelongsToItsTrack();
  configure();
  lyricsBetweenPackets();
  searchThenCover();
  lyricsMessages();
  spectrumPace();
  movingLinesRepaintTheirRows();
  dotsComeAtOnce();
  stageChangeRepaintsAll();
  usbIsReadAfterPaint();
  wordsLightUp();
  picturesAreOrderedAndShown();
  everyPictureRepaints();
  picturesFollowTheSong();
  linesGlide();
  picturesBelongToALook();
  romajiCanBeHidden();
  clockWhileLocked();
  clockFollowsTheTime();
  clockNeedsTheTime();
  clockSurvivesLostMessages();
  clockGoesWithTheData();
  clockAndMusic();
  alertOverTheClock();
  tapOnTheClock();
  tapsWhileLocked();
  clockPaintsOnlyWhatIsNew();
  oneDecisionPerPaint();
  noSpectrumUnderTheClock();
  overflow();
  puts("display_test passed");
}
