#pragma once

#include <initializer_list>
#include <math.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#include "font.h"
#include "text_fit.h"
#include "ui_fonts.h"

constexpr uint16_t rgb(uint32_t hex) {
  return (uint16_t)((hex >> 8 & 0xF800) | (hex >> 5 & 0x07E0) | (hex >> 3 & 0x001F));
}

// Alpha 0..32 mixes from a towards b.
inline uint16_t mix(uint16_t a, uint16_t b, uint32_t alpha) {
  const uint32_t mask = 0x07E0F81F;
  uint32_t from = (a | (uint32_t)a << 16) & mask, to = (b | (uint32_t)b << 16) & mask;
  uint32_t mixed = (from + (((to - from) * alpha) >> 5)) & mask;
  return (uint16_t)(mixed | mixed >> 16);
}

enum class Align : uint8_t { Left, Center, Right };

// A line of text drawn on the PC, 2 bits of coverage per pixel, the first pixel in the highest bits.
// Rows are padded to a whole byte.
struct Picture {
  const uint8_t *bits;
  uint16_t width;
  uint8_t height;
};

// Draws on one horizontal band of the screen in memory. All coordinates are screen
// coordinates; anything outside the band is clipped.
class Canvas {
 public:
  static constexpr int kWidth = 320, kHeight = 240, kBand = 30;

  void begin(int top) {
    top_ = top;
    unclip();
  }
  // Limits drawing to these screen rows until unclip().
  void clip(int y, int height) {
    from_ = y > top_ ? y : top_;
    to_ = y + height < top_ + kBand ? y + height : top_ + kBand;
  }
  void unclip() {
    from_ = top_;
    to_ = top_ + kBand;
  }
  const uint16_t *row(int y) const { return &pixels_[(y - top_) * kWidth]; }
  bool touches(int y, int height) const { return y < to_ && y + height > from_; }

  void rect(int x, int y, int width, int height, uint16_t color) {
    int x1 = x + width, y1 = y + height;
    if (x < 0) x = 0;
    if (x1 > kWidth) x1 = kWidth;
    if (y < from_) y = from_;
    if (y1 > to_) y1 = to_;
    for (; y < y1; y++) {
      uint16_t *line = at(0, y);
      for (int i = x; i < x1; i++) line[i] = color;
    }
  }

  void roundRect(int x, int y, int width, int height, int radius, uint16_t color) {
    if (!touches(y, height)) return;
    if (radius * 2 > height) radius = height / 2;
    if (radius * 2 > width) radius = width / 2;
    rect(x, y + radius, width, height - 2 * radius, color);
    for (int i = 0; i < radius; i++) {
      for (int half = 0; half < 2; half++) {
        int line = half ? y + height - 1 - i : y + i;
        if (!touches(line, 1)) continue;
        rect(x + radius, line, width - 2 * radius, 1, color);
        for (int j = 0; j < radius; j++) {
          uint32_t alpha = corner(radius, j, i);
          blend(x + j, line, color, alpha);
          blend(x + width - 1 - j, line, color, alpha);
        }
      }
    }
  }

  void icon(Icon icon, int x, int y, int size, uint16_t color) {
    const uint8_t *bits = size == 14 ? kIcons14 : size == 20 ? kIcons20 : kIcons28;
    mask(bits + (size_t)icon * (size * size / 2), x, y, size, size, color);
  }

  static int textWidth(const Font &font, const char *text, size_t length = SIZE_MAX) {
    const char *end = length == SIZE_MAX ? text + strlen(text) : text + length;
    int width = 0;
    while (text < end) width += glyph(font, next(text)).advance;
    return width;
  }

  // y is the top of a line as high as the font size. Text that is too wide ends in "...".
  void text(int x, int y, int width, const Font &font, uint16_t color, const char *text, Align align = Align::Left) {
    shadedText(x, y, width, font, [color](size_t) { return color; }, text, align);
  }

