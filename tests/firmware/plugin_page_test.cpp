#include <stdio.h>
#include <stdlib.h>

#include <array>
#include <fstream>
#include <iterator>
#include <string>

#include "plugin_page.h"

#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

static std::string fixture(const char *file) {
  std::ifstream input(std::string("tests/fixtures/plugins/") + file, std::ios::binary);
  CHECK(input.is_open());
  return std::string(std::istreambuf_iterator<char>(input), std::istreambuf_iterator<char>());
}

static bool receive(PluginPageState &state, const std::string &body, bool matchingSession = true) {
  return state.receive(body.data(), body.size(), matchingSession);
}

static std::string replace(std::string body, const char *before, const char *after) {
  size_t position = body.find(before);
  CHECK(position != std::string::npos);
  return body.replace(position, strlen(before), after);
}

static void checkFixtures(const std::string &full) {
  PluginPageState state;
  state.startSession();
  CHECK(receive(state, full));
  const PluginSnapshot &snap = state.snapshot();
  CHECK(state.view() == PluginView::Page && snap.page.present && snap.alert.present);
  CHECK(!strcmp(snap.page.id, "sample") && !strcmp(snap.page.title, "System"));
  CHECK(snap.page.position == 2 && snap.page.count == 4 && snap.page.rowCount == 6);
  const PluginRow *rows = snap.page.rows;
  CHECK(rows[0].y == 52 && rows[0].height == 20 && rows[0].type == PluginRowType::Text);
  CHECK(!strcmp(rows[0].text(), "Ready") && rows[0].color == PluginColor::Good && rows[0].icon == PluginIcon::Check);
  CHECK(rows[1].y == 72 && rows[1].height == 36 && rows[1].type == PluginRowType::Number);
  CHECK(!strcmp(rows[1].label(), "CPU") && !strcmp(rows[1].value(), "42%") && rows[1].icon == PluginIcon::Cpu);
  CHECK(rows[1].color == PluginColor::Primary);
  CHECK(rows[2].y == 108 && rows[2].height == 28 && rows[2].type == PluginRowType::Progress);
  CHECK(!strcmp(rows[2].label(), "Memory") && rows[2].percent == 70 && rows[2].color == PluginColor::Warning);
  CHECK(rows[3].y == 136 && rows[3].height == 20 && rows[3].type == PluginRowType::Pair);
  CHECK(!strcmp(rows[3].label(), "GPU") && !strcmp(rows[3].value(), "65 C") && rows[3].color == PluginColor::Danger);
  CHECK(rows[4].y == 156 && rows[4].height == 40 && rows[4].type == PluginRowType::Chart);
  CHECK(rows[4].sampleCount == 5 && rows[4].sample(0) == 0 && rows[4].sample(3) == 100);
  CHECK(rows[4].icon == PluginIcon::None);
  CHECK(rows[5].y == 196 && rows[5].height == 8 && rows[5].type == PluginRowType::Divider);
  CHECK(rows[5].color == PluginColor::Muted && snap.page.endY() == 204);
  CHECK(snap.alert.slot == 0 && snap.alert.wake && snap.alert.level == PluginAlertLevel::NeedsYou);
  CHECK(!strcmp(snap.alert.title, "Needs you") && !strcmp(snap.alert.detail, "Review the request"));

  const char *const invalid[] = {
    "invalid-height.json", "invalid-missing.json", "invalid-progress.json", "invalid-slot.json", "invalid-wake.json"
  };
  const PluginSnapshot previous = snap;
  for (const char *name : invalid) {
    if (receive(state, fixture(name))) {
      fprintf(stderr, "Accepted invalid fixture: %s\n", name);
      exit(1);
    }
    CHECK(!memcmp(&snap, &previous, sizeof(snap)));
    CHECK(state.view() == PluginView::Page && !state.syncNeeded());
  }
  CHECK(!receive(state, replace(full, "\"slot\": 0", "\"slot\": 80")));
  CHECK(!memcmp(&snap, &previous, sizeof(snap)));

  CHECK(receive(state, fixture("valid-extension.json")));
  CHECK(snap.page.rowCount == 1 && snap.page.endY() == 72 && !snap.alert.present);
  CHECK(!strcmp(snap.page.title, "Caf\xC3\xA9") && !strcmp(snap.page.rows[0].text(), "Still here"));
  CHECK(receive(state, fixture("valid-alert.json")));
  CHECK(state.view() == PluginView::Empty && !snap.page.present && snap.alert.present);
  CHECK(snap.alert.slot == 79 && snap.alert.level == PluginAlertLevel::Finished);
  CHECK(!snap.alert.wake && !snap.alert.detail[0]);
  CHECK(receive(state, fixture("valid-empty.json")));
  CHECK(!snap.alert.present && !snap.page.present);
}

