#pragma once

#include "ui_state.h"

// Black screen, very large white numbers, colour only for a warning or the cover.
class BigTypeLook {
 public:
  static constexpr int kNavTop = 204, kSettingsTop = 35;

  static void draw(Canvas &c, const UiState &s) {
    c.rect(0, 0, 320, 240, kBlack);
    if (s.lockClock) return lockClock(c, s);
    if (s.screen == Screen::Home) home(c, s);
    else if (s.screen == Screen::Plugins) plugins(c, s);
    else if (s.screen == Screen::Media) s.lyricsView ? lyrics(c, s) : media(c, s);
    else settings(c, s);
    if (!s.banner || s.bannerLag > 0) nav(c, s);
    if (const PluginAlert *alert = s.banner ? s.banner : s.leavingBanner) banner(c, *alert, kNavTop + (int)(36 * s.bannerLag));
  }

  static int settingHeight(int count) { return (kNavTop - 1 - kSettingsTop) / count; }
  // The spectrum of the lyrics view: where it stands and how tall a bar can get.
  static int barsBottom(const UiState &) { return 202; }
  static int barsHeight(const UiState &s) { return s.barsWithin(barsBottom(s) - kBarsTop, s.stageSize(22, 106, 202 - kBarsTop)); }

 private:
  static constexpr uint16_t kBlack = rgb(0x000000), kWhite = rgb(0xFFFFFF), kGrey = rgb(0xA3A3A3), kLine = rgb(0x3A3A3A);
  static constexpr uint16_t kRed = rgb(0xFF5A40), kYellow = rgb(0xFFC64F), kGreen = rgb(0x8FE0A8);
  // From the top of the large cover to the progress bar, and where bars below both may begin.
  static constexpr int kCoverTop = 10, kProgressDrop = 117, kBarsTop = kCoverTop + kProgressDrop + 13;

  static uint16_t accent(const UiState &s) { return s.accent ? s.accent : kYellow; }

  static void nav(Canvas &c, const UiState &s) {
    static const char *names[] = {"Home", "Plugins", "Media", "Settings"};
    c.rect(0, kNavTop, 320, 1, kLine);
    for (int i = 0; i < 4; i++) {
      const uint32_t near = UiState::near(i, (int)s.screen, s.screenLag);
      c.text(i * 80, 215, 80, near > 16 ? kBarlow17 : kBarlow16, mix(kGrey, kWhite, near), names[i], Align::Center);
    }
    c.rect((int)(((int)s.screen + s.screenLag) * 80) + 12, kNavTop, 56, 3, kWhite);
  }

  static void banner(Canvas &c, const PluginAlert &alert, int y) {
    const uint16_t fill = alert.level == PluginAlertLevel::Finished ? kGreen : alert.level == PluginAlertLevel::Slow ? kYellow
                        : alert.level == PluginAlertLevel::NeedsYou ? kWhite : kGrey;
    c.rect(0, y, 320, 36, fill);
    c.icon(alertIcon(alert.level), 12, y + 8, 20, kBlack);
    c.text(40, alert.detail[0] ? y + 3 : y + 10, 272, kBarlow17, kBlack, alert.title);
    if (alert.detail[0]) c.text(40, y + 20, 272, kBarlow13, kBlack, alert.detail);
  }

  // Covers the whole screen while the PC is locked. The line fills up within a minute.
  static void lockClock(Canvas &c, const UiState &s) {
    const Text hour = hourText(s), minute = minuteText(s);
    const int baseline = 122, gap = 24, width = Canvas::textWidth(kBarlow140, hour);
    const int x = (320 - 2 * width - gap) / 2, y = baseline - kBarlow140.baseline;
    c.text(x, y, width, kBarlow140, kWhite, hour);
    c.text(x + width + gap, y, width, kBarlow140, kWhite, minute);
    for (int above : {68, 22}) c.rect(x + width + 7, baseline - above, 11, 11, kWhite);
    bar(c, 24, 138, 272, 272 * s.second / 60, kWhite, kLine);
    char text[64];
    snprintf(text, sizeof(text), "%s, %s", s.weekday, s.date);
    c.text(24, 152, 272, kBarlow22, kWhite, text);
    if (s.weather) {
      const Text rain = rainText(s.snow, s.rainMinutes);
      snprintf(text, sizeof(text), "%s  %s", (const char *)weatherTemperature(s, true), s.rainMinutes < 0 ? s.weatherText : rain.value);
      c.icon(weatherIcon(s), 24, 180, 20, kGrey);
      c.text(50, 181, 246, kBarlow17, kGrey, text);
    }
    if (s.banner) banner(c, *s.banner, kNavTop);
  }

