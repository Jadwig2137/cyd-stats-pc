#pragma once

#include <stddef.h>
#include <stdint.h>
#include <string.h>

enum class PluginRowType : uint8_t { Text, Number, Progress, Pair, Chart, Divider };
enum class PluginColor : uint8_t { Primary, Good, Warning, Danger, Muted };
enum class PluginIcon : uint8_t { None, Cpu, Gpu, Memory, Agent, Check, Warning, Clock, Music };
enum class PluginAlertLevel : uint8_t { NeedsYou, Slow, Finished };
enum class PluginView : uint8_t { Waiting, NeedsApp, Empty, Page, Offline };

struct PluginRow {
  PluginRowType type;
  PluginColor color;
  PluginIcon icon;
  uint8_t y, height, percent, sampleCount;

  const char *text() const { return content; }
  const char *label() const { return content; }
  const char *value() const { return content + 41; }
  uint8_t sample(uint8_t index) const { return (uint8_t)content[index]; }

  bool sameAs(const PluginRow &other) const {
    return type == other.type && color == other.color && icon == other.icon &&
           y == other.y && height == other.height && percent == other.percent &&
           sampleCount == other.sampleCount && !memcmp(content, other.content, sizeof(content));
  }

  // Holds either a 96-byte text, label/value (40 + 56), or 24 chart samples.
  char content[98];
};

struct PluginPageChanges {
  bool heading;
  uint8_t rows;      // Bits for rows in the new page.
  uint8_t clearFrom; // Clear from this screen y through 203; 204 means no clearing.
};

struct PluginPage {
  static constexpr uint8_t kTop = 52;
  static constexpr uint8_t kEnd = 204;
  static constexpr uint8_t kMaxRows = 8;

  bool present;
  char id[33], title[49];
  uint8_t position, count, rowCount;
  PluginRow rows[kMaxRows];

  uint8_t endY() const {
    if (!rowCount) return kTop;
    const PluginRow &last = rows[rowCount - 1];
    return last.y + last.height;
  }

  PluginPageChanges changesFrom(const PluginPage &previous) const {
    PluginPageChanges change{};
    change.heading = present != previous.present || position != previous.position ||
                     count != previous.count || strcmp(title, previous.title) != 0;
    uint8_t prior = 0;
    for (uint8_t index = 0; index < rowCount; index++) {
      while (prior < previous.rowCount && previous.rows[prior].y < rows[index].y) prior++;
      if (prior == previous.rowCount || !rows[index].sameAs(previous.rows[prior])) {
        change.rows |= 1u << index;
      }
    }
    change.clearFrom = endY() < previous.endY() ? endY() : kEnd;
    return change;
  }
};

struct PluginAlert {
  bool present, wake;
  uint8_t slot;
  PluginAlertLevel level;
  char id[33], title[49], detail[97];
};

struct PluginSnapshot {
  PluginPage page;
  PluginAlert alert;
};

namespace plugin_detail {

// Each value stores offsets into the input and the index after its subtree.
// The root is slot 0; every member and array element accounts for one more.
struct Token {
  uint16_t start, end, key;
  uint8_t next;
};

class Json {
 public:
  static constexpr uint8_t kSlots = 129;

  Json(const char *body, uint16_t length, Token (&tokens)[kSlots])
      : body_(body), length_(length), tokens_(tokens) {}

  const Token *read() {
    space();
    if (at_ == length_ || body_[at_] != '{' || !readValue(0, 0)) return nullptr;
    space();
    return at_ == length_ ? &tokens_[0] : nullptr;
  }

  bool isNull(const Token *token) const { return startsWith(token, 'n'); }
  bool isObject(const Token *token) const { return startsWith(token, '{'); }
  bool isArray(const Token *token) const { return startsWith(token, '['); }

  const Token *field(const Token &object, const char *name) const {
    const Token *found = nullptr;
    for (const Token *child = &object + 1; child < tokens_ + object.next; child = tokens_ + child->next) {
      char key[9]; // Longest known field is "position".
      uint16_t start = child->key;
      if (readString(start, key, sizeof(key)) && strcmp(key, name) == 0) found = child;
    }
    return found;
  }

