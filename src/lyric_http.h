#pragma once

#include <stddef.h>
#include <stdint.h>

#include "lyric_pictures.h"

// Decodes Base64 in place. Returns the number of bytes, 0 for anything that is not complete Base64.
inline size_t decodeBase64(char *text, size_t length) {
  if (!length || length % 4) return 0;
  const size_t padding = text[length - 1] != '=' ? 0 : text[length - 2] != '=' ? 1 : 2;
  size_t size = 0;
  uint32_t bits = 0;
  for (size_t i = 0; i < length; i++) {
    const char c = text[i];
    uint32_t value = 0;
    if (c >= 'A' && c <= 'Z') value = c - 'A';
    else if (c >= 'a' && c <= 'z') value = c - 'a' + 26;
    else if (c >= '0' && c <= '9') value = c - '0' + 52;
    else if (c == '+') value = 62;
    else if (c == '/') value = 63;
    else if (i < length - padding) return 0;
    bits = bits << 6 | value;
    if (i % 4 != 3) continue;
    text[size++] = (char)(bits >> 16);
    text[size++] = (char)(bits >> 8);
    text[size++] = (char)bits;
  }
  return size - padding;
}

// A picture sent over Wi-Fi, as Base64 text. WebServer reads text by its length. Its way for raw bytes waits
// for full blocks of 1436 bytes instead, which holds up the whole display for seconds at the end of a body.
template <typename Server, typename Receive>
int lyricHttpStatus(Server &server, bool authorized, Receive receive) {
  if (!authorized) return 401;
  auto body = server.arg("plain");  // A copy.
  if (body.length() > (LyricPictures::kMaxMessage + 2) / 3 * 4) return 413;
  const size_t length = body.length() ? decodeBase64(&body[0], body.length()) : 0;
  return length && receive((const uint8_t *)&body[0], length) ? 200 : 400;
}
