#pragma once

#include <initializer_list>
#include <math.h>
#include <stdint.h>
#include <stdio.h>

#include "canvas.h"
#include "lyrics_window.h"
#include "music_stage.h"
#include "plugin_page.h"

enum class Look : uint8_t { BigType, Gauges, Levels };       // The order is saved on the device.
enum class Layout : uint8_t { Balanced, Performance, Media };  // So is this one.
enum class Screen : uint8_t { Home, Plugins, Media, Settings };
enum class Link : uint8_t { Waiting, Live, Offline };
enum class SettingKind : uint8_t { Choice, Toggle, Info };

struct Setting {
  const char *label;
  char value[48];
  SettingKind kind;
  bool on;
  float lag;  // How far a toggle still is from its place, 1..0.
};

// Everything a screen shows. Numbers that are not known are NAN, texts are never null.
struct UiState {
  static constexpr int kCoverSize = 112, kMaxSettings = 6;

  Look look = Look::BigType;
  Layout layout = Layout::Balanced;
  Screen screen = Screen::Home;

  Link link = Link::Waiting;
  bool usb = false;
  uint32_t offlineSeconds = 0;
  char clock[8] = "";
  bool lockClock = false;                // The clock of a locked PC lies over the screen.
  uint8_t second = 0;                    // It also shows this and the date. Its hour and minute are those of clock.
  char weekday[12] = "", date[16] = "";  // "Monday", "28 December"
  char wifiText[48] = "", usbText[32] = "", sender[48] = "";

  float cpu = NAN, cpuTemp = NAN, gpu = NAN, gpuTemp = NAN, memory = NAN;
  uint64_t memoryUsed = 0, memoryTotal = 0, vramUsed = 0, vramTotal = 0;
  float down = NAN, up = NAN, read = NAN, write = NAN;
  bool cpuAlert = false, gpuAlert = false, gpuHot = false, memoryAlert = false;
  bool gpuCritical = false, memoryCritical = false;  // Far above the limit: the red tile blinks.
  bool blinkDark = false;                            // It is in the half of the blink without red.

  bool weather = false, day = true, fahrenheit = false;
  float temperature = NAN;
  int weatherCode = -1;
  const char *weatherText = "";

  const char *title = "", *artist = "", *album = "", *source = "";
  bool playing = false, paused = false;
  float position = NAN, duration = NAN;
  uint16_t accent = 0;              // Taken from the cover, 0 = none.
  const uint16_t *cover = nullptr;  // kCoverSize squared, null = none.
  uint32_t coverVersion = 0;        // Changes with every new picture.

  bool lyricsView = false, lyricsMessage = false;
  const char *previousLine = "", *currentLine = "", *nextLine = "";
  // The same lines in their original script, null = only the text is there.
  const Picture *previousPicture = nullptr, *currentPicture = nullptr, *nextPicture = nullptr;
  bool timedLine = false;     // The current line is sung word by word,
  size_t sung = 0;            // and so many of its bytes are sung.
  size_t litBefore = 0;       // The newest of these words starts here, and so much of it is lit
  float wordPart = 1;         // from the left, 0..1. It follows the song, not Motion.
  bool romaji = true;         // The text stands under the picture of the current line.
  uint8_t spectrum[32] = {};  // 0..255
  bool bars = false;          // The spectrum can be shown: it needs USB and no reduced motion.
  Stage stage = Stage::None;
  int8_t dots = StageView::kNoDots;  // As in StageView.

  const PluginPage *page = nullptr;     // Null = no page, pluginMessage says why.
  const char *pluginMessage = "";
  const PluginAlert *banner = nullptr;  // Null = no banner.

  uint8_t section = 0, settingCount = 0;
  Setting settings[kMaxSettings] = {};

