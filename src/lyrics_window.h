#pragma once

#include <math.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

// End of the UTF-8 character that starts at index.
inline size_t nextCharacter(const char *text, size_t index) {
  if (text[index]) index++;
  while (((uint8_t)text[index] & 0xC0) == 0x80) index++;
  return index;
}

// Line index for each slot on the screen, -1 for a blank slot.
struct LyricsSelection {
  int8_t previous, current, next;
};

// The timed lines around the current position. A new window arrives every
// second, so the storage is fixed and never touches the heap.
class LyricsWindow {
 public:
  static constexpr uint8_t kMaxLines = 6;
  static constexpr uint8_t kMaxCharacters = 180;
  // The fonts and the desktop app stop at U+017F: at most two bytes per character.
  static constexpr size_t kMaxBytes = kMaxCharacters * 2;

  void clear() { count_ = 0; }
  uint8_t count() const { return count_; }
  const char *text(int index) const { return index >= 0 && index < count_ ? lines_[index].text : ""; }

  // False when the line is skipped and the window stays as it was.
  bool add(float seconds, const char *text) {
    if (!text || count_ >= kMaxLines) return false;
    if (!(seconds >= -10.0f && seconds <= 604800.0f)) return false;  // Also false for NAN.
    if (count_ && seconds <= lines_[count_ - 1].seconds) return false;
    lines_[count_].seconds = seconds;
    copy(lines_[count_].text, text);
    count_++;
    return true;
  }

  // An unknown position (NAN) counts as before the first line.
  LyricsSelection select(float position) const {
    int current = -1;
    while (current + 1 < count_ && lines_[current + 1].seconds <= position) current++;
    LyricsSelection shown;
    shown.previous = current > 0 ? current - 1 : -1;
    shown.current = current;
    shown.next = current + 1 < count_ ? current + 1 : -1;
    return shown;
  }

 private:
  struct Line {
    float seconds;
    char text[kMaxBytes + 1];
  };

  static void copy(char *target, const char *source) {
    size_t length = 0;
    while (*source == ' ') source++;
    for (uint8_t characters = 0; *source && characters < kMaxCharacters; characters++) {
      size_t size = nextCharacter(source, 0);
      if (length + size > kMaxBytes) break;
      memcpy(target + length, source, size);
      // The smooth font treats a line break as a cursor move.
      if ((uint8_t)target[length] < ' ') target[length] = ' ';
      length += size;
      source += size;
    }
    target[length] = '\0';
  }

  Line lines_[kMaxLines];
  uint8_t count_ = 0;
};

// Telemetry corrects the extrapolated position every second. Holding still on
// small steps back keeps a line from flipping to the previous one and forth.
class LyricsClock {
 public:
  float follow(float position) {
    if (!(position < held_ && held_ - position < kHoldSeconds)) held_ = position;
    return held_;
  }

 private:
  static constexpr float kHoldSeconds = 0.5f;
  float held_ = NAN;
};

// Word wrap for two lines. measure(bytes) returns the width of that many leading
// bytes. Returns the length of the first line; the second one starts at rest.
// A single word wider than the line is split between characters.
template <typename Measure>
size_t wrapLine(const char *text, int width, Measure measure, size_t &rest) {
  const size_t length = strlen(text);
  rest = length;
  if (measure(length) <= width) return length;
  size_t fits = 0, wordEnd = 0;
  while (fits < length) {
    if (text[fits] == ' ' && fits && text[fits - 1] != ' ') wordEnd = fits;
    size_t end = nextCharacter(text, fits);
    if (measure(end) > width) break;
    fits = end;
  }
  rest = wordEnd ? wordEnd : fits;
  size_t first = rest;
  while (text[rest] == ' ') rest++;
  return first;
}
