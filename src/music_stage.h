#pragma once

#include <math.h>
#include <stdint.h>

#include "lyrics_window.h"

// What takes the place of the lyrics on the Media page.
enum class Stage : uint8_t { None, Break, Cover };

struct StageInput {
  bool track, lyricsOn, lyricsReady, searching;
};

struct StageView {
  Stage stage = Stage::None;
  static const int8_t kNoDots = -1;
  int8_t dots = kNoDots;  // 0 to 3: the number that is lit.
};

// A large spectrum in breaks and while the lyrics are searched for, a large
// cover when the song has none.
inline StageView musicStage(const StageInput &in, const LyricsBreak &pause) {
  StageView view;
  if (!in.track || !in.lyricsOn) return view;
  if (!in.lyricsReady) {
    view.stage = in.searching ? Stage::Break : Stage::Cover;
  } else if (pause.active) {
    view.stage = Stage::Break;
    // They count up to the moment the lines return. Quarters, so that all three are lit for a while.
    if (!isnan(pause.left)) {
      const float early = LyricsWindow::kReturn;
      const int quarters = (int)(4 * (pause.left - early) / (pause.length - early));  // Still to come.
      view.dots = 3 - (quarters < 3 ? quarters : 3);
    }
  }
  return view;
}
