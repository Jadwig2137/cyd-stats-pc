#include <stdio.h>
#include <stdlib.h>

#include <algorithm>
#include <functional>
#include <string>
#include <vector>

#include "looks.h"
#include "motion.h"
#include "tile_painter.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

typedef std::vector<uint16_t> Panel;
static Canvas canvas;
static uint16_t art[UiState::kCoverSize * UiState::kCoverSize];
static PluginPageState pluginState;
static PluginPage pairs, mixed, crowded, unknown;
static PluginAlert needsYou, finished, slow;

static uint32_t paint(TilePainter &painter, const UiState &s, Panel &panel, int top = 0) {
  return painter.paint(canvas, [&](Canvas &c) { drawScreen(c, s); },
    [&](int x, int y, int width, int height, const uint16_t *pixels) {
      CHECK(x >= 0 && y >= 0 && x + width <= 320 && y + height <= 240);
      for (int j = 0; j < height; j++) memcpy(&panel[(y + j) * 320 + x], pixels + j * 320, width * 2);
    }, top);
}

static Panel whole(const UiState &s) {
  TilePainter painter;
  Panel panel(320 * 240, 0xF81F);
  CHECK(paint(painter, s, panel) == 320 * 240);
  return panel;
}

static PluginPage pageFrom(const char *title, const char *rows) {
  std::string body = std::string("{\"version\":2,\"page\":{\"id\":\"test\",\"title\":\"") + title +
    "\",\"position\":1,\"count\":3,\"rows\":[" + rows + "]},\"alert\":null}";
  CHECK(pluginState.receive(body.data(), body.size(), true));
  return pluginState.snapshot().page;
}

static PluginAlert alertOf(PluginAlertLevel level, const char *title, const char *detail) {
  PluginAlert alert{};
  alert.present = true;
  alert.level = level;
  strcpy(alert.title, title);
  strcpy(alert.detail, detail);
  return alert;
}

static void prepare() {
  for (int y = 0; y < 112; y++) for (int x = 0; x < 112; x++) {
    const int dx = x - 60, dy = y - 50;
    art[y * 112 + x] = dx * dx + dy * dy < 900 ? rgb(0xFFC64F) : mix(rgb(0x7A2E5D), rgb(0x1B2B52), y * 32 / 112);
  }
  pluginState.startSession();
  pairs = pageFrom("Claude Code",
    "{\"type\":\"pair\",\"label\":\"cyd-stats-pc\",\"value\":\"Needs you\",\"icon\":\"agent\",\"color\":\"warning\"},"
    "{\"type\":\"pair\",\"label\":\"api\",\"value\":\"Working, 4 min\",\"icon\":\"clock\"},"
    "{\"type\":\"pair\",\"label\":\"website\",\"value\":\"Finished\",\"icon\":\"check\",\"color\":\"good\"}");
  mixed = pageFrom("Build server",
    "{\"type\":\"number\",\"label\":\"Queue\",\"value\":\"12\",\"color\":\"danger\"},"
    "{\"type\":\"progress\",\"label\":\"Tests\",\"value\":64,\"icon\":\"cpu\"},"
    "{\"type\":\"divider\"},"
    "{\"type\":\"chart\",\"values\":[10,40,30,80,60,90,20,50],\"color\":\"good\"},"
    "{\"type\":\"text\",\"text\":\"Last build 4 minutes ago\",\"color\":\"muted\"}");
  crowded = pageFrom("A page with eight rows and quite a long title",
    "{\"type\":\"text\",\"text\":\"Text\"},{\"type\":\"pair\",\"label\":\"A long label that needs cutting\",\"value\":\"A long value that needs cutting too\",\"icon\":\"gpu\"},"
    "{\"type\":\"text\",\"text\":\"Text\",\"color\":\"good\"},{\"type\":\"text\",\"text\":\"Text\",\"color\":\"danger\",\"icon\":\"music\"},"
    "{\"type\":\"text\",\"text\":\"Text\"},{\"type\":\"pair\",\"label\":\"Memory\",\"value\":\"12 G\",\"icon\":\"memory\"},"
    "{\"type\":\"text\",\"text\":\"Text\"},{\"type\":\"divider\"}");
  unknown = pageFrom("From a newer app", "{\"type\":\"future\"}");
  CHECK(unknown.present && !unknown.rowCount);
  needsYou = alertOf(PluginAlertLevel::NeedsYou, "Claude needs you", "cyd-stats-pc: permission to run a command");
  finished = alertOf(PluginAlertLevel::Finished, "Claude finished", "");
  slow = alertOf(PluginAlertLevel::Slow, "Claude is still working", "garden-planner: 45 min");
}

static UiState live(Look look) {
  UiState s;
  s.look = look;
  s.link = Link::Live;
  s.usb = true;
  strcpy(s.clock, "14:32");
  strcpy(s.wifiText, "Wi-Fi: 192.168.100.123");
  strcpy(s.usbText, "USB: waiting for data");
  strcpy(s.sender, "DESKTOP-PC");
  s.cpu = 34; s.cpuTemp = 61; s.gpu = 78; s.gpuTemp = 67; s.memory = 58;
  s.memoryUsed = 19864223744ull; s.memoryTotal = 34276900864ull;
  s.vramUsed = 6657199308ull; s.vramTotal = 12884901888ull;
  s.down = 4.2f * 1048576; s.up = 310 * 1024; s.read = 18 * 1048576; s.write = 2.4f * 1048576;
  s.weather = true; s.temperature = 21.4f; s.weatherCode = 2; s.weatherText = "Partly cloudy";
  s.title = "Paper Lanterns"; s.artist = "The Example Band"; s.album = "By the River"; s.source = "Spotify";
  s.playing = true; s.position = 102; s.duration = 244;
  s.accent = rgb(0xFFC64F); s.cover = art; s.bars = true;
  s.previousLine = "We let it glide"; s.currentLine = "One for the cat who is still on the wall"; s.nextLine = "Paper lanterns";
  for (int i = 0; i < 32; i++) s.spectrum[i] = (uint8_t)(60 + (i * 73) % 190);
  return s;
}

static void stageOf(UiState &s, Stage stage) {
  s.screen = Screen::Media;
  s.lyricsView = true;
  s.stage = stage;
}

static void breakOf(UiState &s) {
  stageOf(s, Stage::Break);
  s.dots = 2;
  s.currentLine = "";
}

static void coverOf(UiState &s) {
  stageOf(s, Stage::Cover);
  s.lyricsMessage = true;
  s.previousLine = s.currentLine = s.nextLine = "";
}

// Over Wi-Fi there is no spectrum.
static void withoutBars(UiState &s) {
  s.bars = false;
  memset(s.spectrum, 0, sizeof(s.spectrum));
}

// Stands for a line drawn on the PC: a frame, so that a missing edge shows, with every shade inside.
static const Picture *drawn(int width, int height) {
  static std::vector<std::pair<Picture, std::vector<uint8_t>>> made;
  if (made.empty()) made.reserve(32);
  for (const auto &known : made) if (known.first.width == width && known.first.height == height) return &known.first;
  CHECK(made.size() < 32);
  const int stride = (width + 3) / 4;
  std::vector<uint8_t> bits(stride * height);
  for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) {
    const bool edge = !x || !y || x == width - 1 || y == height - 1;
    bits[y * stride + x / 4] |= (edge ? 3 : (x / 5 + y / 5) % 4) << (6 - 2 * (x % 4));
  }
  made.emplace_back(Picture(), bits);
  made.back().first = {made.back().second.data(), (uint16_t)width, (uint8_t)height};
  return &made.back().first;
}
static int widest(const UiState &s) { return s.look == Look::BigType ? 296 : s.look == Look::Gauges ? 284 : 256; }
static int tallest(const UiState &s) { return s.look == Look::BigType ? 52 : 50; }

static const char *longRomaji = "wasureta hazu no merod\xC4\xAB ga mada mune no oku de chiisaku natteiru";
// The three lines in Japanese script: a current line on one row or two.
static void scriptOf(UiState &s, int rows, const char *romaji) {
  stageOf(s, Stage::None);
  s.previousLine = "kimi no koe"; s.currentLine = romaji; s.nextLine = "dare mo inai eki";
  const int side = s.look == Look::BigType ? 18 : 17;
  s.previousPicture = drawn(150, side);
  s.currentPicture = rows == 1 ? drawn(201, 32) : drawn(widest(s), tallest(s));
  s.nextPicture = drawn(widest(s), side);
}

static const char *longTitle = "Za\xC5\xBC\xC3\xB3\xC5\x82\xC4\x87 g\xC4\x99\xC5\x9Bl\xC4\x85 ja\xC5\xBA\xC5\x84 and a very long title that goes on";

