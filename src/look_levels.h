#pragma once

#include <stdlib.h>

#include "ui_state.h"

// Bright screen: readings fill columns like tanks, the tabs stand on the left edge.
class LevelsLook {
 public:
  static constexpr int kRail = 48, kTabTop = 30, kTabHeight = 46, kSettingsTop = 38;
  static constexpr int kClockBanner = 176;  // Where the tanks of the clock end.

  static void draw(Canvas &c, const UiState &s) {
    if (s.lockClock) return lockClock(c, s);
    c.rect(kRail, 0, 320 - kRail, 240, kPaper);
    if (s.screen == Screen::Home) home(c, s);
    else if (s.screen == Screen::Plugins) plugins(c, s);
    else if (s.screen == Screen::Media) s.lyricsView ? lyrics(c, s) : media(c, s);
    else settings(c, s);
    if (const PluginAlert *alert = s.banner ? s.banner : s.leavingBanner) banner(c, *alert, bannerTop(s), kRail, (int)((240 - bannerTop(s)) * s.bannerLag));
    rail(c, s);
  }

  static int bannerTop(const UiState &s) { return s.screen == Screen::Home && s.layout == Layout::Balanced ? 172 : 192; }
  static int settingHeight(const UiState &s) { return ((s.banner ? bannerTop(s) : 240) - kSettingsTop) / s.settingCount; }
  // The spectrum of the lyrics view: where it stands and how tall a bar can get.
  static int barsBottom(const UiState &s) { return s.banner ? 192 : 240; }
  static int barsHeight(const UiState &s) {
    return s.barsWithin(barsBottom(s) - kBarsTop, s.banner ? s.stageSize(20, 94, 192 - kBarsTop) : s.stageSize(66, 142, 240 - kBarsTop));
  }

  // Words that are not sung yet: a paler ink, at least 3:1 on every cover colour.
  static uint16_t waiting(uint16_t ground) { return mix(kInk, ground, 13); }

 private:
  static constexpr uint16_t kInk = rgb(0x14161B), kPaper = rgb(0xFFFDF7), kStone = rgb(0xECE8DC), kLine = rgb(0xCFCABB);
  static constexpr uint16_t kGrey = rgb(0x565A66), kWhite = rgb(0xFFFFFF), kYellow = rgb(0xFFD84A), kRed = rgb(0xD9230F);
  static constexpr uint16_t kBlue = rgb(0x6EA8FF), kBlueTrack = rgb(0xD9E7FF), kOrange = rgb(0xFF9F55), kOrangeTrack = rgb(0xFFE4CD);
  // From the top of the large cover to the progress bar, and where bars below both may begin.
  static constexpr int kCoverTop = 8, kProgressDrop = 116, kBarsTop = kCoverTop + kProgressDrop + 10;

  static uint16_t ground(const UiState &s) { return s.accent ? s.accent : rgb(0xFFC64F); }

  static void rail(Canvas &c, const UiState &s) {
    static const Icon icons[] = {Icon::Home, Icon::Plugins, Icon::Media, Icon::Settings};
    c.rect(0, 0, kRail, 240, kInk);
    c.text(0, 8, kRail, kArchivo15, kWhite, s.clock, Align::Center);
    c.rect(0, kTabTop + (int)(((int)s.screen + s.screenLag) * kTabHeight), kRail, kTabHeight, kYellow);
    for (int i = 0; i < 4; i++) c.icon(icons[i], 14, kTabTop + i * kTabHeight + 13, 20, mix(rgb(0xB9BCC6), kInk, UiState::near(i, (int)s.screen, s.screenLag)));
    if (s.link != Link::Live) c.rect(0, 216, kRail, 24, kRed);
    c.text(0, 222, kRail, kArchivo13, kWhite, s.link == Link::Waiting ? "Wait" : s.linkText(), Align::Center);
  }