  // Movement, set by Motion. All of it is 0 on a screen at rest. A lag is the distance
  // that is still missing, in the unit of the thing that moves.
  float vramLag = 0, screenLag = 0, sectionLag = 0, partLag = 0, rowLag[PluginPage::kMaxRows] = {};
  float empty = 0;      // 1 = bars and rings are still empty.
  float titleLag = 0, lineLag = 0, bannerLag = 0;  // 1 = just changed.
  float stageLag = 0;   // 1 = still looks like fromStage.
  Stage fromStage = Stage::None;
  float coverFade = 0;  // 1 = the cover is still invisible.
  float press = 0;      // 1 = pressedButton (0..2) was touched just now.
  uint8_t pressedButton = 0;
  const PluginAlert *leavingBanner = nullptr;  // Still sliding out, no longer there for a touch.

  bool offline() const { return link == Link::Offline; }
  float vram() const { return vramTotal ? (float)((double)vramUsed * 100 / (double)vramTotal) + vramLag : NAN; }
  bool gpuWarning() const { return gpuAlert || gpuHot; }
  // Whether the tile is red right now. The names below do not blink.
  bool gpuFill() const { return gpuWarning() && !(gpuCritical && blinkDark); }
  bool memoryFill() const { return memoryAlert && !(memoryCritical && blinkDark); }
  const char *cpuName() const { return cpuAlert ? "CPU high" : "CPU"; }
  const char *gpuName() const { return gpuCritical ? "GPU hot!" : gpuHot ? "GPU hot" : gpuAlert ? "GPU high" : "GPU"; }
  const char *memoryName() const { return memoryCritical ? "RAM full" : memoryAlert ? "RAM high" : "RAM"; }
  const char *linkText() const { return link == Link::Waiting ? "Waiting" : link == Link::Offline ? "Offline" : usb ? "USB" : "Wi-Fi"; }
  // The small line above a track title.
  const char *mediaNote() const { return link != Link::Live ? linkText() : source[0] ? source : playing ? "Playing" : paused ? "Paused" : ""; }
  // The played part of the track, 0..1.
  float part() const {
    if (!title[0] || isnan(position) || isnan(duration) || duration <= 0) return 0;
    const float part = position / duration + partLag;
    return part < 0 ? 0 : part > 1 ? 1 : part;
  }
  int progress(int width) const { return (int)(width * part()); }
  // How much of a bar or ring of this length a percentage fills.
  float fill(float value, float length) const {
    return isnan(value) || value <= 0 ? 0 : (value > 100 ? 100 : value) / 100 * length * (1 - empty);
  }
  // How strongly something at place i counts as selected, 0..32, while the mark slides by.
  static uint32_t near(int i, int selected, float lag) {
    const float distance = fabsf(selected + lag - i);
    return distance >= 1 ? 0 : (uint32_t)(32 * (1 - distance));
  }
  uint32_t pressOf(int button) const { return button == pressedButton ? (uint32_t)(press * 32) : 0; }
  // A value that depends on the stage, on its way from the stage before.
  float stageMix(float none, float pause, float cover) const {
    const float values[] = {none, pause, cover};
    const float to = values[(int)stage], from = values[(int)fromStage];
    return to + (from - to) * stageLag;
  }
  int stageSize(int none, int pause, int cover) const { return (int)lroundf(stageMix(none, pause, cover)); }
  // Bars that shrink below a large cover keep to the room there from the start.
  int barsWithin(int room, int height) const { return stage == Stage::Cover && height > room ? room : height; }
  // How much of the three lyric lines the stage has taken away. 1 = they are gone.
  float linesGone() const { return stageMix(0, 1, 1); }
  // The lag for their colour, also while a new line moves in.
  float linesLag() const { return fmaxf(lineLag, linesGone()); }
};

// Short texts for one drawing call.
struct Text {
  char value[24];
  operator const char *() const { return value; }
};

// The two digits of the hour or the minute. The large fonts have no colon.
inline Text hourText(const UiState &s) {
  Text out = {};
  memcpy(out.value, s.clock, 2);
  return out;
}
inline Text minuteText(const UiState &s) {
  Text out = {};
  memcpy(out.value, s.clock + 3, 2);
  return out;
}

// A colour that comes out of the ground while something moves in. lag as in UiState.
inline uint16_t arriving(uint16_t color, uint16_t ground, float lag) { return lag > 0 ? mix(color, ground, (uint32_t)(lag * 32)) : color; }

