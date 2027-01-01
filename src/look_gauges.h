#pragma once

#include "ui_state.h"

// Dark green instrument panel: ring gauges, rounded cards, icon tabs.
class GaugesLook {
 public:
  static constexpr int kNavTop = 204, kSettingsTop = 40;

  static void draw(Canvas &c, const UiState &s) {
    c.rect(0, 0, 320, 240, kGround);
    if (s.lockClock) return lockClock(c, s);
    if (s.screen == Screen::Home) home(c, s);
    else if (s.screen == Screen::Plugins) plugins(c, s);
    else if (s.screen == Screen::Media) s.lyricsView ? lyrics(c, s) : media(c, s);
    else settings(c, s);
    if (!s.banner || s.bannerLag > 0) nav(c, s);
    if (const PluginAlert *alert = s.banner ? s.banner : s.leavingBanner) banner(c, *alert, 203 + (int)(37 * s.bannerLag));
  }

  static int settingHeight(int count) { return 160 / count; }
  // The spectrum of the lyrics view: where it stands and how tall a bar can get.
  static int barsBottom(const UiState &) { return 202; }
  static int barsHeight(const UiState &s) { return s.barsWithin(barsBottom(s) - kBarsTop, s.stageSize(30, 106, 202 - kBarsTop)); }

 private:
  static constexpr uint16_t kGround = rgb(0x0F2421), kCard = rgb(0x1B3A35), kTrack = rgb(0x2A514A);
  static constexpr uint16_t kCream = rgb(0xFBF3DF), kMuted = rgb(0xA9C4BB), kMint = rgb(0x7FE3B4), kApricot = rgb(0xFFB37A);
  static constexpr uint16_t kCoral = rgb(0xFF8F7F), kAlarm = rgb(0x4A2622), kAlarmTrack = rgb(0x70403A);
  // From the top of the large cover to the progress bar, and where bars below both may begin.
  static constexpr int kCoverTop = 6, kProgressDrop = 118, kBarsTop = kCoverTop + kProgressDrop + 12;

  static uint16_t accent(const UiState &s) { return s.accent ? s.accent : kApricot; }

  static void nav(Canvas &c, const UiState &s) {
    static const Icon icons[] = {Icon::Home, Icon::Plugins, Icon::Media, Icon::Settings};
    c.roundRect((int)(((int)s.screen + s.screenLag) * 80) + 8, 208, 64, 28, 14, kCream);
    for (int i = 0; i < 4; i++) c.icon(icons[i], i * 80 + 30, 212, 20, mix(kMuted, kGround, UiState::near(i, (int)s.screen, s.screenLag)));
  }

  static void banner(Canvas &c, const PluginAlert &alert, int y) {
    const uint16_t fill = alert.level == PluginAlertLevel::Finished ? kMint : alert.level == PluginAlertLevel::Slow ? kApricot
                        : alert.level == PluginAlertLevel::NeedsYou ? kCoral : kMuted;
    c.roundRect(4, y, 312, 35, 14, fill);
    c.icon(alertIcon(alert.level), 14, y + 7, 20, kGround);
    c.text(42, alert.detail[0] ? y + 3 : y + 10, 264, kRubik15, kGround, alert.title);
    if (alert.detail[0]) c.text(42, y + 19, 264, kRubik13, kGround, alert.detail);
  }

  // Covers the whole screen while the PC is locked. The ring fills up within a minute.
  static void lockClock(Canvas &c, const UiState &s) {
    const int cy = s.banner ? 100 : 120, radius = s.banner ? 96 : 112;
    c.arc(160, cy, radius, 9, 270, 360, kTrack);
    c.arc(160, cy, radius, 9, 270, 6 * s.second, kMint);
    if (s.weather) {
      const Text degrees = weatherTemperature(s, true);
      const int width = Canvas::textWidth(kRubik17, degrees), x = 160 - (width + 26) / 2;
      c.icon(weatherIcon(s), x, cy - 66, 20, kApricot);
      c.text(x + 26, cy - 65, width, kRubik17, kCream, degrees);
      // Between the temperature and the time.
      if (s.rainMinutes >= 0) c.text(80, cy - 42, 160, kRubik13, kApricot, rainText(s.snow, s.rainMinutes), Align::Center);
    }
    const Text hour = hourText(s), minute = minuteText(s);
    const int baseline = cy + 20, gap = 14, width = Canvas::textWidth(kRubik58, hour);
    const int x = (320 - 2 * width - gap) / 2, y = baseline - kRubik58.baseline;
    c.text(x, y, width, kRubik58, kCream, hour);
    c.text(x + width + gap, y, width, kRubik58, kCream, minute);
    for (int above : {31, 11}) c.roundRect(157, baseline - above, 6, 6, 3, kCream);
    c.text(80, cy + 34, 160, kRubik17, kCream, s.weekday, Align::Center);
    c.text(90, cy + 56, 140, kRubik15, kMuted, s.date, Align::Center);
    if (s.banner) banner(c, *s.banner, 203);
  }