static void addSettings(UiState &s, int section) {
  static const Setting rows[3][6] = {
    {{"Look", "Big type", SettingKind::Choice, false}, {"Home layout", "Balanced", SettingKind::Choice, false},
     {"Animations", "On", SettingKind::Toggle, true}, {"Reduced motion", "Off", SettingKind::Toggle, false},
     {"Brightness", "100%", SettingKind::Choice, false}, {"Follow music", "On", SettingKind::Toggle, true}},
    {{"Alerts", "On", SettingKind::Toggle, true}, {"CPU above", "90%", SettingKind::Choice, false},
     {"GPU above", "90%", SettingKind::Choice, false}, {"RAM above", "90%", SettingKind::Choice, false},
     {"GPU hotter than", "85 \xC2\xB0" "C", SettingKind::Choice, false}},
    {{"Connection", "USB", SettingKind::Info, false}, {"PC", "DESKTOP-WITH-A-LONG-NAME", SettingKind::Info, false},
     {"Address", "192.168.100.123", SettingKind::Info, false}, {"Firmware", "5.2.0", SettingKind::Info, false},
     {"Free memory", "214 KB", SettingKind::Info, false}, {"Drawing", "18 ms, 9% sent", SettingKind::Info, false}}};
  s.screen = Screen::Settings;
  s.section = section;
  s.settingCount = section == 1 ? 5 : 6;
  for (int i = 0; i < s.settingCount; i++) s.settings[i] = rows[section][i];
}

static void clockOf(UiState &s, const char *clock = "14:32", int second = 40, const char *weekday = "Monday", const char *date = "28 December") {
  s.lockClock = true;
  s.second = (uint8_t)second;
  strcpy(s.clock, clock);
  strcpy(s.weekday, weekday);
  strcpy(s.date, date);
}

static void criticalOf(UiState &s, Layout layout, bool dark) {
  s.layout = layout;
  s.gpuTemp = 88; s.gpuHot = s.gpuCritical = true;
  s.memory = 97; s.memoryAlert = s.memoryCritical = true;
  s.blinkDark = dark;
}

static void rainOf(UiState &s, int minutes, bool snow = false) {
  s.rainMinutes = minutes;
  s.snow = snow;
}
static void frost(UiState &s) {
  s.temperature = -12.3f;
  s.fahrenheit = true;
  s.title = longTitle;
  s.usb = false;  // "Wi-Fi" is the longest link text.
}
static const PluginAlert rainAlert = alertOf(PluginAlertLevel::Rain, "Rain in 15 min", "");
static const PluginAlert snowAlert = alertOf(PluginAlertLevel::Snow, "Snow in 5 min", "");

struct Shot { const char *name; std::function<void(UiState &)> change; };
static const std::vector<Shot> shots = {
  {"home", [](UiState &) {}},
  {"home_warning", [](UiState &s) { s.gpu = 97; s.gpuTemp = 88; s.gpuHot = true; s.memory = 93; s.memoryAlert = true; s.banner = &needsYou; }},
  {"home_performance", [](UiState &s) { s.layout = Layout::Performance; s.cpu = 100; s.cpuAlert = true; }},
  {"home_media", [](UiState &s) { s.layout = Layout::Media; }},
  {"home_performance_banner", [](UiState &s) { s.layout = Layout::Performance; s.banner = &finished; }},
  {"home_media_banner", [](UiState &s) { s.layout = Layout::Media; s.memoryAlert = true; s.banner = &needsYou; }},
  {"home_critical", [](UiState &s) { criticalOf(s, Layout::Balanced, false); }},
  {"home_critical_dark", [](UiState &s) { criticalOf(s, Layout::Balanced, true); }},
  {"home_critical_performance", [](UiState &s) { criticalOf(s, Layout::Performance, false); }},
  {"home_critical_performance_dark", [](UiState &s) { criticalOf(s, Layout::Performance, true); }},
  {"home_critical_media", [](UiState &s) { criticalOf(s, Layout::Media, false); }},
  {"home_critical_media_dark", [](UiState &s) { criticalOf(s, Layout::Media, true); }},
  {"home_waiting", [](UiState &s) { UiState empty; empty.look = s.look; strcpy(empty.wifiText, s.wifiText); strcpy(empty.usbText, s.usbText); s = empty; }},
  {"home_offline", [](UiState &s) { s.link = Link::Offline; s.offlineSeconds = 34; }},
  {"home_unknown", [](UiState &s) { s.cpuTemp = s.gpu = s.gpuTemp = s.down = s.up = s.read = s.write = NAN; s.vramTotal = 0; s.weather = false; s.title = ""; s.cpu = 100; s.memory = 0; s.usb = false; }},
  {"media", [](UiState &s) { s.screen = Screen::Media; }},
  {"media_long", [](UiState &s) { s.screen = Screen::Media; s.title = longTitle; s.cover = nullptr; s.playing = false; s.paused = true; s.duration = NAN; s.accent = 0; }},
  {"media_banner", [](UiState &s) { s.screen = Screen::Media; s.link = Link::Offline; s.banner = &needsYou; }},
  {"lyrics_banner", [](UiState &s) { s.screen = Screen::Media; s.lyricsView = true; s.link = Link::Offline; s.banner = &finished; }},
  {"lyrics", [](UiState &s) { s.screen = Screen::Media; s.lyricsView = true; }},
  {"lyrics_long", [](UiState &s) { s.screen = Screen::Media; s.lyricsView = true; s.currentLine = "And this is a line of lyrics that is long enough to need two whole lines, or even more"; s.accent = rgb(0x7FC8FF); }},
  {"lyrics_message", [](UiState &s) { s.screen = Screen::Media; s.lyricsView = true; s.lyricsMessage = true; s.previousLine = s.nextLine = ""; s.currentLine = "No lyrics for this track"; }},
  {"lyrics_break", [](UiState &s) { breakOf(s); }},
  {"lyrics_break_outro", [](UiState &s) { breakOf(s); s.dots = StageView::kNoDots; s.nextLine = ""; }},
  {"lyrics_break_start", [](UiState &s) { breakOf(s); s.dots = 0; }},
  {"lyrics_break_end", [](UiState &s) { breakOf(s); s.dots = 3; }},
  {"lyrics_break_wifi", [](UiState &s) { breakOf(s); withoutBars(s); }},
  {"lyrics_break_banner", [](UiState &s) { breakOf(s); s.banner = &needsYou; }},
  {"lyrics_cover", [](UiState &s) { coverOf(s); }},
  {"lyrics_cover_wifi", [](UiState &s) { coverOf(s); withoutBars(s); }},
  {"lyrics_cover_banner", [](UiState &s) { coverOf(s); s.banner = &finished; }},
  {"lyrics_cover_long", [](UiState &s) { coverOf(s); s.title = longTitle; s.cover = nullptr; }},
  {"script", [](UiState &s) { scriptOf(s, 1, "yoru no mado ni ame ga furu"); }},
  {"script_two", [](UiState &s) { scriptOf(s, 2, "mada mune no oku de natteiru"); }},
  {"script_long", [](UiState &s) { scriptOf(s, 2, longRomaji); s.accent = rgb(0x7FC8FF); }},
  {"script_only", [](UiState &s) { scriptOf(s, 2, longRomaji); s.romaji = false; }},
  {"script_banner", [](UiState &s) { scriptOf(s, 2, longRomaji); s.banner = &needsYou; }},
  {"script_late", [](UiState &s) { scriptOf(s, 2, longRomaji); s.currentPicture = nullptr; }},
  {"script_mixed", [](UiState &s) { scriptOf(s, 1, "Good night T\xC5\x8Dky\xC5\x8D"); s.previousPicture = s.nextPicture = nullptr; }},
  {"plugins", [](UiState &s) { s.screen = Screen::Plugins; s.page = &pairs; }},
  {"plugins_mixed", [](UiState &s) { s.screen = Screen::Plugins; s.page = &mixed; }},
  {"plugins_crowded", [](UiState &s) { s.screen = Screen::Plugins; s.page = &crowded; }},
  {"plugins_unknown", [](UiState &s) { s.screen = Screen::Plugins; s.page = &unknown; s.link = Link::Offline; }},
  {"plugins_message", [](UiState &s) { s.screen = Screen::Plugins; s.pluginMessage = "Turn on a plugin in the app"; }},
  {"settings", [](UiState &s) { addSettings(s, 0); }},
  {"settings_banner", [](UiState &s) { addSettings(s, 1); s.banner = &finished; }},
  {"settings_display_banner", [](UiState &s) { addSettings(s, 0); s.banner = &needsYou; }},
  {"settings_alerts", [](UiState &s) { addSettings(s, 1); }},
  {"settings_device", [](UiState &s) { addSettings(s, 2); }},
  {"clock", [](UiState &s) { clockOf(s); }},
  {"clock_needs_you", [](UiState &s) { clockOf(s); s.banner = &needsYou; }},
  {"clock_slow", [](UiState &s) { clockOf(s); s.banner = &slow; }},
  {"clock_finished", [](UiState &s) { clockOf(s); s.banner = &finished; }},
  {"clock_long", [](UiState &s) { clockOf(s, "07:05", 12, "Wednesday", "30 September"); s.temperature = -12.5f; s.weatherText = "Thunderstorm with slight hail and more words"; s.weatherCode = 96; }},
  {"clock_no_weather", [](UiState &s) { clockOf(s); s.weather = false; }},
  {"clock_midnight", [](UiState &s) { clockOf(s, "00:00", 0, "Friday", "1 January"); }},
  {"clock_last_second", [](UiState &s) { clockOf(s, "23:59", 59, "Thursday", "31 December"); s.screen = Screen::Plugins; }},
  {"rain_home", [](UiState &s) { rainOf(s, 25); }},
  {"rain_home_soon", [](UiState &s) { rainOf(s, 0); }},
  {"rain_home_long", [](UiState &s) { rainOf(s, 60, true); frost(s); }},
  {"rain_home_warning", [](UiState &s) { rainOf(s, 55); frost(s); s.gpu = 97; s.gpuTemp = 88; s.gpuHot = true; s.memory = 93; s.memoryAlert = true; }},
  {"rain_home_performance", [](UiState &s) { rainOf(s, 25); s.layout = Layout::Performance; }},
  {"rain_home_performance_long", [](UiState &s) { rainOf(s, 60, true); frost(s); s.layout = Layout::Performance; s.cpuAlert = true; s.cpu = 99; }},
  {"rain_home_media", [](UiState &s) { rainOf(s, 25); s.layout = Layout::Media; }},
  {"rain_clock", [](UiState &s) { rainOf(s, 25); clockOf(s); }},
  {"rain_clock_long", [](UiState &s) { rainOf(s, 60, true); frost(s); clockOf(s, "07:05", 12, "Wednesday", "30 September"); }},
  {"rain_clock_soon", [](UiState &s) { rainOf(s, 0); s.temperature = 21.4f; clockOf(s, "00:00", 0, "Friday", "1 January"); }},
  {"rain_clock_needs_you", [](UiState &s) { rainOf(s, 25); clockOf(s); s.banner = &needsYou; }},
  {"rain_banner_home", [](UiState &s) { rainOf(s, 15); s.banner = &rainAlert; }},
  {"rain_banner_performance", [](UiState &s) { rainOf(s, 15); s.layout = Layout::Performance; s.banner = &rainAlert; }},
  {"rain_banner_media_layout", [](UiState &s) { rainOf(s, 5, true); s.layout = Layout::Media; s.banner = &snowAlert; }},
  {"rain_banner_lyrics", [](UiState &s) { rainOf(s, 15); s.screen = Screen::Media; s.lyricsView = true; s.banner = &rainAlert; }},
  {"rain_banner_media", [](UiState &s) { rainOf(s, 5, true); s.screen = Screen::Media; s.banner = &snowAlert; }},
  {"rain_banner_settings", [](UiState &s) { addSettings(s, 0); s.banner = &rainAlert; }},
};
static const Look looks[] = {Look::BigType, Look::Gauges, Look::Levels};
static const char *lookNames[] = {"big_type", "gauges", "levels"};