  static void linkMark(Canvas &c, const UiState &s) {
    const char *text = s.linkText();
    const int width = Canvas::textWidth(kBarlow13, text);
    c.text(308 - width, 10, width, kBarlow13, s.link == Link::Live ? kGrey : kYellow, text);
    c.roundRect(308 - width - 11, 14, 6, 6, 3, s.link == Link::Live ? kWhite : kYellow);
  }

  static void strip(Canvas &c, const UiState &s) {
    if (s.offline()) {
      char text[48];
      snprintf(text, sizeof(text), "No data for %lu s", (unsigned long)s.offlineSeconds);
      c.rect(0, 0, 320, 31, kRed);
      c.icon(Icon::Warning, 12, 5, 20, kBlack);
      c.text(38, 7, 200, kBarlow17, kBlack, text);
      c.text(248, 7, 60, kBarlow17, kBlack, s.clock, Align::Right);
      return;
    }
    c.rect(0, 30, 320, 1, kLine);
    c.text(12, 7, 50, kBarlow17, kWhite, s.clock);
    linkMark(c, s);
    int x = 60;
    if (s.weather) {
      char text[64];
      const Text rain = rainText(s.snow, s.rainMinutes);
      snprintf(text, sizeof(text), "%s %s", (const char *)weatherTemperature(s, true), s.rainMinutes < 0 ? s.weatherText : rain.value);
      int width = Canvas::textWidth(kBarlow13, text);
      // An announcement is never cut.
      const int room = s.rainMinutes < 0 ? 112 : 120;
      if (width > room) width = room;
      c.text(x, 10, width, kBarlow13, kGrey, text);
      x += width + 14;
    }
    if (s.title[0]) c.text(x, 10, 250 - x, kBarlow13, kGrey, s.title);
  }

  // One of the two large readings: name and temperature, number, bar.
  static void half(Canvas &c, const UiState &s, int x, const char *name, float value, float temperature, bool warning) {
    const int y = 31, height = 114;
    const uint16_t strong = warning ? kBlack : s.offline() ? kGrey : kWhite, weak = warning ? kBlack : kGrey;
    if (warning) c.rect(x, y, 160, height, kRed);
    c.text(x + 12, y + 7, 84, kBarlow17, weak, name);
    if (!isnan(temperature)) c.text(x + 88, y + 7, 60, kBarlow17, strong, celsius(temperature), Align::Right);
    c.text(x + 10, y + 20, 136, kBarlow80, strong, number(value));
    if (!isnan(value)) c.text(x + 118, y + height - 38, 30, kBarlow22, weak, "%", Align::Right);
    bar(c, x + 12, y + height - 9, 136, s.fill(value, 136), strong, warning ? rgb(0xA83221) : kLine);
  }

  // The performance layout shows four of these.
  static void quarter(Canvas &c, const UiState &s, int x, int y, const char *name, float value, const char *detail, bool warning) {
    const uint16_t strong = warning ? kBlack : kWhite, weak = warning ? kBlack : kGrey;
    if (warning) c.rect(x, y, 160, 57, kRed);
    c.text(x + 12, y + 6, 70, kBarlow17, weak, name);
    c.text(x + 12, y + 27, 60, kBarlow13, strong, detail);
    c.text(x + 60, y + 3, 72, kBarlow44, strong, number(value), Align::Right);
    if (!isnan(value)) c.text(x + 134, y + 21, 14, kBarlow17, weak, "%", Align::Right);
    bar(c, x + 12, y + 47, 136, s.fill(value, 136), strong, warning ? rgb(0xA83221) : kLine);
  }

  static void bar(Canvas &c, int x, int y, int width, int fill, uint16_t color, uint16_t track) {
    c.rect(x + fill, y, width - fill, 4, track);
    c.rect(x, y, fill, 4, color);
  }

