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

// A stretch with nothing to sing: before the first line or on an empty one.
// left and length are NAN when no line with text follows.
struct LyricsBreak {
  bool active = false;
  float left = NAN, length = NAN;
};

// The timed lines around the current position. A new window arrives every
// second, so the storage is fixed and never touches the heap.
class LyricsWindow {
 public:
  static constexpr uint8_t kMaxLines = 6;
  static constexpr uint8_t kMaxCharacters = 180;
  static constexpr uint8_t kMaxWords = 32;  // With word times. A line with more has none.
  // The colour flows through a word until the next one starts, but not longer than this.
  static constexpr float kWordFlow = 0.7f;
  // The fonts and the desktop app stop at U+017F: at most two bytes per character.
  static constexpr size_t kMaxBytes = kMaxCharacters * 2;

  // A shorter break is not worth leaving the lyrics for.
  static constexpr float kMinBreak = 5;
  // The lyrics come back this long before the next line.
  static constexpr float kReturn = 1;

  void clear() { count_ = 0; }
  uint8_t count() const { return count_; }
  const char *text(int index) const { return index >= 0 && index < count_ ? lines_[index].text : ""; }
  // The number of the line's picture in its original script, 0 = none.
  uint32_t id(int index) const { return index >= 0 && index < count_ ? lines_[index].id : 0; }

  // The line has word times.
  bool timed(int index) const { return index >= 0 && index < count_ && lines_[index].words; }

  // Bytes of the text up to the first word that has not started, so all of a line without word times.
  size_t sung(int index, float position) const {
    if (index < 0 || index >= count_) return 0;
    const Line &line = lines_[index];
    const int next = newest(line, position) + 1;
    return next < line.words ? line.byte[next] : strlen(line.text);
  }

  // The byte where the newest started word begins, 0 before the first one and without word times.
  size_t wordStart(int index, float position) const {
    if (!timed(index)) return 0;
    const int word = newest(lines_[index], position);
    return word < 0 ? 0 : lines_[index].byte[word];
  }

  // How much of the newest started word is sung, 0..1. It follows the position from the start of the word to
  // the start of the next one, for the last word to the next line. 0 before the first word, 1 without word times.
  float wordPart(int index, float position) const {
    if (!timed(index)) return 1;
    const Line &line = lines_[index];
    const int word = newest(line, position);
    if (word < 0) return 0;
    const float start = line.at[word] / 100.0f, since = position - line.seconds - start;
    float length = kWordFlow;
    // Of the words that start together this is the last one, so the next one is later.
    if (word + 1 < line.words) {
      const float gap = line.at[word + 1] / 100.0f - start;
      if (gap < length) length = gap;
    } else if (index + 1 < count_) {
      const float gap = lines_[index + 1].seconds - line.seconds - start;
      if (gap < length) length = gap;
    }
    if (!(since + 0.001f < length)) return 1;  // Also when the next line is there before the word.
    return since > 0 ? since / length : 0;
  }

  // words: "character:hundredths" for each word, joined by commas. The character is the one of text where
  // the word starts, the hundredths of a second count from the line. Damaged ones leave only the text.
  // False when the line is skipped and the window stays as it was.
  bool add(float seconds, const char *text, uint32_t id = 0, const char *words = nullptr) {
    if (!text || count_ >= kMaxLines) return false;
    if (!(seconds >= -10.0f && seconds <= 604800.0f)) return false;  // Also false for NAN.
    if (count_ && seconds <= lines_[count_ - 1].seconds) return false;
    lines_[count_].seconds = seconds;
    lines_[count_].id = id;
    copy(lines_[count_].text, text);
    // Leading spaces are dropped from the text, so the characters would no longer fit.
    lines_[count_].words = words && *text != ' ' ? readWords(lines_[count_], words) : 0;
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

  // Inactive without lyrics or with an unknown position (NAN).
  LyricsBreak breakAt(float position) const {
    LyricsBreak pause;
    if (!count_ || isnan(position)) return pause;
    const int current = select(position).current;
    if (current >= 0 && lines_[current].text[0]) return pause;
    int next = current + 1;
    while (next < count_ && !lines_[next].text[0]) next++;
    if (next >= count_) {
      pause.active = true;
      return pause;
    }
    // The app merges consecutive empty lines, so the current one is where the break began.
    // The window starts one line early, so its first line is the start of the song.
    const float start = current > 0 ? lines_[current].seconds : 0;
    const float left = lines_[next].seconds - position;
    const float length = lines_[next].seconds - start;
    if (length >= kMinBreak && left > kReturn) {
      pause.active = true;
      pause.left = left;
      pause.length = length;
    }
    return pause;
  }

 private:
  struct Line {
    float seconds;
    uint32_t id;
    char text[kMaxBytes + 1];
    uint8_t words;  // 0 = no word times.
    uint16_t byte[kMaxWords], at[kMaxWords];  // Where each word starts in the text, and hundredths after the line.
  };

  // The last word that has started, -1 before the first one and for NAN.
  static int newest(const Line &line, float position) {
    const float passed = position - line.seconds + 0.001f;  // A millisecond covers the rounding of floats.
    int word = -1;
    while (word + 1 < line.words && passed >= line.at[word + 1] / 100.0f) word++;
    return word;
  }

  // Digits up to 65535. False for anything else.
  static bool number(const char *&from, uint32_t &value) {
    if (*from < '0' || *from > '9') return false;
    for (value = 0; *from >= '0' && *from <= '9'; from++) {
      value = value * 10 + (uint32_t)(*from - '0');
      if (value > 65535) return false;
    }
    return true;
  }

  // The number of words, 0 for damaged word times.
  static uint8_t readWords(Line &line, const char *from) {
    size_t byte = 0;
    uint32_t character = 0;
    for (uint8_t count = 0; count < kMaxWords;) {
      uint32_t next, at;
      if (!number(from, next) || *from++ != ':' || !number(from, at)) return 0;
      if (count ? next <= character || at < line.at[count - 1] : next != 0) return 0;
      for (; character < next; character++) byte = nextCharacter(line.text, byte);
      if (!line.text[byte]) return 0;
      line.byte[count] = (uint16_t)byte;
      line.at[count++] = (uint16_t)at;
      if (!*from) return count;
      if (*from++ != ',') return 0;
    }
    return 0;
  }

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
