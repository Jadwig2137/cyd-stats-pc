#include <stdio.h>
#include <stdlib.h>

#include <algorithm>
#include <memory>
#include <string>
#include <vector>

#include "../../emulator/emulator.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

static const Look looks[] = {Look::BigType, Look::Gauges, Look::Levels};
static const char *const lookNames[] = {"big_type", "gauges", "levels"};
static const Scene scenes[] = {Scene::Desktop, Scene::Gaming, Scene::Music, Scene::Paused, Scene::Agent, Scene::Off, Scene::Locked};
static const char *const kFirstSong = "Paper Lanterns", *const kSecondSong = "Night Bus";

// The page on a computer with 60 pictures per second, and what a visitor does with it.
struct Page {
  std::unique_ptr<Emulator> emulator{new Emulator};
  Emulator &e = *emulator;

  explicit Page(Scene scene = Scene::Music) { e.start(scene); }
  explicit Page(const std::string &link) { e.open(link.c_str()); }

  Display &d() { return e.display(); }
  const UiState &ui() { return e.display().ui; }
  void run(uint32_t ms) {
    for (; ms > 16; ms -= 16) e.advance(16);
    e.advance(ms);
  }

  // The tap points of looks_test.cpp.
  bool levels() { return ui().look == Look::Levels; }
  void tapTab(int i) { levels() ? e.tap(20, 53 + i * 46) : e.tap(40 + i * 80, 222); }
  void tapSection(int i) { e.tap(levels() ? 93 + i * 91 : ui().look == Look::Gauges ? 59 + i * 101 : 30 + i * 78, 18); }
  void tapRow(int row) {
    const bool gauges = ui().look == Look::Gauges, five = ui().settingCount == 5;
    const int top = levels() ? 38 : gauges ? 40 : 35;
    const int height = five ? (levels() ? 40 : gauges ? 32 : 33) : (levels() ? 33 : gauges ? 26 : 28);
    e.tap(200, top + height / 2 + row * height);
  }
  void tapTrack() { e.tap(200, 60); }
  void tapPrevious() { e.tap(levels() ? 82 : 53, 175); }
  void tapPlayPause() { e.tap(levels() ? 150 : 160, 175); }
  void tapNext() { e.tap(levels() ? 218 : 267, 175); }
  void tapBanner() { e.tap(200, 222); }
  void tapClock() { e.tap(160, 100); }

  bool hiddenAlert() {
    const PluginAlert &alert = d().plugins.snapshot().alert;
    return alert.present && !d().alertBanner.active(alert);
  }
};

static bool sameConfig(const DisplayConfig &a, const DisplayConfig &b) {
  return a.look == b.look && a.layout == b.layout && a.animations == b.animations && a.reducedMotion == b.reducedMotion &&
         a.autoBrightness == b.autoBrightness && (a.autoBrightness || a.manualBrightness == b.manualBrightness) &&
         a.sleepEnabled == b.sleepEnabled && a.sleepStart == b.sleepStart && a.sleepEnd == b.sleepEnd &&
         a.cpuAlert == b.cpuAlert && a.gpuAlert == b.gpuAlert && a.gpuTempAlert == b.gpuTempAlert &&
         a.memoryAlert == b.memoryAlert && a.followMusic == b.followMusic;
}