  // Like text(), but colorAt(byte) gives the colour of the character that starts at that byte.
  // "..." has the colour of the last character before it.
  template <typename ColorAt>
  void shadedText(int x, int y, int width, const Font &font, ColorAt colorAt, const char *text, Align align = Align::Left) {
    if (!touches(y - font.size / 4, font.size + font.size / 2)) return;
    const Placed placed = place(x, width, font, text, align);
    int pen = placed.pen;
    const char *const start = text, *const end = text + placed.length;
    size_t last = 0;
    while (text < end) {
      last = (size_t)(text - start);
      pen = put(font, next(text), pen, y + font.baseline, colorAt(last));
    }
    for (int i = 0; placed.cut && i < 3; i++) pen = put(font, '.', pen, y + font.baseline, colorAt(last));
  }

  static constexpr int kSoftEdge = 14;

  // Like text() with three colours: the bytes before `from` are lit, those from `to` on are waiting, and
  // those between light up column by column behind a soft edge. span is the width of that stretch and
  // edge how far the edge has come from its left end, in sixteenths of a pixel: 0 leaves all of it
  // waiting, (span + kSoftEdge) * 16 lights all of it. "..." goes with the last character before it.
  void flowingText(int x, int y, int width, const Font &font, const char *text, Align align, size_t from, size_t to,
                   int span, int edge, uint16_t lit, uint16_t waiting) {
    if (!touches(y - font.size / 4, font.size + font.size / 2)) return;
    const Placed placed = place(x, width, font, text, align);
    const int left = placed.pen + textWidth(font, text, from < placed.length ? from : placed.length);
    // Columns outside the stretch take the share of its nearest end, so that overhanging pixels of
    // its letters are all waiting at the start and all lit at the end.
    const auto column = [&](int at) {
      const int inside = at < left ? left : at > left + span ? left + span : at;
      const int share = (left * 16 + edge - inside * 16) * 2 / kSoftEdge;  // Of 32.
      return share <= 0 ? waiting : share >= 32 ? lit : mix(waiting, lit, (uint32_t)share);
    };
    int pen = placed.pen;
    const char *const start = text, *const end = text + placed.length;
    size_t last = 0;
    const auto draw = [&](uint32_t code) {
      if (last >= from && last < to) pen = putColumns(font, code, pen, y + font.baseline, column);
      else pen = put(font, code, pen, y + font.baseline, last < from ? lit : waiting);
    };
    while (text < end) {
      last = (size_t)(text - start);
      draw(next(text));
    }
    for (int i = 0; placed.cut && i < 3; i++) draw('.');
  }

  // Coloured like text and moved like text: at any height and within clip().
  void picture(int x, int y, const Picture &picture, uint16_t color) {
    const int stride = (picture.width + 3) / 4;
    for (int j = 0; j < picture.height; j++) {
      if (!touches(y + j, 1)) continue;
      const uint8_t *line = picture.bits + j * stride;
      for (int i = 0; i < picture.width; i++) {
        if (!(i & 3) && !line[i / 4]) {
          i += 3;  // Four empty pixels.
          continue;
        }
        const uint32_t shade = line[i / 4] >> (6 - 2 * (i & 3)) & 3;
        if (shade) blend(x + i, y + j, color, (shade * 32 + 1) / 3);
      }
    }
  }

  // A ring segment with round ends. Angles are degrees clockwise from three o'clock.
  void arc(int cx, int cy, float radius, float thickness, float start, float sweep, uint16_t color) {
    if (sweep <= 0) return;
    const float half = thickness / 2, reach = radius + half + 1;
    if (!touches((int)(cy - reach), (int)(2 * reach) + 2)) return;
    const float kRadians = 0.01745329252f;
    const bool closed = sweep >= 360, wide = sweep > 180;
    const float sx = cosf(start * kRadians), sy = sinf(start * kRadians);
    const float ex = cosf((start + sweep) * kRadians), ey = sinf((start + sweep) * kRadians);
    const float inner = radius - half - 1, inner2 = inner > 0 ? inner * inner : 0, outer2 = reach * reach;
    int y0 = (int)(cy - reach), y1 = (int)(cy + reach) + 1, x0 = (int)(cx - reach), x1 = (int)(cx + reach) + 1;
    if (y0 < from_) y0 = from_;
    if (y1 > to_ - 1) y1 = to_ - 1;
    for (int y = y0; y <= y1; y++) {
      for (int x = x0; x <= x1; x++) {
        // The centre lies between pixels, so the ring is symmetric.
        const float px = x - cx + 0.5f, py = y - cy + 0.5f, d2 = px * px + py * py;
        if (d2 < inner2 || d2 > outer2) continue;
        const bool afterStart = sx * py - sy * px >= 0, afterEnd = ex * py - ey * px > 0;
        float cover;
        if (closed || (wide ? afterStart || !afterEnd : afterStart && !afterEnd)) cover = half + 0.5f - fabsf(sqrtf(d2) - radius);
        else {
          const float ax = px - sx * radius, ay = py - sy * radius, bx = px - ex * radius, by = py - ey * radius;
          const float a2 = ax * ax + ay * ay, b2 = bx * bx + by * by;
          cover = half + 0.5f - sqrtf(a2 < b2 ? a2 : b2);
        }
        if (cover > 0) blend(x, y, color, cover >= 1 ? 32 : (uint32_t)(cover * 32));
      }
    }
  }