  // One of four small readings under them.
  static void cell(Canvas &c, const UiState &s, int column, const char *name, const char *value, const char *detail, bool warning = false) {
    const int x = 12 + column * 77;
    if (warning) c.rect(x - 7, 146, 77, 57, kRed);
    c.text(x, 150, 68, kBarlow13, warning ? kBlack : kGrey, name);
    c.text(x, 163, 68, kBarlow22, warning ? kBlack : s.offline() ? kGrey : kWhite, value);
    c.text(x, 187, 70, kBarlow13, warning ? kBlack : kGrey, detail);
  }

  static void home(Canvas &c, const UiState &s) {
    if (s.link == Link::Waiting) return waiting(c, s);
    char up[32], write[32];
    snprintf(up, sizeof(up), "up %s", (const char *)rate(s.up));
    snprintf(write, sizeof(write), "write %s", (const char *)rate(s.write));
    if (s.layout == Layout::Media && !s.offline()) {
      track(c, s, kCoverTop);
      c.rect(0, 145, 320, 1, kLine);
      cell(c, s, 0, s.cpuName(), percentText(s.cpu), celsius(s.cpuTemp), s.cpuAlert);
      cell(c, s, 1, s.gpuName(), percentText(s.gpu), celsius(s.gpuTemp), s.gpuFill());
      cell(c, s, 2, "VRAM", percentText(s.vram()), memoryPair(s.vramUsed, s.vramTotal));
      cell(c, s, 3, s.memoryName(), percentText(s.memory), memoryPair(s.memoryUsed, s.memoryTotal), s.memoryFill());
      return;
    }
    if (s.layout == Layout::Performance && !s.offline()) {
      quarter(c, s, 0, 31, s.cpuName(), s.cpu, celsius(s.cpuTemp), s.cpuAlert);
      quarter(c, s, 160, 31, s.gpuName(), s.gpu, celsius(s.gpuTemp), s.gpuFill());
      quarter(c, s, 0, 88, "VRAM", s.vram(), memorySize(s.vramUsed, s.vramTotal), false);
      quarter(c, s, 160, 88, s.memoryName(), s.memory, memorySize(s.memoryUsed, s.memoryTotal), s.memoryFill());
      c.rect(0, 88, 320, 1, kLine);
      cell(c, s, 0, "Download", rate(s.down), "per second");
      cell(c, s, 1, "Upload", rate(s.up), "per second");
      cell(c, s, 2, "Disk read", rate(s.read), "per second");
      cell(c, s, 3, "Disk write", rate(s.write), "per second");
    } else {
      half(c, s, 0, s.cpuName(), s.cpu, s.cpuTemp, s.cpuAlert);
      half(c, s, 160, s.gpuName(), s.gpu, s.gpuTemp, s.gpuFill());
      if (s.offline()) {
        c.text(12, 154, 296, kBarlow17, kWhite, "Check CYD Stats and the USB or Wi-Fi link");
        char text[80];
        snprintf(text, sizeof(text), "Last data from %s", s.sender);
        c.text(12, 178, 296, kBarlow16, kGrey, text);
      } else {
        cell(c, s, 0, "VRAM", percentText(s.vram()), memoryPair(s.vramUsed, s.vramTotal));
        cell(c, s, 1, s.memoryName(), percentText(s.memory), memoryPair(s.memoryUsed, s.memoryTotal), s.memoryFill());
        cell(c, s, 2, "Net", rate(s.down), up);
        cell(c, s, 3, "Disk", rate(s.read), write);
      }
    }
    strip(c, s);
    if (!s.cpuAlert && !s.gpuFill()) c.rect(160, 31, 1, 114, kLine);
    c.rect(0, 145, 320, 1, kLine);
  }

  static void waiting(Canvas &c, const UiState &s) {
    strip(c, s);
    c.text(12, 48, 296, kBarlow30, kWhite, "Waiting for the PC");
    c.text(12, 90, 296, kBarlow17, kWhite, "Start CydStats.exe on the PC");
    c.rect(0, 124, 320, 1, kLine);
    c.text(12, 137, 296, kBarlow16, kGrey, s.wifiText);
    c.text(12, 161, 296, kBarlow16, kGrey, s.usbText);
  }

