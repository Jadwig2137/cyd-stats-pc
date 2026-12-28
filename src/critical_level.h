#pragma once

// The second level of a warning. It starts some way above the limit, but not above top while the
// limit is lower, and ends a little below its start, so a reading at the edge does not switch it.
class CriticalLevel {
 public:
  CriticalLevel(int above, int margin, int top) : above_(above), margin_(margin), top_(top) {}

  // An unknown value (NAN) ends it.
  bool update(float value, int limit) {
    const int start = larger(limit, limit + above_ < top_ ? limit + above_ : top_);
    on_ = value >= (on_ ? larger(limit, start - margin_) : start);
    return on_;
  }
  bool on() const { return on_; }

 private:
  static int larger(int a, int b) { return a > b ? a : b; }

  const int above_, margin_, top_;
  bool on_ = false;
};
