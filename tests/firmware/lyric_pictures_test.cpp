#include <stdio.h>
#include <stdlib.h>

#include <algorithm>
#include <string>
#include <vector>

#include "lyric_http.h"
#include "lyric_pictures.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

typedef std::vector<uint8_t> Bytes;
static Bytes message(uint32_t id, int kind, int set = 1, int width = 40, int height = 18, uint8_t fill = 0x1B) {
  Bytes out = {(uint8_t)id, (uint8_t)(id >> 8), (uint8_t)(id >> 16), (uint8_t)(id >> 24), (uint8_t)set, (uint8_t)kind,
               (uint8_t)width, (uint8_t)(width >> 8), (uint8_t)height};
  out.resize(out.size() + (size_t)(width + 3) / 4 * height, fill);
  return out;
}
static bool give(LyricPictures &store, const Bytes &data) { return store.receive(data.data(), data.size()); }
static std::string order(const LyricPictures &store) {
  char out[LyricPictures::kMaxOrder];
  const size_t length = store.order(out, sizeof(out));
  CHECK(length == strlen(out));
  return out;
}
static std::string need(const LyricPictures &store) {
  const std::string text = order(store);
  const size_t at = text.find("\"need\":");
  return at == std::string::npos ? "" : text.substr(at + 7, text.size() - at - 8);
}
static LyricsWindow window(std::vector<uint32_t> ids) {
  LyricsWindow out;
  float t = 0;
  for (uint32_t id : ids) out.add(t += 2, "line", id);
  return out;
}

static void checkOrders() {
  static LyricPictures store;
  CHECK(order(store).empty());
  store.want(window({11, 12, 13, 14, 15}), 1);
  CHECK(order(store) == "\"lyric_pictures\":{\"set\":1,\"width\":296,\"size\":28,\"height\":52,\"small\":16,\"center\":false,"
                        "\"need\":[[12,0],[13,0],[13,1],[11,1],[12,1],[14,0],[14,1]]}");
  store.want(window({11, 12, 13}), -1);
  CHECK(need(store) == "[[11,0],[11,1],[12,0],[12,1]]");
  // Lines without a picture and repeated ones.
  store.want(window({11, 0, 11, 11}), 1);
  CHECK(need(store) == "[[11,0],[11,1]]");
  store.want(window({0, 0, 0}), 0);
  CHECK(order(store).empty());
  store.want(LyricsWindow(), -1);
  CHECK(order(store).empty());
  // The longest order fits, and a smaller buffer is never overrun.
  store.use(2);
  store.want(window({4294967291u, 4294967292u, 4294967293u, 4294967294u}), 1);
  const size_t whole = order(store).size();
  CHECK(whole > 180 && whole + 1 < LyricPictures::kMaxOrder);
  for (size_t size = 0; size < 256; size++) {
    char out[257];
    memset(out, 'x', sizeof(out));
    const size_t length = store.order(out, size);
    CHECK(out[size] == 'x' && (length == 0 || length == whole));
    CHECK(length || size < whole + 8);
  }
}