static void save(const std::string &path, const Panel &panel) {
  FILE *file = fopen(path.c_str(), "wb");
  CHECK(file);
  fprintf(file, "P6 320 240 255\n");
  for (uint16_t p : panel) {
    const uint8_t color[] = {(uint8_t)((p >> 11) * 255 / 31), (uint8_t)((p >> 5 & 63) * 255 / 63), (uint8_t)((p & 31) * 255 / 31)};
    fwrite(color, 1, 3, file);
  }
  fclose(file);
}

// The panel must always end up the same as after a full redraw, whatever it showed before.
static void checkTransitions() {
  TilePainter painter;
  Panel panel(320 * 240, 0);
  for (size_t step = 0; step < shots.size() * 9; step++) {
    UiState s = live(looks[step / 5 % 3]);
    shots[step * 7 % shots.size()].change(s);
    paint(painter, s, panel);
    CHECK(panel == whole(s));
    CHECK(paint(painter, s, panel) == 0);
  }
  painter.forget();
  CHECK(paint(painter, live(Look::Gauges), panel) == 320 * 240);
}

static void checkSmallUpdates() {
  for (Look look : looks) {
    UiState s = live(look);
    TilePainter painter;
    Panel panel(320 * 240, 0);
    paint(painter, s, panel);
    s.cpu = 35;
    uint32_t sent = paint(painter, s, panel);
    CHECK(sent > 0 && sent < 320 * 240 / 8);
    CHECK(panel == whole(s));

    for (Stage stage : {Stage::None, Stage::Break, Stage::Cover}) for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) {
      s = live(look);
      stageOf(s, stage);
      s.banner = banner;
      paint(painter, s, panel);
      for (uint8_t &bar : s.spectrum) bar = 255 - bar;
      paint(painter, s, panel, spectrumTop(s));
      CHECK(panel == whole(s));
      for (uint8_t &bar : s.spectrum) bar = 255;
      paint(painter, s, panel, spectrumTop(s));
      CHECK(panel == whole(s));
    }
  }
}

// Rows above the spectrum wait for the next full paint, so a new time never shows in two halves.
static void checkRowsAbove() {
  for (Look look : looks) for (Stage stage : {Stage::None, Stage::Break, Stage::Cover}) for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) {
    UiState s = live(look);
    stageOf(s, stage);
    s.banner = banner;
    TilePainter painter;
    Panel panel(320 * 240, 0);
    paint(painter, s, panel);
    const Panel before = panel;
    s.position = 168;
    for (uint8_t &bar : s.spectrum) bar = 255 - bar;
    const int top = spectrumTop(s);
    CHECK(paint(painter, s, panel, top) > 0);
    CHECK(!memcmp(panel.data(), before.data(), top * 320 * sizeof(uint16_t)));
    CHECK(panel != whole(s));
    paint(painter, s, panel);
    CHECK(panel == whole(s));
  }
}

// Levels that are left over from USB must not show up over Wi-Fi.
static void checkNoBars() {
  for (Look look : looks) for (Stage stage : {Stage::None, Stage::Break, Stage::Cover}) {
    UiState s = live(look), silent;
    stageOf(s, stage);
    silent = s;
    memset(silent.spectrum, 0, sizeof(silent.spectrum));
    CHECK(whole(s) != whole(silent));
    s.bars = silent.bars = false;
    CHECK(whole(s) == whole(silent));
  }
}

// True when a text on a plain ground stands there uncut, ending at x = right.
static bool shows(const Panel &panel, const char *text, const Font &font, int right, int y, uint16_t ink, uint16_t ground) {
  const int width = Canvas::textWidth(font, text);
  for (int band = 0; band < 240; band += Canvas::kBand) {
    canvas.begin(band);
    canvas.rect(0, band, 320, Canvas::kBand, ground);
    canvas.text(right - width, y, width, font, ink, text);
    for (int row = y > band ? y : band; row < y + font.size && row < band + Canvas::kBand; row++) {
      if (memcmp(canvas.row(row) + right - width, &panel[row * 320 + right - width], width * 2)) return false;
    }
  }
  return true;
}

// The rows and the colours of the pixels that differ.
struct Difference {
  int top = 240, bottom = -1, count = 0;
  std::vector<uint16_t> first;  // Their colours in the first picture.
};
static Difference difference(const Panel &a, const Panel &b) {
  Difference d;
  for (int i = 0; i < 320 * 240; i++) {
    if (a[i] == b[i]) continue;
    const int y = i / 320;
    if (y < d.top) d.top = y;
    if (y > d.bottom) d.bottom = y;
    d.count++;
    d.first.push_back(a[i]);
  }
  return d;
}
static bool has(const Difference &d, uint16_t color) { return std::find(d.first.begin(), d.first.end(), color) != d.first.end(); }

// A mix can be longer than 100 minutes.
static void checkLongTime() {
  UiState s = live(Look::Levels);
  coverOf(s);
  s.position = 6042;
  s.duration = 7200;
  CHECK(shows(whole(s), "100:42", kArchivo13, 312, 10, rgb(0x14161B), s.accent));
  s.look = Look::Gauges;
  CHECK(shows(whole(s), "100:42", kRubik13, 308, 94, rgb(0xA9C4BB), rgb(0x0F2421)));
}

