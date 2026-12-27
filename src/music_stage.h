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
  uint8_t dots = 0;  // 0: no dots. 1 to 3: the number still lit.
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
    // One dot for each third of the break still to come.
    if (!isnan(pause.left)) {
      const int thirds = (int)(3 * pause.left / pause.length);
      view.dots = 1 + (thirds < 2 ? thirds : 2);
    }
  }
  return view;
}
