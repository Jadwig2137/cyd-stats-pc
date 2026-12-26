#pragma once

#include <strings.h>
#include "plugin_page.h"

// WebServer buffers the request before invoking the route.
template <typename Server, typename Receive>
int pluginHttpStatus(Server &server, bool authorized, Receive receive) {
  if (!authorized) return 401;
  const auto contentType = server.header("Content-Type");
  size_t typeLength = strcspn(contentType.c_str(), ";");
  while (typeLength && (contentType[typeLength - 1] == ' ' || contentType[typeLength - 1] == '\t')) typeLength--;
  if (typeLength != 16 || strncasecmp(contentType.c_str(), "application/json", 16)) return 400;

  const auto lengthHeader = server.header("Content-Length");
  if (!lengthHeader.length()) return 400;
  size_t length = 0;
  for (size_t i = 0; i < lengthHeader.length(); i++) {
    char digit = lengthHeader[i];
    if (digit < '0' || digit > '9') return 400;
    if (length <= PluginPageState::kMaxBytes) length = length * 10 + digit - '0';
  }
  if (length > PluginPageState::kMaxBytes) return 413;
  if (server.args() != 1 || server.argName(0) != "plain") return 400;
  const auto body = server.arg(0);
  if (!length || body.length() != length) return 400;
  return receive(body.c_str(), length) ? 200 : 400;
}