  static void cover(Canvas &c, const UiState &s, int x, int y, bool halved) {
    const int size = halved ? 56 : 112;
    if (!s.cover || s.coverFade > 0) {
      c.rect(x, y, size, size, rgb(0x1C1C1C));
      c.icon(Icon::Media, x + size / 2 - 14, y + size / 2 - 14, 28, kGrey);
    }
    if (s.cover) c.image(x, y, s.cover, UiState::kCoverSize, halved, 0, 32 - (uint32_t)(32 * s.coverFade));
    if (!halved) return;
    const uint16_t frame = s.playing ? accent(s) : kLine;
    c.rect(x, y, size, 1, frame);
    c.rect(x, y + size - 1, size, 1, frame);
    c.rect(x, y, 1, size, frame);
    c.rect(x + size - 1, y, 1, size, frame);
  }

  static void progress(Canvas &c, const UiState &s, int x, int y, int width) {
    const int fill = s.progress(width);
    c.rect(x + fill, y, width - fill, 4, kLine);
    c.rect(x, y, fill, 4, accent(s));
  }

  // The upper part of Media, also used by the Media layout of Home and for songs without lyrics.
  static void track(Canvas &c, const UiState &s, int y) {
    cover(c, s, 12, y, false);
    c.text(136, y + 2, 110, kBarlow13, s.link == Link::Live ? kGrey : kYellow, s.mediaNote());
    c.text(250, y - 1, 58, kBarlow17, kWhite, s.clock, Align::Right);
    const int drop = (int)(12 * s.titleLag);
    const uint16_t bright = arriving(kWhite, kBlack, s.titleLag), dim = arriving(kGrey, kBlack, s.titleLag);
    if (c.touches(y + 14, 72)) {
      const WrappedText title(s.title[0] ? s.title : "Nothing playing", 172, kBarlow30, kBarlow22);
      // A long title in the large font would take two tall lines, so it always wraps in the small one.
      if (!title.second[0]) c.text(136, y + 25 + drop, 172, *title.font, bright, title.first);
      else {
        const WrappedText small(s.title, 172, kBarlow22, kBarlow22);
        c.text(136, y + 20 + drop, 172, kBarlow22, bright, small.first);
        c.text(136, y + 43 + drop, 172, kBarlow22, bright, small.second);
      }
    }
    c.text(136, y + 70 + drop, 172, kBarlow17, bright, s.title[0] ? s.artist : "Play something on the PC");
    c.text(136, y + 90 + drop, 172, kBarlow13, dim, s.album);
    progress(c, s, 12, y + kProgressDrop, 208);
    char times[52];
    snprintf(times, sizeof(times), "%s / %s", (const char *)timeText(s.position), (const char *)timeText(s.duration));
    c.text(228, y + kProgressDrop - 5, 80, kBarlow13, kGrey, times, Align::Right);
  }

  static void media(Canvas &c, const UiState &s) {
    track(c, s, kCoverTop);
    c.text(238, 100, 70, kBarlow16, accent(s), "Lyrics", Align::Right);
    for (int i = 0; i < 3; i++) {
      if (s.pressOf(i)) c.roundRect(31 + i * 107, 150, 44, 44, 22, mix(kBlack, rgb(0x6A6A6A), s.pressOf(i)));
    }
    c.icon(Icon::Previous, 39, 158, 28, kWhite);
    c.icon(s.playing ? Icon::Pause : Icon::Play, 146, 158, 28, kWhite);
    c.icon(Icon::Next, 253, 158, 28, kWhite);
  }

  // The upper part of the lyrics view.
  static void smallTrack(Canvas &c, const UiState &s) {
    cover(c, s, 12, 8, true);
    const int drop = (int)(10 * s.titleLag);
    c.text(78, 8 + drop, 230, kBarlow22, arriving(kWhite, kBlack, s.titleLag), s.title[0] ? s.title : "Nothing playing");
    c.text(78, 32 + drop, 230, kBarlow16, arriving(kGrey, kBlack, s.titleLag), s.title[0] ? s.artist : "Play something on the PC");
    progress(c, s, 78, 58, 150);
    char times[52];
    snprintf(times, sizeof(times), "%s / %s", (const char *)timeText(s.position), (const char *)timeText(s.duration));
    const bool isLive = s.link == Link::Live;
    c.text(232, 53, 76, kBarlow13, isLive ? kGrey : kYellow, isLive ? times : s.linkText(), Align::Right);
  }

