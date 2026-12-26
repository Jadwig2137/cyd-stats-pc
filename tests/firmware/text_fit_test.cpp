#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

#include <string>

#include "text_fit.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

static uint32_t seed = 2026;
static uint32_t random(uint32_t limit) {
  seed = seed * 1664525u + 1013904223u;
  return (seed >> 8) % limit;
}

static bool continuation(char value) { return ((uint8_t)value & 0xC0) == 0x80; }

// Uneven like the real fonts: 1 to 16 px, the last character by its ink instead of its advance.
static int textWidth(const std::string &text) {
  int width = 0;
  for (size_t index = 0; index < text.size();) {
    uint32_t code = (uint8_t)text[index++];
    while (index < text.size() && continuation(text[index])) code = code * 64 + ((uint8_t)text[index++] & 0x3F);
    int advance = 1 + code * 7 % 16;
    width += index < text.size() ? advance : advance + (int)(code % 4) - 1;
  }
  return width;
}

// The loop fitText used up to 4.0.0: drop one character and measure everything again.
static std::string dropOneByOne(std::string value, int width) {
  if (textWidth(value) <= width) return value;
  while (value.size() && textWidth(value + "...") > width) {
    size_t index = value.size() - 1;
    while (index > 0 && continuation(value[index])) index--;
    value.resize(index);
  }
  return value + "...";
}

static std::string fitted(const std::string &value, int width, int &calls) {
  if (textWidth(value) <= width) return value;
  size_t length = fitPrefix(value.c_str(), value.size(), width, [&](size_t bytes) {
    CHECK(bytes <= value.size());
    calls++;
    return textWidth(value.substr(0, bytes) + "...");
  });
  return value.substr(0, length) + "...";
}

static std::string randomText(uint32_t characters) {
  static const char *const wide[] = {"\xC5\x82", "\xC4\x85", "\xC3\xB3", "\xC5\xBC", "\xE2\x82\xAC", "\xE2\x80\x99", "\xF0\x9F\x8E\xB5"};
  std::string text;
  for (uint32_t index = 0; index < characters; index++) {
    if (random(3)) text += (char)(' ' + random(95));
    else text += wide[random(7)];
  }
  return text;
}

int main() {
  int cut = 0;
  for (int round = 0; round < 20000; round++) {
    std::string text = randomText(random(181));
    int width = random(400), calls = 0;
    std::string expected = dropOneByOne(text, width);
    CHECK(fitted(text, width, calls) == expected);
    CHECK(calls <= 10);
    if (expected != text) cut++;
  }
  CHECK(cut > 10000);
  for (int round = 0; round < 20000; round++) {
    // Broken UTF-8, also starting or ending in the middle of a character.
    std::string text;
    for (uint32_t index = random(60); index > 0; index--) text += (char)(1 + random(255));
    int width = random(200), calls = 0;
    CHECK(fitted(text, width, calls) == dropOneByOne(text, width));
  }
  {
    size_t length = fitPrefix("abcdef", 6, 30, [](size_t bytes) { return (int)bytes * 10; });
    CHECK(length == 3);
    CHECK(fitPrefix("abcdef", 6, 60, [](size_t bytes) { return (int)bytes * 10; }) == 6);
    CHECK(fitPrefix("abcdef", 6, 5, [](size_t bytes) { return (int)bytes * 10; }) == 0);
    CHECK(fitPrefix("", 0, 5, [](size_t) { return 10; }) == 0);
    CHECK(fitPrefix("\xC5\x82\xC5\x82", 4, 30, [](size_t bytes) { return (int)bytes * 10; }) == 2);
  }
  puts("text_fit_test: OK");
  return 0;
}