  // Covers the whole screen while the PC is locked: a tank for the hour of the day and one for the minute of the hour.
  static void lockClock(Canvas &c, const UiState &s) {
    tank(c, 0, "Hour", hourText(s), 24, kBlue, kBlueTrack);
    tank(c, 160, "Minute", minuteText(s), 60, kOrange, kOrangeTrack);
    if (s.banner) return banner(c, *s.banner, kClockBanner, 0, 0);
    c.rect(0, kClockBanner, 320, 240 - kClockBanner, kPaper);
    c.text(12, kClockBanner + 10, 196, kArchivo22, kInk, s.weekday);
    c.text(12, kClockBanner + 38, 196, kArchivo15, kGrey, s.date);
    if (!s.weather) return;
    const Text degrees = weatherTemperature(s, false);
    const int width = Canvas::textWidth(kArchivo22, degrees), x = width > 64 ? 312 - width : 248;
    c.icon(weatherIcon(s), x - 32, kClockBanner + 18, 28, kInk);
    c.text(x, kClockBanner + 20, width, kArchivo22, kInk, degrees);
    if (s.rainMinutes >= 0) c.text(172, kClockBanner + 47, 140, kArchivo13, kInk, rainText(s.snow, s.rainMinutes), Align::Right);
  }

  static void tank(Canvas &c, int x, const char *name, const char *digits, int full, uint16_t fill, uint16_t track) {
    const int level = kClockBanner * atoi(digits) / full, width = Canvas::textWidth(kArchivo100, digits);
    c.rect(x, 0, 160, kClockBanner - level, track);
    c.rect(x, kClockBanner - level, 160, level, fill);
    c.text(x + 12, 10, 136, kArchivo15, kInk, name);
    c.text(x + (160 - width) / 2, kClockBanner - 14 - kArchivo100.baseline, width, kArchivo100, kInk, digits);
  }

  static void banner(Canvas &c, const PluginAlert &alert, int y, int left, int hidden) {
    const uint16_t mark = alert.level == PluginAlertLevel::Finished ? rgb(0x5ED6AC) : alert.level == PluginAlertLevel::Slow ? kOrange
                        : alert.level == PluginAlertLevel::NeedsYou ? kYellow : kBlue;
    const int height = 240 - y, middle = y + height / 2 + hidden;
    const bool tall = height > 60;
    const int x = left + 52, width = 312 - x;
    c.rect(left, y + hidden, 320 - left, height, kInk);
    c.icon(alertIcon(alert.level), left + 12, middle - 14, 28, mark);
    const Font &title = tall ? kArchivo22 : kArchivo15;
    if (!alert.detail[0]) return c.text(x, middle - title.size / 2, width, title, kWhite, alert.title);
    c.text(x, middle - (tall ? 24 : 18), width, title, kWhite, alert.title);
    c.text(x, middle + (tall ? 7 : 4), width, kArchivo13, kWhite, alert.detail);
  }

  static void column(Canvas &c, const UiState &s, int index, int top, int bottom, const char *name, float value, const char *detail, bool warning) {
    static const uint16_t fills[] = {kBlue, kOrange, rgb(0xC9A1FF), rgb(0x5ED6AC)};
    static const uint16_t tracks[] = {kBlueTrack, kOrangeTrack, rgb(0xEFE3FF), rgb(0xD3F4E7)};
    const int x = kRail + index * 68, height = bottom - top, level = (int)s.fill(value, height);
    const uint16_t fill = s.offline() ? rgb(0xC4C1B8) : warning ? kRed : fills[index];
    // White text must stay on red, so a warning fills the whole column.
    c.rect(x, top, 68, height - level, s.offline() ? kStone : warning ? rgb(0xB01A0A) : tracks[index]);
    c.rect(x, bottom - level, 68, level, fill);
    const uint16_t ink = warning && !s.offline() ? kWhite : kInk;
    c.text(x + 8, top + 8, 59, kArchivo13, ink, name);
    const Text shown = number(value);
    if (height < 80) return c.text(x + 7, bottom - 31, 60, kArchivo26, ink, shown);
    const bool narrow = Canvas::textWidth(kArchivo36, shown) > 58;
    c.text(x + 7, bottom - (narrow ? 53 : 60), 60, narrow ? kArchivo26 : kArchivo36, ink, shown);
    c.text(x + 8, bottom - 21, 58, kArchivo13, ink, detail);
  }

  static void columns(Canvas &c, const UiState &s, int top, int bottom) {
    if (!c.touches(top, bottom - top)) return;
    column(c, s, 0, top, bottom, s.cpuName(), s.cpu, celsius(s.cpuTemp), s.cpuAlert);
    column(c, s, 1, top, bottom, s.gpuName(), s.gpu, celsius(s.gpuTemp), s.gpuFill());
    column(c, s, 2, top, bottom, "VRAM", s.vram(), memorySize(s.vramUsed, s.vramTotal), false);
    column(c, s, 3, top, bottom, s.memoryName(), s.memory, memorySize(s.memoryUsed, s.memoryTotal), s.memoryFill());
  }