  static void lyrics(Canvas &c, const UiState &s) {
    const bool large = s.stage == Stage::Cover;
    large ? track(c, s, s.bars ? kCoverTop : 40) : smallTrack(c, s);
    // Between the track and the bars. Drawn first, so that lines on their way out stay whole.
    drawDots(c, s, 160, s.bars ? 80 : 134, s.bars ? 12 : 18, accent(s), kLine, kBlack);
    const float lag = s.linesLag(), gone = s.linesGone();
    static const ScriptStyle style = {12, 296, 12, 296, Align::Left, kBarlow16, kBarlow16, kBarlow13, 66, 180, 18, 3, 0, 0, 34};
    if (!large && gone < 1 && LineGlide::possible(s)) {
      const GlideColors colors = {arriving(kGrey, kBlack, gone), arriving(accent(s), kBlack, gone), arriving(kWhite, kBlack, gone), arriving(kWhite, kBlack, gone)};
      if (c.touches(66, 114)) LineGlide(s, style, kBarlow30, kBarlow22, places).draw(c, colors);
    } else if (lag < 1 && !large && s.currentPicture && c.touches(66, 114)) {
      scriptLines(c, s, style, ScriptLayout(s, style), arriving(accent(s), kBlack, lag), arriving(kWhite, kBlack, lag), arriving(kGrey, kBlack, lag));
    } else if (lag < 1 && !large && c.touches(66, 114)) {
      const WrappedText line(s.currentLine, 296, s.lyricsMessage ? kBarlow22 : kBarlow30, kBarlow22);
      const LinePlaces at = places(line);
      const int previous = at.previous, next = at.next, tall = next - at.current - 4;
      const int current = at.current;
      const int lift = (int)(18 * s.lineLag), middle = current + (int)(34 * s.lineLag);
      const uint16_t dim = arriving(kGrey, kBlack, lag), lit = s.lyricsMessage ? kGrey : accent(s);
      if (lift) c.clip(previous - 6, 24);
      sideLine(c, 12, previous + lift, 296, kBarlow16, dim, s.previousLine, s.previousPicture);
      if (lift) c.clip(current - 2, tall + 2);
      sungText(c, s, 12, middle, 296, *line.font, line.first, 0, lit, kWhite, kBlack, lag);
      if (line.second[0]) sungText(c, s, 12, middle + at.second - current, 296, *line.font, line.second, line.second - s.currentLine, lit, kWhite, kBlack, lag);
      if (lift) c.clip(next - 4, 180 - next + 4);
      sideLine(c, 12, next + lift, 296, kBarlow16, dim, s.nextLine, s.nextPicture);
      c.unclip();
    }
    const int bottom = barsBottom(s), tallest = barsHeight(s);
    for (int i = 0; s.bars && i < 32; i++) {
      const int height = (s.spectrum[i] * tallest + 127) / 255;
      c.rect(12 + i * 298 / 32, bottom - height, 7, height, accent(s));
    }
  }

  // The three lyric lines stay close together, however tall the middle one is.
  static LinePlaces places(const WrappedText &line) {
    const int step = line.font->size, tall = line.second[0] ? 2 * step : step;
    const int previous = 124 - (tall + 40) / 2, current = previous + 20;
    return {previous, current, current + step + 1, current + tall + 4, 0, 0};
  }

  static uint16_t role(PluginColor color) {
    switch (color) {
      case PluginColor::Good: return kGreen;
      case PluginColor::Warning: return kYellow;
      case PluginColor::Danger: return kRed;
      case PluginColor::Muted: return kGrey;
      default: return kWhite;
    }
  }

