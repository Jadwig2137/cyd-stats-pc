#pragma once

#include <math.h>
#include <stdint.h>

#include "display.h"

// What the web page shows. Everything here is made up: no real people, songs or lyrics.
// To change a scene or a song, change the tables. Nothing is random, because a link has
// to bring back the same picture.

enum class Scene : uint8_t { Desktop, Gaming, Music, Paused, Agent, Off, Locked };
enum class Slider : uint8_t { Cpu, Gpu, Temperature };

// Songs

struct SongLine {
  float at;          // Seconds from the start of the song.
  const char *text;  // An empty line marks a break, or the end of the singing.
};

struct Song {
  const char *title, *album, *coverId;
  uint16_t accent;  // Matches the cover. Light enough to be read on a dark ground.
  int seconds, beatsPerMinute;
  const SongLine *lines;
  int lineCount;    // 0: the display finds no lyrics and shows the large cover.
};

static const char *const kArtist = "The Example Band", *const kPlayer = "Example Player";

static const SongLine kPaperLanterns[] = {
  {8.0f, "Fold up the evening"},
  {11.8f, "Light it inside"},
  {15.6f, "Out on the current"},
  {19.4f, "We let it glide"},
  {23.2f, "One for the cat who is still on the wall"},  // Two rows. The others fit on one in every look.
  {28.6f, "Paper lanterns"},
  {32.4f, "Light for us all"},
  {36.0f, ""},  // A break of 9 s.
  {45.0f, "Wind on the water"},
  {48.8f, "Moon on the hill"},
  {52.6f, "If one comes back"},
  {56.4f, "I'll light it still"},
  {60.2f, "Paper lanterns"},
  {64.0f, "Go where you will"},
  {68.5f, ""},
};

// Made-up word times, as the app sends them. The words share three quarters of the gap to the next line
// by their length, none for more than 0.45 s. Null for fewer than three words.
inline const char *wordTimes(const char *text, float gap, char *out, size_t size) {
  int letters = 0, words = 0;
  for (const char *from = text; *from; from++) {
    if (*from == ' ' || (*from & 0xC0) == 0x80) continue;
    letters++;
    words += from == text || from[-1] == ' ';
  }
  if (words < 3) return nullptr;
  float at = 0;
  size_t used = 0;
  for (int character = 0; *text;) {
    if (*text == ' ') {
      text++;
      character++;
      continue;
    }
    const int start = character;
    int length = 0;
    for (; *text && *text != ' '; text++) if ((*text & 0xC0) != 0x80) length++;
    character += length;
    used += snprintf(out + used, size - used, "%s%d:%ld", used ? "," : "", start, lroundf(at * 100));
    if (used >= size) return nullptr;
    at += fminf(0.45f, 0.75f * gap * length / letters);
  }
  return out;
}

// They follow each other in a loop. The link counts them from 1.
static const int kSongCount = 2;
static const Song kSongs[kSongCount] = {
  {"Paper Lanterns", "By the River", "paper-lanterns", rgb(0xFFB765), 75, 96, kPaperLanterns, sizeof(kPaperLanterns) / sizeof(kPaperLanterns[0])},
  {"Night Bus", "Last Stops", "night-bus", rgb(0x6FE3D2), 40, 112, nullptr, 0},
};

// Plugin pages, as the PC sends them. See docs/plugins/format.md.
// Only plugins that come with the app, with the rows that they really send. Just the programs and
// projects are made up.

static const char *const kProgramsPage = R"({"version":2,"page":{"id":"slow-pc","title":"Busiest programs","position":1,"count":1,"rows":[
  {"type":"pair","label":"Example Browser","value":"5% CPU","icon":"cpu"},
  {"type":"pair","label":"Example Notes","value":"2% CPU","icon":"cpu"},
  {"type":"divider"},
  {"type":"pair","label":"Example Browser","value":"3% GPU","icon":"gpu"},
  {"type":"divider"},
  {"type":"pair","label":"Example Browser","value":"2.8 GB","icon":"memory"},
  {"type":"pair","label":"Example Mail","value":"640 MB","icon":"memory"}]},"alert":null})";

