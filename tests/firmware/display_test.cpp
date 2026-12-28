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
  int hour = 14, minute = 32;
  bool timeKnown = true;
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
  bool localTime(int &h, int &m) override {
    if (!timeKnown) return false;
    h = hour;
    m = minute;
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
      for (size_t i = 0; i < lines.size(); i++) window.add(lines[i].first, lines[i].second.c_str(), i < ids.size() ? ids[i] : 0);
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

  {  // The alerts stay on without blinking and end with the live data.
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
    CHECK(r.d.ui.stage == Stage::Break && r.d.ui.dots == 1);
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

  // A new line that a step of the spectrum shows first still gets its own repaint, and at once if it moves.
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
    CHECK(r.d.scheduler.renderPasses == passes);
    const uint32_t shown = r.board.now;
    while (r.d.scheduler.renderPasses == passes && r.board.now - repainted < 500) playSound(r, 5);
    CHECK(r.board.now - shown <= 10 || (!animations && r.board.now - repainted <= 85));
    CHECK(r.board.panel == whole(r.d.ui));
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
  CHECK(other.d.ui.stage == Stage::Break && other.d.ui.dots > 0);
  other.tapTrack();
  CHECK(!other.d.lyricsView && other.d.ui.stage == Stage::None && other.d.ui.dots == 0);
  other.tapTrack();
  CHECK(other.d.ui.stage == Stage::Break);
  other.tapTab(0);
  CHECK(other.d.lyricsView && other.d.ui.stage == Stage::None && other.d.ui.dots == 0);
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

static void overflow() {
  darkAndWake(kNearOverflow);
  followsMusic(kNearOverflow);
}

int main() {
  firstPictureBeforeLight();
  waitingLiveOffline();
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
  stageChangeRepaintsAll();
  usbIsReadAfterPaint();
  picturesAreOrderedAndShown();
  everyPictureRepaints();
  picturesFollowTheSong();
  picturesBelongToALook();
  romajiCanBeHidden();
  overflow();
  puts("display_test passed");
}
