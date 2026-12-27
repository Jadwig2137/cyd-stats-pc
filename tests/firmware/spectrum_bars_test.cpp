#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "spectrum_bars.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

int main() {
  uint8_t levels[SpectrumBars::kBars] = {};
  levels[0] = 255;
  levels[1] = 128;
  levels[2] = 6;
  levels[3] = 7;
  levels[31] = 40;
  {
    SpectrumBars bars;
    for (uint8_t bar = 0; bar < SpectrumBars::kBars; bar++) CHECK(bars.level(bar) == 0);
    bars.receive(levels, 1000);
    CHECK(bars.level(0) == 255);
    CHECK(bars.level(1) == 128);
    CHECK(bars.level(2) == 6);
    CHECK(bars.level(3) == 7);
    CHECK(bars.level(30) == 0);
    CHECK(bars.level(31) == 40);
  }
  {
    SpectrumBars bars;
    bars.receive(levels, 1000);
    for (uint32_t now = 1000; now < 1500; now += 50) bars.fade(now);
    CHECK(bars.level(0) == 255);  // Held for 500 ms.
    uint8_t last = bars.level(0);
    int steps = 0;
    for (uint32_t now = 1500; bars.level(0) > 0; now += 50, steps++) {
      bars.fade(now);
      CHECK(bars.level(0) < last);
      last = bars.level(0);
    }
    CHECK(steps == 8);
    for (uint8_t bar = 0; bar < SpectrumBars::kBars; bar++) CHECK(bars.level(bar) == 0);
    bars.receive(levels, 5000);  // A new frame shows at once.
    bars.fade(5000);
    CHECK(bars.level(0) == 255);
  }
  {
    SpectrumBars bars;
    bars.receive(levels, 0xFFFFFF00u);
    bars.fade(0x000000F3u);  // 499 ms across the millis() overflow.
    CHECK(bars.level(0) == 255);
    bars.fade(0x000000F4u);
    CHECK(bars.level(0) < 255);
  }
  puts("spectrum_bars_test: OK");
  return 0;
}