static void checkStore() {
  static LyricPictures store;
  store.want(window({11, 12, 13, 14}), 1);
  CHECK(!store.find(12, 0));
  CHECK(give(store, message(12, 0, 1, 296, 52)));
  CHECK(need(store) == "[[13,0],[13,1],[11,1],[12,1],[14,0],[14,1]]");
  const Picture *picture = store.find(12, LyricPictures::kCurrent);
  CHECK(picture && picture->width == 296 && picture->height == 52 && picture->bits[0] == 0x1B && picture->bits[52 * 74 - 1] == 0x1B);
  CHECK(!store.find(12, LyricPictures::kNeighbour) && !store.find(0, 0));
  // The same picture again takes no second place.
  CHECK(give(store, message(12, 0, 1, 8, 20, 0xFF)) && store.find(12, 0)->width == 8);
  // The next packet repeats the window.
  store.want(window({11, 12, 13, 14}), 1);
  CHECK(store.find(12, 0));
  // One line further it is the previous line. Its large picture stays for the way up, but is not ordered.
  CHECK(give(store, message(12, 1)));
  store.want(window({12, 13, 14, 15}), 1);
  CHECK(store.find(12, 0) && store.find(12, 1) && need(store).find("[12,0]") == std::string::npos);

  // Too late, but not wrong.
  CHECK(give(store, message(11, 1)) && !store.find(11, 1));
  CHECK(give(store, message(13, 0, 2)) && !store.find(13, 0));
  // Damaged.
  Bytes data = message(13, 0);
  data.pop_back();
  CHECK(!give(store, data));
  data = message(13, 0);
  data.push_back(0);
  CHECK(!give(store, data));
  for (size_t length = 0; length < 9; length++) CHECK(!store.receive(data.data(), length));
  CHECK(!give(store, message(13, 2)) && !give(store, message(0, 0)));
  CHECK(!give(store, message(13, 0, 1, 0)) && !give(store, message(13, 0, 1, 40, 0)));
  CHECK(!give(store, message(13, 0, 1, 297, 10)) && !give(store, message(13, 0, 1, 40, 53)) && !give(store, message(13, 1, 1, 40, 19)));
  CHECK(!store.find(13, 0) && !store.find(13, 1));

  // A new look needs other sizes.
  store.use(1);
  CHECK(store.find(12, 1));
  store.use(3);
  CHECK(!store.find(12, 1) && order(store).empty());
  store.want(window({12, 13, 14, 15}), 1);
  CHECK(order(store).find("\"set\":3,\"width\":256,\"size\":28,\"height\":50,\"small\":15,\"center\":false") != std::string::npos);
  CHECK(!give(store, message(13, 0, 3, 257, 10)) && give(store, message(13, 0, 3, 256, 50)) && store.find(13, 0));
}

// The large picture of the line that has just passed is there while the three lines ahead arrive, and goes a line later.
static void checkPassed() {
  static LyricPictures store;
  store.want(window({11, 12, 13, 14}), 1);
  CHECK(give(store, message(12, 0)));
  store.want(window({12, 13, 14, 15}), 1);
  CHECK(give(store, message(13, 0)) && give(store, message(14, 0)) && give(store, message(15, 0)));
  CHECK(store.find(12, 0) && store.find(13, 0) && store.find(14, 0) && store.find(15, 0));
  store.want(window({13, 14, 15, 16}), 1);
  CHECK(!store.find(12, 0) && store.find(13, 0));
}

// Every ordered picture finds a place, however the song moves.
static void checkWalk() {
  static LyricPictures store;
  uint32_t random = 7;
  const auto next = [&](uint32_t limit) { return (random = random * 1103515245u + 12345u) / 65536 % limit; };
  int line = 0;
  for (int step = 0; step < 2000; step++) {
    line = next(10) ? line + 1 : (int)next(200);
    std::vector<uint32_t> ids;
    for (int i = -1; i < 5; i++) ids.push_back(next(8) ? 1000 + (line + i) % 23 : 0);  // Some lines repeat, some have no picture.
    store.want(window(ids), (int)next(3) - 1 + 1);
    // Some pictures get lost.
    for (int round = 0; round < 2; round++) {
      const std::string before = need(store);
      for (size_t at = 0; (at = before.find('[', at + 1)) != std::string::npos;) {
        unsigned long id;
        unsigned kind;
        CHECK(sscanf(before.c_str() + at, "[%lu,%u]", &id, &kind) == 2);
        if (!round && !next(4)) continue;
        CHECK(give(store, message(id, kind, 1, 296, kind ? 18 : 52, (uint8_t)id)));
        const Picture *picture = store.find(id, kind);
        CHECK(picture && picture->bits[0] == (uint8_t)id);
      }
    }
    CHECK(order(store).empty());
  }
}