static void checkClock() {
  for (Look look : looks) {
    const auto at = [&](const char *clock, int second, const PluginAlert *banner = nullptr) {
      UiState s = live(look);
      clockOf(s, clock, second, "Wednesday", "30 September");
      s.banner = banner;
      return s;
    };
    // It covers everything: the page under it does not matter, nor does a movement there.
    UiState s = at("14:32", 40), other = s;
    other.screen = Screen::Media;
    other.lyricsView = true;
    other.cpu = 99;
    other.screenLag = other.bannerLag = other.empty = other.stageLag = 1;
    other.leavingBanner = &needsYou;
    CHECK(whole(s) == whole(other));
    CHECK(whole(s) != whole(live(look)));

    // A second moves a little, a minute more, and the full minute empties the line.
    TilePainter painter;
    Panel panel(320 * 240, 0);
    for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) {
      paint(painter, at("14:32", 0, banner), panel);
      for (int second = 1; second < 60; second++) {
        const uint32_t sent = paint(painter, at("14:32", second, banner), panel);
        CHECK(look == Look::Levels ? sent == 0 : sent > 0 && sent <= 320 * 240 / 40);
        CHECK(panel == whole(at("14:32", second, banner)));
      }
      CHECK(paint(painter, at("14:33", 0, banner), panel) > 0);
      CHECK(panel == whole(at("14:33", 0, banner)));
    }

    // The line and the ring are as full as the minute.
    for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) for (int second : {0, 15, 30, 59}) {
      if (look == Look::Levels) continue;
      panel = whole(at("14:32", second, banner));
      if (look == Look::BigType) {
        for (int x = 0; x < 320; x++) CHECK(panel[140 * 320 + x] == (x < 24 || x >= 296 ? 0 : x < 24 + 272 * second / 60 ? rgb(0xFFFFFF) : rgb(0x3A3A3A)));
        continue;
      }
      // The middle of each second on the ring. Its round ends reach a little into the seconds next to them.
      for (int i = 0; i < 60; i++) {
        if (second && (i == second || i == 59)) continue;
        const float angle = (6 * i + 3) * 0.01745329252f, radius = banner ? 96 : 112;
        const int x = (int)(160 + radius * sinf(angle)), y = (int)((banner ? 100 : 120) - radius * cosf(angle));
        CHECK(panel[y * 320 + x] == (i < second ? rgb(0x7FE3B4) : rgb(0x2A514A)));
      }
    }

    // The unit of the temperature is there too. Levels has no room for it.
    for (bool fahrenheit : {false, true}) {
      UiState warm = s;
      warm.fahrenheit = fahrenheit;
      const std::string degrees = std::string("21.4 \xC2\xB0") + (fahrenheit ? "F" : "C"), all = degrees + "  Partly cloudy";
      const int width = Canvas::textWidth(kRubik17, degrees.c_str());
      if (look == Look::Gauges) CHECK(shows(whole(warm), degrees.c_str(), kRubik17, 160 - (width + 26) / 2 + 26 + width, 55, rgb(0xFBF3DF), rgb(0x0F2421)));
      if (look == Look::BigType) CHECK(shows(whole(warm), all.c_str(), kBarlow17, 50 + Canvas::textWidth(kBarlow17, all.c_str()), 181, rgb(0xA3A3A3), 0));
    }

    // The longest names stand there uncut.
    panel = whole(s);
    if (look == Look::BigType) {
      const char *text = "Wednesday, 30 September";
      CHECK(shows(panel, text, kBarlow22, 24 + Canvas::textWidth(kBarlow22, text), 152, rgb(0xFFFFFF), 0));
    } else if (look == Look::Gauges) {
      const int day = Canvas::textWidth(kRubik17, "Wednesday"), date = Canvas::textWidth(kRubik15, "30 September");
      CHECK(shows(panel, "Wednesday", kRubik17, 80 + (160 - day) / 2 + day, 154, rgb(0xFBF3DF), rgb(0x0F2421)));
      CHECK(shows(panel, "30 September", kRubik15, 80 + (160 - date) / 2 + date, 176, rgb(0xA9C4BB), rgb(0x0F2421)));
    } else {
      CHECK(shows(panel, "Wednesday", kArchivo22, 12 + Canvas::textWidth(kArchivo22, "Wednesday"), 186, rgb(0x14161B), rgb(0xFFFDF7)));
      CHECK(shows(panel, "30 September", kArchivo15, 12 + Canvas::textWidth(kArchivo15, "30 September"), 214, rgb(0x565A66), rgb(0xFFFDF7)));
      // So does any temperature, with the edge of the screen free.
      for (float temperature : {3.4f, -12.5f, 104.5f}) {
        s.temperature = temperature;
        const Text text = weatherTemperature(s, false);
        const int width = Canvas::textWidth(kArchivo22, text), left = width > 64 ? 312 - width : 248;
        CHECK(shows(whole(s), text, kArchivo22, left + width, 196, rgb(0x14161B), rgb(0xFFFDF7)));
      }
    }

    // Without weather its place is empty, and everything else stays where it is.
    UiState bare = at("14:32", 40);
    s = bare;
    bare.weather = false;
    const Panel with = whole(s), without = whole(bare);
    const int top = look == Look::BigType ? 180 : look == Look::Gauges ? 54 : 194, bottom = look == Look::BigType ? 204 : look == Look::Gauges ? 75 : 222;
    CHECK(with != without);
    for (int i = 0; i < 320 * 240; i++) CHECK(with[i] == without[i] || (i / 320 >= top && i / 320 < bottom));

    // The digits are in the middle. A 0 is symmetric.
    const Panel zeros = whole(at("00:00", 0));
    const uint16_t ink = look == Look::BigType ? rgb(0xFFFFFF) : look == Look::Gauges ? rgb(0xFBF3DF) : rgb(0x14161B);
    const int row = look == Look::BigType ? 70 : look == Look::Gauges ? 120 : 125, columns = look == Look::Levels ? 2 : 1;
    for (int i = 0; i < columns; i++) {
      const uint16_t *line = &zeros[row * 320 + i * 160];
      const int width = 320 / columns;
      const int first = (int)(std::find(line, line + width, ink) - line);
      int last = width - 1;
      while (last > 0 && line[last] != ink) last--;
      CHECK(first < last && abs(first + last + 1 - width) <= 2);
    }
  }

  // The tanks: a full one would be the next day or hour.
  const auto level = [](const Panel &panel, int x, uint16_t fill) {
    int rows = 0;
    for (int y = 0; y < 176; y++) rows += panel[y * 320 + x] == fill;
    return rows;
  };
  for (const auto &time : std::vector<std::pair<const char *, std::pair<int, int>>>{{"00:00", {0, 0}}, {"12:30", {88, 88}}, {"23:59", {168, 173}}}) {
    UiState s = live(Look::Levels);
    clockOf(s, time.first);
    CHECK(level(whole(s), 2, rgb(0x6EA8FF)) == time.second.first && level(whole(s), 162, rgb(0xFF9F55)) == time.second.second);
  }
}

// Rain that starts soon changes nothing but its own places, and stands there uncut.
static void checkRain() {
  for (Look look : looks) for (bool locked : {false, true}) {
    UiState s = live(look);
    if (locked) clockOf(s);
    UiState none = s;
    none.snow = true;
    CHECK(whole(none) == whole(s));
    UiState soon = s, snow = s, other = s;
    rainOf(soon, 25);
    rainOf(snow, 25, true);
    rainOf(other, 30);
    CHECK(whole(soon) != whole(s) && whole(snow) != whole(soon) && whole(other) != whole(soon));
    soon.weather = false;  // Without weather there is nothing to announce.
    s.weather = false;
    CHECK(whole(soon) == whole(s));
  }
  // The longest ones, in the places that are narrow.
  for (const char *text : {"Rain in 60 min", "Snow in 60 min"}) {
    const uint16_t black = 0;
    for (float temperature : {-12.3f, 104.5f}) {
      UiState s = live(Look::BigType);
      frost(s);
      s.temperature = temperature;
      rainOf(s, 60, text[0] == 'S');
      const std::string strip = std::string((const char *)weatherTemperature(s, true)) + " " + text;
      CHECK(shows(whole(s), strip.c_str(), kBarlow13, 60 + Canvas::textWidth(kBarlow13, strip.c_str()), 10, rgb(0xA3A3A3), black));
      CHECK(60 + Canvas::textWidth(kBarlow13, strip.c_str()) + 14 <= 250 - 60);  // The title keeps some room.
      clockOf(s);
      const std::string line = std::string((const char *)weatherTemperature(s, true)) + "  " + text;
      CHECK(shows(whole(s), line.c_str(), kBarlow17, 50 + Canvas::textWidth(kBarlow17, line.c_str()), 181, rgb(0xA3A3A3), black));
    }
  }
  for (const char *text : {"60 min", "soon"}) CHECK(Canvas::textWidth(kArchivo13, text) <= 53);
  // The banner is calm: no red, and its text can be read.
  for (Look look : looks) for (const PluginAlert *alert : {&rainAlert, &snowAlert}) {
    UiState s = live(look), bare = s;
    s.banner = alert;
    const Difference d = difference(whole(s), whole(bare));
    CHECK(d.count > 320 * 20);
    const Panel panel = whole(s);
    for (int y = 206; y < 236; y++) for (int x = 60; x < 300; x++) {
      const uint16_t p = panel[y * 320 + x];
      CHECK(p != rgb(0xFF5A40) && p != rgb(0xFF8F7F) && p != rgb(0xD9230F));
    }
  }
}

static void checkSpectrumTop() {
  for (Look look : looks) {
    UiState s = live(look);
    stageOf(s, Stage::None);
    CHECK(spectrumTop(s) == (look == Look::BigType ? 180 : look == Look::Gauges ? 172 : 170));
    // While the bars shrink they still reach higher than at rest.
    s.fromStage = Stage::Break;
    s.stageLag = 1;
    const int shrinking = spectrumTop(s);
    stageOf(s, Stage::Break);
    s.stageLag = 0;
    CHECK(spectrumTop(s) == shrinking && shrinking % 10 == 0 && shrinking < 100);
    // Below the large cover they stay off the track from the first frame on.
    stageOf(s, Stage::Cover);
    s.fromStage = Stage::Break;
    for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) for (float lag : {1.0f, 0.5f, 0.0f}) {
      s.banner = banner;
      s.stageLag = lag;
      CHECK(spectrumTop(s) >= 130);
    }
  }
}

// With bars the dots stand between the track and the bars, and a repaint of the bars leaves them alone.
static void checkDotsAboveBars() {
  for (Look look : looks) for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) {
    UiState s = live(look);
    breakOf(s);
    s.banner = banner;
    for (uint8_t &bar : s.spectrum) bar = 255;
    s.dots = 0;
    const Panel none = whole(s);
    s.dots = 3;
    const Panel all = whole(s);
    int first = 240, last = -1;
    for (int i = 0; i < 320 * 240; i++) if (none[i] != all[i]) { first = std::min(first, i / 320); last = i / 320; }
    CHECK(first >= 68 && last >= first + 7 && last < spectrumTop(s));
    // The tallest bars keep a gap to them.
    for (uint8_t &bar : s.spectrum) bar = 0;
    const Panel quiet = whole(s);
    for (int i = 0; i < (last + 6) * 320; i++) CHECK(quiet[i] == all[i]);
  }
}