  static void home(Canvas &c, const UiState &s) {
    if (s.link == Link::Waiting) {
      c.rect(kRail, 0, 272, 118, kYellow);
      c.text(60, 22, 252, kArchivo26, kInk, "Waiting for");
      c.text(60, 50, 252, kArchivo26, kInk, "the PC");
      c.text(60, 88, 252, kArchivo15, kInk, "Start CydStats.exe on the PC");
      c.text(60, 138, 252, kArchivo15, kInk, s.wifiText);
      c.text(60, 166, 252, kArchivo15, kInk, s.usbText);
      return;
    }
    if (s.offline()) {
      char text[48];
      snprintf(text, sizeof(text), "No data for %lu s", (unsigned long)s.offlineSeconds);
      columns(c, s, 0, 172);
      c.rect(kRail, 172, 272, 68, kRed);
      c.icon(Icon::Warning, 60, 192, 28, kWhite);
      c.text(100, 180, 214, kArchivo15, kWhite, text);
      c.text(100, 201, 214, kArchivo13, kWhite, "Check CYD Stats and");
      c.text(100, 217, 214, kArchivo13, kWhite, "the USB or Wi-Fi link");
      return;
    }
    if (s.layout == Layout::Performance) {
      columns(c, s, 0, s.banner ? 192 : 196);
      const Text values[] = {rate(s.down), rate(s.up), rate(s.read), rate(s.write)};
      static const char *names[] = {"Down", "Up", "Read", "Write"};
      for (int i = 0; i < 4; i++) {
        const int x = kRail + i * 68;
        if (i) c.rect(x, 202, 1, 32, kLine);
        c.text(x + 8, 201, 58, kArchivo13, kGrey, names[i]);
        c.text(x + 8, 218, 58, kArchivo15, kInk, values[i]);
      }
      return;
    }
    if (s.layout == Layout::Media) {
      c.rect(kRail, 0, 272, 132, ground(s));
      track(c, s, kCoverTop, 136);
      progress(c, s, kCoverTop + kProgressDrop, 8);
      columns(c, s, 132, s.banner ? 192 : 240);
      return;
    }
    columns(c, s, 0, 172);
    c.text(56, 179, 126, kArchivo15, kInk, s.title[0] ? s.title : "Nothing playing");
    c.text(56, 199, 126, kArchivo13, kGrey, s.title[0] ? s.artist : "Play something");
    const int fill = s.progress(120);
    c.rect(56 + fill, 221, 120 - fill, 8, kStone);
    c.rect(56, 221, fill, 8, kInk);
    c.rect(186, 180, 1, 52, kLine);
    c.icon(Icon::Down, 191, 179, 14, kInk);
    c.text(207, 179, 52, kArchivo15, kInk, rate(s.down));
    c.icon(Icon::Up, 191, 199, 14, kInk);
    c.text(207, 199, 52, kArchivo15, kInk, rate(s.up));
    char disk[32];
    snprintf(disk, sizeof(disk), "Disk %s", (const char *)rate(isnan(s.read) || isnan(s.write) ? NAN : s.read + s.write));
    c.text(192, 219, 66, kArchivo13, kGrey, disk);
    c.rect(260, 180, 1, 52, kLine);
    if (s.weather && s.rainMinutes >= 0) {
      // The tile is narrow: the icon says what is coming, the text when.
      char when[16];
      if (s.rainMinutes) snprintf(when, sizeof(when), "%d min", s.rainMinutes);
      else strcpy(when, "soon");
      c.text(266, 179, 53, kArchivo15, kInk, weatherTemperature(s, false));
      c.icon(weatherIcon(s), 278, 199, 20, kInk);
      c.text(262, 220, 56, kArchivo13, kInk, when, Align::Center);
    } else if (s.weather) {
      c.text(266, 179, 53, kArchivo15, kInk, weatherTemperature(s, false));
      c.icon(weatherIcon(s), 274, 201, 28, kInk);
    } else {
      c.text(266, 190, 53, kArchivo13, kGrey, "No");
      c.text(266, 206, 53, kArchivo13, kGrey, "weather");
    }
  }

