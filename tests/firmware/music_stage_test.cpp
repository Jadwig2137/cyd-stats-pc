#include <math.h>
#include <stdio.h>
#include <stdlib.h>

#include "music_stage.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

int main() {
  const LyricsBreak none, outro{true, NAN, NAN};
  const auto at = [](float left) { return LyricsBreak{true, left, 12}; };
  const StageInput ready{true, true, true, false};
  CHECK(musicStage(ready, none).stage == Stage::None);
  CHECK(musicStage(ready, at(12)).stage == Stage::Break && musicStage(ready, at(12)).dots == 0);
  // They count up, one more after each quarter, so that all three are lit before the line.
  CHECK(musicStage(ready, at(9.1f)).dots == 0 && musicStage(ready, at(8.9f)).dots == 1);
  CHECK(musicStage(ready, at(6.1f)).dots == 1 && musicStage(ready, at(5.9f)).dots == 2);
  CHECK(musicStage(ready, at(3.1f)).dots == 2 && musicStage(ready, at(2.9f)).dots == 3);
  CHECK(musicStage(ready, at(0)).dots == 3);
  CHECK(musicStage(ready, outro).stage == Stage::Break && musicStage(ready, outro).dots == StageView::kNoDots);
  CHECK(musicStage({true, true, false, true}, none).stage == Stage::Break);   // Searching.
  CHECK(musicStage({true, true, false, true}, none).dots == StageView::kNoDots);
  CHECK(musicStage({true, true, false, true}, at(12)).dots == StageView::kNoDots);  // Old lines do not count.
  CHECK(musicStage({true, true, false, false}, at(12)).stage == Stage::Cover);
  CHECK(musicStage({true, true, false, false}, none).stage == Stage::Cover);  // No lyrics exist.
  CHECK(musicStage({true, false, false, false}, none).stage == Stage::None);  // "Enable lyrics in Sources" stays.
  CHECK(musicStage({false, true, false, false}, none).stage == Stage::None);  // Nothing is playing.
  puts("music_stage_test: OK");
  return 0;
}