static void scenesShowWhatTheyPromise() {
  for (Look look : looks) {
    const auto after = [&](Scene scene) {
      Page page(scene);
      page.e.setLook(look);
      page.run(2000);
      CHECK(page.e.scene() == scene && page.ui().look == look && !page.e.dark());
      CHECK(!strcmp(page.ui().clock, "14:32"));
      return page;
    };
    {
      Page page = after(Scene::Desktop);
      const UiState &ui = page.ui();
      CHECK(ui.screen == Screen::Home && ui.link == Link::Live && !ui.banner && !ui.title[0]);
      CHECK(!ui.cpuAlert && !ui.gpuAlert && !ui.gpuHot && !ui.memoryAlert);
      CHECK(fabsf(ui.cpu - 12) <= 3 && fabsf(ui.gpu - 5) <= 3 && fabsf(ui.gpuTemp - 41) <= 3);
      CHECK(ui.weather && ui.temperature == 21.4f && !strcmp(ui.weatherText, "Partly cloudy"));
    }
    {
      Page page = after(Scene::Gaming);
      const UiState &ui = page.ui();
      CHECK(ui.screen == Screen::Home && ui.gpuHot && ui.gpuAlert && !ui.cpuAlert);
    }
    {
      Page page = after(Scene::Music);
      const UiState &ui = page.ui();
      CHECK(ui.screen == Screen::Media && ui.lyricsView && ui.stage == Stage::Break && ui.dots >= 0);
      CHECK(ui.playing && ui.cover && ui.accent && ui.bars && !strcmp(ui.title, kFirstSong) && !strcmp(ui.artist, "The Example Band"));
      CHECK(*std::max_element(ui.spectrum, ui.spectrum + SpectrumBars::kBars) > 0);
    }
    {
      Page page = after(Scene::Paused);
      const UiState &ui = page.ui();
      CHECK(ui.screen == Screen::Media && ui.lyricsView && ui.paused && !ui.playing && ui.currentLine[0]);
      CHECK(fabsf(ui.position - 30) < 0.1f);
    }
    {
      Page page = after(Scene::Agent);
      CHECK(page.ui().screen == Screen::Home && page.ui().banner);
    }
    {
      Page page = after(Scene::Off);
      CHECK(page.ui().screen == Screen::Home && page.ui().link == Link::Offline);
      CHECK(page.ui().offlineSeconds >= 21 && page.ui().offlineSeconds <= 22);
    }
    {
      Page page = after(Scene::Locked);
      const UiState &ui = page.ui();
      CHECK(ui.lockClock && !strcmp(ui.weekday, "Monday") && !strcmp(ui.date, "28 December") && ui.second <= 2);
      CHECK(ui.screen == Screen::Home && ui.link == Link::Live && !ui.banner && !ui.title[0]);
      CHECK(ui.weather && ui.temperature == 21.4f && !strcmp(ui.weatherText, "Partly cloudy"));
      CHECK(ui.rainMinutes == 25 && !ui.snow);
    }
    // Rain is announced on the locked PC only, and too far off for a banner.
    for (Scene scene : scenes) if (scene != Scene::Locked) CHECK(after(scene).ui().rainMinutes == -1);
  }

  // The readings move, but never far.
  Page page(Scene::Desktop);
  float least = 100, most = 0;
  for (int second = 0; second < 30; second++) {
    page.run(1000);
    least = std::min(least, page.d().stats.cpu);
    most = std::max(most, page.d().stats.cpu);
  }
  CHECK(least >= 9 && most <= 15 && most - least > 2);
  page.run(31000);
  CHECK(!strcmp(page.ui().clock, "14:33"));

  // Another scene starts from its beginning and keeps the settings.
  page.tapTab(3);
  page.tapSection(1);
  page.tapRow(0);
  CHECK(page.d().config.cpuAlert == 95);
  page.e.start(Scene::Paused);
  page.run(100);
  CHECK(page.d().config.cpuAlert == 95 && page.d().settingsSection == 0 && page.ui().screen == Screen::Media && page.ui().paused);
}

static void scenesGoOn() {
  {
    Page page(Scene::Paused);
    page.run(9000);
    CHECK(page.ui().screen == Screen::Media);
    page.run(2000);
    CHECK(page.ui().screen == Screen::Home);
  }
  {
    Page page(Scene::Off);
    page.run(9000);
    CHECK(!page.e.dark());
    page.run(2000);
    CHECK(page.e.dark());
    page.e.tap(160, 100);
    CHECK(!page.e.dark());
    page.run(29000);
    CHECK(!page.e.dark());
    page.run(2000);
    CHECK(page.e.dark());
  }
  Page page(Scene::Music);
  // Each line of the first song comes.
  std::vector<std::string> shown;
  bool marked = false;
  int8_t most = 0;
  for (int step = 0; step < 750; step++) {
    page.run(100);
    const UiState &ui = page.ui();
    if (ui.stage == Stage::Break) { marked |= ui.position > 20 && ui.dots > 0; most = std::max(most, ui.dots); }
    else if (ui.currentLine[0] && (shown.empty() || shown.back() != ui.currentLine)) shown.push_back(ui.currentLine);
  }
  std::vector<std::string> written;
  for (const SongLine &line : kPaperLanterns) if (line.text[0]) written.push_back(line.text);
  CHECK(shown == written && marked && most == 3);
  page.run(3000);
  CHECK(!strcmp(page.ui().title, kSecondSong) && page.ui().stage == Stage::Break && page.ui().cover);
  page.run(9000);
  CHECK(!strcmp(page.ui().title, kSecondSong) && page.ui().stage == Stage::Cover && page.ui().cover);
  page.run(29000);
  CHECK(!strcmp(page.ui().title, kFirstSong) && page.ui().position < 2 && page.ui().stage == Stage::Break && page.ui().dots == 0);
}

// Only the scene Locked has the clock. A tap shows the page under it for 30 s.
static void lockedPcShowsTheClock() {
  for (Scene scene : scenes) {
    Page page(scene);
    CHECK(page.ui().lockClock == (scene == Scene::Locked));  // From the first picture on.
    page.run(3000);
    CHECK(page.ui().lockClock == (scene == Scene::Locked));
  }
  for (Look look : looks) {
    Page page(Scene::Locked);
    page.e.setLook(look);
    page.run(5000);
    CHECK(page.ui().lockClock && page.ui().look == look);
    page.tapClock();
    CHECK(!page.ui().lockClock && page.ui().screen == Screen::Home);
    page.run(29500);
    CHECK(!page.ui().lockClock);
    page.run(700);
    CHECK(page.ui().lockClock && !strcmp(page.ui().clock, "14:32"));

    // The tabs work meanwhile, and each tap starts the 30 s again. The clock comes back over the open page.
    page.tapClock();
    page.run(20000);
    page.tapTab(1);
    page.run(20000);
    CHECK(!page.ui().lockClock && page.ui().screen == Screen::Plugins);
    page.run(10500);
    CHECK(page.ui().lockClock && page.d().currentPage == 1 && !strcmp(page.ui().clock, "14:33"));

    // Without music the playback buttons do nothing, as in Desktop.
    page.tapClock();
    page.tapTab(2);
    page.tapPlayPause();
    page.run(1500);
    CHECK(page.ui().screen == Screen::Media && !page.ui().playing && !page.ui().title[0]);
    page.run(29000);
    CHECK(page.ui().lockClock && page.d().currentPage == 2);
  }

  // A slider changes what is under the clock.
  Page page(Scene::Locked);
  page.e.setSlider(Slider::Cpu, 95);
  page.run(1100);
  CHECK(page.ui().lockClock && page.d().stats.cpu == 95 && page.e.slider(Slider::Cpu) == 95);
  page.tapClock();
  CHECK(!page.ui().lockClock && page.ui().cpuAlert);

  // The next scene is not locked, and this one starts with its clock again.
  page.e.start(Scene::Desktop);
  page.run(100);
  CHECK(!page.ui().lockClock && page.ui().screen == Screen::Home);
  page.e.start(Scene::Locked);
  page.run(100);
  CHECK(page.ui().lockClock && page.d().currentPage == 0);
}

