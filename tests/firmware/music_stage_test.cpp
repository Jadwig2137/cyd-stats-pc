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
  CHECK(musicStage(ready, at(12)).stage == Stage::Break && musicStage(ready, at(12)).dots == 3);
  CHECK(musicStage(ready, at(7.9f)).dots == 2 && musicStage(ready, at(3.9f)).dots == 1);
  CHECK(musicStage(ready, at(8)).dots == 3 && musicStage(ready, at(4)).dots == 2);  // A dot goes out after its third.
  CHECK(musicStage(ready, outro).stage == Stage::Break && musicStage(ready, outro).dots == 0);
  CHECK(musicStage({true, true, false, true}, none).stage == Stage::Break);   // Searching.
  CHECK(musicStage({true, true, false, true}, none).dots == 0);
  CHECK(musicStage({true, true, false, true}, at(12)).dots == 0);             // Old lines do not count.
  CHECK(musicStage({true, true, false, false}, at(12)).stage == Stage::Cover);
  CHECK(musicStage({true, true, false, false}, none).stage == Stage::Cover);  // No lyrics exist.
  CHECK(musicStage({true, false, false, false}, none).stage == Stage::None);  // "Enable lyrics in Sources" stays.
  CHECK(musicStage({false, true, false, false}, none).stage == Stage::None);  // Nothing is playing.
  puts("music_stage_test: OK");
  return 0;
}
