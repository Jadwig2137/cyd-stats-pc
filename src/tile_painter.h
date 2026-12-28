#pragma once

#include "canvas.h"

// Draws the screen band by band in memory and sends only the tiles that differ from
// what the panel already shows. Nothing is ever erased on the panel itself.
class TilePainter {
 public:
  static constexpr int kTileWidth = 16, kTileHeight = 10;
  static constexpr int kColumns = Canvas::kWidth / kTileWidth, kRows = Canvas::kHeight / kTileHeight;

  // The panel no longer shows what was sent, so the next paint sends everything.
  void forget() { memset(known_, 0, sizeof(known_)); }

  // draw(canvas) draws the whole screen and is called once per band.
  // push(x, y, width, height, pixels) gets rows that are Canvas::kWidth pixels apart.
  // Tile rows above top are neither sent nor remembered, so the next full paint sends them.
  // Returns the number of pixels sent.
  template <typename Draw, typename Push>
  uint32_t paint(Canvas &canvas, Draw draw, Push push, int top = 0, int bottom = Canvas::kHeight) {
    uint32_t sent = 0;
    for (int band = top / Canvas::kBand * Canvas::kBand; band < bottom; band += Canvas::kBand) {
      canvas.begin(band);
      draw(canvas);
      for (int y = band; y < band + Canvas::kBand; y += kTileHeight) {
        if (y + kTileHeight > top) sent += sendRow(canvas, y, push);
      }
    }
    return sent;
  }

 private:
  template <typename Push>
  uint32_t sendRow(const Canvas &canvas, int y, Push push) {
    const int row = y / kTileHeight;
    uint32_t sent = 0;
    int first = -1;
    for (int column = 0; column <= kColumns; column++) {
      bool changed = false;
      if (column < kColumns) {
        const uint32_t hash = tileHash(canvas, column * kTileWidth, y);
        changed = !known_[row] || hash != hashes_[row][column];
        hashes_[row][column] = hash;
      }
      if (changed && first < 0) first = column;
      if (!changed && first >= 0) {
        const int x = first * kTileWidth, width = (column - first) * kTileWidth;
        push(x, y, width, kTileHeight, canvas.row(y) + x);
        sent += width * kTileHeight;
        first = -1;
      }
    }
    known_[row] = true;
    return sent;
  }

  static uint32_t tileHash(const Canvas &canvas, int x, int y) {
    uint32_t hash = 2166136261u;
    for (int j = 0; j < kTileHeight; j++) {
      const uint16_t *line = canvas.row(y + j) + x;
      for (int i = 0; i < kTileWidth; i += 2) {
        hash = (hash ^ (line[i] | (uint32_t)line[i + 1] << 16)) * 16777619u;
        hash ^= hash >> 15;
      }
    }
    return hash;
  }

  uint32_t hashes_[kRows][kColumns] = {};
  bool known_[kRows] = {};
};