// Monday, 28 December ends and the calendar goes on. In the dark nothing is painted, which makes these nine hours short.
static void theCalendarRunsOn() {
  Page page(std::string("scene=locked&t=3600&sleep=1&sleep-from=15:00&sleep-to=00:00"));
  CHECK(page.e.asleep());
  int minutes = 0;
  for (; page.e.dark() && minutes < 600; minutes++) for (int i = 0; i < 600; i++) page.e.advance(100);
  page.run(100);
  CHECK(minutes == 8 * 60 + 28 && page.ui().lockClock);
  CHECK(!strcmp(page.ui().clock, "00:00") && !strcmp(page.ui().weekday, "Tuesday") && !strcmp(page.ui().date, "29 December"));
}

// One line of the song needs two rows, the others one, and none is cut. Widths and fonts are those of the looks.
static void linesFit() {
  const struct { int width; const Font &large, &small; } rooms[] = {{296, kBarlow30, kBarlow22}, {284, kRubik21, kRubik17}, {256, kArchivo26, kArchivo22}};
  for (const auto &room : rooms) {
    int wrapped = 0;
    for (const SongLine &line : kPaperLanterns) {
      const WrappedText text(line.text, room.width, room.large, room.small);
      CHECK(Canvas::textWidth(*text.font, text.second) <= room.width);
      wrapped += text.second[0] != 0;
    }
    CHECK(wrapped == 1);
  }
}

// The made-up songs light up word by word.
static void wordsAreSung() {
  // Every line of three words or more gets times that the display accepts, done before the next line.
  for (int i = 0; i < kSongs[0].lineCount; i++) {
    const SongLine &line = kPaperLanterns[i];
    const float gap = i + 1 < kSongs[0].lineCount ? kPaperLanterns[i + 1].at - line.at : 4;
    char words[LyricsWindow::kMaxWords * 12];
    const char *made = wordTimes(line.text, gap, words, sizeof(words));
    const std::string text = line.text;
    const int count = text.empty() ? 0 : 1 + (int)std::count(text.begin(), text.end(), ' ');
    CHECK((made != nullptr) == (count >= 3));
    if (!made) continue;
    LyricsWindow window;
    CHECK(window.add(line.at, line.text, 0, made) && window.timed(0));
    CHECK(window.sung(0, line.at) > 0 && window.sung(0, line.at) < text.size());
    CHECK(window.sung(0, line.at + 0.75f * gap) == text.size());
  }
  // Long pauses do not stretch a word beyond 0.45 s.
  char words[64];
  CHECK(!strcmp(wordTimes("aa bb cc", 60, words, sizeof(words)), "0:0,3:45,6:90"));
  CHECK(!strcmp(wordTimes("aaaa bb cc", 1.6f, words, sizeof(words)), "0:0,5:45,8:75"));
  CHECK(!wordTimes("aa bb", 4, words, sizeof(words)));

  Page page(Scene::Music);
  bool partly = false, fully = false, plain = false, flowing = false;
  for (int step = 0; step < 750; step++) {
    page.run(100);
    const UiState &ui = page.ui();
    if (ui.stage != Stage::None || !ui.currentLine[0]) continue;
    if (!ui.timedLine) plain |= !strcmp(ui.currentLine, "Paper lanterns");
    else if (ui.sung < strlen(ui.currentLine)) partly = true;
    else fully = true;
    flowing |= ui.timedLine && ui.wordPart > 0 && ui.wordPart < 1;
  }
  CHECK(partly && fully && plain && flowing);
}

static void everySceneHasAPluginPage() {
  for (Scene scene : scenes) {
    Page page(scene);
    page.run(2000);
    CHECK(page.d().plugins.view() == (scene == Scene::Off ? PluginView::Offline : PluginView::Page));
    CHECK(page.d().plugins.snapshot().page.present && page.d().plugins.snapshot().page.rowCount >= 2);
    CHECK(page.d().plugins.snapshot().alert.present == (scene == Scene::Agent));
    // Only plugins that come with the app.
    const std::string sent = kScenes[(int)scene].plugins;
    CHECK(sent.find(scene == Scene::Agent ? "\"id\":\"agent-status\",\"title\":\"Agents\"" : "\"id\":\"slow-pc\",\"title\":\"Busiest programs\"") != std::string::npos);
  }
}