  static void head(Canvas &c, const UiState &s) {
    c.text(12, 7, 60, kRubik17, kCream, s.clock);
    if (s.weather) {
      const Text degrees = weatherTemperature(s, true);
      // An announcement moves the weather to the left to make room.
      const bool rain = s.rainMinutes >= 0;
      const int x = rain ? 72 : 112;
      c.icon(weatherIcon(s), x, 6, 20, rain ? kApricot : kMuted);
      c.text(x + 24, 9, 70, kRubik13, kMuted, degrees);
      if (rain) c.text(162, 9, 100, kRubik13, kApricot, rainText(s.snow, s.rainMinutes));
    }
    c.text(230, 9, 78, kRubik13, s.link == Link::Live ? kMint : kCoral, s.linkText(), Align::Right);
  }

  // A gauge open at the bottom. The name sits in the opening.
  static void gauge(Canvas &c, const UiState &s, int cx, int cy, int radius, const char *name, float value, const char *detail, uint16_t color, bool warning) {
    const bool small = radius < 30, medium = !small && radius < 44;
    const int thickness = small ? 6 : 10;
    if (warning && !small) c.roundRect(cx - radius - 8, cy - radius - 8, 2 * radius + 16, 2 * radius + 17, 14, kAlarm);
    if (warning) color = kCoral;
    if (s.offline()) color = kMuted;
    c.arc(cx, cy, radius, thickness, 135, 270, warning ? kAlarmTrack : kTrack);
    c.arc(cx, cy, radius, thickness, 135, s.fill(value, 270), color);
    const uint16_t ink = s.offline() ? kMuted : kCream;
    if (small) {
      c.text(cx - 30, cy - 9, 60, kRubik15, ink, number(value), Align::Center);
      c.text(cx - 42, cy + radius, 84, kRubik13, color, name, Align::Center);
      return;
    }
    c.text(cx - 40, cy - (medium ? 15 : 22), 80, medium ? kRubik21 : kRubik34, ink, number(value), Align::Center);
    c.text(cx - 40, cy + (medium ? 8 : 15), 80, kRubik13, warning ? kCream : kMuted, detail, Align::Center);
    c.text(cx - 44, cy + radius - (medium ? 6 : 11), 88, kRubik15, color, name, Align::Center);
  }

  static void netCard(Canvas &c, const UiState &s, int x, int y, int width) {
    c.roundRect(x, y, width, 52, 12, kCard);
    c.icon(Icon::Down, x + 9, y + 9, 14, kMint);
    c.text(x + 27, y + 8, 50, kRubik15, kCream, rate(s.down));
    c.icon(Icon::Up, x + 78, y + 9, 14, kApricot);
    c.text(x + 95, y + 8, width - 98, kRubik15, kCream, rate(s.up));
    char text[52];
    snprintf(text, sizeof(text), "%s / %s", (const char *)rate(s.read), (const char *)rate(s.write));
    c.text(x + 10, y + 31, 34, kRubik13, kMuted, "Disk");
    c.text(x + 44, y + 31, width - 48, kRubik13, kCream, text);
  }

  static void trackCard(Canvas &c, const UiState &s, int x, int y, int width) {
    c.roundRect(x, y, width, 52, 12, kCard);
    c.text(x + 10, y + 6, width - 20, kRubik15, kCream, s.title[0] ? s.title : "Nothing playing");
    c.text(x + 10, y + 25, width - 20, kRubik13, kMuted, s.title[0] ? s.artist : "Play something");
    c.roundRect(x + 10, y + 43, width - 20, 4, 2, kTrack);
    c.rect(x + 10, y + 43, s.progress(width - 20), 4, kApricot);
  }

