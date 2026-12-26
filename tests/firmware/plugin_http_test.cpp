#include <cassert>
#include <string>
#include <utility>
#include <vector>
#include "plugin_http.h"

struct BufferedRequest {
  std::string type = "application/json";
  std::string length;
  std::vector<std::pair<std::string, std::string>> arguments;

  const std::string &header(const char *name) const {
    return strcmp(name, "Content-Type") == 0 ? type : length;
  }
  size_t args() const { return arguments.size(); }
  const std::string &argName(size_t index) const { return arguments.at(index).first; }
  const std::string &arg(size_t index) const { return arguments.at(index).second; }
};

int main() {
  const std::string page = R"({"version":2,"page":{"id":"demo","title":"Test","position":1,"count":1,"rows":[{"type":"text","text":"Hello"}]},"alert":null})";
  const std::string empty = R"({"version":2,"page":null,"alert":null})";
  PluginPageState state;
  state.startSession();
  unsigned parseCalls = 0;
  auto receive = [&](const char *bytes, size_t length) {
    parseCalls++;
    return state.receive(bytes, length, true);
  };
  BufferedRequest request;
  request.length = std::to_string(page.size());
  request.arguments = {{"plain", page}};
  assert(pluginHttpStatus(request, true, receive) == 200);
  assert(state.snapshot().page.present && parseCalls == 1);

  // The actual WebServer places decoded ?plain=... before its buffered body.
  request.arguments = {{"plain", empty}, {"plain", std::string(empty.size(), '!')}};
  request.length = std::to_string(empty.size());
  assert(pluginHttpStatus(request, true, receive) == 400);
  assert(state.snapshot().page.present && parseCalls == 1);
  request.arguments[0].first = "other";
  assert(pluginHttpStatus(request, true, receive) == 400);
  request.arguments = {{"plain", empty.substr(0, 3)}}; // Truncated at an embedded NUL.
  assert(pluginHttpStatus(request, true, receive) == 400);
  request.arguments = {{"plain", ""}};
  request.length = "0";
  assert(pluginHttpStatus(request, true, receive) == 400);

  request.type = "multipart/form-data";
  request.length = "4097";
  assert(pluginHttpStatus(request, false, receive) == 401);
  assert(pluginHttpStatus(request, true, receive) == 400);
  request.type = "Application/JSON; charset=utf-8";
  assert(pluginHttpStatus(request, true, receive) == 413);
  for (const char *length : {"", "-1", "+1", "4097x", "4 096"}) {
    request.length = length;
    assert(pluginHttpStatus(request, true, receive) == 400);
  }
  assert(state.snapshot().page.present && parseCalls == 1);

  request.length = "4096";
  request.arguments = {{"plain", std::string(4096, '!')}};
  assert(pluginHttpStatus(request, true, receive) == 400);
  assert(state.snapshot().page.present && parseCalls == 2);
  request.arguments = {{"plain", empty + std::string(4096 - empty.size(), ' ')}};
  assert(pluginHttpStatus(request, true, receive) == 200);
  assert(!state.snapshot().page.present && parseCalls == 3);
}