// Lines in Japanese script keep to their rows, also while a new one moves in: a repaint of the spectrum
// alone would leave anything else behind.
static void checkScriptRows() {
  for (Look look : looks) for (int rows = 1; rows <= 2; rows++) for (const char *romaji : {"", "yoru no mado", longRomaji}) {
    for (float lag : {0.0f, 0.02f, 0.3f, 0.7f, 0.99f, 1.0f}) {
      UiState s = live(look);
      scriptOf(s, rows, romaji);
      s.lineLag = lag;
      UiState empty = s;
      empty.previousPicture = empty.currentPicture = empty.nextPicture = nullptr;
      empty.previousLine = empty.currentLine = empty.nextLine = "";
      const Panel with = whole(s), without = whole(empty);
      const int top = look == Look::Gauges ? 62 : 66, bottom = look == Look::BigType ? 180 : look == Look::Gauges ? 172 : 170;
      CHECK(!memcmp(with.data(), without.data(), top * 320 * 2));
      CHECK(!memcmp(&with[bottom * 320], &without[bottom * 320], (240 - bottom) * 320 * 2));
      CHECK(spectrumTop(s) == bottom);
      if (lag < 0.5f) CHECK(with != without);
    }
  }
}

// Long romaji takes the place of the previous line, short romaji leaves it alone.
static void checkScriptPrevious() {
  for (Look look : looks) for (int rows = 1; rows <= 2; rows++) for (const char *romaji : {"", "yoru no mado", longRomaji}) for (bool shown : {true, false}) {
    UiState s = live(look);
    scriptOf(s, rows, romaji);
    s.romaji = shown;
    UiState alone = s;
    alone.previousPicture = nullptr;
    alone.previousLine = "";
    CHECK((whole(s) == whole(alone)) == (shown && romaji == longRomaji));
    // Hidden romaji leaves nothing behind.
    UiState silent = s;
    silent.currentLine = "";
    if (!shown) CHECK(whole(s) == whole(silent));
    else if (romaji[0]) CHECK(whole(s) != whole(silent));
    // The whole frame of the picture is there, down to its last row.
    const Panel panel = whole(s);
    const uint16_t ink = look == Look::Levels ? rgb(0x14161B) : s.accent;
    const int left = look == Look::BigType ? 12 : look == Look::Levels ? 56 : 18 + (284 - s.currentPicture->width) / 2;
    int frames = 0;
    for (int y = 60; y < 180; y++) {
      const uint16_t *line = &panel[y * 320 + left];
      frames += std::all_of(line, line + s.currentPicture->width, [&](uint16_t p) { return p == ink; });
    }
    CHECK(frames >= 2);
  }
}

// A picture that comes late moves in once, like a new line.
static void checkLatePicture() {
  Motion motion;
  const auto at = [&](uint32_t now, bool there) {
    UiState s = live(Look::BigType);
    scriptOf(s, 1, "yoru no mado");
    if (!there) s.currentPicture = nullptr;
    motion.apply(s, now, true);
    return s.lineLag;
  };
  CHECK(at(1000, false) == 0 && at(1100, false) == 0);
  CHECK(at(1200, true) == 1);
  CHECK(at(1300, true) > 0 && at(1300, true) < 1);
  CHECK(at(1700, true) == 0 && !motion.moving() && at(1800, true) == 0);
}

static bool atRest(const UiState &s) {
  float sum = fabsf(s.vramLag) + fabsf(s.screenLag) + fabsf(s.sectionLag) + fabsf(s.partLag) + s.empty + s.titleLag + s.lineLag + s.lineGlide + s.stageLag + s.bannerLag + s.coverFade + s.press;
  for (float lag : s.rowLag) sum += fabsf(lag);
  for (const Setting &setting : s.settings) sum += setting.lag;
  return sum == 0 && !s.leavingBanner;
}

// Jumps between all screens at any moment, also in the middle of a movement and across the millis() overflow.
static void checkMotion() {
  TilePainter painter;
  Panel panel(320 * 240, 0);
  Motion motion;
  uint32_t now = UINT32_MAX - 20000;
  uint32_t random = 7;
  const auto next = [&](uint32_t limit) { return (random = random * 1103515245u + 12345u) / 65536 % limit; };
  for (int step = 0; step < 400; step++) {
    UiState target = live(looks[step / 40 % 3]);
    shots[next(shots.size())].change(target);
    if (target.link != Link::Waiting) {
      target.cpu = next(101);
      target.down = next(9000000);
      target.position = next(244);
      target.accent = next(3) ? (uint16_t)rgb(0x7FC8FF) : target.accent;
      target.coverVersion = next(2);
    }
    if (!next(4)) motion.press(next(3), now);
    bool finished = false;
    const int frames = next(3) ? 60 : 4;  // Some changes come before the last movement has ended.
    for (int frame = 0; frame < frames; frame++) {
      UiState s = target;
      motion.apply(s, now, true);
      for (int i = 0; i < 32; i++) CHECK(s.spectrum[i] <= 255);
      CHECK(isnan(s.cpu) || (s.cpu >= 0 && s.cpu <= 100));
      CHECK(s.empty >= 0 && s.empty <= 1 && s.lineLag <= 1 && s.lineGlide >= 0 && s.lineGlide <= 1 && s.stageLag >= 0 && s.stageLag <= 1 && s.bannerLag >= 0 && s.bannerLag <= 1);
      paint(painter, s, panel);
      if (frame % 8 == 0) CHECK(panel == whole(s));
      if (!motion.moving()) {
        CHECK(atRest(s));
        CHECK(s.accent == target.accent && (isnan(s.cpu) || s.cpu == target.cpu));
        memcpy(s.spectrum, target.spectrum, sizeof(s.spectrum));  // Levels follow the music on their own.
        if (!finished) CHECK(whole(s) == whole(target));
        finished = true;
      } else CHECK(!finished);
      now += 15 + next(60);
    }
    CHECK(finished || frames == 4);
  }

  // Switched off, nothing differs from the plain state.
  UiState plain = live(Look::Gauges), s = plain;
  plain.cpu = s.cpu = 3;
  motion.apply(s, now, false);
  CHECK(!motion.moving() && atRest(s) && s.cpu == 3 && !memcmp(s.spectrum, plain.spectrum, 32));
}

// A reading walks to its new value without passing it, and is there after 0.7 s.
static void checkGlide() {
  Motion motion;
  UiState s = live(Look::BigType);
  s.cpu = 20;
  motion.apply(s, 1000, true);
  CHECK(!motion.moving() && s.cpu == 20);
  float last = 20;
  for (uint32_t now = 1010; now < 1720; now += 10) {
    s = live(Look::BigType);
    s.cpu = 80;
    motion.apply(s, now, true);
    CHECK(s.cpu >= last && s.cpu <= 80 && s.cpu - last < 4);
    last = s.cpu;
  }
  CHECK(last == 80 && !motion.moving());
  s = live(Look::BigType);
  s.cpu = NAN;
  motion.apply(s, 1800, true);
  CHECK(isnan(s.cpu) && !motion.moving());
  // After a long sleep the old value is no starting point.
  s = live(Look::BigType);
  s.cpu = 50;
  motion.apply(s, 1900, true);
  s.cpu = 10;
  motion.apply(s, 90000, true);
  CHECK(s.cpu == 10 && !motion.moving());
}

// The stage grows for 0.4 s and is then at rest.
static void checkStage() {
  for (Look look : looks) {
    Motion motion;
    const auto at = [&](uint32_t now, Stage stage) {
      UiState s = live(look);
      s.screen = Screen::Media; s.lyricsView = true; s.stage = stage;
      motion.apply(s, now, true);
      return s;
    };
    CHECK(at(1000, Stage::None).stageLag == 0);
    UiState s = at(1010, Stage::Break);
    CHECK(s.stageLag == 1 && s.fromStage == Stage::None && s.stageSize(20, 100, 60) == 20);
    s = at(1200, Stage::Break);
    CHECK(s.stageLag > 0 && s.stageLag < 1 && s.stageSize(20, 100, 60) > 20 && s.stageSize(20, 100, 60) < 100);
    s = at(1420, Stage::Break);
    CHECK(s.stageLag == 0 && s.stageSize(20, 100, 60) == 100);
    CHECK(s.titleLag == 0 && s.coverFade == 0);  // The small cover and the title stay in a break.

    // The large cover and its title arrive like those of a new track.
    s = at(1500, Stage::Cover);
    CHECK(s.fromStage == Stage::Break && s.titleLag == 1 && s.coverFade == 1);
    s = at(2100, Stage::Cover);
    CHECK(atRest(s) && s.stageSize(20, 100, 60) == 60);

    // Opening the view shows the stage at once.
    s = live(look);
    motion.apply(s, 2200, true);
    s = at(2300, Stage::Break);
    CHECK(s.stageLag == 0 && s.titleLag == 0 && s.coverFade == 0);
  }
}

static bool is(TouchAction action, TouchKind kind, int index = 0) { return action.kind == kind && action.index == index; }