  static void cover(Canvas &c, const UiState &s, int x, int y, bool halved) {
    const int size = halved ? 56 : 112;
    if (!s.cover || s.coverFade > 0) {
      c.rect(x, y, size, size, kInk);
      c.icon(Icon::Media, x + size / 2 - 14, y + size / 2 - 14, 28, kPaper);
    }
    if (s.cover) c.image(x, y, s.cover, UiState::kCoverSize, halved, 0, 32 - (uint32_t)(32 * s.coverFade));
  }

  static void track(Canvas &c, const UiState &s, int y, int noteWidth) {
    cover(c, s, 56, y, false);
    c.text(178, y + 2, noteWidth, kArchivo13, kInk, s.mediaNote());
    const int drop = (int)(10 * s.titleLag);
    const uint16_t ink = arriving(kInk, ground(s), s.titleLag);
    if (c.touches(y + 18, 70)) {
      const WrappedText title(s.title[0] ? s.title : "Nothing playing", 138, kArchivo22, kArchivo15);
      const int step = title.font->size + 2;
      c.text(178, y + (title.second[0] ? 24 : 34) + drop, 138, *title.font, ink, title.first);
      if (title.second[0]) c.text(178, y + 24 + step + drop, 138, *title.font, ink, title.second);
    }
    c.text(178, y + 78 + drop, 138, kArchivo15, ink, s.title[0] ? s.artist : "Play something");
    c.text(178, y + 98 + drop, 138, kArchivo13, ink, s.album);
  }

  static void progress(Canvas &c, const UiState &s, int y, int height) {
    const int fill = s.progress(272);
    c.rect(kRail + fill, y, 272 - fill, height, mix(ground(s), kWhite, 14));
    c.rect(kRail, y, fill, height, kPaper);
  }

  static void media(Canvas &c, const UiState &s) {
    const uint16_t color = ground(s);
    c.rect(kRail, 0, 272, 240, color);
    track(c, s, kCoverTop, 136);
    progress(c, s, 128, 28);
    c.text(56, 134, 70, kArchivo15, kInk, timeText(s.position));
    c.text(242, 134, 70, kArchivo15, kInk, timeText(s.duration), Align::Right);
    const int y = s.banner ? 160 : 184;
    if (s.pressOf(0)) c.rect(kRail, 156, 68, 84, mix(color, kWhite, s.pressOf(0)));
    if (s.pressOf(2)) c.rect(184, 156, 68, 84, mix(color, kWhite, s.pressOf(2)));
    c.icon(Icon::Previous, 68, y, 28, kInk);
    c.rect(116, 156, 68, 84, mix(kInk, kGrey, s.pressOf(1)));
    c.icon(s.playing ? Icon::Pause : Icon::Play, 136, y, 28, kWhite);
    c.icon(Icon::Next, 204, y, 28, kInk);
    c.rect(252, 170, 1, 56, kInk);
    c.text(253, y + 6, 67, kArchivo15, kInk, "Lyrics", Align::Center);
  }

  // The upper part of the lyrics view.
  static void smallTrack(Canvas &c, const UiState &s) {
    const uint16_t color = ground(s);
    cover(c, s, 56, 8, true);
    const int drop = (int)(10 * s.titleLag);
    c.text(120, 11 + drop, 192, kArchivo22, arriving(kInk, color, s.titleLag), s.title[0] ? s.title : "Nothing playing");
    c.text(120, 38 + drop, 130, kArchivo13, arriving(kInk, color, s.titleLag), s.title[0] ? s.artist : "Play something");
    c.text(252, 38, 60, kArchivo13, kInk, timeText(s.position), Align::Right);
    const int fill = s.progress(192);
    c.rect(120 + fill, 57, 192 - fill, 7, mix(color, kWhite, 14));
    c.rect(120, 57, fill, 7, kInk);
  }

  // The three lyric lines stay close together, however tall the middle one is.
  static LinePlaces places(const WrappedText &line) {
    const int step = line.font->size + 2, tall = line.second[0] ? 2 * step : step;
    const int previous = 120 - (tall + 36) / 2, current = previous + 18;
    return {previous, current, current + step, current + tall + 5, 0, 0};
  }

