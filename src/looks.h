#pragma once

#include "look_big_type.h"
#include "look_gauges.h"
#include "look_levels.h"

inline void drawScreen(Canvas &c, const UiState &s) {
  if (s.look == Look::Gauges) GaugesLook::draw(c, s);
  else if (s.look == Look::Levels) LevelsLook::draw(c, s);
  else BigTypeLook::draw(c, s);
}

// The lowest part of the lyrics view that the spectrum can change.
inline int spectrumTop(const UiState &s) {
  if (s.stage == Stage::None && s.stageLag == 0) return s.look == Look::Levels ? 170 : s.look == Look::Gauges ? 172 : 180;
  const int top = s.look == Look::Levels ? LevelsLook::barsBottom(s) - LevelsLook::barsHeight(s)
                : s.look == Look::Gauges ? GaugesLook::barsBottom(s) - GaugesLook::barsHeight(s)
                                         : BigTypeLook::barsBottom(s) - BigTypeLook::barsHeight(s);
  return top / 10 * 10;
}

// Both begin and end with a band of the canvas: the rows below the track, and those above the tabs.
static constexpr int kLyricsTop = 60;
inline int spectrumBottom(const UiState &s) { return s.look == Look::Levels ? 240 : 210; }

enum class TouchKind : uint8_t { None, Page, Banner, Previous, PlayPause, Next, Lyrics, Section, Setting, Clock };
struct TouchAction {
  TouchKind kind;
  uint8_t index;  // Page, section or setting row.
};

// What a touch at (x, y) means on the screen described by s.
inline TouchAction touchAction(const UiState &s, int x, int y) {
  const bool levels = s.look == Look::Levels;
  if (s.lockClock) return {s.banner && y >= (levels ? LevelsLook::kClockBanner : BigTypeLook::kNavTop) ? TouchKind::Banner : TouchKind::Clock, 0};
  const int left = levels ? LevelsLook::kRail : 0;
  if (levels && x < left) {
    if (y < LevelsLook::kTabTop) return {TouchKind::None, 0};
    const int tab = (y - LevelsLook::kTabTop) / LevelsLook::kTabHeight;
    return {TouchKind::Page, (uint8_t)(tab > 3 ? 3 : tab)};
  }
  if (s.banner && y >= (levels ? LevelsLook::bannerTop(s) : BigTypeLook::kNavTop)) return {TouchKind::Banner, 0};
  if (!levels && y >= BigTypeLook::kNavTop) return {TouchKind::Page, (uint8_t)(x / 80 > 3 ? 3 : x / 80)};

  if (s.screen == Screen::Media) {
    if (s.lyricsView || y < (levels ? 156 : 138)) return {TouchKind::Lyrics, 0};
    if (levels) {
      const int button = (x - left) / 68;
      return {button == 0 ? TouchKind::Previous : button == 1 ? TouchKind::PlayPause : button == 2 ? TouchKind::Next : TouchKind::Lyrics, 0};
    }
    return {x < 114 ? TouchKind::Previous : x < 206 ? TouchKind::PlayPause : TouchKind::Next, 0};
  }
  if (s.screen == Screen::Settings) {
    const int top = levels ? LevelsLook::kSettingsTop : s.look == Look::Gauges ? GaugesLook::kSettingsTop : BigTypeLook::kSettingsTop;
    if (y < top) {
      const int section = levels ? (x - left) / 91 : s.look == Look::Gauges ? (x - 8) / 101 : (x - 6) / 78;
      if (section > 2 && s.look == Look::BigType) return {TouchKind::None, 0};
      return {TouchKind::Section, (uint8_t)(section < 0 ? 0 : section > 2 ? 2 : section)};
    }
    if (!s.settingCount) return {TouchKind::None, 0};
    const int height = levels ? LevelsLook::settingHeight(s)
                     : s.look == Look::Gauges ? GaugesLook::settingHeight(s.settingCount) : BigTypeLook::settingHeight(s.settingCount);
    const int row = (y - top) / height;
    return {TouchKind::Setting, (uint8_t)(row >= s.settingCount ? s.settingCount - 1 : row)};
  }
  return {TouchKind::None, 0};
}