static void checkTouch() {
  for (Look look : looks) {
    UiState s = live(look);
    const bool levels = look == Look::Levels;
    for (int i = 0; i < 4; i++) CHECK(is(levels ? touchAction(s, 20, 53 + i * 46) : touchAction(s, 40 + i * 80, 222), TouchKind::Page, i));
    CHECK(touchAction(s, 200, 100).kind == TouchKind::None);
    s.banner = &needsYou;
    CHECK(is(touchAction(s, 200, 222), TouchKind::Banner));
    if (levels) CHECK(is(touchAction(s, 20, 120), TouchKind::Page, 1));
    s.banner = nullptr;

    s.screen = Screen::Media;
    CHECK(is(touchAction(s, 200, 60), TouchKind::Lyrics));
    CHECK(is(touchAction(s, levels ? 82 : 53, 175), TouchKind::Previous));
    CHECK(is(touchAction(s, levels ? 150 : 160, 175), TouchKind::PlayPause));
    CHECK(is(touchAction(s, levels ? 218 : 267, 175), TouchKind::Next));
    s.lyricsView = true;
    CHECK(is(touchAction(s, 160, 175), TouchKind::Lyrics));

    addSettings(s, 0);
    CHECK(s.settingCount == 6);
    const int rowsTop = levels ? 38 : look == Look::Gauges ? 40 : 35, rowHeight = levels ? 33 : look == Look::Gauges ? 26 : 28;
    for (int i = 0; i < 6; i++) CHECK(is(touchAction(s, 200, rowsTop + rowHeight / 2 + i * rowHeight), TouchKind::Setting, i));
    s.banner = &needsYou;  // Only Levels has to move its rows together.
    const int tight = levels ? 25 : rowHeight;
    for (int i = 0; i < 6; i++) CHECK(is(touchAction(s, 200, rowsTop + tight / 2 + i * tight), TouchKind::Setting, i));
    s.banner = nullptr;

    // Under the clock nothing can be touched.
    UiState covered = s;
    clockOf(covered);
    for (const PluginAlert *banner : {(const PluginAlert *)nullptr, (const PluginAlert *)&needsYou}) {
      covered.banner = banner;
      const Panel panel = whole(covered);
      covered.banner = nullptr;
      const Panel bare = whole(covered);
      covered.banner = banner;
      for (int y = 0; y < 240; y++) for (int x = 0; x < 320; x += 5) {
        const TouchAction action = touchAction(covered, x, y);
        CHECK(action.kind == (banner && y >= (levels ? 176 : 204) ? TouchKind::Banner : TouchKind::Clock));
      }
      CHECK((panel != bare) == (banner != nullptr));
    }

    addSettings(s, 1);
    for (int i = 0; i < 3; i++) CHECK(is(touchAction(s, levels ? 93 + i * 91 : look == Look::Gauges ? 59 + i * 101 : 30 + i * 78, 18), TouchKind::Section, i));
    const int top = levels ? 38 : look == Look::Gauges ? 40 : 35;
    const int height = levels ? 40 : look == Look::Gauges ? 32 : 33;
    for (int i = 0; i < 5; i++) CHECK(is(touchAction(s, 200, top + height / 2 + i * height), TouchKind::Setting, i));
    for (int y = 0; y < 240; y++) for (int x = 0; x < 320; x += 5) {
      const TouchAction action = touchAction(s, x, y);
      CHECK(action.kind != TouchKind::Setting || action.index < s.settingCount);
      CHECK(action.kind != TouchKind::Section || action.index < 3);
      CHECK(action.kind != TouchKind::Page || action.index < 4);
    }
  }
}

static void checkText() {
  CHECK(!strcmp(rate(NAN), "--") && !strcmp(rate(310 * 1024), "310 K") && !strcmp(rate(4.2f * 1048576), "4.2 M"));
  CHECK(!strcmp(rate(1023 * 1024), "1.0 M") && !strcmp(rate(0), "0 K") && !strcmp(rate(-5), "0 K"));
  CHECK(!strcmp(memoryPair(19864223744ull, 34276900864ull), "18.5 of 32 G"));
  CHECK(!strcmp(timeText(3725), "62:05") && !strcmp(timeText(NAN), "--:--"));
  CHECK(!strcmp(number(-0.2f), "0") && !strcmp(percentText(NAN), "--"));
  // At half size a plain picture keeps its colour and a mixture of two shades becomes the shade between them.
  static uint16_t plain[112 * 112], mixture[112 * 112];
  for (int i = 0; i < 112 * 112; i++) {
    plain[i] = 0xA5B7;
    mixture[i] = (i + i / 112) % 2 ? rgb(0x848484) : rgb(0x7B7D7B);
  }
  canvas.begin(0);
  canvas.image(0, 0, plain, 112, true);
  for (int y = 0; y < 30; y++) for (int x = 0; x < 56; x++) CHECK(canvas.row(y)[x] == 0xA5B7);
  canvas.image(0, 0, mixture, 112, true);
  int bright = 0;
  for (int y = 0; y < 30; y++) for (int x = 0; x < 56; x++) bright += canvas.row(y)[x] >> 11 == 16;
  CHECK(bright == 30 * 56 / 2);
  CHECK(Canvas::textWidth(kBarlow80, "11") == Canvas::textWidth(kBarlow80, "88"));
  CHECK(Canvas::textWidth(kRubik15, "\xC5") > 0);  // A cut character must not read past the end.
}

// A critical tile blinks, its label does not.
// A current line that is sung word by word, with this many of its bytes lit.
static UiState singing(Look look, const char *line, size_t sung, size_t word = 0, float part = 1) {
  UiState s = live(look);
  stageOf(s, Stage::None);
  s.currentLine = line;
  s.timedLine = true;
  s.sung = sung;
  s.litBefore = word;
  s.wordPart = part;
  return s;
}

static uint16_t waitingColor(Look look, uint16_t accent) {
  return look == Look::BigType ? rgb(0xFFFFFF) : look == Look::Gauges ? rgb(0xFBF3DF) : LevelsLook::waiting(accent);
}

static void checkWordColors() {
  const char *const line = "Paper boats go home";
  for (Look look : looks) for (bool banner : {false, true}) {
    UiState untimed = live(look);
    stageOf(untimed, Stage::None);
    untimed.currentLine = line;
    if (banner) untimed.banner = &needsYou;
    UiState s = untimed;
    s.timedLine = true;
    s.sung = strlen(line);
    const Panel full = whole(s);
    CHECK(full == whole(untimed));  // All sung: as before there were words.
    s.sung = 12;
    const Panel half = whole(s);
    s.sung = 0;
    const Panel none = whole(s);
    CHECK(half != full && half != none);
    CHECK(has(difference(half, full), waitingColor(look, s.accent)));
    CHECK(has(difference(half, none), look == Look::Levels ? rgb(0x14161B) : s.accent));
    // Untimed lines ignore the rest.
    untimed.sung = 6;
    untimed.litBefore = 3;
    untimed.wordPart = 0.5f;
    CHECK(whole(untimed) == full);
  }
}

// The second row counts from its place in the line, also when it ends in "...".
static void checkWordRows() {
  const char *const lines[] = {
    "One for the cat who is still on the wall",
    "And this is a line of lyrics that is long enough to need two whole lines, or even more than two of them can hold",
  };
  const struct { Look look; int width; const Font &large, &small; } rooms[] = {
    {Look::BigType, 296, kBarlow30, kBarlow22}, {Look::Gauges, 284, kRubik21, kRubik17}, {Look::Levels, 256, kArchivo26, kArchivo22}};
  for (const auto &room : rooms) for (const char *line : lines) {
    const WrappedText wrapped(line, room.width, room.large, room.small);
    CHECK(wrapped.second[0]);
    const size_t second = wrapped.second - line;
    const Panel full = whole(singing(room.look, line, strlen(line)));
    UiState untimed = singing(room.look, line, 0);
    untimed.timedLine = false;
    CHECK(full == whole(untimed));
    const Panel none = whole(singing(room.look, line, 0)), first = whole(singing(room.look, line, second));
    const Difference all = difference(none, full), rest = difference(first, full), start = difference(none, first);
    CHECK(rest.count && start.count);
    // The first row is lit, the second one waits, with its "..." if it has one.
    CHECK(start.top == all.top && rest.bottom == all.bottom && rest.top > start.top + room.small.size / 2 && start.bottom < rest.bottom);
  }
}