  static void rateCard(Canvas &c, int x, const char *name, Icon first, const char *one, Icon second, const char *two) {
    c.roundRect(x, 142, 149, 56, 12, kCard);
    c.text(x + 12, 148, 120, kRubik13, kMuted, name);
    c.icon(first, x + 10, 173, 14, kMint);
    c.text(x + 27, 172, 48, kRubik15, kCream, one);
    c.icon(second, x + 77, 173, 14, kApricot);
    c.text(x + 94, 172, 52, kRubik15, kCream, two);
  }

  static void home(Canvas &c, const UiState &s) {
    if (s.link == Link::Waiting) {
      head(c, s);
      c.roundRect(8, 34, 304, 80, 14, kCard);
      c.text(22, 47, 276, kRubik21, kCream, "Waiting for the PC");
      c.text(22, 80, 276, kRubik15, kApricot, "Start CydStats.exe on the PC");
      c.roundRect(8, 122, 304, 74, 14, kCard);
      c.text(22, 138, 276, kRubik15, kCream, s.wifiText);
      c.text(22, 164, 276, kRubik15, kCream, s.usbText);
      return;
    }
    if (s.layout == Layout::Media && !s.offline()) {
      track(c, s, 8, 172);
      progress(c, s, 126);
      gauge(c, s, 44, 158, 20, s.cpuName(), s.cpu, "", kMint, s.cpuAlert);
      gauge(c, s, 121, 158, 20, s.gpuName(), s.gpu, "", kApricot, s.gpuFill());
      gauge(c, s, 198, 158, 20, "VRAM", s.vram(), "", kApricot, false);
      gauge(c, s, 275, 158, 20, s.memoryName(), s.memory, "", kMint, s.memoryFill());
      return;
    }
    head(c, s);
    if (s.layout == Layout::Performance && !s.offline()) {
      gauge(c, s, 40, 78, 32, s.cpuName(), s.cpu, celsius(s.cpuTemp), kMint, s.cpuAlert);
      gauge(c, s, 120, 78, 32, s.gpuName(), s.gpu, celsius(s.gpuTemp), kApricot, s.gpuFill());
      gauge(c, s, 200, 78, 32, "VRAM", s.vram(), memorySize(s.vramUsed, s.vramTotal), kApricot, false);
      gauge(c, s, 280, 78, 32, s.memoryName(), s.memory, memorySize(s.memoryUsed, s.memoryTotal), kMint, s.memoryFill());
      rateCard(c, 8, "Network", Icon::Down, rate(s.down), Icon::Up, rate(s.up));
      rateCard(c, 163, "Disk read and write", Icon::Up, rate(s.read), Icon::Down, rate(s.write));
      return;
    }
    gauge(c, s, 62, 84, 48, s.cpuName(), s.cpu, celsius(s.cpuTemp), kMint, s.cpuAlert);
    gauge(c, s, 178, 84, 48, s.gpuName(), s.gpu, celsius(s.gpuTemp), kApricot, s.gpuFill());
    gauge(c, s, 276, 50, 20, "VRAM", s.vram(), "", kApricot, false);
    gauge(c, s, 276, 109, 20, s.memoryName(), s.memory, "", kMint, s.memoryFill());
    if (s.offline()) {
      char text[80];
      snprintf(text, sizeof(text), "No data for %lu s", (unsigned long)s.offlineSeconds);
      c.roundRect(8, 146, 304, 52, 12, kCoral);
      c.icon(Icon::Warning, 18, 162, 20, kGround);
      c.text(48, 153, 256, kRubik17, kGround, text);
      c.text(48, 176, 256, kRubik13, kGround, "Check CYD Stats and the USB or Wi-Fi link");
      return;
    }
    netCard(c, s, 8, 146, 150);
    trackCard(c, s, 166, 146, 146);
  }

  static void cover(Canvas &c, const UiState &s, int x, int y, bool halved, int radius) {
    const int size = halved ? 56 : 112;
    if (!s.cover || s.coverFade > 0) {
      c.roundRect(x, y, size, size, radius, kCard);
      c.icon(Icon::Media, x + size / 2 - 14, y + size / 2 - 14, 28, kMuted);
    }
    if (s.cover) c.image(x, y, s.cover, UiState::kCoverSize, halved, radius, 32 - (uint32_t)(32 * s.coverFade));
  }

  // A current line stands in the middle of the card, its neighbours outside it.
  static LinePlaces places(const WrappedText &line) {
    const int step = line.font->size + 3, middle = 115;
    const bool two = line.second[0];
    return {67, two ? middle + 1 - step : middle - line.font->size / 2, middle + 2, 151, 85, 60};
  }