  // Two pixels thick, for charts.
  void line(float x0, float y0, float x1, float y1, uint16_t color) {
    const float dx = x1 - x0, dy = y1 - y0, length2 = dx * dx + dy * dy;
    int top = (int)(y0 < y1 ? y0 : y1) - 2, bottom = (int)(y0 > y1 ? y0 : y1) + 2;
    if (top < from_) top = from_;
    if (bottom > to_ - 1) bottom = to_ - 1;
    for (int y = top; y <= bottom; y++) {
      for (int x = (int)(x0 < x1 ? x0 : x1) - 2; x <= (int)(x0 > x1 ? x0 : x1) + 2; x++) {
        float t = length2 > 0 ? ((x - x0) * dx + (y - y0) * dy) / length2 : 0;
        t = t < 0 ? 0 : t > 1 ? 1 : t;
        const float ax = x - x0 - t * dx, ay = y - y0 - t * dy;
        const float cover = 1.5f - sqrtf(ax * ax + ay * ay);
        if (cover > 0) blend(x, y, color, cover >= 1 ? 32 : (uint32_t)(cover * 32));
      }
    }
  }

  // A square picture of `size` source pixels, drawn at full or half size.
  void image(int x, int y, const uint16_t *source, int size, bool halved, int radius = 0, uint32_t alpha = 32) {
    const int shown = halved ? size / 2 : size;
    if (!touches(y, shown)) return;
    for (int j = 0; j < shown; j++) {
      if (!touches(y + j, 1)) continue;
      const uint16_t *line = source + (halved ? 2 * j : j) * size;
      for (int i = 0; i < shown; i++) {
        uint16_t color = line[i];
        if (halved) color = average(line + 2 * i, size, i, j);
        const int fromX = i < shown - 1 - i ? i : shown - 1 - i, fromY = j < shown - 1 - j ? j : shown - 1 - j;
        blend(x + i, y + j, color, fromX < radius && fromY < radius ? corner(radius, fromX, fromY) * alpha / 32 : alpha);
      }
    }
  }

 private:
  // The mean of 2x2 pixels. It falls between two shades most of the time, so neighbours round differently.
  static uint16_t average(const uint16_t *p, int size, int x, int y) {
    uint32_t sum = 0, green = 0;  // Red and blue share a sum, 11 bits apart.
    for (uint16_t color : {p[0], p[1], p[size], p[size + 1]}) {
      sum += color & 0xF81F;
      green += color & 0x07E0;
    }
    const uint32_t up = y & 1 ? (x & 1 ? 1 : 3) : (x & 1 ? 2 : 0);
    return (uint16_t)((((sum >> 11) + up) >> 2) << 11 | (((green >> 5) + up) >> 2) << 5 | (((sum & 0x7FF) + up) >> 2));
  }

  uint16_t *at(int x, int y) { return &pixels_[(y - top_) * kWidth + x]; }

  void blend(int x, int y, uint16_t color, uint32_t alpha) {
    if (!alpha || x < 0 || x >= kWidth || y < from_ || y >= to_) return;
    uint16_t *pixel = at(x, y);
    *pixel = alpha >= 32 ? color : mix(*pixel, color, alpha);
  }