  static void lyrics(Canvas &c, const UiState &s) {
    const uint16_t color = ground(s);
    const bool large = s.stage == Stage::Cover;
    c.rect(kRail, 0, 272, 240, color);
    if (large) {
      const int y = s.bars ? kCoverTop : s.banner ? 34 : 58;
      const Text time = timeText(s.position);
      const int width = Canvas::textWidth(kArchivo13, time);
      track(c, s, y, 126 - width);  // The time shares its row with the note.
      c.text(312 - width, y + 2, width, kArchivo13, kInk, time);
      progress(c, s, y + kProgressDrop, 6);
    } else smallTrack(c, s);
    // Between the track and the bars. Drawn first, so that lines on their way out stay whole.
    // A paler shade would hardly show on a pale cover colour, so a dot that is not lit is an outline.
    drawDots(c, s, 184, s.bars ? 81 : s.banner ? 128 : 152, s.bars ? 12 : 18, kInk, kInk, color, 2);
    const float lag = s.linesLag(), gone = s.linesGone();
    static const ScriptStyle style = {56, 256, 56, 256, Align::Left, kArchivo13, kArchivo13, kArchivo13, 66, 170, 17, 2, 0, 0, 36};
    if (!large && gone < 1 && LineGlide::possible(s)) {
      const uint16_t ink = arriving(kInk, color, gone);
      const GlideColors colors = {ink, ink, arriving(waiting(color), color, gone), ink};
      if (c.touches(66, 104)) LineGlide(s, style, kArchivo26, kArchivo22, places).draw(c, colors);
    } else if (lag < 1 && !large && s.currentPicture && c.touches(66, 104)) {
      const uint16_t ink = arriving(kInk, color, lag);
      scriptLines(c, s, style, ScriptLayout(s, style), ink, ink, ink);
    } else if (lag < 1 && !large && c.touches(66, 104)) {
      const WrappedText line(s.currentLine, 256, s.lyricsMessage ? kArchivo15 : kArchivo26, s.lyricsMessage ? kArchivo15 : kArchivo22);
      const LinePlaces at = places(line);
      const int previous = at.previous, current = at.current, next = at.next, tall = next - current - 5;
      const int lift = (int)(18 * s.lineLag);
      const uint16_t ink = arriving(kInk, color, lag);
      if (lift) c.clip(previous - 5, 22);
      sideLine(c, 56, previous + lift, 256, kArchivo13, ink, s.previousLine, s.previousPicture);
      if (lift) c.clip(current - 1, tall + 2);
      sungText(c, s, 56, current + 2 * lift, 256, *line.font, line.first, 0, kInk, waiting(color), color, lag);
      if (line.second[0]) sungText(c, s, 56, at.second + 2 * lift, 256, *line.font, line.second, line.second - s.currentLine, kInk, waiting(color), color, lag);
      if (lift) c.clip(next - 4, 170 - next + 4);
      sideLine(c, 56, next + lift, 256, kArchivo13, ink, s.nextLine, s.nextPicture);
      c.unclip();
    }
    const int bottom = barsBottom(s), tallest = barsHeight(s);
    for (int i = 0; s.bars && i < 32; i++) {
      const int height = (s.spectrum[i] * tallest + 127) / 255, x = kRail + i * 17 / 2;
      c.rect(x, bottom - height, kRail + (i + 1) * 17 / 2 - x, height, waiting(color));
    }
  }

  struct Block { uint16_t fill, ink; };
  static Block block(PluginColor color) {
    switch (color) {
      case PluginColor::Good: return {rgb(0xBDEBD9), kInk};
      case PluginColor::Warning: return {rgb(0xFFB67D), kInk};
      case PluginColor::Danger: return {kRed, kWhite};
      case PluginColor::Muted: return {kStone, kInk};
      default: return {rgb(0x8DBAFF), kInk};
    }
  }
  // The same roles as text on paper.
  static uint16_t role(PluginColor color) {
    switch (color) {
      case PluginColor::Good: return rgb(0x0B7A52);
      case PluginColor::Warning: return rgb(0xA84B00);
      case PluginColor::Danger: return kRed;
      case PluginColor::Muted: return kGrey;
      default: return rgb(0x1F5FD0);
    }
  }

  static void plugins(Canvas &c, const UiState &s) {
    if (!s.page) {
      c.text(58, 10, 200, kArchivo15, kInk, "Plugins");
      c.text(56, 110, 256, kArchivo15, kGrey, s.pluginMessage, Align::Center);
      return;
    }
    const PluginPage &page = *s.page;
    char place[16];
    snprintf(place, sizeof(place), "%u of %u", page.position, page.count);
    c.text(58, 11, 190, kArchivo15, kInk, page.title);
    c.text(250, 12, 62, kArchivo13, s.offline() ? kRed : kGrey, s.offline() ? "Offline" : place, Align::Right);
    const RowPlaces places(page, 36, 204, 68);
    for (int i = 0; i < page.rowCount; i++) row(c, page.rows[i], places.y[i], places.height[i], i > 0, page.rows[i].percent + s.rowLag[i], s);
  }