static void slidersHold() {
  Page page(Scene::Desktop);
  CHECK(page.e.slider(Slider::Cpu) == 12 && page.e.slider(Slider::Gpu) == 5 && page.e.slider(Slider::Temperature) == 41);
  page.e.setSlider(Slider::Cpu, 95);
  page.run(1100);
  for (int step = 0; step < 100; step++) {
    page.run(100);
    CHECK(page.d().stats.cpu == 95 && page.ui().cpuAlert);
  }
  CHECK(page.e.slider(Slider::Cpu) == 95 && page.e.slider(Slider::Gpu) == 5 && page.d().stats.gpu != 95);
  page.e.setSlider(Slider::Gpu, 91);
  page.e.setSlider(Slider::Temperature, 80);
  page.run(1100);
  CHECK(page.ui().gpuAlert && page.ui().gpuHot && page.d().stats.gpu == 91 && page.d().stats.gpuTemp == 80);
  CHECK(!page.ui().gpuCritical && !page.ui().blinkDark);
  page.e.setSlider(Slider::Temperature, 90);
  page.run(1100);
  bool red = false, dark = false;
  for (int step = 0; step < 50; step++) {
    page.run(20);
    CHECK(page.ui().gpuCritical);
    (page.ui().blinkDark ? dark : red) = true;
  }
  CHECK(red && dark);
  page.e.setSlider(Slider::Cpu, 900);
  CHECK(page.e.slider(Slider::Cpu) == 100);
  page.e.setSlider(Slider::Cpu, -5);
  CHECK(page.e.slider(Slider::Cpu) == 0);

  page.e.start(Scene::Gaming);
  page.run(100);
  CHECK(page.e.slider(Slider::Cpu) == 64 && page.e.slider(Slider::Gpu) == 97 && page.e.slider(Slider::Temperature) == 78);
  CHECK(fabsf(page.d().stats.cpu - 64) <= 3);

  page.e.start(Scene::Off);
  page.run(100);
  const float before = page.d().stats.cpu;
  page.e.setSlider(Slider::Cpu, 95);
  page.run(3000);
  CHECK(page.e.slider(Slider::Cpu) == 34 && page.d().stats.cpu == before && page.ui().link == Link::Offline);
}

static void lookAgrees() {
  Page tapped(Scene::Desktop), set(Scene::Desktop);
  tapped.tapTab(3);
  for (int i = 1; i <= 3; i++) {
    tapped.tapRow(0);
    set.e.setLook(looks[i % 3]);
    tapped.run(100);
    set.run(100);
    CHECK(tapped.d().config.look == looks[i % 3] && set.d().config.look == looks[i % 3]);
    CHECK(tapped.ui().look == looks[i % 3] && set.ui().look == looks[i % 3]);
  }
  set.e.setLook(Look::Levels);
  set.e.start(Scene::Music);
  CHECK(set.ui().look == Look::Levels);
}

static void buttonsWork() {
  for (Look look : looks) {
    Page page(Scene::Music);
    page.e.setLook(look);
    page.run(5000);
    page.tapTrack();
    page.run(100);
    CHECK(!page.ui().lyricsView);

    page.tapPlayPause();
    page.run(500);
    CHECK(page.ui().paused && !page.ui().playing);
    const float stopped = page.ui().position;
    CHECK(stopped > 4.5f && stopped < 6);
    page.run(3000);
    CHECK(page.ui().position == stopped && page.ui().paused);
    page.tapPlayPause();
    page.run(1500);
    CHECK(page.ui().playing && page.ui().position > stopped + 1 && page.ui().position < stopped + 2);

    page.tapNext();
    page.run(500);
    CHECK(!strcmp(page.ui().title, kSecondSong) && page.ui().playing && page.ui().position < 1);
    page.tapPrevious();
    page.run(500);
    CHECK(!strcmp(page.ui().title, kFirstSong) && page.ui().position < 1);
    page.run(4000);
    page.tapPrevious();  // Too late to go back a song.
    page.run(500);
    CHECK(!strcmp(page.ui().title, kFirstSong) && page.ui().position < 1);
  }

  // The accent and the cover belong to the song.
  Page page(Scene::Music);
  page.run(1000);
  const uint16_t accent = page.d().media.accent;
  const std::vector<uint16_t> cover(page.ui().cover, page.ui().cover + UiState::kCoverSize * UiState::kCoverSize);
  page.tapTrack();
  page.tapNext();
  page.run(1000);
  CHECK(page.d().media.accent != accent && page.ui().cover && !std::equal(cover.begin(), cover.end(), page.ui().cover));

  // Without music there is nothing to control.
  Page quiet(Scene::Desktop);
  quiet.tapTab(2);
  quiet.tapTrack();
  quiet.tapNext();
  quiet.run(1500);
  CHECK(!quiet.ui().title[0] && !quiet.ui().playing);
}

