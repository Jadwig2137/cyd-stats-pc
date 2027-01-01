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
  int rainMinutes = -1;  // Until rain or snow starts, -1 = nothing is announced.
  bool snow = false;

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
  // For a line that is moving: the line above the previous one, and the other size of two pictures.
  const char *leavingLine = "";
  const Picture *leavingPicture = nullptr, *currentSmallPicture = nullptr, *previousLargePicture = nullptr;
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
  float lineGlide = 0;  // 1 = the song has just moved on by one line, see LineGlide.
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

// "Rain in 25 min". 0 minutes stands for less than five.
inline Text rainText(bool snow, int minutes) {
  Text out;
  const char *what = snow ? "Snow" : "Rain";
  if (minutes > 0) snprintf(out.value, sizeof(out.value), "%s in %d min", what, minutes);
  else snprintf(out.value, sizeof(out.value), "%s soon", what);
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
  if (s.rainMinutes >= 0) return s.snow ? Icon::Snow : Icon::Rain;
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
  switch (level) {
    case PluginAlertLevel::Finished: return Icon::Check;
    case PluginAlertLevel::Slow: return Icon::Clock;
    case PluginAlertLevel::Rain: return Icon::Rain;
    case PluginAlertLevel::Snow: return Icon::Snow;
    default: return Icon::Warning;
  }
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
      size_t rest = 0, known = 0;
      int used = 0;
      // Most calls ask for one more character than the last one, so only that one is measured.
      size_t length = wrapLine(text, width, [&](size_t bytes) {
        if (bytes < known) used = known = 0;
        used += Canvas::textWidth(*candidate, text + known, bytes - known);
        known = bytes;
        return used;
      }, rest);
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

  ScriptLayout(const UiState &s, const ScriptStyle &style) : ScriptLayout(s.currentLine, *s.currentPicture, s.romaji, style) {}

  // The layout of a line, which is the current one or has just been it.
  ScriptLayout(const char *text, const Picture &picture, bool shown, const ScriptStyle &style)
      : romaji(shown ? text : "", style.width, fits(text, style) ? style.large : style.small, style.small) {
    const bool two = romaji.second[0];
    romajiStep = romaji.font->size + 1;
    cardHeight = style.above + picture.height + style.below;
    if (romaji.first[0]) cardHeight += kGap + (two ? 2 * romajiStep : romaji.font->size);
    const int side = style.row + style.gap, total = cardHeight + (two ? side : 2 * side);
    int y = style.top + (style.bottom - style.top - total) / 2;
    if (y < style.top) y = style.top;
    previous = two ? -1 : y;
    card = two ? y : y + side;
    next = card + cardHeight + style.gap;
  }

 private:
  static bool fits(const char *text, const ScriptStyle &style) { return Canvas::textWidth(style.large, text) <= style.width; }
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

// Where a current line and its neighbours stand: the top of each of them, as for text().
struct LinePlaces {
  int previous;  // -1 = there is no room for it.
  int current, second, next;
  int card, cardHeight;  // Only Gauges has a card.
};

struct GlideColors {
  uint16_t dim, lit, waiting, romaji;
};

// The three lines move like one sheet when the song moves on by one line. The next line grows on its way
// to the middle, the current one shrinks on its way up, the previous one leaves and a new one comes in.
// All of it follows s.lineGlide, and at 0 the caller draws the lines as usual.
class LineGlide {
 public:
  typedef LinePlaces (*Plain)(const WrappedText &);  // The places of a look for a line without a picture.

  // False when there is nothing to glide, or a picture that is needed is missing.
  static bool possible(const UiState &s) {
    return s.lineGlide > 0 && !s.lyricsMessage && !s.currentPicture == !s.currentSmallPicture &&
           !s.previousPicture == !s.previousLargePicture;
  }

  // style has the places of both kinds of lines, large and small are the fonts of a current line without a picture.
  LineGlide(const UiState &s, const ScriptStyle &style, const Font &large, const Font &small, Plain plain)
      : s_(s), style_(style), p_(1 - s.lineGlide),
        old_(s, s.previousLine, s.previousLargePicture, style, large, small, plain),
        new_(s, s.currentLine, s.currentPicture, style, large, small, plain) {}

  int card() const { return (int)lroundf(between((float)old_.at.card, (float)new_.at.card, p_)); }
  int cardHeight() const { return (int)lroundf(between((float)old_.at.cardHeight, (float)new_.at.cardHeight, p_)); }

  void draw(Canvas &c, const GlideColors &colors) const {
    if (!c.touches(style_.top, style_.bottom - style_.top)) return;
    c.clip(style_.top, style_.bottom - style_.top);
    const LinePlaces &from = old_.at, &to = new_.at;
    // Long romaji needs the place of the previous line. The old current line then fades out above it.
    const int above = to.previous >= 0 ? to.previous : to.card - style_.row - style_.gap + (style_.row - style_.side.size) / 2;
    if (from.previous >= 0) {
      side(c, s_.leavingLine, s_.leavingPicture, from.previous - (from.current - above) * p_, part(1 - 2 * p_), colors.dim);
    }
    side(c, s_.nextLine, s_.nextPicture, to.next + (from.next - to.current) * (1 - p_), part(2 * p_ - 1), colors.dim);
    // The old current line was sung to its end.
    const Highlighting sung = {colors.lit, colors.lit, colors.dim, 1 - p_, false};
    moving(c, old_, s_.previousLine, s_.previousPicture, s_.previousLargePicture, 1 - p_, above, sung,
           part(1 - 2.5f * p_), to.previous >= 0 ? 256 : part(1 - 2 * p_), colors);
    const Highlighting coming = {colors.lit, colors.waiting, colors.dim, p_, s_.timedLine};
    moving(c, new_, s_.currentLine, s_.currentSmallPicture, s_.currentPicture, p_, from.next, coming,
           part(2 * p_ - 1), 256, colors);
    c.unclip();
  }

 private:
  // A line in the middle, with or without a picture.
  struct Centre {
    WrappedText text;          // The line, or the romaji under its picture.
    LinePlaces at;
    int romajiStep;

    Centre(const UiState &s, const char *line, const Picture *picture, const ScriptStyle &style,
           const Font &large, const Font &small, Plain plain)
        : text(!picture ? line : s.romaji ? line : "", style.width,
               !picture ? large : Canvas::textWidth(style.large, line) <= style.width ? style.large : style.small,
               !picture ? small : style.small),
          at(), romajiStep(0) {
      if (!picture) {
        at = plain(text);
        return;
      }
      const ScriptLayout layout(line, *picture, s.romaji, style);
      const int drop = (style.row - style.side.size) / 2;
      at.previous = layout.previous < 0 ? -1 : layout.previous + drop;
      at.current = layout.card + style.above;
      at.next = layout.next + drop;
      at.card = layout.card;
      at.cardHeight = layout.cardHeight;
      romajiStep = layout.romajiStep;
    }
  };

  // The colours of a moving line: sung and waiting words, both on their way out of dim.
  struct Highlighting {
    uint16_t lit, waiting, dim;
    float strength;  // 0 = dim, 1 = the colours themselves.
    bool words;
  };

  static float between(float a, float b, float t) { return a + (b - a) * t; }
  static int32_t fixed(float value) { return (int32_t)lroundf(value * 256); }
  static int part(float value) { return value <= 0 ? 0 : value >= 1 ? 256 : (int)lroundf(value * 256); }
  float aligned(int x, int width, float used) const { return style_.align == Align::Center ? x + (width - (int)lroundf(used)) / 2 : x; }
  int leftEdge() const { return style_.x < style_.sideX ? style_.x : style_.sideX; }
  int rightEdge() const {
    const int line = style_.x + style_.width, side = style_.sideX + style_.sideWidth;
    return line > side ? line : side;
  }

  static Stretched words(const Font &font, const char *text, size_t length, float x, float baseline, float sx, float sy,
                         int weight, bool dots = false) {
    return {&font, text, nullptr, length, length, dots, fixed(x), fixed(baseline), fixed(sx), fixed(sy), weight, weight, nullptr, 0, 0};
  }
  static Stretched stretchedPicture(const Picture &picture, float x, float y, float width, float height, int weight) {
    return {nullptr, nullptr, &picture, 0, 0, false, fixed(x), fixed(y), fixed(width / picture.width), fixed(height / picture.height),
            weight, weight, nullptr, 0, 0};
  }

  void one(Canvas &c, const Stretched &source, uint16_t color) const {
    c.stretched(&source, 1, leftEdge(), rightEdge(), [color](int) { return color; });
  }

  // A line above or below at its own size, like sideLine().
  void side(Canvas &c, const char *text, const Picture *picture, float y, int weight, uint16_t color) const {
    if (!weight) return;
    const Font &font = style_.side;
    if (picture) {
      const float x = aligned(style_.sideX, style_.sideWidth, picture->width);
      return one(c, stretchedPicture(*picture, x, y + (font.size - picture->height) / 2, picture->width, picture->height, weight), color);
    }
    const Canvas::Placed placed = Canvas::place(style_.sideX, style_.sideWidth, font, text, style_.align);
    one(c, words(font, text, placed.length, placed.pen, y + font.baseline, 1, 1, weight, placed.cut), color);
  }

  // A line between its small place (grown 0, its top at small) and the middle (grown 1). rows is the
  // opacity of what only the large line has, the second row or the romaji, and weight that of the rest.
  void moving(Canvas &c, const Centre &centre, const char *line, const Picture *small, const Picture *large, float grown,
              int smallTop, const Highlighting &colors, int rows, int weight, const GlideColors &plain) const {
    const Font &side = style_.side;
    // The small version fades into the large one in the first half of the way, where their sizes are close.
    const int faded = part(1 - 2 * grown) * weight / 256, full = weight - faded;
    if (large) {
      const float smallX = aligned(style_.sideX, style_.sideWidth, small->width), largeX = aligned(style_.x, style_.width, large->width);
      const float x = between(smallX, largeX, grown), y = between(smallTop + (side.size - small->height) / 2, centre.at.current, grown);
      const float width = between(small->width, large->width, grown), height = between(small->height, large->height, grown);
      const Stretched sources[] = {stretchedPicture(*large, x, y, width, height, full), stretchedPicture(*small, x, y, width, height, faded)};
      const uint16_t color = shade(colors, colors.lit);
      c.stretched(sources, 2, leftEdge(), rightEdge(), [color](int) { return color; });
      const WrappedText &romaji = centre.text;
      const int shown = rows * weight / 256;
      if (!shown || !romaji.first[0]) return;
      const char *texts[] = {romaji.first, romaji.second};
      float top = y + height + ScriptLayout::kGap;
      for (int i = 0; i < 2; i++, top += centre.romajiStep) {
        const Canvas::Placed placed = Canvas::place(style_.x, style_.width, *romaji.font, texts[i], style_.align);
        one(c, words(*romaji.font, texts[i], placed.length, placed.pen, top + romaji.font->baseline, 1, 1, shown, placed.cut), plain.romaji);
      }
      return;
    }
    const WrappedText &text = centre.text;
    const Font &font = *text.font;
    const Canvas::Placed flat = Canvas::place(style_.sideX, style_.sideWidth, side, line, style_.align);
    const Canvas::Placed first = Canvas::place(style_.x, style_.width, font, text.first, style_.align);
    // The first row of the large line is the beginning of the small one.
    size_t shared = strlen(text.first);
    if (shared > flat.length) shared = flat.length;
    const int smallWidth = Canvas::textWidth(side, line, shared);
    const int largeWidth = Canvas::textWidth(font, text.first, first.length);
    if (!smallWidth || !largeWidth) return;  // An empty line.
    const float size = between(side.size, font.size, grown), width = between(smallWidth, largeWidth, grown);
    const float x = between(flat.pen, first.pen, grown);
    const float baseline = between(smallTop + side.baseline, centre.at.current + font.baseline, grown);
    Stretched sources[] = {
      words(font, text.first, first.length, x, baseline, width / largeWidth, size / font.size, full, first.cut),
      words(side, line, flat.length, x, baseline, width / smallWidth, size / side.size, faded, flat.cut)};
    // What the first row does not have fades in at the end of the way down.
    sources[1].split = shared;
    sources[1].tailWeight = part(1 - 4 * grown) * weight / 256;
    for (int i = 0; i < 2; i++) {
      sources[i].mate = sources[1 - i].font;
      sources[i].mateSx = sources[1 - i].sx;
    }
    sources[0].toMate = part(1 - grown);
    sources[1].toMate = part(grown);
    row(c, sources, 2, text.first, 0, font, colors);
    if (!text.second[0] || !rows) return;
    const Canvas::Placed second = Canvas::place(style_.x, style_.width, font, text.second, style_.align);
    const float scale = size / font.size;
    const float used = (Canvas::textWidth(font, text.second, second.length) + (second.cut ? Canvas::textWidth(font, "...") : 0)) * scale;
    const float left = style_.align == Align::Center ? aligned(style_.x, style_.width, used) : x;
    const Stretched source = words(font, text.second, second.length, left,
                                   baseline + (centre.at.second - centre.at.current) * scale, scale, scale, rows * weight / 256, second.cut);
    row(c, &source, 1, text.second, (size_t)(text.second - line), font, colors);
  }

  static uint16_t shade(const Highlighting &colors, uint16_t color) { return mix(colors.dim, color, (uint32_t)lroundf(colors.strength * 32)); }

  // One row of a text line, which begins at byte start of it, coloured like sungText(). The first source is
  // in the large font, so columns are measured in its pixels.
  void row(Canvas &c, const Stretched *sources, int count, const char *text, size_t start, const Font &font,
           const Highlighting &colors) const {
    const uint16_t lit = shade(colors, colors.lit), waiting = shade(colors, colors.waiting);
    int sungTo = INT32_MAX, end = INT32_MAX, span = 0, edge = 0;  // Columns: lit before sungTo, waiting from end on.
    if (colors.words) {
      const size_t length = strlen(text), sung = s_.sung, word = s_.litBefore;
      const auto width = [&](size_t bytes) { return Canvas::textWidth(font, text, bytes < length ? bytes : length); };
      if (s_.wordPart < 1 && word < sung && word < start + length && sung > start) {
        const char *const from = s_.currentLine + word;
        const int whole = Canvas::textWidth(font, from, sung - word);
        const int before = word < start ? Canvas::textWidth(font, from, start - word) : 0;
        sungTo = width(word > start ? word - start : 0);
        end = width(sung - start);
        span = whole - before;
        edge = (int)lroundf(s_.wordPart * (whole + Canvas::kSoftEdge) * 16) - before * 16;
      } else sungTo = end = width(sung > start ? sung - start : 0);
      // A row that is all sung is lit past its end too, where its "..." stands.
      if (sung >= start + length) {
        if (sungTo == end) sungTo = INT32_MAX;
        end = INT32_MAX;
      }
    }
    const int32_t x = sources[0].x, sx = sources[0].sx;
    // Most columns are clearly lit or clearly waiting. Only those in between need a division.
    const int litTo = sungTo == INT32_MAX ? INT32_MAX : sungTo ? (sungTo * sx + x) / 256 - 1 : INT32_MIN;
    const int waitingFrom = end == INT32_MAX ? INT32_MAX : (end * sx + x) / 256 + 1;
    c.stretched(sources, count, leftEdge(), rightEdge(), [=](int column) {
      if (column < litTo) return lit;
      if (column > waitingFrom) return waiting;
      int u = (column * 256 + 128 - x) / sx;
      if (u < 0) u = 0;
      if (u < sungTo) return lit;
      if (u >= end) return waiting;
      const int inside = u > sungTo + span ? sungTo + span : u;
      const int share = (sungTo * 16 + edge - inside * 16) * 2 / Canvas::kSoftEdge;  // Of 32.
      return share <= 0 ? waiting : share >= 32 ? lit : mix(waiting, lit, (uint32_t)share);
    });
  }

  const UiState &s_;
  const ScriptStyle &style_;
  const float p_;  // 0 = the old places, 1 = the new ones.
  const Centre old_, new_;
};