inline Text number(float value) {
  Text out;
  if (isnan(value)) snprintf(out.value, sizeof(out.value), "--");
  else snprintf(out.value, sizeof(out.value), "%ld", lroundf(value));
  return out;
}
inline Text percentText(float value) {
  Text out = number(value);
  if (!isnan(value)) strcat(out.value, "%");
  return out;
}
inline Text celsius(float value) {
  Text out;
  if (isnan(value)) snprintf(out.value, sizeof(out.value), "-- \xC2\xB0" "C");
  else snprintf(out.value, sizeof(out.value), "%ld \xC2\xB0" "C", lroundf(value));
  return out;
}
inline Text weatherTemperature(const UiState &s, bool unit) {
  Text out;
  if (!s.weather || isnan(s.temperature)) snprintf(out.value, sizeof(out.value), "--");
  else snprintf(out.value, sizeof(out.value), "%.1f%s%s", s.temperature, unit ? " \xC2\xB0" : "\xC2\xB0", unit ? (s.fahrenheit ? "F" : "C") : "");
  return out;
}

// 4.2 M, 310 K. Bytes per second, in units of 1024.
inline Text rate(float value) {
  Text out;
  if (isnan(value)) { snprintf(out.value, sizeof(out.value), "--"); return out; }
  float shown = value / 1024;
  const char *unit = "K";
  if (shown >= 999.5f) { shown /= 1024; unit = "M"; }
  if (shown >= 999.5f) { shown /= 1024; unit = "G"; }
  snprintf(out.value, sizeof(out.value), shown < 9.95f && *unit != 'K' ? "%.1f %s" : "%.0f %s", shown < 0 ? 0 : shown, unit);
  return out;
}
inline float gigabytes(uint64_t bytes) { return (float)((double)bytes / 1073741824.0); }
inline Text memorySize(uint64_t bytes, bool known) {
  Text out;
  if (known) snprintf(out.value, sizeof(out.value), "%.1f G", gigabytes(bytes));
  else snprintf(out.value, sizeof(out.value), "--");
  return out;
}
inline Text memoryPair(uint64_t used, uint64_t total) {
  Text out;
  if (!total) { snprintf(out.value, sizeof(out.value), "--"); return out; }
  const float whole = gigabytes(total);
  // Windows reports a little less than the installed amount.
  snprintf(out.value, sizeof(out.value), whole < 9.95f && fabsf(whole - roundf(whole)) > 0.25f ? "%.1f of %.1f G" : "%.1f of %.0f G", gigabytes(used), whole);
  return out;
}
inline Text timeText(float seconds) {
  Text out;
  if (isnan(seconds)) { snprintf(out.value, sizeof(out.value), "--:--"); return out; }
  const long whole = seconds < 0 ? 0 : (long)seconds;
  snprintf(out.value, sizeof(out.value), "%ld:%02ld", whole / 60, whole % 60);
  return out;
}

inline Icon weatherIcon(const UiState &s) {
  const int code = s.weatherCode;
  if (code >= 95) return Icon::Storm;
  if ((code >= 71 && code <= 77) || code == 85 || code == 86) return Icon::Snow;
  if (code >= 51) return Icon::Rain;
  if (code >= 0 && code <= 1) return s.day ? Icon::Sun : Icon::Moon;
  return Icon::Cloud;
}

inline bool hasIcon(PluginIcon icon) { return icon != PluginIcon::None; }
inline Icon pluginIcon(PluginIcon icon) {
  switch (icon) {
    case PluginIcon::Cpu: return Icon::Cpu;
    case PluginIcon::Gpu: return Icon::Gpu;
    case PluginIcon::Memory: return Icon::Memory;
    case PluginIcon::Agent: return Icon::Agent;
    case PluginIcon::Check: return Icon::Check;
    case PluginIcon::Clock: return Icon::Clock;
    case PluginIcon::Music: return Icon::Media;
    default: return Icon::Warning;
  }
}
inline Icon alertIcon(PluginAlertLevel level) {
  return level == PluginAlertLevel::Finished ? Icon::Check : level == PluginAlertLevel::Slow ? Icon::Clock : Icon::Warning;
}

