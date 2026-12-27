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
  char wifiText[48] = "", usbText[32] = "", sender[48] = "";

  float cpu = NAN, cpuTemp = NAN, gpu = NAN, gpuTemp = NAN, memory = NAN;
  uint64_t memoryUsed = 0, memoryTotal = 0, vramUsed = 0, vramTotal = 0;
  float down = NAN, up = NAN, read = NAN, write = NAN;
  bool cpuAlert = false, gpuAlert = false, gpuHot = false, memoryAlert = false;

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
  uint8_t spectrum[32] = {};  // 0..255
  bool bars = false;          // The spectrum can be shown: it needs USB and no reduced motion.
  Stage stage = Stage::None;
  uint8_t dots = 0;           // As in StageView.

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

// The time left in a break, centred on (x, y). The right dot goes out first. A dot
// that is out has the colour out. With a ring it is an outline of that thickness.
inline void drawDots(Canvas &c, const UiState &s, int x, int y, int size, uint16_t lit, uint16_t out, uint16_t ground, int ring = 0) {
  for (int i = 0; s.dots && i < 3; i++) {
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