  const Token *first(const Token &array) const { return &array + 1; }
  const Token *after(const Token &token) const { return tokens_ + token.next; }

  bool text(const Token *token, char *out, size_t capacity, bool allowEmpty = false) const {
    if (!startsWith(token, '"')) return false;
    uint16_t start = token->start;
    return readString(start, out, capacity) && (allowEmpty || out[0]);
  }

  bool integer(const Token *token, uint8_t minimum, uint8_t maximum, uint8_t &out) const {
    if (!token) return false;
    uint16_t start = token->start;
    bool negative = take(start, '-');
    unsigned value = 0;
    for (; start < token->end; start++) {
      char c = body_[start];
      if (!digit(c)) return false;
      value = value * 10 + c - '0';
      if (value > maximum) return false;
    }
    if (value < minimum || (negative && value != 0)) return false;
    out = (uint8_t)value;
    return true;
  }

  bool boolean(const Token *token, bool &out) const {
    if (!startsWith(token, 't') && !startsWith(token, 'f')) return false;
    out = body_[token->start] == 't';
    return true;
  }

 private:
  bool startsWith(const Token *token, char value) const {
    return token && body_[token->start] == value;
  }

  static bool digit(char c) { return c >= '0' && c <= '9'; }

  bool take(uint16_t &at, char c) const {
    if (at == length_ || body_[at] != c) return false;
    at++;
    return true;
  }

  void space() {
    while (at_ < length_) {
      char c = body_[at_];
      if (c != ' ' && c != '\t' && c != '\r' && c != '\n') break;
      at_++;
    }
  }

  bool literal(const char *word) {
    size_t bytes = strlen(word);
    if (bytes > (size_t)(length_ - at_) || memcmp(body_ + at_, word, bytes)) return false;
    at_ += bytes;
    return true;
  }

  bool readValue(uint16_t key, uint8_t depth) {
    if (used_ == kSlots || at_ == length_) return false;
    Token &token = tokens_[used_++];
    token.start = at_;
    token.key = key;
    bool valid;
    switch (body_[at_]) {
      case '{': valid = container(true, depth + 1); break;
      case '[': valid = container(false, depth + 1); break;
      case '"': valid = readString(at_, nullptr, 0); break;
      case 'n': valid = literal("null"); break;
      case 't': valid = literal("true"); break;
      case 'f': valid = literal("false"); break;
      default: valid = number(); break;
    }
    token.end = at_;
    token.next = used_;
    return valid;
  }

  bool container(bool object, uint8_t depth) {
    if (depth > 5) return false;
    char close = object ? '}' : ']';
    at_++;
    space();
    if (take(at_, close)) return true;
    do {
      space();
      uint16_t key = 0;
      if (object) {
        key = at_;
        if (!readString(at_, nullptr, 0)) return false;
        space();
        if (!take(at_, ':')) return false;
        space();
      }
      if (!readValue(key, depth)) return false;
      space();
      if (take(at_, close)) return true;
    } while (take(at_, ','));
    return false;
  }

  bool number() {
    take(at_, '-');
    uint16_t start = at_;
    if (!take(at_, '0') && !digits()) return false;
    uint16_t integerEnd = at_;
    if (take(at_, '.') && !digits()) return false;
    uint16_t mantissaEnd = at_;
    int exponent = 0;
    if (take(at_, 'e') || take(at_, 'E')) {
      bool negative = take(at_, '-');
      if (!negative) take(at_, '+');
      uint16_t exponentStart = at_;
      while (at_ < length_ && digit(body_[at_])) {
        // A larger exponent cannot be cancelled by a mantissa of at most 4096 bytes.
        if (exponent < 10000) exponent = exponent * 10 + body_[at_] - '0';
        at_++;
      }
      if (at_ == exponentStart) return false;
      if (negative) exponent = -exponent;
    }
    return finiteNumber(start, integerEnd, mantissaEnd, exponent);
  }

  bool digits() {
    uint16_t start = at_;
    while (at_ < length_ && digit(body_[at_])) at_++;
    return at_ != start;
  }