// Plugin rows have fixed minimum heights. A page with few rows grows to fill the space.
struct RowPlaces {
  int16_t y[PluginPage::kMaxRows], height[PluginPage::kMaxRows];

  RowPlaces(const PluginPage &page, int top, int space, int tallest) {
    int used = 0, growing = 0;
    for (int i = 0; i < page.rowCount; i++) {
      height[i] = page.rows[i].height;
      used += height[i];
      growing += grows(page.rows[i]);
    }
    for (int i = 0, left = space - used; i < page.rowCount; i++) {
      if (left > 0 && grows(page.rows[i])) {
        int more = left / growing--;
        if (more > tallest - height[i]) more = tallest > height[i] ? tallest - height[i] : 0;
        height[i] += more;
        left -= more;
      }
      y[i] = top;
      top += height[i];
    }
  }

 private:
  static bool grows(const PluginRow &row) { return row.type != PluginRowType::Divider && row.type != PluginRowType::Chart; }
};

inline void drawChart(Canvas &c, const PluginRow &row, int x, int y, int width, int height, uint16_t color) {
  if (!c.touches(y - 2, height + 4)) return;
  for (int i = 1; i < row.sampleCount; i++) {
    const float step = (float)(width - 1) / (row.sampleCount - 1);
    c.line(x + step * (i - 1), y + (height - 1) * (100 - row.sample(i - 1)) / 100.0f,
           x + step * i, y + (height - 1) * (100 - row.sample(i)) / 100.0f, color);
  }
}

// Counts up to the next line in a break, centred on (x, y). The left dot is lit first. A dot
// that is not lit has the colour out. With a ring it is an outline of that thickness.
inline void drawDots(Canvas &c, const UiState &s, int x, int y, int size, uint16_t lit, uint16_t out, uint16_t ground, int ring = 0) {
  for (int i = 0; s.dots != StageView::kNoDots && i < 3; i++) {
    const int left = x + (i - 1) * 2 * size - size / 2, top = y - size / 2, inner = size - 2 * ring;
    c.roundRect(left, top, size, size, size / 2, arriving(i < s.dots ? lit : out, ground, s.stageLag));
    if (ring && i >= s.dots) c.roundRect(left + ring, top + ring, inner, inner, inner / 2, ground);
  }
}

// One or two lines: the first font whose two lines hold the whole text, else the last one cut.
struct WrappedText {
  const Font *font;
  char first[LyricsWindow::kMaxBytes + 1];
  const char *second;  // Empty when one line is enough.

  WrappedText(const char *text, int width, const Font &large, const Font &small) {
    for (const Font *candidate : {&large, &small}) {
      font = candidate;
      size_t rest = 0;
      size_t length = wrapLine(text, width, [&](size_t bytes) { return Canvas::textWidth(*candidate, text, bytes); }, rest);
      if (length > sizeof(first) - 1) length = sizeof(first) - 1;
      memcpy(first, text, length);
      first[length] = '\0';
      second = text + rest;
      if (Canvas::textWidth(*candidate, second) <= width) break;
    }
  }
};

// How a look shows a line in its original script: neighbours in rows of their own, the picture with romaji between them.
struct ScriptStyle {
  int x, width;          // The current line.
  int sideX, sideWidth;  // The lines above and below it.
  Align align;
  const Font &side, &large, &small;  // Lines above and below without a picture, romaji on one row, romaji on two.
  int top, bottom;       // The screen rows that all of it may use.
  int row, gap;          // The height of a neighbour and the space next to it.
  int above, below;      // Space around the current line, for a card.
  int rise;              // How far a new line travels.
};

struct ScriptLayout {
  static constexpr int kGap = 2;  // Between the picture and its romaji.
  int previous, card, cardHeight, next;  // Screen rows. previous is -1 when long romaji needs its place.
  int romajiStep;
  WrappedText romaji;

