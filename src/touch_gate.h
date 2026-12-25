#pragma once

#include <stdint.h>

// One touch = one action. After accept(), the gate stays closed until the touch
// line has been seen released for 60 ms, so a held finger or a bouncing IRQ
// line does not repeat the action.
class TouchGate {
 public:
  // Call on every loop pass, touched or not. True when a touch may be handled.
  bool ready(bool down, uint32_t now) {
    if (down) {
      released_ = false;
      return !locked_;
    }
    if (!released_) {
      released_ = true;
      releasedAt_ = now;
    } else if (now - releasedAt_ >= kReleaseMs) {  // Unsigned: survives millis() overflow.
      locked_ = false;
    }
    return false;
  }

  void accept() {
    locked_ = true;
    released_ = false;
  }

 private:
  static constexpr uint32_t kReleaseMs = 60;
  bool locked_ = false;
  bool released_ = false;
  uint32_t releasedAt_ = 0;
};