static void checkWireLimits(const std::string &full) {
  PluginPageState state;
  state.startSession();
  const std::string empty = R"({"version":2,"page":null,"alert":null})";
  std::string padded = empty + std::string(4096 - empty.size(), ' ');
  CHECK(receive(state, padded));
  CHECK(!receive(state, padded + ' '));
  CHECK(!receive(state, ""));
  CHECK(!state.receive(nullptr, 1, true));
  std::array<char, 38> exact;
  CHECK(exact.size() == empty.size());
  memcpy(exact.data(), empty.data(), exact.size());
  CHECK(state.receive(exact.data(), exact.size(), true));

  const char *const invalid[] = {
    "[]", "\xEF\xBB\xBF{}", "{}", "/*comment*/{}", "{'version':2,'page':null,'alert':null}",
    R"({"version":"2","page":null,"alert":null})", R"({"version":2e0,"page":null,"alert":null})",
    R"({"version":2.0,"page":null,"alert":null})", R"({"version":02,"page":null,"alert":null})",
    R"({"version":+2,"page":null,"alert":null})", R"({"version":2,"page":null,"alert":null,})",
    R"({"version":2,"page":null,"alert":null,"x":1.})", R"({"version":2,"page":null,"alert":null,"x":1e+})",
    R"({"version":2,"page":null,"alert":null,"x":[1,]})",
    R"({"version":2,"page":null,"alert":null,"x":NaN})",
    R"({"version":2,"page":null,"alert":null,"x":1e309})",
    R"({"version":2,"page":null,"alert":null,"x":1.7976931348623159e308})",
    R"({"version":2,"page":null,"alert":null,"x":[[[[[]]]]]})",
    R"({"version":2,"page":null,"alert":null,"x":"\u0000"})",
    R"({"version":2,"page":null,"alert":null,"x":"\uD800"})",
    R"({"version":2,"page":null,"alert":null,"x":"\uDC00\uD800"})",
    R"({"version":2,"page":null,"alert":null,"x":"\x20"})",
    R"({"version":2,"page":null,"alert":null}{})"
  };
  for (const char *body : invalid) {
    if (receive(state, body)) {
      fprintf(stderr, "Accepted invalid JSON: %s\n", body);
      exit(1);
    }
  }
  CHECK(!receive(state, empty + '\0'));
  CHECK(receive(state, R"({"version":2,"page":null,"alert":null,"x":[[[[]]]]})"));
  CHECK(receive(state, R"({"version":2,"page":null,"alert":null,"x":1.7976931348623157E+308})"));
  CHECK(receive(state, R"({"version":2,"page":null,"alert":null,"x":0e999999999})"));
  CHECK(receive(state, R"({"version":0,"\u0076ersion":2,"page":false,"page":null,"alert":null})"));
  CHECK(!receive(state, R"({"version":2,"page":null,"alert":null,"page":false})"));

  std::string entries = empty.substr(0, empty.size() - 1) + ",\"x\":[0";
  for (int i = 1; i < 124; i++) entries += ",0";
  CHECK(receive(state, entries + "]}"));
  CHECK(!receive(state, entries + ",0]}"));
  entries = empty.substr(0, empty.size() - 1);
  for (int i = 0; i < 125; i++) entries += ",\"version\":2";
  CHECK(receive(state, entries + "}"));
  CHECK(!receive(state, entries + ",\"version\":2}"));
  for (const char *body : {"{\"version\":2,\"page\":null,\"alert\":null,\"x\":\"\xF4\x90\x80\x80\"}",
                          "{\"version\":2,\"page\":null,\"alert\":null,\"x\":\"\xE0\x80\xAF\"}",
                          "{\"version\":2,\"page\":null,\"alert\":null,\"x\":\"\xED\xA0\x80\"}"}) {
    CHECK(!receive(state, body));
  }
  CHECK(receive(state, replace(full, "Ready", R"(\uD83C\uDFB5 Caf\u00e9)")));
  CHECK(!strcmp(state.snapshot().page.rows[0].text(), "\xF0\x9F\x8E\xB5 Caf\xC3\xA9"));
  CHECK(!receive(state, replace(full, "Ready", R"(not\na line)")));
  CHECK(!receive(state, replace(full, "Ready", R"(\u007F)")));
  std::string title;
  for (int i = 0; i < 24; i++) title += "\\u00e9";
  CHECK(receive(state, replace(full, "System", title.c_str())));
  CHECK(strlen(state.snapshot().page.title) == 48);
  CHECK(!receive(state, replace(full, "System", (title + "e").c_str())));

  CHECK(!receive(state, replace(full, "\"sample\"", "\"com7\"")));
  CHECK(!receive(state, replace(full, "\"position\": 2", "\"position\": 5")));
  CHECK(!receive(state, replace(full, "\"icon\":\"check\"", "\"icon\":\"heart\"")));
  CHECK(!receive(state, replace(full, "\"color\":\"good\"", "\"color\":null")));
  CHECK(!receive(state, replace(full, "\"divider\"", "\"divider\",\"icon\":\"check\"")));
  CHECK(!receive(state, replace(full, "[0,15,50,100,40]", "[0]")));
  CHECK(!receive(state, replace(full, "[0,15,50,100,40]", "[0,true]")));
  std::string samples = "[0";
  for (int i = 1; i < 24; i++) samples += ",100";
  CHECK(receive(state, replace(full, "[0,15,50,100,40]", (samples + "]").c_str())));
  CHECK(!receive(state, replace(full, "[0,15,50,100,40]", (samples + ",0]").c_str())));
  CHECK(!receive(state, replace(full, "0123456789abcdef0123456789abcdef", "0123456789ABCDEF0123456789abcdef")));
  CHECK(receive(state, replace(full, "\"slot\": 0", "\"slot\": -0")));
  CHECK(receive(state, replace(fixture("valid-extension.json"),
                               R"({"type":"text","text":"Still here"})",
                               R"({"type":"future","icon":23,"color":null})")));
  CHECK(state.snapshot().page.present && state.snapshot().page.rowCount == 0);
}