// Opens the link of a page somewhere else and compares the two.
static void checkLink(Page &page) {
  static Page copy;  // It still shows the last link, which must not matter.
  copy.e.open(page.e.link().c_str());
  Display &a = page.d(), &b = copy.d();
  CHECK(copy.e.scene() == page.e.scene() && copy.e.dark() == page.e.dark());
  CHECK(a.currentPage == b.currentPage && a.settingsSection == b.settingsSection && a.lyricsView == b.lyricsView);
  CHECK(sameConfig(a.config, b.config));
  for (Slider slider : {Slider::Cpu, Slider::Gpu, Slider::Temperature}) CHECK(page.e.slider(slider) == copy.e.slider(slider));
  CHECK(a.media.title == b.media.title && a.media.playing == b.media.playing && a.media.state == b.media.state);
  CHECK(page.hiddenAlert() == copy.hiddenAlert());
  if (!page.e.dark()) {
    CHECK(a.ui.screen == b.ui.screen && a.ui.stage == b.ui.stage && a.ui.look == b.ui.look && a.ui.link == b.ui.link);
    CHECK(!a.ui.banner == !b.ui.banner && !strcmp(a.ui.clock, b.ui.clock));
    CHECK(a.ui.lockClock == b.ui.lockClock && !strcmp(a.ui.weekday, b.ui.weekday) && !strcmp(a.ui.date, b.ui.date));
    CHECK(isnan(a.ui.position) ? isnan(b.ui.position) : fabsf(a.ui.position - b.ui.position) < 1);
  }
  CHECK(copy.e.link() == page.e.link());
}

static void linkKeepsTheView() {
  for (Scene scene : scenes) for (Look look : looks) {
    Page page(scene);
    page.e.setLook(look);
    page.run(7000);
    if (look == Look::BigType) checkLink(page);
    if (scene == Scene::Desktop) {
      page.e.setSlider(Slider::Cpu, 95);
      page.tapTab(3);
    }
    if (scene == Scene::Gaming) page.tapTab(1);
    if (scene == Scene::Music || scene == Scene::Paused) page.tapTrack();
    if (scene == Scene::Agent) page.tapBanner();
    if (scene == Scene::Off) page.tapTab(2);
    if (scene == Scene::Locked) page.tapClock();
    page.run(400);
    CHECK(page.hiddenAlert() == (scene == Scene::Agent));
    checkLink(page);
  }

  {  // Every name of the link comes back as it was.
    const std::string link =
      "scene=paused&t=125&page=settings&section=2&view=buttons&look=levels&layout=media&animations=0&reduced=1&brightness=60"
      "&follow=0&cpu-alert=50&gpu-alert=100&temp-alert=85&memory-alert=95&sleep=1&sleep-from=22:30&sleep-to=06:00"
      "&cpu=95&gpu=12.5&temp=70&song=2&at=20&playing=1";
    Page page(link);
    CHECK(page.e.link() == link);
    const DisplayConfig &config = page.d().config;
    CHECK(config.look == Look::Levels && config.layout == Layout::Media && !config.animations && config.reducedMotion);
    CHECK(!config.autoBrightness && config.manualBrightness == 60 && !config.followMusic);
    CHECK(config.cpuAlert == 50 && config.gpuAlert == 100 && config.gpuTempAlert == 85 && config.memoryAlert == 95);
    CHECK(config.sleepEnabled && config.sleepStart == "22:30" && config.sleepEnd == "06:00");
    CHECK(page.d().currentPage == 3 && page.d().settingsSection == 2 && !page.d().lyricsView);
    CHECK(page.d().stats.cpu == 95 && page.d().stats.gpu == 12.5f && page.d().stats.gpuTemp == 70);
    CHECK(page.d().media.title == kSecondSong && page.d().media.playing && !strcmp(page.ui().clock, "14:34"));
    // The link says everything, so what was there before does not matter.
    page.e.open("scene=agent&t=3&page=plugins&alert=hidden");
    CHECK(page.e.link() == "scene=agent&t=3&page=plugins&alert=hidden");
    page.tapTab(0);
    page.run(500);
    CHECK(!page.ui().banner && sameConfig(page.d().config, DisplayConfig()));
  }

  // The first moment, the second song after its search, and the end of a song.
  for (const char *link : {"scene=music&t=0&page=media", "scene=music&t=100&page=media&song=2&at=25", "scene=music&t=74&page=media&at=74"}) {
    Page page{std::string(link)};
    CHECK(page.e.link() == link);
    checkLink(page);
  }
  CHECK(Page(std::string("scene=music&t=100&page=media&song=2&at=25")).ui().stage == Stage::Cover);
  CHECK(Page(std::string("scene=music&t=80&page=media&song=2&at=5")).ui().stage == Stage::Break);

  {  // A paused song counts as just paused.
    Page page(std::string("scene=music&t=40&page=media&at=40&playing=0"));
    CHECK(page.ui().screen == Screen::Media && page.ui().paused);
    page.run(9000);
    CHECK(page.ui().screen == Screen::Media && page.ui().position == 40);
    page.run(1500);
    CHECK(page.ui().screen == Screen::Home);
  }

  {  // The dark display, and one that was woken.
    Page page(Scene::Off);
    page.run(10500);
    CHECK(page.e.dark() && page.e.link().find("awake") == std::string::npos);
    checkLink(page);
    page.e.tap(160, 100);
    page.tapTab(3);
    page.run(400);
    CHECK(!page.e.dark() && page.d().currentPage == 3 && page.e.link().find("&awake=1") != std::string::npos);
    checkLink(page);
    Page copy(page.e.link());
    copy.run(29000);
    CHECK(!copy.e.dark());
    copy.run(2000);
    CHECK(copy.e.dark());
  }

  for (Look look : looks) {  // The clock, the page under it, and one that was tapped away.
    Page page(Scene::Locked);
    page.e.setLook(look);
    page.run(5500);
    const std::string start = "scene=locked&t=", name = look == Look::BigType ? "" : look == Look::Gauges ? "&look=gauges" : "&look=levels";
    CHECK(page.e.link() == start + "5&page=home" + name);
    page.tapClock();
    page.tapTab(1);
    page.run(500);
    CHECK(page.e.link() == start + "6&page=plugins" + name + "&clock=hidden");
    checkLink(page);
    Page copy(page.e.link());
    CHECK(!copy.ui().lockClock && copy.ui().screen == Screen::Plugins);
    copy.run(29000);
    CHECK(!copy.ui().lockClock);
    copy.run(2000);
    CHECK(copy.ui().lockClock && copy.d().currentPage == 1);
    page.run(30000);
    CHECK(page.ui().lockClock && page.e.link() == start + "36&page=plugins" + name);
    checkLink(page);
  }
  {  // The settings opened from the clock, up to a schedule that makes it dark.
    Page page(Scene::Locked);
    page.run(1000);
    page.tapClock();
    page.tapTab(3);
    page.tapSection(2);
    page.run(400);
    checkLink(page);
    page.e.open("scene=locked&page=settings&section=2&sleep-from=14:00&sleep-to=15:00&clock=hidden");
    CHECK(!page.e.dark() && page.ui().screen == Screen::Settings && !page.ui().lockClock);
    page.tapRow(0);
    page.run(100);
    CHECK(page.e.dark() && page.e.asleep());
    checkLink(page);
  }

  // A link keeps at most an hour.
  Page page(std::string("scene=desktop&t=3595&page=home"));
  page.run(8000);
  CHECK(!strcmp(page.ui().clock, "15:32") && page.e.link() == "scene=desktop&t=3600&page=home");
}

