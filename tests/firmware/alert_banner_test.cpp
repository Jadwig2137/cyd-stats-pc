#include <stdio.h>
#include <stdlib.h>

#include <string>

#include "alert_banner.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

static std::string id(unsigned number) {
  char text[33];
  snprintf(text, sizeof(text), "%032x", number);
  return text;
}

static std::string body(int slot, const std::string &alertId, const char *level, bool wake, const char *detail = "") {
  return "{\"version\":2,\"page\":null,\"alert\":{\"id\":\"" + alertId + "\",\"slot\":" + std::to_string(slot) +
         ",\"level\":\"" + level + "\",\"title\":\"Title\",\"detail\":\"" + detail + "\",\"wake\":" +
         (wake ? "true" : "false") + "}}";
}

// The display as main.ino drives it: snapshots in, paints and taps out.
struct Screen {
  PluginPageState plugins;
  AlertBanner banner;
  bool homePage = true, fresh = true;

  Screen() { plugins.startSession(); }
  const PluginAlert &alert() const { return plugins.snapshot().alert; }
  void send(const std::string &text) { CHECK(plugins.receive(text.data(), text.size(), true)); }
  void clear() { send(R"({"version":2,"page":null,"alert":null})"); }
  bool pending() const { return banner.needsDraw(alert(), homePage); }
  bool paint() {
    bool shown = banner.draw(alert(), homePage);
    CHECK(!pending());
    return shown;
  }
  bool wakes() const { return banner.wakes(alert(), fresh); }
};

static void checkDrawing() {
  Screen screen;
  CHECK(!screen.pending() && !screen.paint());
  screen.send(body(0, id(1), "needs_you", true));
  CHECK(screen.pending() && screen.paint());
  screen.send(body(0, id(1), "needs_you", true));
  CHECK(!screen.pending());
  screen.send(body(0, id(1), "needs_you", true, "Changed"));
  CHECK(screen.pending() && screen.paint());
  screen.send(body(0, id(1), "slow", true, "Changed"));
  CHECK(screen.pending() && screen.paint());
  screen.send(body(1, id(2), "slow", true, "Changed"));
  CHECK(screen.pending() && screen.paint());

  screen.homePage = false;
  CHECK(!screen.paint() && !screen.banner.tap());
  screen.homePage = true;
  CHECK(screen.pending() && screen.paint());
  screen.clear();
  CHECK(screen.pending() && !screen.paint());

  screen.send(body(1, id(2), "slow", true));
  CHECK(screen.paint());
  screen.plugins.markStale();
  CHECK(screen.pending() && !screen.paint());
  screen.plugins.startSession();
  CHECK(!screen.pending());
  screen.send(body(1, id(2), "slow", true));
  CHECK(screen.paint());
  screen.plugins.startSession();
  CHECK(screen.pending() && !screen.paint());
}

static void checkDismissal() {
  Screen screen;
  CHECK(!screen.banner.tap());
  // An id of zeros must not look dismissed in an unused slot.
  screen.send(body(5, id(0), "slow", true));
  CHECK(!screen.banner.tap());  // Tabs are still on the screen.
  CHECK(screen.paint() && screen.banner.tap());
  CHECK(screen.pending() && screen.banner.tap());  // A second tap before the repaint is consumed too.
  CHECK(!screen.paint() && !screen.banner.tap());

  screen.send(body(5, id(0), "slow", true, "New detail"));
  CHECK(!screen.pending() && !screen.wakes());
  screen.clear();
  screen.plugins.markStale();
  screen.plugins.startSession();
  screen.send(body(5, id(0), "slow", true));
  CHECK(!screen.pending() && !screen.wakes());
  screen.send(body(6, id(0), "slow", true));  // Only the matching slot counts.
  CHECK(screen.pending());
  screen.send(body(5, id(1), "slow", true));
  CHECK(screen.pending() && screen.wakes() && screen.paint());

  // Tapping the old banner must neither navigate nor dismiss an alert not shown yet.
  screen.send(body(7, id(2), "needs_you", true));
  CHECK(screen.banner.tap() && screen.wakes() && screen.paint());
  screen.send(body(5, id(1), "slow", true));
  CHECK(!screen.paint());
  screen.send(body(7, id(2), "needs_you", true));
  CHECK(screen.paint());
  screen.clear();
  CHECK(screen.banner.tap() && !screen.paint());
  screen.send(body(7, id(2), "needs_you", true));
  CHECK(!screen.pending());

  // Every digit and both ends of the id take part in the comparison.
  const std::string full = "0123456789abcdeffedcba9876543210";
  screen.send(body(79, full, "slow", true));
  CHECK(screen.paint() && screen.banner.tap() && !screen.paint());
  for (size_t i = 0; i < full.size(); i++) {
    std::string other = full;
    other[i] = other[i] == 'f' ? '0' : 'f';
    screen.send(body(79, other, "slow", true));
    CHECK(screen.pending());
  }
  screen.send(body(79, full, "slow", true));
  CHECK(!screen.pending());
}

