#pragma once

#include <stdint.h>
#include <string.h>

// The latest 32 sound levels as bar heights. Without new frames for 500 ms the
// bars sink to zero in eight steps.
class SpectrumBars {
 public:
  static constexpr uint8_t kBars = 32;
  static constexpr uint8_t kMaxHeight = 20;

  void receive(const uint8_t *levels, uint32_t now) {
    memcpy(levels_, levels, kBars);
    receivedAt_ = now;
  }

  // Call every 50 ms, also while the bars are hidden.
  void fade(uint32_t now) {
    if (now - receivedAt_ < kHoldMs) return;  // Unsigned: survives millis() overflow.
    for (uint8_t &level : levels_) level = level > kFadeStep ? level - kFadeStep : 0;
  }

  uint8_t height(uint8_t bar) const { return (levels_[bar] * kMaxHeight + 127) / 255; }

 private:
  static constexpr uint32_t kHoldMs = 500;
  static constexpr uint8_t kFadeStep = 32;
  uint8_t levels_[kBars] = {};
  uint32_t receivedAt_ = 0;
};