  ScriptLayout(const UiState &s, const ScriptStyle &style)
      : romaji(s.romaji ? s.currentLine : "", style.width, fits(s, style) ? style.large : style.small, style.small) {
    const bool two = romaji.second[0];
    romajiStep = romaji.font->size + 1;
    cardHeight = style.above + s.currentPicture->height + style.below;
    if (romaji.first[0]) cardHeight += kGap + (two ? 2 * romajiStep : romaji.font->size);
    const int side = style.row + style.gap, total = cardHeight + (two ? side : 2 * side);
    int y = style.top + (style.bottom - style.top - total) / 2;
    if (y < style.top) y = style.top;
    previous = two ? -1 : y;
    card = two ? y : y + side;
    next = card + cardHeight + style.gap;
  }

 private:
  static bool fits(const UiState &s, const ScriptStyle &style) { return Canvas::textWidth(style.large, s.currentLine) <= style.width; }
};

// A row of the current line, which begins at byte start of it. Words that are not sung yet wait in
// their own colour, and the lit one flows through the newest word, over both rows if it is split.
// A line without word times is all lit. All colours come out of the ground by lag.
inline void sungText(Canvas &c, const UiState &s, int x, int y, int width, const Font &font, const char *row, size_t start,
                     uint16_t lit, uint16_t waiting, uint16_t ground, float lag, Align align = Align::Left) {
  if (!s.timedLine) return c.text(x, y, width, font, arriving(lit, ground, lag), row, align);
  const uint16_t on = arriving(lit, ground, lag), off = arriving(waiting, ground, lag);
  const size_t sung = s.sung, word = s.litBefore;
  if (s.wordPart < 1 && word < sung && word < start + strlen(row) && sung > start) {
    const char *const from = s.currentLine + word;
    const int whole = Canvas::textWidth(font, from, sung - word);
    const int before = word < start ? Canvas::textWidth(font, from, start - word) : 0;  // On the row above.
    const int edge = (int)lroundf(s.wordPart * (whole + Canvas::kSoftEdge) * 16) - before * 16;
    c.flowingText(x, y, width, font, row, align, word > start ? word - start : 0, sung - start, whole - before, edge, on, off);
  } else c.shadedText(x, y, width, font, [&](size_t byte) { return start + byte < sung ? on : off; }, row, align);
}

// A line above or below the current one, as a picture if there is one. y is where its text would start.
inline void sideLine(Canvas &c, int x, int y, int width, const Font &font, uint16_t color, const char *text, const Picture *picture, Align align = Align::Left) {
  if (!picture) c.text(x, y, width, font, color, text, align);
  else c.picture(align == Align::Center ? x + (width - picture->width) / 2 : x, y + (font.size - picture->height) / 2, *picture, color);
}

// Draws all three lines. The picture and its romaji move as one.
inline void scriptLines(Canvas &c, const UiState &s, const ScriptStyle &style, const ScriptLayout &at, uint16_t color, uint16_t romaji, uint16_t dim) {
  const int lift = (int)(18 * s.lineLag), drop = (style.row - style.side.size) / 2;
  if (at.previous >= 0) {
    if (lift) c.clip(at.previous, style.row);
    sideLine(c, style.sideX, at.previous + drop + lift, style.sideWidth, style.side, dim, s.previousLine, s.previousPicture, style.align);
  }
  if (lift) c.clip(at.card, at.cardHeight);
  const Picture &picture = *s.currentPicture;
  int y = at.card + style.above + (int)(style.rise * s.lineLag);
  c.picture(style.align == Align::Center ? style.x + (style.width - picture.width) / 2 : style.x, y, picture, color);
  y += picture.height + ScriptLayout::kGap;
  c.text(style.x, y, style.width, *at.romaji.font, romaji, at.romaji.first, style.align);
  if (at.romaji.second[0]) c.text(style.x, y + at.romajiStep, style.width, *at.romaji.font, romaji, at.romaji.second, style.align);
  if (lift) c.clip(at.next, style.bottom - at.next);
  sideLine(c, style.sideX, at.next + drop + lift, style.sideWidth, style.side, dim, s.nextLine, s.nextPicture, style.align);
  c.unclip();
}
