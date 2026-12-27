#pragma once

#include <stdint.h>

// Glyphs hold 4-bit coverage, two pixels per byte, rows padded to a whole byte.
struct Glyph {
  uint32_t offset;
  uint8_t width, height, advance;
  int8_t left, top;  // From the pen position and from the baseline (up is positive).
};

struct Font {
  const Glyph *glyphs;
  const uint8_t *bits;
  uint8_t size, baseline;  // The baseline is measured from the top of a line `size` pixels high.
  bool digitsOnly;         // Holds only 0-9 and '-'.
};

enum class Icon : uint8_t {
  Home, Plugins, Media, Settings, Previous, Next, Play, Pause, Down, Up, Warning, Check, Agent,
  Cpu, Gpu, Memory, Clock, Sun, Moon, Cloud, Rain, Snow, Storm
};