static void checkChangesAndLifetime(const std::string &full) {
  PluginPageState state;
  const PluginSnapshot &snap = state.snapshot();
  CHECK(state.view() == PluginView::Waiting && !state.syncNeeded());
  CHECK(receive(state, full) && !snap.page.present && !snap.alert.present);
  state.startSession();
  CHECK(state.view() == PluginView::NeedsApp && state.syncNeeded());
  CHECK(receive(state, full, false) && !snap.page.present && state.syncNeeded());
  CHECK(!receive(state, "{", false) && state.syncNeeded());
  CHECK(receive(state, full) && state.view() == PluginView::Page && !state.syncNeeded());
  CHECK(state.changes().heading && state.changes().rows == 0x3F && state.changes().clearFrom == 204);
  CHECK(receive(state, full) && !state.changes().heading && state.changes().rows == 0);
  CHECK(receive(state, replace(full, "Review the request", "A different detail")));
  CHECK(!state.changes().heading && state.changes().rows == 0 && state.changes().clearFrom == 204);
  CHECK(receive(state, replace(full, "Ready", "Busy")));
  CHECK(!state.changes().heading && state.changes().rows == 1 && state.changes().clearFrom == 204);
  CHECK(receive(state, replace(replace(full, "Ready", "Busy"), "System", "Other title")));
  CHECK(state.changes().heading && state.changes().rows == 0);
  const char *numberRow = R"({"type":"number","label":"CPU","value":"42%","icon":"cpu"},)";
  const char *splitRow = R"({"type":"text","text":"CPU 42%"},{"type":"divider"},{"type":"divider"},)";
  CHECK(receive(state, full));
  CHECK(receive(state, replace(full, numberRow, splitRow)));
  CHECK(state.changes().rows == 0x0E && state.changes().clearFrom == 204);
  CHECK(!receive(state, replace(full, numberRow,
      R"({"type":"text","text":"CPU 42%"},{"type":"divider"},{"type":"divider"},{"type":"future"},)")));
  CHECK(receive(state, full));
  CHECK(receive(state, replace(full, numberRow, "")));
  CHECK(state.changes().rows == 0x1E && state.changes().clearFrom == 168);
  CHECK(receive(state, fixture("valid-empty.json")));
  CHECK(state.changes().heading && state.changes().rows == 0 && state.changes().clearFrom == 52);

  CHECK(receive(state, full) && snap.alert.wake);
  state.markStale();
  CHECK(state.view() == PluginView::Offline && snap.page.present && !snap.alert.present && !state.syncNeeded());
  CHECK(receive(state, fixture("valid-empty.json")) && snap.page.present && state.view() == PluginView::Offline);
  CHECK(receive(state, full) && !snap.alert.present);
  state.startSession();
  CHECK(state.view() == PluginView::NeedsApp && state.syncNeeded() && !snap.page.present);
  CHECK(receive(state, full) && snap.alert.wake && !state.syncNeeded());
  state.startSession();
  CHECK(state.syncNeeded() && !snap.page.present && !snap.alert.present);
  CHECK(receive(state, fixture("valid-empty.json")) && state.view() == PluginView::Empty && !state.syncNeeded());
}

int main() {
  const std::string full = fixture("valid-snapshot.json");
  checkFixtures(full);
  checkWireLimits(full);
  checkChangesAndLifetime(full);
  printf("plugin_page_test: OK (%zu-byte state, %zu-byte snapshot)\n", sizeof(PluginPageState), sizeof(PluginSnapshot));
}
