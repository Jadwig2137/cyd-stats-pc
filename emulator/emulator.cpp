// The functions that emulator.js calls. Numbers for scenes, looks and sliders are those of
// the enums Scene, Look and Slider.

#include "emulator.h"

#ifdef __EMSCRIPTEN__
#include <emscripten.h>
#define EXPORT extern "C" EMSCRIPTEN_KEEPALIVE
#else
#define EXPORT extern "C"
#endif

static Emulator emulator;
static uint8_t picture[Canvas::kWidth * Canvas::kHeight * 4];  // RGBA, as a canvas wants it.

// Copies the panel into the picture. Returns whether it looks different now.
static bool refresh() {
  bool changed = false;
  uint8_t *out = picture;
  for (int i = 0; i < Canvas::kWidth * Canvas::kHeight; i++, out += 4) {
    const uint16_t p = emulator.panel()[i];
    const uint8_t color[4] = {(uint8_t)((p >> 11) * 255 / 31), (uint8_t)((p >> 5 & 63) * 255 / 63), (uint8_t)((p & 31) * 255 / 31), 255};
    if (!memcmp(out, color, 4)) continue;
    memcpy(out, color, 4);
    changed = true;
  }
  return changed;
}

EXPORT void emu_open(const char *link) { emulator.open(link); }
EXPORT void emu_start(int scene) { emulator.start((Scene)scene); }

// True when emu_pixels() holds a new picture. Only this function brings it up to date.
EXPORT bool emu_advance(int ms) {
  emulator.advance(ms > 0 ? ms : 0);
  return refresh();
}
EXPORT const uint8_t *emu_pixels() { return picture; }

EXPORT void emu_tap(int x, int y) { emulator.tap(x, y); }
EXPORT void emu_look(int look) { emulator.setLook((Look)look); }
EXPORT void emu_slider(int slider, float value) { emulator.setSlider((Slider)slider, value); }

EXPORT int emu_get_look() { return (int)emulator.display().config.look; }
EXPORT int emu_get_scene() { return (int)emulator.scene(); }
EXPORT float emu_get_slider(int slider) { return emulator.slider((Slider)slider); }

EXPORT bool emu_dark() { return emulator.dark(); }
EXPORT bool emu_asleep() { return emulator.asleep(); }
EXPORT float emu_brightness() { return emulator.brightness(); }

// The text stays valid until the next call.
EXPORT const char *emu_link() {
  static std::string link;
  link = emulator.link();
  return link.c_str();
}