  bool finiteNumber(uint16_t start, uint16_t integerEnd, uint16_t end, int exponent) const {
    int order = exponent + (int)integerEnd - start - 1;
    while (start < end && (body_[start] == '0' || body_[start] == '.')) {
      if (body_[start++] == '0') order--;
    }
    if (start == end || order < 308) return true;
    if (order > 308) return false;

    // The binary64 overflow rounding midpoint (2^1024 - 2^970) is an integer.
    // Compare its decimal digits without allocating or calling strtod.
    static constexpr char overflow[] =
        "1797693134862315807937289714053034150799341327100378269361737789804449"
        "6829276475094664901797758720709633028641669288791094655554785194040263"
        "0657488671505820681908902000708383676273854845817711531764475730270069"
        "8555713669596228429148198608349364752927190741684443655107043427115596"
        "99508093042880177904174497792";
    for (size_t i = 0; i < sizeof(overflow) - 1; i++) {
      if (start < end && body_[start] == '.') start++;
      char c = start < end ? body_[start++] : '0';
      if (c != overflow[i]) return c < overflow[i];
    }
    return false;
  }

  static int hex(char c) {
    if (digit(c)) return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
  }

  bool hexCode(uint16_t &at, uint32_t &code) const {
    if (length_ - at < 4) return false;
    code = 0;
    for (uint8_t i = 0; i < 4; i++) {
      int value = hex(body_[at++]);
      if (value < 0) return false;
      code = code * 16 + value;
    }
    return true;
  }

  bool escape(uint16_t &at, uint32_t &code) const {
    if (at == length_) return false;
    switch (body_[at++]) {
      case '"': case '\\': case '/': code = body_[at - 1]; return true;
      case 'b': code = '\b'; return true;
      case 'f': code = '\f'; return true;
      case 'n': code = '\n'; return true;
      case 'r': code = '\r'; return true;
      case 't': code = '\t'; return true;
      case 'u': {
        if (!hexCode(at, code)) return false;
        if (code < 0xD800 || code > 0xDFFF) return true;
        uint32_t low;
        if (code >= 0xDC00 || !take(at, '\\') || !take(at, 'u') || !hexCode(at, low) ||
            low < 0xDC00 || low > 0xDFFF) return false;
        code = 0x10000 + ((code - 0xD800) << 10) + low - 0xDC00;
        return true;
      }
      default: return false;
    }
  }

  bool utf8(uint16_t &at, uint32_t &code) const {
    uint8_t lead = (uint8_t)body_[at++];
    if (lead < 0x80) {
      code = lead;
      return true;
    }
    if (lead < 0xC2 || lead > 0xF4) return false;
    uint8_t size = lead < 0xE0 ? 2 : lead < 0xF0 ? 3 : 4;
    if (length_ - at < size - 1) return false;
    code = lead & (0x7Fu >> size);
    for (uint8_t i = 1; i < size; i++) {
      uint8_t next = (uint8_t)body_[at++];
      if ((next & 0xC0) != 0x80) return false;
      code = (code << 6) | (next & 0x3F);
    }
    return (size != 3 || code >= 0x800) && (size != 4 || code >= 0x10000) &&
           (code < 0xD800 || code > 0xDFFF) && code <= 0x10FFFF;
  }

  bool readString(uint16_t &at, char *out, size_t capacity) const {
    if (!take(at, '"')) return false;
    size_t used = 0;
    while (!take(at, '"')) {
      if (at == length_ || (uint8_t)body_[at] < 0x20) return false;
      uint32_t code;
      if (!(take(at, '\\') ? escape(at, code) : utf8(at, code)) || !code) return false;
      if (!out) continue;
      if (code < 0x20 || code == 0x7F || code == 0x85 || code == 0x2028 || code == 0x2029) return false;
      uint8_t size = code < 0x80 ? 1 : code < 0x800 ? 2 : code < 0x10000 ? 3 : 4;
      if (used + size >= capacity) return false;
      if (size == 1) out[used] = (char)code;
      else {
        static constexpr uint8_t prefix[] = {0, 0, 0xC0, 0xE0, 0xF0};
        for (uint8_t i = size - 1; i > 0; i--) {
          out[used + i] = (char)(0x80 | (code & 0x3F));
          code >>= 6;
        }
        out[used] = (char)(prefix[size] | code);
      }
      used += size;
    }
    if (out) out[used] = '\0';
    return true;
  }