  static void row(Canvas &c, const PluginRow &row, int y, int height, bool ruled, float percent, const UiState &s) {
    if (!c.touches(y, height)) return;
    const int middle = y + height / 2;
    int x = 58, width = 254;
    if (row.type == PluginRowType::Pair && height >= 44) {
      const Block colors = block(row.color);
      c.rect(kRail, y, 272, height, colors.fill);
      if (hasIcon(row.icon)) {
        c.icon(pluginIcon(row.icon), 60, middle - 14, 28, colors.ink);
        x = 102;
        width = 210;
      }
      c.text(x, middle - 21, width, kArchivo22, colors.ink, row.label());
      c.text(x, middle + 5, width, kArchivo13, colors.ink, row.value());
      return;
    }
    const uint16_t color = role(row.color);
    if (ruled && row.type != PluginRowType::Divider) c.rect(58, y, 254, 1, kStone);
    if (hasIcon(row.icon)) {
      c.icon(pluginIcon(row.icon), x, middle - 7, 14, color);
      x += 22;
      width -= 22;
    }
    switch (row.type) {
      case PluginRowType::Text: c.text(x, middle - 7, width, kArchivo15, color, row.text()); break;
      case PluginRowType::Number:
        c.text(x, middle - 6, width / 2, kArchivo13, kInk, row.label());
        c.text(x + width / 2, middle - 13, width / 2, kArchivo26, color, row.value(), Align::Right);
        break;
      case PluginRowType::Progress: {
        const int fill = (int)s.fill(percent, width);
        c.text(x, middle - 12, width - 50, kArchivo13, kInk, row.label());
        c.text(x + width - 48, middle - 13, 48, kArchivo15, color, percentText(percent), Align::Right);
        c.rect(x + fill, middle + 4, width - fill, 8, kStone);
        c.rect(x, middle + 4, fill, 8, color);
        break;
      }
      case PluginRowType::Pair: {
        int right = Canvas::textWidth(kArchivo15, row.value());
        if (right > width * 3 / 5) right = width * 3 / 5;
        c.text(x, middle - 6, width - right - 8, kArchivo13, kInk, row.label());
        c.text(x + width - right, middle - 7, right, kArchivo15, color, row.value());
        break;
      }
      case PluginRowType::Chart: drawChart(c, row, x, y + 3, width, height - 6, color); break;
      case PluginRowType::Divider: c.rect(x, middle, width, 2, kInk); break;
    }
  }

  static void settings(Canvas &c, const UiState &s) {
    static const char *names[] = {"Display", "Alerts", "Device"};
    for (int i = 0; i < 3; i++) {
      const int x = kRail + i * 91, width = i < 2 ? 91 : 90;
      if (!i) {
        c.rect(kRail, 0, 272, kSettingsTop, kStone);
        c.rect(kRail + (int)((s.section + s.sectionLag) * 91), 0, 91, kSettingsTop, kYellow);
      }
      c.text(x, 12, width, kArchivo15, kInk, names[i], Align::Center);
    }
    if (!s.settingCount) return;
    const int height = settingHeight(s);
    for (int i = 0; i < s.settingCount; i++) {
      const Setting &setting = s.settings[i];
      const int y = kSettingsTop + i * height, middle = y + height / 2;
      const bool info = setting.kind == SettingKind::Info;
      const Font &label = info ? kArchivo13 : kArchivo15;
      c.text(58, middle - label.size / 2, 160, label, info ? kGrey : kInk, setting.label);
      if (setting.kind == SettingKind::Toggle) {
        const float on = setting.on ? 1 - setting.lag : setting.lag;
        c.rect(258, middle - 11, 52, 22, mix(kStone, kInk, (uint32_t)(32 * on)));
        c.text(258, middle - 7, 52, kArchivo15, setting.on ? kWhite : kInk, setting.value, Align::Center);
      } else {
        const int left = 58 + Canvas::textWidth(label, setting.label) + 8;
        c.text(left, middle - label.size / 2, 310 - left, label, kInk, setting.value, Align::Right);
      }
      if (i + 1 < s.settingCount) c.rect(kRail, y + height - 1, 272, 1, kLine);
    }
  }
};