static const char *const kGameProgramsPage = R"({"version":2,"page":{"id":"slow-pc","title":"Busiest programs","position":1,"count":1,"rows":[
  {"type":"pair","label":"Example Game","value":"48% CPU","icon":"cpu"},
  {"type":"pair","label":"Example Voice Chat","value":"4% CPU","icon":"cpu"},
  {"type":"divider"},
  {"type":"pair","label":"Example Game","value":"93% GPU","icon":"gpu"},
  {"type":"pair","label":"Example Voice Chat","value":"1% GPU","icon":"gpu"},
  {"type":"divider"},
  {"type":"pair","label":"Example Game","value":"9.6 GB","icon":"memory"},
  {"type":"pair","label":"Example Browser","value":"2.8 GB","icon":"memory"}]},"alert":null})";

static const char *const kMusicProgramsPage = R"({"version":2,"page":{"id":"slow-pc","title":"Busiest programs","position":1,"count":1,"rows":[
  {"type":"pair","label":"Example Browser","value":"14% CPU","icon":"cpu"},
  {"type":"pair","label":"Example Player","value":"5% CPU","icon":"cpu"},
  {"type":"divider"},
  {"type":"pair","label":"Example Browser","value":"11% GPU","icon":"gpu"},
  {"type":"pair","label":"Example Player","value":"4% GPU","icon":"gpu"},
  {"type":"divider"},
  {"type":"pair","label":"Example Browser","value":"3.4 GB","icon":"memory"},
  {"type":"pair","label":"Example Player","value":"520 MB","icon":"memory"}]},"alert":null})";

static const char *const kAgentsPage = R"({"version":2,"page":{"id":"agent-status","title":"Agents","position":1,"count":1,"rows":[
  {"type":"pair","label":"garden-planner","value":"Needs you","color":"danger","icon":"warning"},
  {"type":"pair","label":"recipe-box","value":"Working","color":"primary","icon":"agent"},
  {"type":"pair","label":"star-map","value":"Finished","color":"good","icon":"check"}]},
  "alert":{"id":"00000000000000000000000000000001","slot":16,"level":"needs_you","title":"Needs you","detail":"garden-planner","wake":true}})";

// Scenes

struct SceneData {
  const char *name;             // In the link.
  float cpu, gpu, temperature;  // Percent and degrees Celsius. The sliders start here.
  float memory, videoMemory;    // Percent.
  float down, up, read, write;  // Megabytes per second.
  bool music, playing;
  int songAt;                   // Where the first song starts, in seconds.
  const char *plugins;
};

static const int kSceneCount = 7;
static const SceneData kScenes[kSceneCount] = {  // In the order of Scene.
  {"desktop", 12, 5, 41, 38, 14, 0.3f, 0.05f, 0.8f, 0.4f, false, false, 0, kProgramsPage},
  {"gaming", 64, 97, 78, 71, 83, 1.6f, 0.4f, 46, 3.2f, false, false, 0, kGameProgramsPage},
  {"music", 34, 22, 52, 46, 27, 4.2f, 0.3f, 6, 1.4f, true, true, 0, kMusicProgramsPage},
  {"paused", 34, 22, 52, 46, 27, 0.6f, 0.1f, 2, 1.1f, true, false, 30, kMusicProgramsPage},
  {"agent", 34, 22, 52, 58, 24, 2.4f, 0.6f, 12, 8, false, false, 0, kAgentsPage},
  {"off", 34, 22, 52, 46, 27, 0.6f, 0.1f, 2, 1.1f, false, false, 0, kMusicProgramsPage},
  {"locked", 8, 4, 38, 37, 14, 0.2f, 0.04f, 0.5f, 0.3f, false, false, 0, kProgramsPage},
};

static const uint64_t kMemoryBytes = 32ull << 30, kVideoMemoryBytes = 12ull << 30;
static const int kClockStart = 14 * 60 + 32;  // Minutes since midnight.

inline Weather sceneWeather() {
  Weather weather;
  weather.available = true;
  weather.temperature = 21.4f;
  weather.weatherCode = 2;
  weather.description = "Partly cloudy";
  weather.units = "celsius";
  return weather;
}

// How far a reading is from the value of the scene in this second: -3 to 3.
// kind keeps the readings from moving together.
inline float wobble(uint32_t second, int kind) {
  return 1.8f * sinf(second * 1.1f + kind * 2.1f) + 1.2f * sinf(second * 0.43f + kind);
}

// Rhythm