  static uint32_t corner(int radius, int x, int y) {
    const float dx = radius - x - 0.5f, dy = radius - y - 0.5f, cover = radius + 0.5f - sqrtf(dx * dx + dy * dy);
    return cover <= 0 ? 0 : cover >= 1 ? 32 : (uint32_t)(cover * 32);
  }

  void mask(const uint8_t *bits, int x, int y, int width, int height, uint16_t color) {
    const int stride = (width + 1) / 2;
    for (int j = 0; j < height; j++) {
      if (!touches(y + j, 1)) continue;
      const uint8_t *line = bits + j * stride;
      for (int i = 0; i < width; i++) {
        const uint32_t level = i & 1 ? line[i / 2] & 15 : line[i / 2] >> 4;
        if (level) blend(x + i, y + j, color, (level * 34 + 8) >> 4);
      }
    }
  }

  int put(const Font &font, uint32_t code, int pen, int baseline, uint16_t color) {
    const Glyph &shape = glyph(font, code);
    if (shape.width) mask(font.bits + shape.offset, pen + shape.left, baseline - shape.top, shape.width, shape.height, color);
    return pen + shape.advance;
  }

  // put() with a colour for each column.
  template <typename ColumnColor>
  int putColumns(const Font &font, uint32_t code, int pen, int baseline, const ColumnColor &colorAt) {
    const Glyph &shape = glyph(font, code);
    const int stride = (shape.width + 1) / 2, x = pen + shape.left, y = baseline - shape.top;
    for (int i = 0; i < shape.width; i++) {
      const uint16_t color = colorAt(x + i);
      for (int j = 0; j < shape.height; j++) {
        const uint8_t pair = font.bits[shape.offset + j * stride + i / 2];
        const uint32_t level = i & 1 ? pair & 15 : pair >> 4;
        if (level) blend(x + i, y + j, color, (level * 34 + 8) >> 4);
      }
    }
    return pen + shape.advance;
  }

  // Where a line of text goes: how many of its bytes are shown, the left end and whether "..." follows.
  struct Placed {
    size_t length;
    int pen;
    bool cut;
  };
  static Placed place(int x, int width, const Font &font, const char *text, Align align) {
    size_t length = strlen(text);
    int used = textWidth(font, text);
    const bool cut = used > width && !font.digitsOnly;
    if (cut) {
      const int dots = textWidth(font, "...");
      length = fitPrefix(text, length, width, [&](size_t bytes) { return textWidth(font, text, bytes) + dots; });
      used = textWidth(font, text, length) + dots;
    }
    return {length, align == Align::Left ? x : align == Align::Right ? x + width - used : x + (width - used) / 2, cut};
  }

  // The order of the glyphs is set in tools/generate_fonts.py.
  static const Glyph &glyph(const Font &font, uint32_t code) {
    if (font.digitsOnly) return font.glyphs[code >= '0' && code <= '9' ? code - '0' : 10];
    if (code >= 0x20 && code < 0x180) return font.glyphs[code - 0x20];
    static const uint16_t extra[] = {0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2026, 0x20AC};
    for (int i = 0; i < 8; i++) if (extra[i] == code) return font.glyphs[0x160 + i];
    return font.glyphs[code < 0x20 ? 0 : '?' - 0x20];
  }

  // Decodes one UTF-8 character. Damaged input yields '?' and never reads past the end.
  static uint32_t next(const char *&text) {
    const uint8_t lead = (uint8_t)*text++;
    if (lead < 0x80) return lead;
    int more = lead >= 0xF0 ? 3 : lead >= 0xE0 ? 2 : lead >= 0xC0 ? 1 : 0;
    uint32_t code = more == 3 ? lead & 7 : more == 2 ? lead & 15 : lead & 31;
    if (!more) return '?';
    for (; more; more--) {
      if (((uint8_t)*text & 0xC0) != 0x80) return '?';
      code = code << 6 | ((uint8_t)*text++ & 0x3F);
    }
    return code;
  }

  uint16_t pixels_[kWidth * kBand];
  int top_ = 0, from_ = 0, to_ = kBand;
};
