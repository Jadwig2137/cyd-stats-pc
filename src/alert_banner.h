#pragma once

#include <stdint.h>
#include <string.h>

#include "plugin_page.h"

// Decides when the alert covers the tabs and when it may light a sleeping screen.
class AlertBanner {
 public:
  static constexpr uint8_t kSlots = 80;

  bool active(const PluginAlert &alert) const { return alert.present && !dismissed(alert); }

  bool wakes(const PluginAlert &alert, bool fresh) const {
    return fresh && alert.wake && alert.level != PluginAlertLevel::Finished && active(alert);
  }

  // Compares with the screen, so no path that changes the alert has to ask for a repaint.
  bool needsDraw(const PluginAlert &alert, bool pageHasBanner) const {
    bool show = pageHasBanner && active(alert);
    if (show != drawn_.present) return true;
    return show && (alert.slot != drawn_.slot || alert.level != drawn_.level || strcmp(alert.id, drawn_.id) ||
                    strcmp(alert.title, drawn_.title) || strcmp(alert.detail, drawn_.detail));
  }

  // Call whenever the bottom band is painted. True means banner, false means tabs.
  bool draw(const PluginAlert &alert, bool pageHasBanner) {
    if (pageHasBanner && active(alert)) drawn_ = alert;
    else drawn_.present = false;
    return drawn_.present;
  }

  // Handles a tap on the bottom band. Dismisses the alert the user sees, which can
  // differ from the latest one for a moment. False means the tap belongs to the tabs.
  bool tap() {
    if (!drawn_.present || drawn_.slot >= kSlots) return false;
    pack(drawn_.id, ids_[drawn_.slot]);
    used_[drawn_.slot / 8] |= 1u << (drawn_.slot % 8);
    return true;
  }

 private:
  static constexpr uint8_t kIdBytes = 16;

  bool dismissed(const PluginAlert &alert) const {
    if (alert.slot >= kSlots || !(used_[alert.slot / 8] & (1u << (alert.slot % 8)))) return false;
    uint8_t id[kIdBytes];
    pack(alert.id, id);
    return !memcmp(id, ids_[alert.slot], kIdBytes);
  }

  // The parser accepts only 32 lowercase hexadecimal digits.
  static void pack(const char *id, uint8_t (&out)[kIdBytes]) {
    auto digit = [](char c) { return (uint8_t)(c <= '9' ? c - '0' : c - 'a' + 10); };
    for (uint8_t i = 0; i < kIdBytes; i++) out[i] = (uint8_t)(digit(id[i * 2]) << 4 | digit(id[i * 2 + 1]));
  }

  uint8_t ids_[kSlots][kIdBytes] = {};
  uint8_t used_[kSlots / 8] = {};
  PluginAlert drawn_{};
};

// True when both events are at least limit old. Comparing ages instead of taking the
// later timestamp keeps a live screen lit after millis() overflows.
inline bool bothOlderThan(uint32_t now, uint32_t first, uint32_t second, uint32_t limit) {
  return now - first >= limit && now - second >= limit;
}
