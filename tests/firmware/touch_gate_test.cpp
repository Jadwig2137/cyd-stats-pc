#include <stdio.h>
#include <stdlib.h>

#include "touch_gate.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

int main() {
  {
    TouchGate gate;
    CHECK(gate.ready(true, 0));
    CHECK(gate.ready(true, 10));  // A bad coordinate read does not use up the touch.
  }
  {
    TouchGate gate;
    CHECK(gate.ready(true, 0));
    gate.accept();
    for (uint32_t now = 1; now <= 5000; now++) CHECK(!gate.ready(true, now));
  }
  {
    TouchGate gate;
    CHECK(gate.ready(true, 0));
    gate.accept();
    CHECK(!gate.ready(false, 100));
    CHECK(!gate.ready(false, 159));
    CHECK(!gate.ready(true, 159));  // Released for 59 ms only.
    CHECK(!gate.ready(false, 200));
    CHECK(!gate.ready(false, 260));
    CHECK(gate.ready(true, 260));  // Released for 60 ms.
  }
  {
    TouchGate gate;
    CHECK(gate.ready(true, 0));
    gate.accept();
    // IRQ bounce: 20 ms gaps while the finger stays down, further apart than 60 ms in total.
    for (uint32_t start = 100; start <= 500; start += 100) {
      CHECK(!gate.ready(false, start));
      CHECK(!gate.ready(false, start + 20));
      CHECK(!gate.ready(true, start + 21));
    }
  }
  {
    TouchGate gate;
    CHECK(gate.ready(true, 0xFFFFFF00u));
    gate.accept();
    CHECK(!gate.ready(false, 0xFFFFFFE0u));
    CHECK(!gate.ready(false, 0x0000001Bu));
    CHECK(!gate.ready(true, 0x0000001Bu));  // 59 ms across the millis() overflow.
    CHECK(!gate.ready(false, 0xFFFFFFE0u));
    CHECK(!gate.ready(false, 0x0000001Cu));  // 60 ms across the millis() overflow.
    CHECK(gate.ready(true, 0x0000001Cu));
  }
  puts("touch_gate_test: OK");
  return 0;
}