// Words that are not sung yet are paler in Levels, and still readable on every cover colour.
static void checkWordContrast() {
  const auto luminance = [](uint16_t color) {
    const int r = color >> 11, g = color >> 5 & 63, b = color & 31;
    const auto linear = [](int c) { return c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : pow((c / 255.0 + 0.055) / 1.055, 2.4); };
    return 0.2126 * linear(r << 3 | r >> 2) + 0.7152 * linear(g << 2 | g >> 4) + 0.0722 * linear(b << 3 | b >> 2);
  };
  const auto contrast = [&](uint16_t a, uint16_t b) {
    const double x = luminance(a) + 0.05, y = luminance(b) + 0.05;
    return x > y ? x / y : y / x;
  };
  double lowest = 21;
  uint16_t darkest = 0xFFFF;
  int covers = 0;
  for (uint32_t color = 0; color <= 0xFFFF; color++) {
    // As CoverColor.cs picks them: 4.5:1 on every surface of the looks.
    bool sent = true;
    for (uint16_t surface : {0x0000, 0x0924, 0x19C6, 0x10A3}) sent &= (luminance(color) + 0.05) / (luminance(surface) + 0.05) >= 4.5;
    if (!sent) continue;
    covers++;
    if (luminance(color) < luminance(darkest)) darkest = color;
    lowest = std::min(lowest, contrast(LevelsLook::waiting(color), color));
    CHECK(contrast(LevelsLook::waiting(color), rgb(0x14161B)) > 1.5);  // And it differs from the ink.
  }
  CHECK(covers > 1000 && lowest >= 3);
  printf("Levels, words not sung yet: lowest contrast %.2f:1 on %d cover colours\n", lowest, covers);
  for (uint16_t accent : {(uint16_t)0xFFFF, darkest, rgb(0xFFC64F)}) {
    UiState s = singing(Look::Levels, "Paper boats go home", 0);
    s.accent = accent;
    UiState lit = s;
    lit.sung = strlen(lit.currentLine);
    CHECK(has(difference(whole(s), whole(lit)), LevelsLook::waiting(accent)));
  }
}

// Where a channel stands between two pictures: it must never move away from the final one.
static bool nearer(uint16_t before, uint16_t now, uint16_t after) {
  const int shift[] = {11, 5, 0}, mask[] = {31, 63, 31};
  for (int i = 0; i < 3; i++) {
    const int a = before >> shift[i] & mask[i], b = now >> shift[i] & mask[i], c = after >> shift[i] & mask[i];
    if (abs(b - c) > abs(a - c)) return false;
  }
  return true;
}

// The columns of the pixels that differ.
struct Columns { int left = 320, right = -1; };
static Columns columns(const Panel &a, const Panel &b) {
  Columns found;
  for (int i = 0; i < 320 * 240; i++) {
    if (a[i] == b[i]) continue;
    found.left = std::min(found.left, i % 320);
    found.right = std::max(found.right, i % 320);
  }
  return found;
}

// The word in bytes word..sung lights up from the left, frame by frame.
static void checkFlow(Look look, const char *line, size_t word, size_t sung) {
  const Panel before = whole(singing(look, line, word, word)), after = whole(singing(look, line, sung, word));
  CHECK(before != after);
  // The ends of the movement are the pictures at rest, also through the code that draws the columns.
  CHECK(whole(singing(look, line, sung, word, 0)) == before);
  CHECK(whole(singing(look, line, sung, word, 0.999999f)) == after);
  Panel last = before;
  bool between = false;
  for (int step = 0; step <= 40; step++) {
    const Panel now = whole(singing(look, line, sung, word, step / 40.0f));
    for (int i = 0; i < 320 * 240; i++) {
      if (before[i] == after[i]) CHECK(now[i] == before[i]);  // Nothing else changes: no letter of another word.
      else CHECK(nearer(last[i], now[i], after[i]));
    }
    between |= now != before && now != after;
    last = now;
  }
  CHECK(last == after && between);
}

static void checkWordFlow() {
  const char *const line = "Paper boats go home";
  for (Look look : looks) {
    checkFlow(look, line, 0, 6);
    checkFlow(look, line, 6, 12);
    checkFlow(look, line, 15, 19);
    // From the left: early on only the left part has changed, later only the right part is missing.
    const Panel before = whole(singing(look, line, 6, 6)), after = whole(singing(look, line, 12, 6));
    const Columns word = columns(before, after);
    const Columns early = columns(before, whole(singing(look, line, 12, 6, 0.25f)));
    const Columns late = columns(after, whole(singing(look, line, 12, 6, 0.75f)));
    CHECK(early.left <= word.left + 1 && early.right < word.left + (word.right - word.left) / 2);
    CHECK(late.right >= word.right - 1 && late.left > word.left + (word.right - word.left) / 3);
    // The hand-over to the next word changes nothing.
    CHECK(whole(singing(look, line, 12, 6, 1)) == whole(singing(look, line, 15, 12, 0)));
  }
}

// Two rows, a word split between them, and a line that is cut with "...".
static void checkWordPlaces() {
  const char *const two = "One for the cat who is still on the wall";
  const char *const split = "Loooooooooooooooooooooooooooooong";
  const char *const cut = "And this is a line of lyrics that is long enough to need two whole lines, or even more than two of them can hold";
  const struct { Look look; int width; const Font &large, &small; } rooms[] = {
    {Look::BigType, 296, kBarlow30, kBarlow22}, {Look::Gauges, 284, kRubik21, kRubik17}, {Look::Levels, 256, kArchivo26, kArchivo22}};
  for (const auto &room : rooms) {
    const WrappedText wrapped(two, room.width, room.large, room.small);
    CHECK(wrapped.second[0]);
    const size_t second = wrapped.second - two;
    checkFlow(room.look, two, 0, 4);
    checkFlow(room.look, two, second, strlen(two));

    const WrappedText halves(split, room.width, room.large, room.small);
    CHECK(halves.second[0] && halves.second == split + strlen(halves.first));
    checkFlow(room.look, split, 0, strlen(split));
    // First the first row, then the second.
    const Panel before = whole(singing(room.look, split, 0)), after = whole(singing(room.look, split, strlen(split)));
    const Difference all = difference(before, after);
    const Difference early = difference(before, whole(singing(room.look, split, strlen(split), 0, 0.2f)));
    const Difference late = difference(after, whole(singing(room.look, split, strlen(split), 0, 0.95f)));
    CHECK(early.count && early.bottom < all.bottom - room.small.size / 2);
    CHECK(late.count && late.top > all.top + room.small.size / 2);

    // A word that starts in sight and ends behind "...", and one that is wholly behind it.
    size_t word = strlen(cut);
    const size_t start = WrappedText(cut, room.width, room.large, room.small).second - cut;
    for (size_t i = start; i < strlen(cut); i++) if (cut[i - 1] == ' ' && whole(singing(room.look, cut, i)) != whole(singing(room.look, cut, strlen(cut)))) word = i;
    CHECK(word < strlen(cut));
    checkFlow(room.look, cut, word, strlen(cut));
    CHECK(whole(singing(room.look, cut, strlen(cut), strlen(cut) - 4, 0.5f)) == whole(singing(room.look, cut, strlen(cut))));
  }
}

static void checkBlink() {
  for (Look look : looks) for (Layout layout : {Layout::Balanced, Layout::Performance, Layout::Media}) {
    UiState lit = live(look), dark = live(look);
    criticalOf(lit, layout, false);
    criticalOf(dark, layout, true);
    CHECK(whole(dark) != whole(lit));
    for (bool gpu : {true, false}) {  // Each of the two alone.
      UiState oneLit = lit, oneDark = dark;
      for (UiState *s : {&oneLit, &oneDark}) {
        if (gpu) s->memoryAlert = s->memoryCritical = false;
        else s->gpuHot = s->gpuCritical = false;
      }
      CHECK(whole(oneDark) != whole(oneLit));
      UiState calm = oneDark;
      calm.gpuHot = calm.gpuCritical = calm.memoryAlert = calm.memoryCritical = false;
      CHECK(whole(oneDark) != whole(calm));  // The label still warns.
    }
  }
  // The narrowest places for these labels.
  for (const char *text : {"GPU hot!", "RAM full"}) {
    CHECK(Canvas::textWidth(kArchivo13, text) <= 59);
    CHECK(Canvas::textWidth(kBarlow13, text) <= 68 && Canvas::textWidth(kBarlow17, text) <= 70);
  }
}

// The five lines of a short song. at is the current one.
static const char *const kSong[] = {"We let it glide", "One for the cat", "Paper lanterns on the water, drifting slowly past the old stone bridge tonight",
                                    "Softly now", "And home again"};
static UiState songAt(Look look, int at) {
  UiState s = live(look);
  stageOf(s, Stage::None);
  s.leavingLine = at > 1 ? kSong[at - 2] : "";
  s.previousLine = at > 0 ? kSong[at - 1] : "";
  s.currentLine = kSong[at];
  s.nextLine = at < 4 ? kSong[at + 1] : "";
  return s;
}

// The same song in its original script, with every picture that a moving line needs.
static void scriptMoving(UiState &s, int rows, const char *romaji) {
  scriptOf(s, rows, romaji);
  const int side = s.look == Look::BigType ? 16 : 15;
  s.previousPicture = drawn(150, side);
  s.previousLargePicture = drawn(220, 30);
  s.nextPicture = drawn(170, side);
  s.currentSmallPicture = drawn(rows == 1 ? 110 : 140, side);
  s.leavingPicture = drawn(100, side);
  s.leavingLine = "mae";
}