  const char *body_;
  uint16_t length_, at_ = 0;
  Token (&tokens_)[kSlots];
  uint8_t used_ = 0;
};

template <typename Enum, size_t Count>
bool choice(const char *text, const char *const (&names)[Count], Enum &out) {
  for (size_t i = 0; i < Count; i++) {
    if (!strcmp(text, names[i])) {
      out = static_cast<Enum>(i);
      return true;
    }
  }
  return false;
}

inline bool pluginId(const char *id) {
  if (*id < 'a' || *id > 'z') return false;
  for (const char *c = id + 1; *c; c++) {
    if (!(*c >= 'a' && *c <= 'z') && !(*c >= '0' && *c <= '9') && *c != '-') return false;
  }
  static constexpr const char *reserved[] = {"con", "prn", "aux", "nul"};
  for (const char *name : reserved) {
    if (!strcmp(id, name)) return false;
  }
  return !(strlen(id) == 4 && id[3] >= '1' && id[3] <= '9' &&
           (!strncmp(id, "com", 3) || !strncmp(id, "lpt", 3)));
}

inline bool row(const Json &json, const Token &item, PluginPage &page) {
  static constexpr const char *types[] = {"text", "number", "progress", "pair", "chart", "divider"};
  static constexpr const char *colors[] = {"primary", "good", "warning", "danger", "muted"};
  static constexpr const char *icons[] = {"", "cpu", "gpu", "memory", "agent", "check", "warning", "clock", "music"};
  static constexpr uint8_t heights[] = {20, 36, 28, 20, 40, 8};

  char type[25];
  if (!json.isObject(&item) || !json.text(json.field(item, "type"), type, sizeof(type))) return false;
  PluginRow &out = page.rows[page.rowCount];
  if (!choice(type, types, out.type)) return true;
  out.y = page.endY();
  out.height = heights[static_cast<uint8_t>(out.type)];
  if (out.y + out.height > PluginPage::kEnd) return false;
  char name[9];
  const Token *color = json.field(item, "color");
  if (color && (!json.text(color, name, sizeof(name)) || !choice(name, colors, out.color))) return false;
  const Token *icon = json.field(item, "icon");
  if (icon && (out.type == PluginRowType::Divider || !json.text(icon, name, sizeof(name)) ||
               !choice(name, icons, out.icon))) return false;

  switch (out.type) {
    case PluginRowType::Text:
      if (!json.text(json.field(item, "text"), out.content, 97)) return false;
      break;
    case PluginRowType::Number:
    case PluginRowType::Pair:
      if (!json.text(json.field(item, "label"), out.content, 41) ||
          !json.text(json.field(item, "value"), out.content + 41, out.type == PluginRowType::Number ? 21 : 57)) {
        return false;
      }
      break;
    case PluginRowType::Progress:
      if (!json.text(json.field(item, "label"), out.content, 41) ||
          !json.integer(json.field(item, "value"), 0, 100, out.percent)) return false;
      break;
    case PluginRowType::Chart: {
      const Token *values = json.field(item, "values");
      if (!json.isArray(values)) return false;
      for (const Token *sample = json.first(*values); sample < json.after(*values); sample = json.after(*sample)) {
        uint8_t value;
        if (out.sampleCount == 24 || !json.integer(sample, 0, 100, value)) return false;
        out.content[out.sampleCount++] = (char)value;
      }
      if (out.sampleCount < 2) return false;
      break;
    }
    case PluginRowType::Divider: break;
  }
  page.rowCount++;
  return true;
}

inline bool page(const Json &json, const Token *item, PluginPage &out) {
  if (json.isNull(item)) return true;
  if (!json.isObject(item) ||
      !json.text(json.field(*item, "id"), out.id, sizeof(out.id)) || !pluginId(out.id) ||
      !json.text(json.field(*item, "title"), out.title, sizeof(out.title)) ||
      !json.integer(json.field(*item, "count"), 1, 16, out.count) ||
      !json.integer(json.field(*item, "position"), 1, out.count, out.position)) return false;
  const Token *rows = json.field(*item, "rows");
  if (!json.isArray(rows)) return false;
  uint8_t count = 0;
  for (const Token *child = json.first(*rows); child < json.after(*rows); child = json.after(*child)) {
    if (++count > PluginPage::kMaxRows || !row(json, *child, out)) return false;
  }
  out.present = count > 0;
  return out.present;
}

inline bool alert(const Json &json, const Token *item, PluginAlert &out) {
  if (json.isNull(item)) return true;
  static constexpr const char *levels[] = {"needs_you", "slow", "finished"};
  char level[10];
  if (!json.isObject(item) ||
      !json.text(json.field(*item, "id"), out.id, sizeof(out.id)) || strlen(out.id) != 32 ||
      !json.integer(json.field(*item, "slot"), 0, 79, out.slot) ||
      !json.text(json.field(*item, "level"), level, sizeof(level)) || !choice(level, levels, out.level) ||
      !json.text(json.field(*item, "title"), out.title, sizeof(out.title))) return false;
  for (const char *c = out.id; *c; c++) {
    if (!(*c >= '0' && *c <= '9') && !(*c >= 'a' && *c <= 'f')) return false;
  }
  const Token *detail = json.field(*item, "detail");
  const Token *wake = json.field(*item, "wake");
  if (detail && !json.text(detail, out.detail, sizeof(out.detail), true)) return false;
  if (wake && (!json.boolean(wake, out.wake) || (out.wake && out.level == PluginAlertLevel::Finished))) return false;
  out.present = true;
  return true;
}

} // namespace plugin_detail