static void checkManyRequests() {
  Screen screen;
  screen.send(body(3, id(100), "slow", true));
  CHECK(screen.paint() && screen.banner.tap() && !screen.paint());
  for (int i = 0; i < 17; i++) {
    screen.send(body(16 + i, id(200 + i), "needs_you", true));
    CHECK(screen.wakes() && screen.paint() && screen.banner.tap());
    CHECK(!screen.wakes() && !screen.paint());
  }
  screen.send(body(3, id(100), "slow", true));
  CHECK(!screen.pending() && !screen.wakes());

  for (int slot = 0; slot < AlertBanner::kSlots; slot++) {
    screen.send(body(slot, id(1000 + slot), "slow", true));
    CHECK(screen.paint() && screen.banner.tap() && !screen.paint());
  }
  for (int slot = 0; slot < AlertBanner::kSlots; slot++) {
    screen.send(body(slot, id(1000 + slot), "slow", true));
    CHECK(!screen.pending());
  }
}

static void checkWaking() {
  Screen screen;
  CHECK(!screen.wakes());
  screen.send(body(0, id(1), "needs_you", false));
  CHECK(!screen.wakes() && screen.pending());
  screen.send(body(0, id(1), "needs_you", true));
  CHECK(screen.wakes());
  screen.homePage = false;  // Waking does not depend on the page.
  CHECK(screen.wakes() && !screen.pending());
  screen.homePage = true;
  screen.fresh = false;
  CHECK(!screen.wakes());
  screen.fresh = true;
  screen.send(body(1, id(2), "slow", false));
  CHECK(!screen.wakes());
  screen.send(body(1, id(2), "slow", true));
  CHECK(screen.wakes());
  screen.clear();
  CHECK(!screen.wakes());
  screen.send(body(1, id(2), "slow", true));
  screen.plugins.markStale();
  CHECK(!screen.wakes());
  screen.plugins.startSession();
  screen.send(body(1, id(2), "finished", false));
  CHECK(!screen.wakes() && screen.paint());
  PluginAlert finished = screen.alert();
  finished.wake = true;
  CHECK(!screen.banner.wakes(finished, true));
}

static void checkClockOverflow() {
  const uint32_t limit = 30000;
  CHECK(!bothOlderThan(29999, 0, 0, limit) && bothOlderThan(30000, 0, 0, limit));
  CHECK(!bothOlderThan(100000, 99000, 0, limit) && !bothOlderThan(100000, 0, 99000, limit));
  CHECK(bothOlderThan(100000, 70000, 60000, limit));
  // Telemetry arrived after the overflow, the last touch came long before it.
  CHECK(!bothOlderThan(100000, 99500, 0xFFFF0000u, limit));
  CHECK(!bothOlderThan(500, 0xFFFFFF00u, 0xFFF00000u, limit));
  CHECK(bothOlderThan(40000, 0xFFFFFF00u, 0xFFF00000u, limit));
}

int main() {
  checkDrawing();
  checkDismissal();
  checkManyRequests();
  checkWaking();
  checkClockOverflow();
  printf("alert_banner_test: OK (%zu-byte state)\n", sizeof(AlertBanner));
}
