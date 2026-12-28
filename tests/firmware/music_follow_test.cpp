#include <initializer_list>
#include <stdio.h>
#include <stdlib.h>

#include "music_follow.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

// Feeds the rules the way display.h does: it opens the page they ask for.
struct Display {
  MusicFollow follow;
  uint8_t page = 0;
  bool enabled = true;
  void at(uint32_t now, bool music, bool fresh = true) {
    const int next = follow.update(now, fresh, music, page, enabled);
    if (next != MusicFollow::kStay) page = (uint8_t)next;
  }
  void tap(uint8_t tab) { page = tab; follow.tabTapped(); }
};

int main() {
  {
    // Music that already plays when the first data arrives is a start.
    Display d;
    d.at(0, true, false);
    CHECK(d.page == 0);
    d.at(1000, true);
    CHECK(d.page == 2);
  }
  {
    // Off for 10 s leads to Home, resuming leads back.
    Display d;
    d.at(0, true);
    d.at(5000, false);
    d.at(14999, false);
    CHECK(d.page == 2);
    d.at(15000, false);
    CHECK(d.page == 0);
    d.at(20000, true);
    CHECK(d.page == 2);
  }
  {
    // A gap between two songs is no new start for someone who chose Home.
    Display d;
    d.at(0, true);
    d.tap(0);
    d.at(5000, false);
    d.at(6000, true);
    CHECK(d.page == 0);
  }
  {
    // The same when Home is tapped inside the gap.
    Display d;
    d.at(0, true);
    d.at(5000, false);
    d.tap(0);
    d.at(9000, true);
    CHECK(d.page == 0);
  }
  {
    // A start while Plugins is open opens Media.
    Display d;
    d.tap(1);
    d.at(0, true);
    CHECK(d.page == 2);
  }
  // Only Media is left. Plugins and Settings stay open.
  for (int page : {1, 3}) {
    Display d;
    d.at(0, true);
    d.tap(page);
    d.at(1000, false);
    d.at(11000, false);
    CHECK(d.page == page);
  }
  {
    // A start while Settings is open is skipped, not saved.
    Display d;
    d.tap(3);
    d.at(0, true);
    CHECK(d.page == 3);
    d.tap(0);
    d.at(1000, true);
    CHECK(d.page == 0);
  }
  {
    // Tapping Media during the 10 s keeps it. The next stop works again.
    Display d;
    d.at(0, true);
    d.at(1000, false);
    d.tap(2);
    d.at(11000, false);
    CHECK(d.page == 2);
    d.at(12000, true);
    d.at(13000, false);
    d.at(23000, false);
    CHECK(d.page == 0);
  }
  {
    // A tap while the music plays does not cancel the later return.
    Display d;
    d.at(0, true);
    d.tap(2);
    d.at(1000, false);
    d.at(11000, false);
    CHECK(d.page == 0);
  }
  {
    // Without fresh data nothing happens, and the 10 s start again afterwards.
    Display d;
    d.at(0, true);
    d.at(1000, false);
    d.at(60000, false, false);
    CHECK(d.page == 2);
    d.at(61000, false);
    d.at(70999, false);
    CHECK(d.page == 2);
    d.at(71000, false);
    CHECK(d.page == 0);
  }
  {
    // A tab tapped inside the 10 s still cancels the return after a lost connection.
    Display d;
    d.at(0, true);
    d.at(1000, false);
    d.tap(2);
    d.at(2000, false, false);
    d.at(3000, false);
    d.at(13000, false);
    CHECK(d.page == 2);
  }
  {
    // Music on both sides of a lost connection is no new start.
    Display d;
    d.at(0, true);
    d.tap(0);
    d.at(9000, true, false);
    d.at(10000, true);
    CHECK(d.page == 0);
  }
  {
    // Switched off it never moves. Switched on while music plays it waits for the next start.
    Display d;
    d.enabled = false;
    d.at(0, true);
    CHECK(d.page == 0);
    d.enabled = true;
    d.at(1000, true);
    CHECK(d.page == 0);
    d.at(2000, false);
    d.at(12000, false);
    d.at(13000, true);
    CHECK(d.page == 2);
  }
  {
    // millis() overflows inside the 10 s.
    Display d;
    d.at(UINT32_MAX - 4000, true);
    d.at(UINT32_MAX - 3000, false);
    d.at(6998, false);
    CHECK(d.page == 2);
    d.at(6999, false);
    CHECK(d.page == 0);
  }
  {
    // Music counts as playing until it has been off for 10 s, whatever the page and the setting.
    Display d;
    d.enabled = false;
    CHECK(!d.follow.on());
    d.at(0, false);
    CHECK(!d.follow.on());
    d.at(1000, true);
    CHECK(d.follow.on());
    d.at(2000, false);
    d.at(11999, false);
    CHECK(d.follow.on());
    d.at(12000, false);
    CHECK(!d.follow.on());
    d.at(13000, true);
    d.at(14000, false);
    d.at(15000, true);
    d.at(24500, false);
    CHECK(d.follow.on());
  }
  puts("music_follow_test: OK");
  return 0;
}
