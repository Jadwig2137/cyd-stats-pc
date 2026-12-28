#pragma once

#include <stdint.h>

class RenderScheduler {
 public:
  void request() { pending_ = true; }
  bool hasPending() const { return pending_; }
  void take() { pending_ = false; }

  // full: every pixel was sent.
  void record(uint32_t durationMs, bool full) {
    lastRenderMs = durationMs;
    maxRenderMs = max(maxRenderMs, durationMs);
    totalRenderMs += durationMs;
    renderPasses++;
    if (full) fullRedraws++;
    else partialRedraws++;
  }

  // Spectrum frames count on their own, because lastRenderMs sets the pace of movements.
  void recordSpectrum(uint32_t durationMs) {
    lastSpectrumRenderMs = durationMs;
    maxSpectrumRenderMs = max(maxSpectrumRenderMs, durationMs);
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
  uint32_t lastSpectrumRenderMs = 0;
  uint32_t maxSpectrumRenderMs = 0;
  uint32_t maxLoopGapMs = 0;
  uint32_t minFreeHeap = 0;

 private:
  static uint32_t max(uint32_t a, uint32_t b) { return a > b ? a : b; }

  bool pending_ = true;
  uint32_t lastLoopAt_ = 0;
  uint64_t totalRenderMs = 0;
};