static void linkKeepsAPageFromTheMusic() {
  Page page(Scene::Music);
  page.run(3000);
  page.tapTab(0);
  Page copy(page.e.link());
  for (int step = 0; step < 50; step++) {
    copy.run(100);
    CHECK(copy.ui().screen == Screen::Home && copy.d().media.playing);
  }
}

static void brokenLinks() {
  const std::string start = Page(std::string("scene=music&t=0")).e.link();
  for (const std::string &link : {std::string(), std::string("scene=nope"), std::string("look=7"), std::string("cpu=-5"), std::string("cpu=1e99"),
                                  std::string("cpu=nan"), std::string("cpu="), std::string("&&=&=5&cpu&t"), std::string("sleep-from=99:99"), std::string("sleep-to=1x:30"),
                                  std::string("cpu-alert=93&gpu-alert=45&temp-alert=105"), std::string("brightness=5"), std::string("t=-1&at=75&song=3"),
                                  std::string("t=99999999999999999999"), std::string("page=nowhere&section=7&view=x&layout=x"), std::string(10000, 'a'),
                                  "scene=" + std::string(10000, 'a')}) {
    Page page(link);
    CHECK(page.e.scene() == Scene::Music && page.ui().screen == Screen::Media && page.ui().stage == Stage::Break);
    CHECK(sameConfig(page.d().config, DisplayConfig()) && page.e.link() == start);
  }
  Page page(std::string("scene=gaming&look=7&cpu=-5&gpu=1e99&temp=60&sleep-from=99:99&page=settings"));
  CHECK(page.e.scene() == Scene::Gaming && page.d().config.look == Look::BigType && page.ui().screen == Screen::Settings);
  CHECK(page.e.slider(Slider::Cpu) == 64 && page.e.slider(Slider::Gpu) == 97 && page.e.slider(Slider::Temperature) == 60);
  // Only a locked PC has a clock to hide.
  CHECK(Page(std::string("scene=desktop&t=5&page=home&clock=hidden")).e.link() == "scene=desktop&t=5&page=home");
  CHECK(Page(std::string("scene=locked&clock=x")).ui().lockClock && Page(std::string("scene=locked&clock=")).ui().lockClock);
  CHECK(!Page(std::string("scene=locked&clock=hidden.")).ui().lockClock);
  // The song decides how far it goes, wherever it stands in the link.
  CHECK(Page(std::string("at=45&song=2&scene=music")).d().media.title == kSecondSong);
  CHECK(Page(std::string("at=45&song=2&scene=music")).ui().position < 1);
  CHECK(Page(std::string("at=45&scene=music")).ui().position > 44);
}

