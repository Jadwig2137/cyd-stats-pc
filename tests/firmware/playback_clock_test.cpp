#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

#include <algorithm>
#include <functional>
#include <vector>

#include "playback_clock.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

static bool near(float value, double expected, double tolerance = 0.002) { return fabs(value - expected) <= tolerance; }

struct Result {
  double median, worst;  // Distance from the true position in milliseconds after the settling time.
  int stepsBack;
};

// One packet a second, each delayed by 30 ms plus up to `jitter`; the display looks every 20 ms.
static Result play(int jitter, double speed, double settle, uint32_t start = 1000) {
  PlaybackClock clock;
  uint32_t seed = 7, receivedAt = 0;
  std::vector<double> errors;
  Result result = {0, 0, 0};
  float last = -1;
  int sent = 0, arrival = 30;
  for (int now = 0; now < 180000; now += 10) {
    while (now >= arrival) {
      clock.receive((float)(sent / 1000.0 * speed), true, false, start + now);
      receivedAt = start + now;
      sent += 1000;
      seed = seed * 1664525u + 1013904223u;
      arrival = sent + 30 + (jitter ? (int)((seed >> 8) % jitter) : 0);
    }
    if (now < 30 || now % 20) continue;
    float shown = clock.position(start + now - receivedAt);
    if (shown < last) result.stepsBack++;
    last = shown;
    if (now >= settle * 1000) errors.push_back(fabs(now / 1000.0 * speed - shown) / speed * 1000);
  }
  std::sort(errors.begin(), errors.end());
  result.median = errors[errors.size() / 2];
  result.worst = errors.back();
  return result;
}

int main() {
  {
    PlaybackClock clock;
    CHECK(isnan(clock.position(0)));
    clock.receive(NAN, true, false, 1000);
    CHECK(isnan(clock.position(500)));
    clock.receive(5, true, false, 2000);
    CHECK(near(clock.position(0), 5));
    CHECK(near(clock.position(700), 5.7));
    clock.receive(NAN, false, false, 3000);
    CHECK(isnan(clock.position(100)));
  }
  {
    // Pause right after a line start at 10 s: the exact position counts, not the extrapolated one.
    PlaybackClock clock;
    clock.receive(9.2f, true, false, 1000);
    CHECK(near(clock.position(1000), 10.2));
    clock.receive(9.9f, false, false, 2000);
    CHECK(near(clock.position(0), 9.9));
    CHECK(near(clock.position(4000), 9.9));
    clock.receive(9.8f, false, false, 3000);
    CHECK(near(clock.position(0), 9.8));
    // Resume starts from the received position as well.
    clock.receive(9.7f, true, false, 4000);
    CHECK(near(clock.position(0), 9.7));
    CHECK(near(clock.position(300), 10));
  }
  {
    // A late packet neither moves the position back nor slows it down.
    PlaybackClock clock;
    clock.receive(20, true, false, 1000);
    clock.receive(21, true, false, 2000);
    clock.receive(22, true, false, 3700);
    CHECK(near(clock.position(0), 22.7));
    clock.receive(23, true, false, 4000);
    CHECK(near(clock.position(0), 23));
    clock.receive(24.4f, true, false, 5000);  // Ahead: trusted at once.
    CHECK(near(clock.position(0), 24.4));
  }
  {
    // Five packets in a row at least 300 ms behind are no longer a delay. The position waits, it does not step back.
    PlaybackClock clock;
    clock.receive(50, true, false, 0);
    float last = 0;
    for (int second = 1; second <= 7; second++) {
      clock.receive(49.7f + second, true, false, second * 1000);
      for (int step = 0; step < 50; step++) {
        float shown = clock.position(step * 20);
        CHECK(shown >= last);
        last = shown;
      }
    }
    CHECK(near(clock.position(0), 56.7, 0.05) || near(clock.position(1000), 57.7, 0.05));
  }
  {
    // Seeks take effect at once in both directions, also right after a late packet.
    PlaybackClock clock;
    clock.receive(100, true, false, 0);
    clock.receive(101, true, false, 1000);
    clock.receive(100.5f, true, false, 2000);  // Back by 1.5 s.
    CHECK(near(clock.position(0), 100.5));
    clock.receive(101.5f, true, false, 3700);  // 700 ms late.
    clock.receive(101, true, false, 4000);     // Back by 1.5 s again.
    CHECK(near(clock.position(0), 101));
    clock.receive(150, true, false, 5000);
    CHECK(near(clock.position(0), 150));
    clock.receive(151, true, false, 6000);
    CHECK(near(clock.position(500), 151.5));
  }
  {
    // A new track, and data that comes back after a stale period, start over.
    PlaybackClock clock;
    clock.receive(0.6f, true, false, 1000);
    clock.receive(0, true, true, 1500);
    CHECK(near(clock.position(0), 0));
    clock.receive(200, true, false, 2500);
    clock.receive(0, true, true, 3500);
    CHECK(near(clock.position(0), 0));
    clock.receive(6.2f, true, true, 10000);
    CHECK(near(clock.position(0), 6.2));
  }
  {
    Result clean = play(0, 1, 2);
    Result jitter400 = play(400, 1, 10);
    Result jitter700 = play(700, 1, 10);
    Result slow = play(0, 0.5, 20);
    Result fast = play(0, 1.25, 20);
    Result slowJitter = play(400, 0.5, 20);
    Result wrap = play(700, 1, 10, 0xFFFFFFFFu - 60000);
    const struct { const char *name; Result result; } rows[] = {
      {"clean", clean}, {"jitter 0-400", jitter400}, {"jitter 0-700", jitter700}, {"speed 0.5", slow},
      {"speed 1.25", fast}, {"speed 0.5, jitter 0-400", slowJitter}, {"millis() wrap", wrap}};
    for (const auto &row : rows)
      printf("  %-24s median %4.0f ms, worst %4.0f ms, steps back %d\n", row.name, row.result.median, row.result.worst, row.result.stepsBack);
    CHECK(clean.worst <= 35);
    CHECK(jitter400.median <= 110 && jitter400.worst <= 300);
    CHECK(jitter700.median <= 160 && jitter700.worst <= 500);
    CHECK(slow.median <= 100 && slow.worst <= 300);
    CHECK(fast.median <= 100 && fast.worst <= 300);
    for (const auto &row : rows) CHECK(row.result.stepsBack == 0);
    CHECK(near((float)wrap.median, jitter700.median, 1) && near((float)wrap.worst, jitter700.worst, 1));
  }
  puts("playback_clock_test: OK");
  return 0;
}
