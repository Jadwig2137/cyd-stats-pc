#pragma once

#include <stddef.h>
#include <stdint.h>

// Longest prefix, in bytes, that ends between UTF-8 characters and fits the width.
// measure(bytes) returns the width of that prefix with the ellipsis already added;
// it must not shrink as the prefix grows. Needs about log2(length) measurements.
template <typename Measure>
size_t fitPrefix(const char *text, size_t length, int width, Measure measure) {
  auto inside = [text](size_t index) { return ((uint8_t)text[index] & 0xC0) == 0x80; };
  size_t low = 0, high = length;  // The answer is in low..high, both between characters.
  while (low < high) {
    size_t middle = low + (high - low + 1) / 2;
    while (middle > low && inside(middle)) middle--;
    if (middle == low) {
      middle++;
      while (middle < high && inside(middle)) middle++;
    }
    if (measure(middle) <= width) low = middle;
    else {
      high = middle - 1;
      while (high > low && inside(high)) high--;
    }
  }
  return low;
}