  static void track(Canvas &c, const UiState &s, int y, int albumWidth) {
    cover(c, s, 12, y, false, 12);
    c.text(136, y + 2, 108, kRubik13, s.link == Link::Live ? kMuted : kCoral, s.mediaNote());
    c.text(248, y, 60, kRubik17, kCream, s.clock, Align::Right);
    const int drop = (int)(12 * s.titleLag);
    const uint16_t bright = arriving(kCream, kGround, s.titleLag), dim = arriving(kMuted, kGround, s.titleLag);
    if (c.touches(y + 16, 64)) {
      const WrappedText title(s.title[0] ? s.title : "Nothing playing", 172, kRubik21, kRubik17);
      const int step = title.font->size + 1;
      c.text(136, (title.second[0] ? y + 22 : y + 28) + drop, 172, *title.font, bright, title.first);
      if (title.second[0]) c.text(136, y + 22 + step + drop, 172, *title.font, bright, title.second);
    }
    c.text(136, y + 68 + drop, 172, kRubik15, bright, s.title[0] ? s.artist : "Play something");
    c.text(136, y + 88 + drop, albumWidth, kRubik13, dim, s.album);
  }

  static void progress(Canvas &c, const UiState &s, int y) {
    c.roundRect(12, y, 296, 5, 2, kTrack);
    c.rect(12, y, s.progress(296), 5, accent(s));
  }

  static void media(Canvas &c, const UiState &s) {
    track(c, s, 12, 92);
    c.roundRect(236, 100, 72, 24, 12, kCard);
    c.text(236, 105, 72, kRubik13, kCream, "Lyrics", Align::Center);
    c.text(4, 159, 58, kRubik15, kCream, timeText(s.position), Align::Center);
    c.roundRect(66, 144, 44, 44, 22, mix(kCard, kMuted, s.pressOf(0)));
    c.icon(Icon::Previous, 78, 156, 20, kCream);
    c.arc(160, 166, 31, 6, -90, 360, kTrack);
    c.arc(160, 166, 31, 6, -90, s.part() * 360, accent(s));
    c.roundRect(135, 141, 50, 50, 25, mix(accent(s), rgb(0xFFFFFF), s.pressOf(1)));
    c.icon(s.playing ? Icon::Pause : Icon::Play, 150, 156, 20, kGround);
    c.roundRect(210, 144, 44, 44, 22, mix(kCard, kMuted, s.pressOf(2)));
    c.icon(Icon::Next, 222, 156, 20, kCream);
    c.text(258, 159, 58, kRubik15, kMuted, timeText(s.duration), Align::Center);
  }

  // The upper part of the lyrics view.
  static void smallTrack(Canvas &c, const UiState &s) {
    cover(c, s, 12, 6, true, 8);
    const int drop = (int)(10 * s.titleLag);
    c.text(78, 13 + drop, 142, kRubik17, arriving(kCream, kGround, s.titleLag), s.title[0] ? s.title : "Nothing playing");
    c.text(78, 37 + drop, 122, kRubik13, arriving(kMuted, kGround, s.titleLag), s.title[0] ? s.artist : "Play something");
    c.arc(288, 34, 17, 5, -90, 360, kTrack);
    c.arc(288, 34, 17, 5, -90, s.part() * 360, accent(s));
    if (s.link == Link::Live) c.text(224, 28, 40, kRubik13, kMuted, timeText(s.position), Align::Right);
    else c.text(204, 28, 60, kRubik13, kCoral, s.linkText(), Align::Right);
  }

