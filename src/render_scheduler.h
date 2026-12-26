#pragma once

#include <Arduino.h>

enum RenderDirty : uint16_t {
  RENDER_NONE = 0,
  RENDER_HEADER = 1 << 0,
  RENDER_HOME = 1 << 1,
  RENDER_HOME_METRICS = 1 << 2,
  RENDER_PLUGIN = 1 << 3,
  RENDER_MEDIA_DETAILS = 1 << 4,
  RENDER_MEDIA_ARTWORK = 1 << 5,
  RENDER_MEDIA_PROGRESS = 1 << 6,
  RENDER_SETTINGS = 1 << 7,
  RENDER_MEDIA_LYRICS = 1 << 8,
  RENDER_MEDIA_FRAME = 1 << 9,
  RENDER_MEDIA_SPECTRUM = 1 << 10,
  RENDER_NAV = 1 << 11,
  RENDER_FULL = 1 << 15,
};

class RenderScheduler {
 public:
  void request(uint16_t regions) { pending_ |= regions; }
  bool hasPending() const { return pending_ != RENDER_NONE; }
  uint16_t take() {
    uint16_t result = pending_;
    pending_ = RENDER_NONE;
    return result;
  }

  void record(uint32_t durationMs, bool full) {
    lastRenderMs = durationMs;
    maxRenderMs = max(maxRenderMs, durationMs);
    totalRenderMs += durationMs;
    renderPasses++;
    if (full) fullRedraws++;
    else partialRedraws++;
  }

  void observeLoop(uint32_t now, uint32_t freeHeap) {
    if (lastLoopAt_ != 0) maxLoopGapMs = max(maxLoopGapMs, now - lastLoopAt_);
    lastLoopAt_ = now;
    if (minFreeHeap == 0 || freeHeap < minFreeHeap) minFreeHeap = freeHeap;
  }

  uint32_t averageRenderMs() const { return renderPasses ? totalRenderMs / renderPasses : 0; }

  uint32_t fullRedraws = 0;
  uint32_t partialRedraws = 0;
  uint32_t renderPasses = 0;
  uint32_t lastRenderMs = 0;
  uint32_t maxRenderMs = 0;
  uint32_t maxLoopGapMs = 0;
  uint32_t minFreeHeap = 0;

 private:
  uint16_t pending_ = RENDER_FULL;
  uint32_t lastLoopAt_ = 0;
  uint64_t totalRenderMs = 0;
};