// Single main-loop owner. Keep this in static storage: two snapshots and one
// 129-slot index use at most 3328 bytes, excluding the transport's input buffer.
class PluginPageState {
 public:
  static constexpr size_t kMaxBytes = 4096;

  bool receive(const char *body, size_t length, bool matchingSession) {
    if (!body || !length || length > kMaxBytes) return false;
    plugin_detail::Json json(body, (uint16_t)length, tokens_);
    const auto *root = json.read();
    uint8_t version;
    if (!root || !json.integer(json.field(*root, "version"), 2, 2, version)) return false;
    memset(&staged_, 0, sizeof(staged_));
    if (!plugin_detail::page(json, json.field(*root, "page"), staged_.page) ||
        !plugin_detail::alert(json, json.field(*root, "alert"), staged_.alert)) return false;
    if (fresh_ && matchingSession) {
      changes_ = staged_.page.changesFrom(live_.page);
      live_ = staged_;
      synced_ = true;
    }
    return true;
  }

  void startSession() {
    changes_ = {live_.page.present, 0, live_.page.rowCount ? PluginPage::kTop : PluginPage::kEnd};
    memset(&live_, 0, sizeof(live_));
    seenTelemetry_ = fresh_ = true;
    synced_ = false;
  }

  void markStale() {
    memset(&live_.alert, 0, sizeof(live_.alert));
    fresh_ = false;
    synced_ = false;
  }

  bool syncNeeded() const { return fresh_ && !synced_; }

  PluginView view() const {
    if (!seenTelemetry_) return PluginView::Waiting;
    if (!fresh_) return PluginView::Offline;
    if (!synced_) return PluginView::NeedsApp;
    return live_.page.present ? PluginView::Page : PluginView::Empty;
  }

  const PluginSnapshot &snapshot() const { return live_; }
  PluginPageChanges changes() const { return changes_; }

 private:
  PluginSnapshot live_{}, staged_{};
  plugin_detail::Token tokens_[plugin_detail::Json::kSlots];
  PluginPageChanges changes_{false, 0, PluginPage::kEnd};
  bool seenTelemetry_ = false, fresh_ = false, synced_ = false;
};

static_assert(sizeof(PluginPageState) <= 3328, "Plugin state exceeds its static memory budget");