  static void lines(Canvas &c, const UiState &s) {
    const float lag = s.linesLag();
    const uint16_t card = arriving(kCard, kGround, s.linesGone()), dim = arriving(kMuted, kGround, lag);
    static const ScriptStyle style = {18, 284, 12, 296, Align::Center, kRubik13, kRubik13, kRubik13, 62, 172, 17, 1, 4, 5, 36};
    if (LineGlide::possible(s)) {
      if (!c.touches(62, 110)) return;
      const LineGlide glide(s, style, kRubik21, kRubik17, places);
      const float gone = s.linesGone();
      c.roundRect(8, glide.card(), 304, glide.cardHeight(), 14, card);
      const GlideColors colors = {arriving(kMuted, card, gone), arriving(accent(s), card, gone), arriving(kCream, card, gone), arriving(kCream, card, gone)};
      glide.draw(c, colors);
      return;
    }
    if (s.currentPicture) {
      if (!c.touches(62, 110)) return;
      const ScriptLayout at(s, style);
      c.roundRect(8, at.card, 304, at.cardHeight, 14, card);
      scriptLines(c, s, style, at, arriving(accent(s), card, lag), arriving(kCream, card, lag), dim);
      return;
    }
    c.clip(63, 22);
    sideLine(c, 12, 67 + (int)(18 * s.lineLag), 296, kRubik13, dim, s.previousLine, s.previousPicture, Align::Center);
    c.unclip();
    c.roundRect(8, 85, 304, 60, 14, card);
    c.clip(85, 60);
    if (c.touches(85, 60)) {
      const WrappedText line(s.currentLine, 284, s.lyricsMessage ? kRubik17 : kRubik21, kRubik17);
      const uint16_t lit = s.lyricsMessage ? kMuted : accent(s);
      const LinePlaces at = places(line);
      const int lift = (int)(36 * s.lineLag), y = at.current + lift;
      if (line.second[0]) {
        sungText(c, s, 18, y, 284, *line.font, line.first, 0, lit, kCream, card, lag, Align::Center);
        sungText(c, s, 18, at.second + lift, 284, *line.font, line.second, line.second - s.currentLine, lit, kCream, card, lag, Align::Center);
      } else sungText(c, s, 18, y, 284, *line.font, line.first, 0, lit, kCream, card, lag, Align::Center);
    }
    c.clip(145, 27);
    sideLine(c, 12, 151 + (int)(18 * s.lineLag), 296, kRubik13, dim, s.nextLine, s.nextPicture, Align::Center);
    c.unclip();
  }

  static void lyrics(Canvas &c, const UiState &s) {
    const bool large = s.stage == Stage::Cover;
    if (large) {
      const int y = s.bars ? kCoverTop : 40;
      track(c, s, y, 116);
      c.text(256, y + 88, 52, kRubik13, kMuted, timeText(s.position), Align::Right);
      progress(c, s, y + kProgressDrop);
    } else {
      smallTrack(c, s);
      // Between the track and the bars. Drawn first, so that lines on their way out stay whole.
      drawDots(c, s, 160, s.bars ? 78 : 134, s.bars ? 12 : 18, accent(s), kTrack, kGround);
      if (s.linesGone() < 1) lines(c, s);
    }
    const int bottom = barsBottom(s), tallest = barsHeight(s);
    for (int i = 0; s.bars && i < 16; i++) {
      const int level = s.spectrum[2 * i] > s.spectrum[2 * i + 1] ? s.spectrum[2 * i] : s.spectrum[2 * i + 1];
      const int height = (level * tallest + 127) / 255;
      c.roundRect(15 + i * 37 / 2, bottom - height, 12, height, 4, accent(s));
    }
  }

  static uint16_t role(PluginColor color) {
    switch (color) {
      case PluginColor::Good: return kMint;
      case PluginColor::Warning: return kApricot;
      case PluginColor::Danger: return kCoral;
      case PluginColor::Muted: return kMuted;
      default: return kCream;
    }
  }

  static void plugins(Canvas &c, const UiState &s) {
    if (!s.page) {
      c.text(12, 9, 200, kRubik17, kCream, "Plugins");
      c.roundRect(8, 80, 304, 60, 14, kCard);
      c.text(20, 101, 280, kRubik17, kMuted, s.pluginMessage, Align::Center);
      return;
    }
    const PluginPage &page = *s.page;
    char place[16];
    snprintf(place, sizeof(place), "%u / %u", page.position, page.count);
    c.text(12, 7, 220, kRubik17, kCream, page.title);
    c.text(238, 9, 70, kRubik13, s.offline() ? kCoral : kMuted, s.offline() ? "Offline" : place, Align::Right);
    if (!page.rowCount) return;
    const RowPlaces places(page, 36, 164, 54);
    // Rows with room get a card each, crowded pages share one.
    bool cards = true;
    for (int i = 0; i < page.rowCount; i++) cards &= places.height[i] >= 40;
    if (!cards) c.roundRect(8, 30, 304, places.y[page.rowCount - 1] + places.height[page.rowCount - 1] - 26, 12, kCard);
    for (int i = 0; i < page.rowCount; i++) {
      if (cards) c.roundRect(8, places.y[i] - 4, 304, places.height[i] - 5, 14, kCard);
      const float percent = page.rows[i].percent + s.rowLag[i];
      cards ? card(c, page.rows[i], places.y[i] - 4, places.height[i] - 5, percent, s) : row(c, page.rows[i], places.y[i], places.height[i], percent, s);
    }
  }

