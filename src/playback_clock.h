#pragma once

#include <math.h>
#include <stdint.h>

// Track position between telemetry packets. A delay can only make a packet look
// old, so a packet ahead of the running position is trusted at once and one
// behind it is not: the running position stays until five packets in a row
// prove that it is ahead. While a track plays, a correction makes the position
// wait instead of stepping back, so a lyric line never flips to the previous one.
class PlaybackClock {
 public:
  // restart: another track, or the first packet after a stale period.
  void receive(float position, bool playing, bool restart, uint32_t now) {
    float elapsed = (now - receivedAt_) / 1000.0f;  // Unsigned: survives millis() overflow.
    float running = base_ + elapsed * rate();
    float behind = running - position;
    float advance = position - received_;
    // Packets are sent in order: one older than the last one, or one that lost a second on it, is a seek back.
    bool follow = !restart && playing && playing_ && behind > -kSeekSeconds && advance >= 0 &&
                  elapsed - advance < kSeekSeconds;  // Also false for NAN.
    playing_ = playing;
    receivedAt_ = now;
    received_ = position;
    base_ = position;
    if (!follow) {
      shown_ = NAN;
      speed_ = 1;
      late_ = 0;
      return;
    }
    // A running average of the playback speed; single delays barely move it.
    speed_ += kSpeedGain * (advance - speed_ * elapsed);
    if (behind <= 0 || behind >= kSeekSeconds) {
      late_ = 0;
      return;
    }
    leastBehind_ = late_ && leastBehind_ < behind ? leastBehind_ : behind;
    base_ = running;
    if (++late_ < kLatePackets) return;
    base_ -= leastBehind_;
    late_ = 0;
  }

  // NAN while unknown. elapsedMs counts from the last packet.
  float position(uint32_t elapsedMs) {
    if (!playing_) return base_;
    float position = base_ + elapsedMs / 1000.0f * rate();
    if (!(position < shown_)) shown_ = position;
    return shown_;
  }

 private:
  static constexpr float kSeekSeconds = 1.0f;
  static constexpr float kSpeedGain = 0.2f;
  static constexpr uint8_t kLatePackets = 5;

  // Delays below a second move the average by less than 0.15, so normal speed stays exact.
  float rate() const { return speed_ > 0.85f && speed_ < 1.15f ? 1.0f : speed_; }

  float base_ = NAN, received_ = NAN, shown_ = NAN;
  float speed_ = 1, leastBehind_ = 0;
  uint32_t receivedAt_ = 0;
  uint8_t late_ = 0;
  bool playing_ = false;
};