static void linksFromChatApps() {
  for (const char *link : {"scene=gaming&amp;look=levels&amp;page=home", "scene=gaming&look=levels&page=home&t=5.", "t=5&page=home&look=levels.&scene=gaming."}) {
    Page page{std::string(link)};
    CHECK(page.e.scene() == Scene::Gaming && page.ui().look == Look::Levels && page.ui().screen == Screen::Home);
  }
  CHECK(Page(std::string("scene=gaming&t=5.")).e.link() == "scene=gaming&t=5&page=home");
  CHECK(Page(std::string("scene=gaming&sleep-from=22:30.")).d().config.sleepStart == "22:30");
}

static void longPauseOfTheTab() {
  for (Scene scene : scenes) {
    Page page(scene);
    page.run(3000);
    const uint32_t before = page.e.millis();
    const Screen screen = page.ui().screen;
    page.e.advance(3600000);
    // A paint runs ahead of the clock by up to one screen, and the next calls wait for it.
    CHECK(page.e.millis() - before <= 100 + 5 + 31);
    CHECK(!page.e.dark() && page.ui().screen == screen);
    for (int i = 0; i < 19; i++) page.e.advance(3600000);
    CHECK(page.e.millis() - before <= 2000 + 5 + 31 && !page.e.dark());
  }
}

// Notes when each paint starts and what it sends.
struct Watched : Emulator {
  struct Paint { uint32_t start, end, pixels; bool moving; };
  std::vector<Paint> paints;

  void startPixels() override {
    paints.push_back({millis(), 0, 0, false});
    Emulator::startPixels();
  }
  void pixels(int x, int y, int width, int height, const uint16_t *rows) override {
    paints.back().pixels += width * height;
    Emulator::pixels(x, y, width, height, rows);
  }
  void endPixels() override {
    Emulator::endPixels();
    paints.back().end = millis();
    const UiState &ui = display().ui;
    paints.back().moving = ui.screenLag != 0 || ui.empty > 0;
  }
};

static void pace() {
  std::unique_ptr<Watched> watched(new Watched);
  uint32_t whole = 0, quick = 0, movements = 0;
  const auto movement = [&](void (*change)(Emulator &)) {
    for (int i = 0; i < 100; i++) watched->advance(16);
    watched->paints.clear();
    change(*watched);
    for (int i = 0; i < 20; i++) watched->advance(16);
    CHECK(watched->paints.size() >= 5);
    uint32_t pixels = 0, passed = 0;
    for (size_t i = 0; i < watched->paints.size(); i++) {
      const Watched::Paint &paint = watched->paints[i];
      pixels += paint.pixels;
      passed += paint.end - paint.start;
      if (paint.pixels == 320 * 240) CHECK(paint.end - paint.start == 31);
      if (!i || !watched->paints[i - 1].moving) continue;
      const Watched::Paint &last = watched->paints[i - 1];
      const uint32_t gap = paint.start - last.start, rest = last.pixels * 31 / 76800 * 3 / 2;
      CHECK(gap >= std::max(33u, rest));
      movements++;
      whole += last.pixels == 320 * 240 && gap >= 46;
      quick += gap < 40;
    }
    // Small paints cost less than a millisecond each, but not nothing.
    CHECK((uint64_t)pixels * 31 / 76800 - passed + 1 <= 2);
  };
  watched->start(Scene::Desktop);
  movement([](Emulator &e) { e.tap(120, 222); });
  movement([](Emulator &e) { e.tap(40, 222); });
  movement([](Emulator &e) { e.setLook(Look::Gauges); });  // Another ground, so every pixel is sent.
  CHECK(movements >= 15 && whole == 1 && quick >= 5);
}

static void brightness() {
  Page page(Scene::Desktop);
  CHECK(page.e.brightness() == 1);
  page.tapTab(3);
  float last = 0;
  for (int percent : {20, 40, 60, 80, 100}) {
    page.tapRow(4);
    CHECK(page.d().config.manualBrightness == percent && page.e.brightness() > last);
    if (percent == 20) CHECK(fabsf(page.e.brightness() - 0.45f) < 0.001f);
    last = page.e.brightness();
  }
  CHECK(last == 1);
  page.tapRow(4);
  CHECK(page.d().config.autoBrightness && page.e.brightness() == 1);
}

// Follow music only decides what happens later, not whether these scenes show the music.
static void musicShowsItselfWithoutFollowing() {
  Page page(Scene::Desktop);
  page.tapTab(3);
  page.tapRow(5);
  CHECK(!page.d().config.followMusic);
  for (Scene scene : {Scene::Music, Scene::Paused}) {
    page.e.start(scene);
    page.run(100);
    CHECK(page.ui().screen == Screen::Media && !page.d().config.followMusic);
    checkLink(page);
    page.run(12000);
    CHECK(page.ui().screen == Screen::Media);  // Nothing leaves the page after a pause.
    page.tapTab(0);
    page.run(400);
    CHECK(page.e.link().find("&page=home&follow=0") != std::string::npos);
    checkLink(page);
    page.run(2000);
    CHECK(page.ui().screen == Screen::Home);
  }
  CHECK(Page(std::string("scene=music&follow=0")).ui().screen == Screen::Media);
  page.e.start(Scene::Desktop);
  page.run(100);
  CHECK(page.ui().screen == Screen::Home);
}

