#pragma once

#include <stdint.h>

// When music starts, the display opens Media. When it has been off for 10 s,
// Media goes back to Home. A shorter gap, like the one between two songs,
// changes nothing. Pages are numbered like Screen: Home 0, Plugins 1, Media 2,
// Settings 3.
class MusicFollow {
 public:
  static constexpr uint32_t kStopMs = 10000;
  static constexpr int kStay = -1;

  // Call on every loop pass. Returns the page to open, or kStay. The music is
  // tracked while disabled too, so switching it on waits for the next start.
  int update(uint32_t now, bool fresh, bool music, uint8_t page, bool enabled) {
    if (!fresh) {
      timing_ = false;  // Old data says nothing, so the 10 s start again.
      return kStay;
    }
    if (music) {
      const bool started = !on_;
      on_ = true;
      gap_ = false;
      timing_ = false;
      if (started && enabled && page != kMedia && page != kSettings) return kMedia;
      return kStay;
    }
    if (!on_) return kStay;
    if (!gap_) {
      gap_ = true;
      tapped_ = false;
    }
    if (!timing_) {
      timing_ = true;
      gapStart_ = now;
    }
    if (now - gapStart_ < kStopMs) return kStay;  // Unsigned: survives millis() overflow.
    on_ = false;
    gap_ = false;
    timing_ = false;
    if (enabled && !tapped_ && page == kMedia) return kHome;
    return kStay;
  }

  // The user chose a page. In a gap that choice outlasts the end of the gap.
  void tabTapped() {
    if (gap_) tapped_ = true;
  }

  // Music counts as playing, also in a gap that is still short.
  bool on() const { return on_; }

 private:
  static constexpr int kHome = 0;
  static constexpr int kMedia = 2;
  static constexpr int kSettings = 3;
  bool on_ = false;      // Music counts as playing.
  bool gap_ = false;     // It is off, but not for 10 s yet.
  bool timing_ = false;  // gapStart_ is valid.
  bool tapped_ = false;  // A tab was tapped in this gap.
  uint32_t gapStart_ = 0;
};