// Motion sets the glide when the song moves on by one line, and for nothing else.
static void checkGlideStarts() {
  const auto started = [](std::function<void(UiState &)> before, std::function<void(UiState &)> after) {
    Motion motion;
    UiState s = songAt(Look::BigType, 1);
    before(s);
    motion.apply(s, 1000, true);
    s = songAt(Look::BigType, 2);
    after(s);
    motion.apply(s, 1100, true);
    return s.lineGlide;
  };
  const auto same = [](UiState &) {};
  CHECK(started(same, same) == 1);
  // A seek, another track, texts instead of lyrics, a break and the large cover.
  CHECK(started(same, [](UiState &s) { s.previousLine = kSong[2]; s.currentLine = kSong[3]; s.nextLine = kSong[4]; }) == 0);
  CHECK(started(same, [](UiState &s) { s.title = "Another song"; }) == 0);
  CHECK(started(same, [](UiState &s) { s.lyricsMessage = true; }) == 0);
  CHECK(started([](UiState &s) { s.lyricsMessage = true; }, same) == 0);
  CHECK(started(same, [](UiState &s) { s.stage = Stage::Break; }) == 0);
  CHECK(started([](UiState &s) { s.stage = Stage::Break; }, same) == 0);
  CHECK(started(same, [](UiState &s) { s.stage = Stage::Cover; }) == 0);
  CHECK(started([](UiState &s) { s.screen = Screen::Home; }, same) == 0);
  CHECK(started([](UiState &s) { s.lyricsView = false; }, same) == 0);

  Motion motion;
  const auto at = [&](uint32_t now, int line, bool enabled = true) {
    UiState s = songAt(Look::BigType, line);
    motion.apply(s, now, enabled);
    return s;
  };
  CHECK(at(1000, 0).lineGlide == 0 && at(1100, 1).lineGlide == 1);
  CHECK(at(1300, 1).lineGlide > 0 && at(1300, 1).lineGlide < 0.3f);
  CHECK(at(1560, 1).lineGlide == 0 && !motion.moving());
  // Quick lines: each one starts its own movement.
  CHECK(at(2000, 2).lineGlide == 1 && at(2200, 3).lineGlide == 1 && at(2400, 4).lineGlide == 1);
  CHECK(at(2900, 4).lineGlide == 0 && !motion.moving());
  // A seek in the middle of a movement ends it.
  CHECK(at(3000, 0).lineGlide == 0 && at(3100, 1).lineGlide == 1 && at(3200, 4).lineGlide == 0);
  // Animations off or reduced motion: nothing moves.
  at(4000, 1, false);
  CHECK(at(4100, 2, false).lineGlide == 0 && !motion.moving());
}

static int changed(const Panel &a, const Panel &b) {
  int count = 0;
  for (int i = 0; i < 320 * 240; i++) count += a[i] != b[i];
  return count;
}

static int lyricsTop(Look look) { return look == Look::Gauges ? 62 : 66; }

// A moving line keeps to the rows of the lyrics, whichever band draws it, and ends where it stands at rest.
static void checkGlideFrames() {
  for (Look look : looks) for (int variant = 0; variant < 10; variant++) {
    UiState s = songAt(look, variant < 5 ? variant : 2);
    if (variant == 5 || variant == 6) scriptMoving(s, variant - 4, "yoru no mado");
    if (variant == 7) scriptMoving(s, 2, longRomaji);
    // The new line has a picture and the old one none, or the other way round.
    if (variant == 8) { scriptMoving(s, 1, "yoru no mado"); s.previousPicture = s.previousLargePicture = nullptr; }
    if (variant == 9) { s.previousPicture = drawn(150, 16); s.previousLargePicture = drawn(220, 30); s.previousLine = "kimi"; }
    UiState empty = s;
    empty.previousPicture = empty.currentPicture = empty.nextPicture = empty.leavingPicture = nullptr;
    empty.currentSmallPicture = empty.previousLargePicture = nullptr;
    empty.previousLine = empty.currentLine = empty.nextLine = empty.leavingLine = "";
    const Panel rest = whole(s);
    for (float glide : {1.0f, 0.8f, 0.5f, 0.3f, 0.1f, 0.02f, 0.0001f}) {
      s.lineGlide = empty.lineGlide = glide;
      s.lineLag = empty.lineLag = glide;  // Motion sets both, and the glide wins.
      const Panel with = whole(s), without = whole(empty);
      const int top = lyricsTop(look), bottom = spectrumTop(s);
      CHECK(!memcmp(with.data(), without.data(), top * 320 * 2));
      CHECK(!memcmp(&with[bottom * 320], &without[bottom * 320], (240 - bottom) * 320 * 2));
      CHECK(with != without);
      // Bands drawn in any order give the same picture.
      TilePainter painter;
      Panel panel(320 * 240, 0);
      for (int band = 210; band >= 0; band -= 30) {
        painter.forget();
        painter.paint(canvas, [&](Canvas &c) { drawScreen(c, s); },
          [&](int x, int y, int width, int height, const uint16_t *pixels) {
            for (int j = 0; j < height; j++) memcpy(&panel[(y + j) * 320 + x], pixels + j * 320, width * 2);
          }, band, band + 30);
      }
      CHECK(panel == with);
    }
    // The last frame is all but the resting picture.
    CHECK(changed(whole(s), rest) < 300);
    // Nothing of a moving line stays behind.
    s.lineGlide = s.lineLag = 0;
    CHECK(whole(s) == rest);
  }
}

// At the start the lines stand where they stood before, so nothing jumps.
static void checkGlideStart() {
  for (Look look : looks) for (int line = 1; line < 5; line++) {
    UiState before = songAt(look, line - 1), after = songAt(look, line);
    after.lineGlide = after.lineLag = 1;
    const Panel old = whole(before), first = whole(after), now = whole(songAt(look, line));
    // A line of two rows shows only its first row and what follows it in the small font.
    CHECK(changed(old, first) < changed(old, now) / 2);
  }
  // The incoming line starts exactly as the next line stood.
  for (Look look : looks) {
    UiState before = songAt(look, 0);
    before.previousLine = before.nextLine = "";
    before.currentLine = "";
    before.nextLine = "Paper lanterns";
    UiState after = before;
    after.currentLine = "Paper lanterns";
    after.nextLine = "";
    after.lineGlide = 1;
    const Panel old = whole(before), first = whole(after);
    CHECK(changed(old, first) < 40);
  }
}

// The word highlight goes on while the line moves.
static void checkGlideWords() {
  for (Look look : looks) for (int line : {1, 2}) {
    UiState s = songAt(look, line);
    s.timedLine = true;
    s.sung = 8; s.litBefore = 4; s.wordPart = 0.5f;
    s.lineGlide = 0.2f;
    UiState all = s;
    all.timedLine = false;
    const Panel half = whole(s);
    CHECK(half != whole(all));
    s.wordPart = 1;
    CHECK(half != whole(s));
    s.sung = strlen(s.currentLine); s.litBefore = 0;
    CHECK(whole(s) == whole(all));
  }
}

// A picture that is missing leaves the movement as it was before lines could glide.
static void checkGlideMissing() {
  for (Look look : looks) for (int missing = 0; missing < 2; missing++) {
    UiState s = live(look);
    scriptMoving(s, 1, "yoru no mado");
    (missing ? s.previousLargePicture : s.currentSmallPicture) = nullptr;
    s.lineLag = 0.4f;
    const Panel lagging = whole(s);
    s.lineGlide = 0.4f;
    CHECK(whole(s) == lagging);
  }
}

// Lines of the same text, stretched by hand: a stretched glyph at its own size is the glyph.
static void checkStretched() {
  static Canvas one, two;
  for (const Font *font : {&kBarlow16, &kRubik21, &kArchivo26}) {
    const char *text = "Za\xC5\xBC\xC3\xB3\xC5\x82\xC4\x87 gAy!";
    one.begin(30);
    one.rect(0, 30, 320, 30, 0);
    one.text(11, 31, 300, *font, 0xFFFF, text);
    two.begin(30);
    two.rect(0, 30, 320, 30, 0);
    const Stretched source = {font, text, nullptr, strlen(text), strlen(text), false, 11 * 256, (31 + font->baseline) * 256, 256, 256, 256, 256, nullptr, 0, 0};
    two.stretched(&source, 1, 0, 320, [](int) { return (uint16_t)0xFFFF; });
    for (int y = 30; y < 60; y++) CHECK(!memcmp(one.row(y), two.row(y), 640));
    // Far outside the screen and the band nothing is drawn or overrun.
    for (int32_t x : {-400 * 256, -20 * 256, 310 * 256, 500 * 256}) for (int32_t y : {0, 35 * 256, 59 * 256 + 128, 200 * 256}) {
      const Stretched far = {font, text, nullptr, strlen(text), 3, true, x, y, 113, 301, 256, 100, &kBarlow22, 190, 128};
      two.stretched(&far, 1, -50, 500, [](int) { return (uint16_t)0x1234; });
    }
  }
}

int main(int count, char **arguments) {
  prepare();
  checkText();
  checkTransitions();
  checkSmallUpdates();
  checkRowsAbove();
  checkNoBars();
  checkLongTime();
  checkClock();
  checkRain();
  checkSpectrumTop();
  checkDotsAboveBars();
  checkScriptRows();
  checkScriptPrevious();
  checkLatePicture();
  checkStage();
  checkMotion();
  checkGlide();
  checkTouch();
  checkBlink();
  checkWordColors();
  checkWordRows();
  checkWordContrast();
  checkWordFlow();
  checkWordPlaces();
  checkGlideStarts();
  checkStretched();
  checkGlideFrames();
  checkGlideStart();
  checkGlideWords();
  checkGlideMissing();
  for (int look = 0; count > 1 && look < 3; look++) {
    for (const Shot &shot : shots) {
      UiState s = live(looks[look]);
      shot.change(s);
      save(std::string(arguments[1]) + "/" + lookNames[look] + "-" + shot.name + ".ppm", whole(s));
    }
  }
  puts("looks_test passed");
}