// The schedule can put the display to sleep, and no tap wakes it. Another scene does.
static void scenesEndTheSleep() {
  for (Scene scene : scenes) {
    Page page(Scene::Desktop);
    page.tapTab(3);
    page.tapSection(2);
    page.run(100);
    page.tapRow(0);
    page.run(100);
    CHECK(page.d().config.sleepEnabled && !page.e.dark() && !page.e.asleep());  // It is 14:32, the sleep starts at 23:00.
    page.e.start(Scene::Desktop);
    page.run(100);
    CHECK(page.d().config.sleepEnabled && !page.e.dark());  // An awake display keeps the setting.

    page.tapTab(3);
    page.tapSection(2);
    page.run(100);
    for (int i = 0; i < 16; i++) page.tapRow(2);
    page.run(100);
    CHECK(page.d().config.sleepEnd == "15:00" && page.e.dark() && page.e.asleep());
    page.e.tap(160, 100);
    page.run(1000);
    CHECK(page.e.dark() && page.e.asleep());
    checkLink(page);
    CHECK(Page(page.e.link()).e.asleep());

    page.e.start(scene);
    page.run(500);
    CHECK(!page.e.dark() && !page.e.asleep());
    CHECK(!page.d().config.sleepEnabled && page.d().config.sleepEnd == "15:00");
  }
  // Old data makes it dark too, but then a tap helps.
  Page off(Scene::Off);
  off.run(11000);
  CHECK(off.e.dark() && !off.e.asleep());
  off.e.tap(160, 100);
  CHECK(!off.e.dark());
}

// The alert of Agent keeps the display lit although it should sleep at 14:32. The next scene has no
// alert and starts at 14:32 again.
static void scenesStartAwake() {
  for (Scene scene : scenes) {
    Page page("scene=agent&sleep=1&sleep-from=14:00&sleep-to=15:00");
    page.run(500);
    CHECK(page.d().config.sleepEnabled && !page.e.dark());
    page.e.start(scene);
    CHECK(!page.e.dark());
    page.run(500);
    CHECK(!page.e.dark() && page.d().config.sleepStart == "14:00");
    CHECK(page.d().config.sleepEnabled == (scene == Scene::Agent));  // Its alert is enough.
  }
}

// The first picture is there before any time has passed, also in a new scene.
static void panelIsPainted() {
  Page page(Scene::Desktop);
  const std::vector<uint16_t> first(page.e.panel(), page.e.panel() + 320 * 240);
  CHECK(*std::max_element(first.begin(), first.end()) > 0);
  page.e.start(Scene::Music);
  CHECK(!std::equal(first.begin(), first.end(), page.e.panel()));
}

static void save(const std::string &path, const uint16_t *panel) {
  FILE *file = fopen(path.c_str(), "wb");
  CHECK(file);
  fprintf(file, "P6 320 240 255\n");
  for (int i = 0; i < 320 * 240; i++) {
    const uint16_t p = panel[i];
    const uint8_t color[] = {(uint8_t)((p >> 11) * 255 / 31), (uint8_t)((p >> 5 & 63) * 255 / 63), (uint8_t)((p & 31) * 255 / 31)};
    fwrite(color, 1, 3, file);
  }
  fclose(file);
}

static void savePictures(const std::string &folder) {
  static const char *const names[] = {"desktop", "gaming", "music", "paused", "agent", "off", "locked"};
  for (int look = 0; look < 3; look++) {
    const std::string start = folder + "/" + lookNames[look] + "-";
    for (int scene = 0; scene < kSceneCount; scene++) {
      Page page(scenes[scene]);
      page.e.setLook(looks[look]);
      page.run(2000);
      save(start + names[scene] + ".ppm", page.e.panel());
      page.tapTab(1);
      if (page.d().currentPage != 1) page.tapTab(1);  // The first tap hid the banner or the clock.
      page.run(1000);
      save(start + names[scene] + "-plugins.ppm", page.e.panel());
    }
    Page page(Scene::Music);
    page.e.setLook(looks[look]);
    int passed = 0;
    for (int second : {4, 20, 25, 40, 90}) {
      page.run((second - passed) * 1000);
      passed = second;
      save(start + "song-" + std::to_string(second) + ".ppm", page.e.panel());
    }
    page.tapTrack();
    page.run(1000);
    save(start + "buttons.ppm", page.e.panel());
  }
}

int main(int count, char **arguments) {
  scenesShowWhatTheyPromise();
  scenesGoOn();
  lockedPcShowsTheClock();
  theCalendarRunsOn();
  linesFit();
  wordsAreSung();
  everySceneHasAPluginPage();
  slidersHold();
  lookAgrees();
  buttonsWork();
  linkKeepsTheView();
  linkKeepsAPageFromTheMusic();
  brokenLinks();
  linksFromChatApps();
  longPauseOfTheTab();
  pace();
  brightness();
  musicShowsItselfWithoutFollowing();
  scenesEndTheSleep();
  scenesStartAwake();
  panelIsPainted();
  if (count > 1) savePictures(arguments[1]);
  puts("emulator_test passed");
}