// The 32 sound levels at this moment of a song: a bass drum on each beat, a snare on
// every second one, a cymbal between them and a melody that walks up and down.
inline void soundLevels(const Song &song, float seconds, uint8_t *levels) {
  static const uint8_t melody[] = {9, 12, 16, 12, 14, 19, 16, 11, 9, 14, 18, 21, 18, 14, 12, 7};
  const float beats = seconds * song.beatsPerMinute / 60, beat = beats - floorf(beats);
  const float half = beats * 2 - floorf(beats * 2);
  const bool second = (int)beats % 2 != 0;
  const float drum = expf(-4 * beat), snare = second ? expf(-6 * beat) : 0, cymbal = expf(-7 * half);
  const int step = (int)(beats * 2) % 16;
  const float note = melody[step] + (melody[(step + 1) % 16] - melody[step]) * half * half;
  // Quiet at both ends of the song.
  const float loud = fminf(1, fminf(0.45f + seconds * 0.07f, (song.seconds - seconds) * 0.25f));
  for (int i = 0; i < SpectrumBars::kBars; i++) {
    const float bass = expf(-i * i / 18.0f), top = i / 31.0f, away = (i - note) / 2.6f;
    float level = 0.16f + 0.06f * sinf(i * 1.7f + seconds * 5) - 0.08f * top;
    level += (0.25f + 0.55f * drum) * bass + 0.55f * expf(-away * away) * (1 - 0.4f * half);
    level += 0.28f * snare * expf(-(i - 15) * (i - 15) / 60.0f) + 0.3f * cymbal * top * top;
    level *= loud > 0 ? loud : 0;
    levels[i] = (uint8_t)(255 * (level < 0 ? 0 : level > 1 ? 1 : level));
  }
}

// Covers