  static void card(Canvas &c, const PluginRow &item, int y, int height, float percent, const UiState &s) {
    if (item.type != PluginRowType::Pair || !hasIcon(item.icon)) return row(c, item, y, height, percent, s);
    if (!c.touches(y, height)) return;
    const uint16_t color = role(item.color);
    c.roundRect(17, y + height / 2 - 16, 32, 32, 16, color);
    c.icon(pluginIcon(item.icon), 23, y + height / 2 - 10, 20, kGround);
    c.text(60, y + height / 2 - 18, 240, kRubik17, kCream, item.label());
    c.text(60, y + height / 2 + 4, 240, kRubik13, color, item.value());
  }

  static void row(Canvas &c, const PluginRow &row, int y, int height, float percent, const UiState &s) {
    if (!c.touches(y, height)) return;
    const uint16_t color = role(row.color);
    int x = 20, width = 280;
    if (hasIcon(row.icon)) {
      c.icon(pluginIcon(row.icon), x, y + height / 2 - 7, 14, color);
      x += 22;
      width -= 22;
    }
    const int middle = y + height / 2;
    switch (row.type) {
      case PluginRowType::Text: c.text(x, middle - 8, width, kRubik15, color, row.text()); break;
      case PluginRowType::Number:
        c.text(x, middle - 7, width / 2, kRubik13, kMuted, row.label());
        c.text(x + width / 2, middle - 11, width / 2, kRubik21, color, row.value(), Align::Right);
        break;
      case PluginRowType::Progress: {
        const int fill = (int)s.fill(percent, width);
        c.text(x, middle - 13, width - 50, kRubik13, kCream, row.label());
        c.text(x + width - 48, middle - 13, 48, kRubik13, color, percentText(percent), Align::Right);
        c.roundRect(x, middle + 5, width, 6, 3, kTrack);
        if (fill > 5) c.roundRect(x, middle + 5, fill, 6, 3, color);
        else c.rect(x, middle + 5, fill, 6, color);
        break;
      }
      case PluginRowType::Pair: {
        int right = Canvas::textWidth(kRubik15, row.value());
        if (right > width * 3 / 5) right = width * 3 / 5;
        c.text(x, middle - 8, width - right - 8, kRubik15, kCream, row.label());
        c.text(x + width - right, middle - 8, right, kRubik15, color, row.value());
        break;
      }
      case PluginRowType::Chart: drawChart(c, row, x, y + 2, width, height - 4, color); break;
      case PluginRowType::Divider: c.rect(x, middle, width, 1, kTrack); break;
    }
  }

  static void settings(Canvas &c, const UiState &s) {
    static const char *names[] = {"Display", "Alerts", "Device"};
    c.roundRect(8, 5, 304, 28, 14, kCard);
    c.roundRect(8 + (int)((s.section + s.sectionLag) * 101), 5, 102, 28, 14, kCream);
    for (int i = 0; i < 3; i++) c.text(8 + i * 101, 11, 102, kRubik15, mix(kMuted, kGround, UiState::near(i, s.section, s.sectionLag)), names[i], Align::Center);
    c.roundRect(8, kSettingsTop, 304, 160, 14, kCard);
    if (!s.settingCount) return;
    const int height = settingHeight(s.settingCount);
    for (int i = 0; i < s.settingCount; i++) {
      const Setting &setting = s.settings[i];
      const int y = kSettingsTop + i * height, middle = y + height / 2;
      const bool info = setting.kind == SettingKind::Info;
      c.text(20, middle - 8, 150, kRubik15, info ? kMuted : kCream, setting.label);
      if (setting.kind == SettingKind::Toggle) {
        const float on = setting.on ? 1 - setting.lag : setting.lag;
        c.roundRect(262, middle - 10, 38, 20, 10, mix(kTrack, kMint, (uint32_t)(32 * on)));
        c.roundRect(264 + (int)(18 * on), middle - 8, 16, 16, 8, mix(kMuted, kGround, (uint32_t)(32 * on)));
      } else {
        const int left = 20 + Canvas::textWidth(kRubik15, setting.label) + 8;
        c.text(left, middle - (info ? 7 : 8), 300 - left, info ? kRubik13 : kRubik15, info ? kCream : kApricot, setting.value, Align::Right);
      }
      if (i + 1 < s.settingCount) c.rect(20, y + height - 1, 280, 1, kTrack);
    }
  }
};
