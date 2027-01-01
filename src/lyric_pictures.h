#pragma once

#include <stdio.h>
#include <string.h>

#include "canvas.h"
#include "lyrics_window.h"

// The lines around the current one as pictures from the PC. The display orders what it is missing with
// every answer to telemetry, so neither side has to remember what the other one has.
class LyricPictures {
 public:
  enum Kind : uint8_t { kCurrent = 0, kNeighbour = 1 };
  static constexpr int kCurrentPlaces = 4, kNeighbourPlaces = 4, kPlaces = kCurrentPlaces + kNeighbourPlaces;
  static constexpr size_t kHead = 9, kCurrentBytes = 296 / 4 * 52, kNeighbourBytes = 296 / 4 * 18;
  static constexpr size_t kMaxMessage = kHead + kCurrentBytes;
  static constexpr size_t kMaxOrder = 256;

  // The sizes belong to a look: 1 = Big type, 2 = Gauges, 3 = Levels. Pictures for another look are useless.
  void use(uint8_t set) {
    if (set == set_) return;
    set_ = set;
    wanted_ = 0;
    for (Place &place : places_) place.id = 0;
  }

  // Asks for the lines around the current one, -1 before the first. The most urgent come first, and there are
  // two lines in advance, so that a picture is there before its line. Everything else makes room.
  void want(const LyricsWindow &window, int current) {
    wanted_ = 0;
    add(window.id(current), kCurrent);
    add(window.id(current + 1), kCurrent);
    add(window.id(current + 1), kNeighbour);
    add(window.id(current - 1), kNeighbour);
    add(window.id(current), kNeighbour);
    add(window.id(current + 2), kCurrent);
    add(window.id(current + 2), kNeighbour);
    // The large picture of the line that has just been current stays while there is a place for it: it shrinks
    // on its way up.
    const uint32_t passed = window.id(current - 1);
    for (int i = 0; i < kPlaces; i++) {
      if (places_[i].id && !wants(places_[i].id, kindOf(i)) && !(kindOf(i) == kCurrent && places_[i].id == passed)) places_[i].id = 0;
    }
  }

  // False for a damaged message. One that comes too late is fine and changes nothing.
  bool receive(const uint8_t *data, size_t length) {
    if (length < kHead) return false;
    const uint32_t id = data[0] | (uint32_t)data[1] << 8 | (uint32_t)data[2] << 16 | (uint32_t)data[3] << 24;
    const uint8_t set = data[4], kind = data[5], height = data[8];
    const uint16_t width = data[6] | data[7] << 8;
    if (!id || kind > kNeighbour || !width || !height || length != kHead + (size_t)(width + 3) / 4 * height) return false;
    if (set != set_ || !wants(id, kind)) return true;
    const Sizes sizes = sizesOf(set_);
    if (width > sizes.width || height > (kind == kCurrent ? sizes.height : sizes.small + 2)) return false;
    int free = -1;
    for (int i = 0; i < kPlaces; i++) {
      if (kindOf(i) != kind) continue;
      if (places_[i].id == id) { free = i; break; }
      if (!places_[i].id && free < 0) free = i;
    }
    if (free < 0) return true;  // Cannot happen: there are more places than lines to ask for.
    memcpy(bitsOf(free), data + kHead, length - kHead);
    places_[free].id = id;
    places_[free].picture.bits = bitsOf(free);
    places_[free].picture.width = width;
    places_[free].picture.height = height;
    return true;
  }

  // Null when the picture is not there. Valid until the next want(), use() or receive().
  const Picture *find(uint32_t id, uint8_t kind) const {
    for (int i = 0; id && i < kPlaces; i++) {
      if (places_[i].id == id && kindOf(i) == kind) return &places_[i].picture;
    }
    return nullptr;
  }

  // Writes the member "lyric_pictures" for an answer. Returns its length, 0 when nothing is missing.
  size_t order(char *out, size_t size) const {
    if (size) out[0] = '\0';
    size_t length = 0;
    const Sizes sizes = sizesOf(set_);
    for (int i = 0; i < wanted_; i++) {
      if (find(wants_[i].id, wants_[i].kind)) continue;
      char text[128];
      if (!length) {
        length = snprintf(text, sizeof(text), "\"lyric_pictures\":{\"set\":%u,\"width\":%u,\"size\":28,\"height\":%u,\"small\":%u,\"center\":%s,\"need\":[",
                          (unsigned)set_, (unsigned)sizes.width, (unsigned)sizes.height, (unsigned)sizes.small, sizes.center ? "true" : "false");
        if (length + 3 > size) return 0;
        memcpy(out, text, length + 1);
      } else out[length++] = ',';
      const size_t more = snprintf(text, sizeof(text), "[%lu,%u]", (unsigned long)wants_[i].id, (unsigned)wants_[i].kind);
      if (length + more + 4 > size) {  // Room for a comma, the end and the zero.
        out[0] = '\0';
        return 0;
      }
      memcpy(out + length, text, more + 1);
      length += more;
    }
    if (length) {
      memcpy(out + length, "]}", 3);
      length += 2;
    }
    return length;
  }

 private:
  struct Sizes {
    uint16_t width;
    uint8_t height, small;
    bool center;
  };
  struct Want {
    uint32_t id;
    uint8_t kind;
  };
  struct Place {
    uint32_t id;  // 0 = empty.
    Picture picture;
  };

  static Sizes sizesOf(uint8_t set) {
    if (set == 2) return {284, 50, 15, true};
    if (set == 3) return {256, 50, 15, false};
    return {296, 52, 16, false};
  }
  static uint8_t kindOf(int place) { return place < kCurrentPlaces ? kCurrent : kNeighbour; }
  uint8_t *bitsOf(int place) {
    return place < kCurrentPlaces ? bits_ + place * kCurrentBytes
                                  : bits_ + kCurrentPlaces * kCurrentBytes + (place - kCurrentPlaces) * kNeighbourBytes;
  }

  bool wants(uint32_t id, uint8_t kind) const {
    for (int i = 0; i < wanted_; i++) if (wants_[i].id == id && wants_[i].kind == kind) return true;
    return false;
  }
  void add(uint32_t id, uint8_t kind) {
    if (!id || wants(id, kind)) return;
    wants_[wanted_].id = id;
    wants_[wanted_].kind = kind;
    wanted_++;
  }

  uint8_t set_ = 1;
  uint8_t wanted_ = 0;
  Want wants_[kPlaces] = {};
  Place places_[kPlaces] = {};
  uint8_t bits_[kCurrentPlaces * kCurrentBytes + kNeighbourPlaces * kNeighbourBytes];
};
