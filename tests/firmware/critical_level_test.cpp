#include <math.h>
#include <stdio.h>
#include <stdlib.h>

#include "critical_level.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

int main() {
  CriticalLevel heat(10, 3, 1000);  // No upper bound that matters.
  CHECK(!heat.on());
  CHECK(!heat.update(84.9f, 75) && heat.update(85, 75) && heat.on());
  CHECK(heat.update(82, 75) && !heat.update(81.9f, 75) && !heat.update(84, 75));
  CHECK(heat.update(90, 75) && !heat.update(NAN, 75) && !heat.on());
  CHECK(heat.update(90, 75) && !heat.update(90, 100));  // The limit was raised.

  CriticalLevel memory(5, 2, 98);
  CHECK(!memory.update(94, 90) && memory.update(95, 90) && memory.update(93, 90) && !memory.update(92, 90));
  CHECK(!memory.update(97, 95) && memory.update(98, 95));
  CHECK(!memory.update(99, 100) && memory.update(100, 100) && !memory.update(99, 100));  // Never below the limit.
  puts("critical_level_test passed");
}