static void checkDrawing() {
  static Canvas canvas;
  // 0 1 2 3 | 3 0 0 0 | padding, three times.
  const uint8_t bits[] = {0x1B, 0xC0, 0x1B, 0xC0, 0x1B, 0xC0};
  const Picture picture = {bits, 5, 3};
  const auto pixel = [&](int x, int y) { return canvas.row(y)[x]; };
  const auto clear = [&] { canvas.begin(30); canvas.rect(0, 30, 320, 30, 0); };
  clear();
  canvas.picture(10, 40, picture, 0xFFFF);
  CHECK(pixel(10, 40) == 0 && pixel(13, 40) == 0xFFFF && pixel(14, 42) == 0xFFFF && pixel(15, 40) == 0);
  CHECK(pixel(11, 40) == mix(0, 0xFFFF, 11) && pixel(12, 41) == mix(0, 0xFFFF, 21));
  CHECK(pixel(13, 39) == 0 && pixel(13, 43) == 0);
  // Above and below the band, beyond the sides and outside clip().
  clear();
  canvas.picture(-3, 28, picture, 0xFFFF);
  canvas.picture(316, 58, picture, 0xFFFF);
  CHECK(pixel(0, 30) == 0xFFFF && pixel(1, 30) == 0xFFFF && pixel(0, 31) == 0);
  CHECK(pixel(319, 58) == 0xFFFF && pixel(319, 59) == 0xFFFF && pixel(0, 59) == 0);
  clear();
  canvas.clip(41, 1);
  canvas.picture(10, 40, picture, 0xFFFF);
  canvas.unclip();
  CHECK(pixel(13, 40) == 0 && pixel(13, 41) == 0xFFFF && pixel(13, 42) == 0);
}

static std::string base64(const Bytes &data) {
  static const char digits[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  std::string out;
  for (size_t i = 0; i < data.size(); i += 3) {
    const size_t left = data.size() - i;
    const uint32_t three = data[i] << 16 | (left > 1 ? data[i + 1] << 8 : 0) | (left > 2 ? data[i + 2] : 0);
    out += digits[three >> 18];
    out += digits[three >> 12 & 63];
    out += left > 1 ? digits[three >> 6 & 63] : '=';
    out += left > 2 ? digits[three & 63] : '=';
  }
  return out;
}

struct Request {
  std::string body;
  const std::string &arg(const char *name) const {
    CHECK(!strcmp(name, "plain"));
    return body;
  }
};

static void checkHttp() {
  Bytes got;
  int calls = 0;
  const auto status = [&](const std::string &body, bool authorized = true, bool accept = true) {
    Request request = {body};
    got.clear();
    return lyricHttpStatus(request, authorized, [&](const uint8_t *data, size_t length) {
      calls++;
      got.assign(data, data + length);
      return accept;
    });
  };
  // Every byte value and every length of the last group. A zero in the middle is no end.
  Bytes all;
  for (int i = 0; i < 256; i++) all.push_back((uint8_t)(i * 7));
  for (int i = 0; i < 3; i++, all.push_back(0)) CHECK(status(base64(all)) == 200 && got == all);
  Bytes largest(LyricPictures::kMaxMessage, 0xFF);
  CHECK(status(base64(largest)) == 200 && got == largest);
  CHECK(status(base64(all), true, false) == 400 && calls == 5);

  // None of these reaches the display.
  CHECK(status(base64(all), false) == 401);
  largest.resize(largest.size() + 3);
  CHECK(status(base64(largest)) == 413);
  for (const char *text : {"", "=", "====", "A===", "AAA", "AAAAA", "AA=A", "AA==AAAA", "AAA*", "AA A", "AAA\n", "AA\xC3\xA9", "AA-_"}) CHECK(status(text) == 400);
  CHECK(calls == 5);

  // The whole way into the store.
  LyricPictures store;
  LyricsWindow window;
  window.add(0, "Hitotsu", 7);
  store.want(window, 0);
  Request request = {base64(message(7, LyricPictures::kCurrent))};
  const auto receive = [&](const uint8_t *data, size_t length) { return store.receive(data, length); };
  CHECK(lyricHttpStatus(request, true, receive) == 200 && store.find(7, LyricPictures::kCurrent));
  request.body = base64(Bytes(20, 1));
  CHECK(lyricHttpStatus(request, true, receive) == 400);
}

int main() {
  checkOrders();
  checkStore();
  checkPassed();
  checkWalk();
  checkDrawing();
  checkHttp();
  puts("lyric_pictures_test passed");
}