namespace cover_paint {

struct Paint { float r, g, b; };

inline Paint paint(uint32_t hex) { return {(float)(hex >> 16 & 255), (float)(hex >> 8 & 255), (float)(hex & 255)}; }

// amount 0 keeps the ground, 1 covers it.
inline Paint over(Paint ground, Paint color, float amount) {
  const float a = amount < 0 ? 0 : amount > 1 ? 1 : amount;
  return {ground.r + (color.r - ground.r) * a, ground.g + (color.g - ground.g) * a, ground.b + (color.b - ground.b) * a};
}

// The display has few shades, so neighbours round differently and gradients stay smooth.
inline uint16_t pixel(Paint color, int x, int y) {
  static const uint8_t order[16] = {0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5};
  const float up = (order[y % 4 * 4 + x % 4] + 0.5f) / 16;
  const int r = (int)(color.r * 31 / 255 + up), g = (int)(color.g * 63 / 255 + up), b = (int)(color.b * 31 / 255 + up);
  return (uint16_t)((r > 31 ? 31 : r) << 11 | (g > 63 ? 63 : g) << 5 | (b > 31 ? 31 : b));
}

// How much of the pixel lies in the shape, 0..1.
inline float inside(float distance) { return distance <= -0.5f ? 1 : distance >= 0.5f ? 0 : 0.5f - distance; }
inline float disc(float x, float y, float cx, float cy, float rx, float ry) {
  const float dx = (x - cx) / rx, dy = (y - cy) / ry;
  return inside((sqrtf(dx * dx + dy * dy) - 1) * fminf(rx, ry));
}
inline float box(float x, float y, float left, float top, float right, float bottom, float radius) {
  const float dx = fmaxf(fmaxf(left + radius - x, x - right + radius), 0), dy = fmaxf(fmaxf(top + radius - y, y - bottom + radius), 0);
  if (dx > 0 || dy > 0) return inside(sqrtf(dx * dx + dy * dy) - radius);
  return inside(fmaxf(fmaxf(left - x, x - right), fmaxf(top - y, y - bottom)));
}

inline Paint lantern(Paint ground, float x, float y, float cx, float cy, float size) {
  const float rx = size, ry = size * 1.2f, dx = (x - cx) / rx, dy = (y - cy) / ry, away = dx * dx + dy * dy;
  Paint out = over(ground, paint(0xFFA04A), 0.55f * expf(-away * 0.7f));  // The light around it.
  Paint skin = over(paint(0xE2572B), paint(0xFFE08A), expf(-(dx * dx * 1.6f + (dy - 0.25f) * (dy - 0.25f) * 1.2f)));
  const float rib = sinf(dy * 11);
  skin = over(skin, paint(0xB03A1E), rib > 0.8f ? 0.35f : 0);
  out = over(out, skin, disc(x, y, cx, cy, rx, ry));
  out = over(out, paint(0x5A2418), box(x, y, cx - rx * 0.45f, cy - ry - 2, cx + rx * 0.45f, cy - ry + 2, 1));
  return over(out, paint(0x5A2418), box(x, y, cx - rx * 0.4f, cy + ry - 2, cx + rx * 0.4f, cy + ry + 2, 1));
}

// Three lanterns over a river at dusk.
inline Paint lanterns(float x, float y) {
  const float shore = 88;
  Paint out = y < shore ? over(paint(0x1C2352), paint(0xA8486A), y / shore) : over(paint(0x6B3560), paint(0x1A1C44), (y - shore) / 24);
  const float hills = 80 + 5 * sinf(x * 0.06f + 1) + 2 * sinf(x * 0.17f);
  if (y < shore) out = over(out, paint(0x2A1F45), inside(hills - y));
  // Their light on the water.
  for (float cx : {36.0f, 80.0f}) {
    const float dx = (x - cx - 2 * sinf(y * 1.3f)) / 9;
    if (y > shore) out = over(out, paint(0xFFB45C), 0.75f * expf(-dx * dx) * (0.6f + 0.4f * sinf(y * 1.9f)));
  }
  out = lantern(out, x, y, 97, 22, 8);
  out = lantern(out, x, y, 76, 54, 13);
  return lantern(out, x, y, 36, 42, 20);
}

// A bus in the light of its own windows, under a moon.
inline Paint nightBus(float x, float y) {
  Paint out = over(paint(0x0A1030), paint(0x1E5A66), y / 90);
  out = over(out, paint(0xE8F2D8), 0.35f * expf(-((x - 88) * (x - 88) + (y - 22) * (y - 22)) / 260));
  out = over(out, paint(0xF4F3DC), disc(x, y, 88, 22, 9, 9));
  // Houses, some of them awake.
  static const uint8_t roofs[] = {46, 34, 52, 40, 28, 44, 50, 38};
  const int house = (int)x / 14, roof = roofs[house % 8];
  if (y >= roof) {
    out = paint(0x101B3A);
    const int column = (int)x % 14, row = (int)(y - roof) % 9;
    const bool window = (column >= 3 && column < 6) || (column >= 8 && column < 11);
    if (window && row >= 4 && row < 7 && ((house * 5 + (int)(y - roof) / 9 * 3 + column / 7) % 4 == 0)) out = paint(0xD9A94E);
  }
  if (y >= 92) {
    out = over(paint(0x1B2233), paint(0x0C1020), (y - 92) / 20);
    if (y >= 101 && y < 103 && (int)(x + 4) % 22 < 12) out = paint(0x8E96A8);
  }
  // Its headlight.
  const float ahead = x - 101, beam = 3 + ahead * 0.35f;
  if (ahead > 0) out = over(out, paint(0xFFF0B0), 0.6f * inside(fabsf(y - 84) - beam) * (1 - ahead / 14));
  out = over(out, paint(0x2BB5A3), box(x, y, 9, 48, 102, 92, 7));
  out = over(out, paint(0x1B7F78), box(x, y, 9, 77, 102, 81, 0));
  for (int i = 0; i < 4; i++) {
    const float left = 15 + i * 17.5f;
    out = over(out, over(paint(0xFFE7A0), paint(0xF6B653), (y - 54) / 18), box(x, y, left, 54, left + 14, 71, 2));
  }
  out = over(out, over(paint(0xFFF3C8), paint(0xF6C873), (y - 54) / 30), box(x, y, 86, 54, 98, 88, 2));
  out = over(out, paint(0x1B7F78), box(x, y, 91.5f, 54, 92.5f, 88, 0));
  for (float wheel : {30.0f, 74.0f}) {
    out = over(out, paint(0x0B0F1C), disc(x, y, wheel, 92, 9, 9));
    out = over(out, paint(0x9AA6B4), disc(x, y, wheel, 92, 4, 4));
  }
  return out;
}

}  // namespace cover_paint

// pixels holds UiState::kCoverSize squared.
inline void paintCover(int song, uint16_t *pixels) {
  using namespace cover_paint;
  for (int y = 0; y < UiState::kCoverSize; y++) for (int x = 0; x < UiState::kCoverSize; x++) {
    *pixels++ = pixel(song ? nightBus(x + 0.5f, y + 0.5f) : lanterns(x + 0.5f, y + 0.5f), x, y);
  }
}