  static void plugins(Canvas &c, const UiState &s) {
    if (!s.page) {
      c.text(12, 10, 200, kBarlow17, kWhite, "Plugins");
      c.rect(0, 34, 320, 1, kLine);
      c.text(12, 96, 296, kBarlow22, kGrey, s.pluginMessage, Align::Center);
      return;
    }
    const PluginPage &page = *s.page;
    char place[16];
    snprintf(place, sizeof(place), "%u of %u", page.position, page.count);
    c.text(12, 10, s.offline() ? 170 : 230, kBarlow17, kWhite, page.title);
    c.text(218, 12, 90, kBarlow13, s.offline() ? kYellow : kGrey, s.offline() ? "Offline" : place, Align::Right);
    c.rect(0, 34, 320, 1, kLine);
    const RowPlaces places(page, 38, 164, 54);
    for (int i = 0; i < page.rowCount; i++) {
      row(c, page.rows[i], places.y[i], places.height[i], page.rows[i].percent + s.rowLag[i], s);
      if (i + 1 < page.rowCount && places.height[i] >= 30 && page.rows[i].type == PluginRowType::Pair) c.rect(12, places.y[i] + places.height[i] - 1, 296, 1, kLine);
    }
  }

  static void row(Canvas &c, const PluginRow &row, int y, int height, float percent, const UiState &s) {
    if (!c.touches(y, height)) return;
    const uint16_t color = role(row.color);
    const bool large = height >= 40;
    int x = 12, width = 296;
    if (hasIcon(row.icon)) {
      const int size = large ? 20 : 14;
      c.icon(pluginIcon(row.icon), x, y + (height - size) / 2, size, color);
      x += size + 8;
      width -= size + 8;
    }
    const int middle = y + height / 2;
    switch (row.type) {
      case PluginRowType::Text: c.text(x, middle - 8, width, kBarlow16, color, row.text()); break;
      case PluginRowType::Number:
        c.text(x, middle - 8, width / 2, kBarlow16, kGrey, row.label());
        c.text(x + width / 2, middle - 15, width / 2, kBarlow30, color, row.value(), Align::Right);
        break;
      case PluginRowType::Progress:
        c.text(x, middle - 13, width - 50, kBarlow16, kWhite, row.label());
        c.text(x + width - 46, middle - 13, 46, kBarlow17, color, percentText(percent), Align::Right);
        bar(c, x, middle + 7, width, s.fill(percent, width), color, kLine);
        break;
      case PluginRowType::Pair: {
        const Font &value = kBarlow17;
        int right = Canvas::textWidth(value, row.value());
        if (right > width * 3 / 5) right = width * 3 / 5;
        c.text(x, middle - (large ? 11 : 8), width - right - 8, large ? kBarlow22 : kBarlow16, kWhite, row.label());
        c.text(x + width - right, middle - 8, right, value, color, row.value());
        break;
      }
      case PluginRowType::Chart: drawChart(c, row, x, y + 2, width, height - 4, color); break;
      case PluginRowType::Divider: c.rect(x, middle, width, 1, kLine); break;
    }
  }

  static void settings(Canvas &c, const UiState &s) {
    static const char *names[] = {"Display", "Alerts", "Device"};
    for (int i = 0; i < 3; i++) c.text(12 + i * 78, 9, 72, kBarlow17, mix(kGrey, kWhite, UiState::near(i, s.section, s.sectionLag)), names[i]);
    c.rect(12 + (int)((s.section + s.sectionLag) * 78), 31, Canvas::textWidth(kBarlow17, names[s.section]), 3, kWhite);
    c.text(250, 9, 58, kBarlow17, kGrey, s.clock, Align::Right);
    c.rect(0, 34, 320, 1, kLine);
    if (!s.settingCount) return;
    const int height = settingHeight(s.settingCount);
    for (int i = 0; i < s.settingCount; i++) {
      const Setting &setting = s.settings[i];
      const int y = kSettingsTop + i * height, text = y + height / 2 - 8;
      const bool info = setting.kind == SettingKind::Info, off = setting.kind == SettingKind::Toggle && !setting.on;
      c.text(12, text, 130, kBarlow16, info ? kGrey : kWhite, setting.label);
      c.text(130, text, 178, kBarlow17, info || off ? kGrey : kWhite, setting.value, Align::Right);
      if (i + 1 < s.settingCount) c.rect(12, y + height - 1, 296, 1, kLine);
    }
  }
};
