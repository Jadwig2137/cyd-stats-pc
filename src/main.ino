#include <ArduinoOTA.h>
#include <ArduinoJson.h>
#include <ElegantOTA.h>
#include <ESPmDNS.h>
#include <HTTPClient.h>
#include <IRsend.h>
#include <Preferences.h>
#include <SPI.h>
#include <TFT_eSPI.h>
#include <TJpg_Decoder.h>
#include <WebServer.h>
#include <WiFi.h>
#include <time.h>

#include "looks.h"
#include "motion.h"
#include "tile_painter.h"
#include "render_scheduler.h"
#include "touch_gate.h"
#include "alert_banner.h"
#include "lyrics_window.h"
#include "playback_clock.h"
#include "plugin_page.h"
#include "plugin_http.h"
#include "spectrum_bars.h"
#include "music_follow.h"
#include "lyric_pictures.h"
#include "lyric_http.h"

#if __has_include("config.local.h")
#include "config.local.h"
#else
const char *ssid = "";
const char *password = "";
const char *ntpServer = "pool.ntp.org";
const long gmtOffset_sec = 3600;
const int daylightOffset_sec = 0;
const int telemetryProtocolVersion = 2;
const uint32_t telemetryStaleAfterMs = 5000;
const char *telemetryToken = "";
const char *mediaControlToken = "";
#endif

#ifndef CYD_TIMEZONE_RULE
#define CYD_TIMEZONE_RULE ""
#endif
#ifndef CYD_DEFAULT_TRANSPORT_MODE
#define CYD_DEFAULT_TRANSPORT_MODE "wifi_only"
#endif

#ifndef LDR_PIN
#define LDR_PIN 34
#endif
#ifndef MINBRIGHT
#define MINBRIGHT 10
#endif
#ifndef TFT_BRIGHT_CHANNEL
#define TFT_BRIGHT_CHANNEL 0
#endif
#ifndef TFT_BRIGHT_Bits
#define TFT_BRIGHT_Bits 8
#endif
#ifndef TFT_BRIGHT_FREQ
#define TFT_BRIGHT_FREQ 5000
#endif
#ifndef TFT_BL
#define TFT_BL 21
#endif
#ifndef LDR_RAW_BRIGHT
#define LDR_RAW_BRIGHT 0
#endif
#ifndef LDR_RAW_DARK
#define LDR_RAW_DARK 1500
#endif

static const int TOUCH_CLK_PIN = 25, TOUCH_MOSI_PIN = 32, TOUCH_CS_PIN = 33;
static const int TOUCH_IRQ_PIN = 36, TOUCH_MISO_PIN = 39;
static const char *DEVICE_MODEL = "CYD-2432S028";
static const char *DEVICE_HOSTNAME = "cyd-pc-stats";
static const char *FIRMWARE_VERSION = "5.3.0";
static const int PROTOCOL_VERSION = 2;
static const uint32_t AUTO_BACKLIGHT_OFF_AFTER_MS = 30000;
static const size_t MAX_JPEG_BYTES = 24 * 1024;
static const size_t COVER_BYTES = UiState::kCoverSize * UiState::kCoverSize * sizeof(uint16_t);  // Finished RGB565 pixels.
static const uint32_t LYRICS_SEARCH_MS = 9000;  // The app gives up on a lyrics request after 8 s.
static const uint32_t SERIAL_BAUD = 921600;
static const uint32_t SERIAL_MAX_PAYLOAD = 32 * 1024;
static const uint8_t SERIAL_MAGIC[4] = {'C', 'Y', 'D', '2'};
enum SerialMessageType : uint8_t { SERIAL_HELLO = 1, SERIAL_STATUS_REQUEST = 2, SERIAL_TELEMETRY = 3, SERIAL_DISPLAY_CONFIG = 4, SERIAL_ARTWORK = 5, SERIAL_TIME_SYNC = 6, SERIAL_SET_MODE = 7, SERIAL_ACK = 8, SERIAL_NACK = 9, SERIAL_STATUS = 10, SERIAL_MEDIA_COMMAND = 11, SERIAL_SPECTRUM = 12, SERIAL_PLUGIN = 13, SERIAL_LYRIC = 14 };

WebServer server(80);
TFT_eSPI tft;
SPIClass touchSPI(VSPI);
IRsend irsend(27);
Preferences preferences;
bool serverStarted = false;
bool handlersRegistered = false;
bool serialAuthenticated = false, mediaOverUsb = false;
String transportMode = "wifi_only";

struct SerialReceiver {
  uint8_t header[16];
  size_t headerLength = 0, payloadLength = 0, payloadRead = 0;
  uint8_t type = 0;
  uint16_t sequence = 0;
  uint32_t expectedCrc = 0;
  uint32_t discardedCrc = 0;
  unsigned long lastByteAt = 0;
  uint8_t *payload = nullptr;
} serialReceiver;

struct DisplayConfig {
  Look look = Look::BigType;
  Layout layout = Layout::Balanced;
  bool animations = true;
  bool reducedMotion = false;
  bool autoBrightness = true;
  uint8_t manualBrightness = 70;
  bool sleepEnabled = false;
  String sleepStart = "23:00", sleepEnd = "07:00";
  int cpuAlert = 90, gpuAlert = 90, gpuTempAlert = 75, memoryAlert = 90;
  uint16_t trendSeconds = 300;
  bool followMusic = true;
} displayConfig;

struct Telemetry {
  float cpu = NAN, cpuTemp = NAN, memoryPct = NAN;
  float gpu = NAN, gpuTemp = NAN, gpuFan = NAN, gpuPower = NAN;
  float networkRx = NAN, networkTx = NAN, diskRead = NAN, diskWrite = NAN;
  uint64_t memoryUsed = 0, memoryTotal = 0, gpuMemoryUsed = 0, gpuMemoryTotal = 0;
  uint32_t uptime = 0;
} stats;

struct Media {
  String title, artist, album, source, state, artworkId;
  bool playing = false, follows = false;  // follows: this source counts as music.
  bool romaji = true;  // Shown under a line in Japanese script.
  float duration = NAN;
  uint16_t accent = 0;  // RGB565 taken from the cover, 0 = none.
  unsigned long receivedAt = 0;
} media;
PlaybackClock playback;

enum LyricsState : uint8_t { LYRICS_OFF, LYRICS_NONE, LYRICS_READY };
LyricsState lyricsState = LYRICS_OFF;
unsigned long trackChangedAt = 0;
LyricsWindow lyrics;
LyricPictures lyricPictures;
LyricUpload lyricUpload;
bool lyricsView = false;          // Chosen by touch and kept on the device only.
SpectrumBars spectrum;
MusicFollow musicFollow;
// music_follow.h numbers the pages like Screen.
static_assert((int)Screen::Home == 0, "music_follow.h expects Home to be page 0");
static_assert((int)Screen::Media == 2, "music_follow.h expects Media to be page 2");
static_assert((int)Screen::Settings == 3, "music_follow.h expects Settings to be page 3");

PluginPageState plugins;
bool pluginSessionValid = false, pluginTelemetryOverUsb = false;
AlertBanner alertBanner;

struct Weather {
  float temperature = NAN, apparentTemperature = NAN, windKmh = NAN;
  String description, units, location;
  int weatherCode = -1;
  bool available = false, isDay = true;
} weather;

uint16_t *cover = nullptr;  // The decoded cover, UiState::kCoverSize squared.
bool coverReady = false;
size_t artworkLength = 0;
String cachedArtworkId;
uint8_t *incomingArtworkData = nullptr;
size_t incomingArtworkLength = 0;
bool incomingArtworkError = false;
uint8_t lastJpegResult = 255;
uint16_t lastJpegWidth = 0, lastJpegHeight = 0, lastJpegBlocks = 0;
String mediaCommandHost, mediaCommandPath = "/media/command";
uint16_t mediaCommandPort = 8765;

unsigned long lastStatMillis = 0;
unsigned long lastTick = 0, lastDisplayUpdate = 0, lastBrightnessUpdate = 0;
unsigned long lastTimeSyncCheck = 0, lastTouchMillis = 0;
TouchGate touchGate;
unsigned long lastSpectrumStep = 0, lastSpectrumFade = 0;
bool timeSynced = false, backlightOff = false;
bool otaInProgress = false;
String lastSender = "-";
uint8_t currentPage = 0, settingsSection = 0;
int currentBrightness = 255, lastLdrRaw = 0, lastTargetBrightness = 255;
RenderScheduler renderScheduler;
Canvas canvas;
TilePainter painter;
UiState ui;               // What the panel shows. Its texts are valid only while painting.
Motion motion;
bool inMotion = false;    // Something above the spectrum has not reached its place yet.
uint32_t coverVersion = 0;
int8_t shownLyric = -1;
uint32_t serialRejectedFrames = 0, serialCrcErrors = 0;

int configuredProtocolVersion() { return telemetryProtocolVersion > 0 ? telemetryProtocolVersion : PROTOCOL_VERSION; }
uint32_t configuredStaleAfterMs() { return telemetryStaleAfterMs > 0 ? telemetryStaleAfterMs : 5000; }
const char *configuredTelemetryToken() { return telemetryToken ? telemetryToken : ""; }
const char *configuredMediaControlToken() { return mediaControlToken ? mediaControlToken : ""; }
const char *configuredDefaultTransportMode() { return CYD_DEFAULT_TRANSPORT_MODE; }

String clockText() {
  struct tm info; int hour, minute;
  if (timeSynced && getLocalTime(&info)) { hour = info.tm_hour; minute = info.tm_min; }
  else { uint32_t now = millis() / 1000; hour = (now / 3600) % 24; minute = (now / 60) % 60; }
  return (hour < 10 ? "0" : "") + String(hour) + ":" + (minute < 10 ? "0" : "") + String(minute);
}

bool stale() { return lastStatMillis == 0 || millis() - lastStatMillis > configuredStaleAfterMs(); }

void invalidatePluginSession() {
  if (!pluginSessionValid) return;
  pluginSessionValid = false;
  plugins.markStale();
  renderScheduler.request();
}

bool receivePlugin(const char *body, size_t length, bool matchingSender) {
  const bool matchingSession = pluginSessionValid && !stale() && matchingSender;
  if (!plugins.receive(body, length, matchingSession)) return false;
  renderScheduler.request();
  return true;
}

bool autoBacklightExpired() {
  return bothOlderThan(millis(), lastStatMillis, lastTouchMillis, AUTO_BACKLIGHT_OFF_AFTER_MS);
}

int minutesFromText(const String &value) {
  if (value.length() != 5 || value[2] != ':') return -1;
  int hour = value.substring(0, 2).toInt(), minute = value.substring(3).toInt();
  if (hour < 0 || hour > 23 || minute < 0 || minute > 59) return -1;
  return hour * 60 + minute;
}

bool scheduledSleepActive() {
  if (!displayConfig.sleepEnabled || !timeSynced) return false;
  struct tm info; if (!getLocalTime(&info)) return false;
  int now = info.tm_hour * 60 + info.tm_min, start = minutesFromText(displayConfig.sleepStart), end = minutesFromText(displayConfig.sleepEnd);
  if (start < 0 || end < 0 || start == end) return false;
  return start < end ? now >= start && now < end : now >= start || now < end;
}

// Every sleep and wake decision goes through here, so an urgent alert counts in all of them.
bool sleepDue() {
  return scheduledSleepActive() && !alertBanner.wakes(plugins.snapshot().alert, pluginSessionValid && !stale());
}

void writeBacklightPWM(int value) { ledcWrite(TFT_BRIGHT_CHANNEL, constrain(value, 0, 255)); }
void updateBacklight(bool force = false) {
  if (backlightOff) return;
  unsigned long now = millis(); if (!force && now - lastBrightnessUpdate < 500) return;
  lastBrightnessUpdate = now;
  if (displayConfig.autoBrightness) {
    lastLdrRaw = analogRead(LDR_PIN);
    lastTargetBrightness = constrain(map(lastLdrRaw, LDR_RAW_BRIGHT, LDR_RAW_DARK, 255, MINBRIGHT), MINBRIGHT, 255);
  } else {
    lastTargetBrightness = constrain((int)round(displayConfig.manualBrightness * 255.0f / 100.0f), MINBRIGHT, 255);
  }
  currentBrightness = lastTargetBrightness; writeBacklightPWM(currentBrightness);
}
void paintScreen(int top = 0);
// The picture is finished before the light comes on.
void setBacklight(bool on) {
  if (on) paintScreen();
  backlightOff = !on;
  if (on) updateBacklight(true); else writeBacklightPWM(0);
}
void setupBacklight() {
  pinMode(LDR_PIN, INPUT); analogReadResolution(12);
  ledcSetup(TFT_BRIGHT_CHANNEL, TFT_BRIGHT_FREQ, TFT_BRIGHT_Bits);
  ledcAttachPin(TFT_BL, TFT_BRIGHT_CHANNEL); setBacklight(true);
}

void loadDisplayConfig() {
  preferences.begin("cyd-display", true);
  displayConfig.look = (Look)min((int)preferences.getUChar("theme", 0), 2);
  displayConfig.layout = (Layout)min((int)preferences.getUChar("layout", 0), 2);
  displayConfig.animations = preferences.getBool("animations", true);
  displayConfig.reducedMotion = preferences.getBool("reduced", false);
  displayConfig.autoBrightness = preferences.getBool("autoBright", true);
  displayConfig.manualBrightness = constrain((int)preferences.getUChar("manualBright", 70), 20, 100);
  displayConfig.sleepEnabled = preferences.getBool("sleep", false);
  displayConfig.sleepStart = preferences.getString("sleepStart", "23:00");
  displayConfig.sleepEnd = preferences.getString("sleepEnd", "07:00");
  displayConfig.cpuAlert = preferences.getInt("cpuAlert", 90);
  displayConfig.gpuAlert = preferences.getInt("gpuAlert", 90);
  displayConfig.gpuTempAlert = preferences.getInt("tempAlert", 75);
  displayConfig.memoryAlert = preferences.getInt("memAlert", 90);
  displayConfig.trendSeconds = preferences.getUShort("trend", 300);
  displayConfig.followMusic = preferences.getBool("follow", true);
  lyricsView = preferences.getBool("lyricsView", false);
  preferences.end();
  preferences.begin("cyd-link", true);
  transportMode = preferences.getString("mode", configuredDefaultTransportMode());
  preferences.end();
  if (transportMode != "wifi_only" && transportMode != "usb_only" && transportMode != "usb_preferred") transportMode = "wifi_only";
}

void saveTransportMode() {
  preferences.begin("cyd-link", false); preferences.putString("mode", transportMode); preferences.end();
}

void saveDisplayConfig() {
  preferences.begin("cyd-display", false);
  preferences.putUChar("theme", (uint8_t)displayConfig.look); preferences.putUChar("layout", (uint8_t)displayConfig.layout);
  preferences.putBool("animations", displayConfig.animations); preferences.putBool("reduced", displayConfig.reducedMotion);
  preferences.putBool("autoBright", displayConfig.autoBrightness); preferences.putUChar("manualBright", displayConfig.manualBrightness); preferences.putBool("sleep", displayConfig.sleepEnabled);
  preferences.putString("sleepStart", displayConfig.sleepStart); preferences.putString("sleepEnd", displayConfig.sleepEnd);
  preferences.putInt("cpuAlert", displayConfig.cpuAlert); preferences.putInt("gpuAlert", displayConfig.gpuAlert);
  preferences.putInt("tempAlert", displayConfig.gpuTempAlert); preferences.putInt("memAlert", displayConfig.memoryAlert);
  preferences.putUShort("trend", displayConfig.trendSeconds); preferences.putBool("follow", displayConfig.followMusic); preferences.end();
}

void setLyricsView(bool enabled) {
  if (lyricsView == enabled) return;
  lyricsView = enabled;
  preferences.begin("cyd-display", false); preferences.putBool("lyricsView", lyricsView); preferences.end();
}

bool pageHasBanner() { return currentPage != 1; }
bool lyricsViewActive() { return currentPage == 2 && lyricsView; }

bool jpgOutput(int16_t x, int16_t y, uint16_t width, uint16_t height, uint16_t *bitmap) {
  const int size = UiState::kCoverSize;
  for (int j = 0; j < height; j++) {
    for (int i = 0; i < width; i++) {
      int px = x + i, py = y + j;
      if (px >= 0 && px < size && py >= 0 && py < size) cover[py * size + px] = bitmap[j * width + i];
    }
  }
  lastJpegBlocks++; return true;
}

// Finished pixels have exactly the size of the cover, which no accepted JPEG reaches.
bool validArtwork(const uint8_t *data, size_t length) {
  return length == COVER_BYTES || (length >= 2 && length <= MAX_JPEG_BYTES && data[0] == 0xFF && data[1] == 0xD8);
}

// Keeps finished pixels as they are and decodes a JPEG once, on arrival. The JPEG itself is not kept.
void saveArtwork(const uint8_t *data, size_t length, const String &id) {
  const int size = UiState::kCoverSize;
  cachedArtworkId = id; artworkLength = length; coverReady = false; lastJpegBlocks = 0;
  if (!cover) return;
  if (length == COVER_BYTES) {
    memcpy(cover, data, length);
    lastJpegResult = JDR_OK; lastJpegWidth = lastJpegHeight = size;
    coverReady = true; coverVersion++;
    renderScheduler.request();
    return;
  }
  lastJpegResult = TJpgDec.getJpgSize(&lastJpegWidth, &lastJpegHeight, data, length);
  if (lastJpegResult == JDR_OK) {
    uint8_t scale = 1;
    while (scale < 8 && max(lastJpegWidth, lastJpegHeight) / scale > size) scale *= 2;
    memset(cover, 0, size * size * sizeof(uint16_t));
    TJpgDec.setJpgScale(scale);
    lastJpegResult = TJpgDec.drawJpg((size - lastJpegWidth / scale) / 2, (size - lastJpegHeight / scale) / 2, data, length);
  }
  coverReady = lastJpegResult == JDR_OK && lastJpegBlocks > 0; coverVersion++;
  renderScheduler.request();
}

bool artworkReady() { return coverReady && media.artworkId.length() && media.artworkId == cachedArtworkId; }

bool cpuAlertActive() { return !isnan(stats.cpu) && stats.cpu >= displayConfig.cpuAlert; }
bool gpuLoadAlertActive() { return !isnan(stats.gpu) && stats.gpu >= displayConfig.gpuAlert; }
bool gpuTempAlertActive() { return !isnan(stats.gpuTemp) && stats.gpuTemp >= displayConfig.gpuTempAlert; }
bool memAlertActive() { return !isnan(stats.memoryPct) && stats.memoryPct >= displayConfig.memoryAlert; }

float liveMediaPosition() {
  // Freeze playback extrapolation at the stale boundary and cap at track duration.
  float livePosition = playback.position(!stale() ? (millis() - media.receivedAt) : configuredStaleAfterMs());
  if (!isnan(livePosition) && !isnan(media.duration) && media.duration > 0) livePosition = min(livePosition, media.duration);
  return livePosition;
}

const char *pluginEmptyMessage(PluginView view) {
  switch (view) {
    case PluginView::Waiting: return "Waiting for the PC";
    case PluginView::NeedsApp: return "Use the latest Windows app";
    case PluginView::Offline: return "Offline";
    default: return "No plugins installed";
  }
}

// Takes the place of the current line while there are no lyrics.
const char *lyricsMessage() {
  if (lastStatMillis == 0) return "Waiting for the PC";
  if (lyricsState == LYRICS_OFF) return "Enable lyrics in Sources";
  // The app also sends an empty list while it is still searching.
  return millis() - trackChangedAt < LYRICS_SEARCH_MS ? "" : "No synced lyrics";
}

// What the track and its position call for right now.
StageView currentStage() {
  const StageInput input = {media.title.length() > 0, lyricsState != LYRICS_OFF, lyricsState == LYRICS_READY,
                            millis() - trackChangedAt < LYRICS_SEARCH_MS};
  return musicStage(input, lyrics.breakAt(liveMediaPosition()));
}

const char *themeApiName(Look look) { return look == Look::Gauges ? "dark_neon" : look == Look::Levels ? "monochrome" : "cyberpunk"; }
const char *layoutApiName(Layout layout) { return layout == Layout::Performance ? "performance" : layout == Layout::Media ? "media" : "balanced"; }

void addSetting(const char *label, const String &value, SettingKind kind = SettingKind::Choice, bool on = false) {
  Setting &row = ui.settings[ui.settingCount++];
  row.label = label; row.kind = kind; row.on = on;
  strlcpy(row.value, value.c_str(), sizeof(row.value));
}
void addToggle(const char *label, bool on) { addSetting(label, on ? "On" : "Off", SettingKind::Toggle, on); }

// The rows match changeSetting().
void fillSettings() {
  if (settingsSection == 0) {
    addSetting("Look", displayConfig.look == Look::Gauges ? "Gauges" : displayConfig.look == Look::Levels ? "Levels" : "Big type");
    addSetting("Home layout", displayConfig.layout == Layout::Performance ? "Performance" : displayConfig.layout == Layout::Media ? "Media" : "Balanced");
    addToggle("Animations", displayConfig.animations);
    addToggle("Reduced motion", displayConfig.reducedMotion);
    addSetting("Brightness", displayConfig.autoBrightness ? String("Auto") : String(displayConfig.manualBrightness) + "%");
    addToggle("Follow music", displayConfig.followMusic);
  } else if (settingsSection == 1) {
    addSetting("CPU alert", String(displayConfig.cpuAlert) + "%");
    addSetting("GPU alert", String(displayConfig.gpuAlert) + "%");
    addSetting("GPU temperature", String(displayConfig.gpuTempAlert) + " \xC2\xB0" "C");
    addSetting("RAM alert", String(displayConfig.memoryAlert) + "%");
    addSetting("Defaults", "Reset");
  } else {
    if (displayConfig.sleepEnabled && !timeSynced) addSetting("Scheduled sleep", "Waiting for time");
    else addToggle("Scheduled sleep", displayConfig.sleepEnabled);
    addSetting("Sleep start", displayConfig.sleepStart);
    addSetting("Sleep end", displayConfig.sleepEnd);
    addSetting("Connection", mediaOverUsb ? String("USB") : WiFi.status() == WL_CONNECTED ? WiFi.localIP().toString() + ", " + String(WiFi.RSSI()) + " dBm" : String("Reconnecting"), SettingKind::Info);
    addSetting("Firmware", FIRMWARE_VERSION, SettingKind::Info);
    addSetting("Free memory", String(ESP.getFreeHeap() / 1024) + (transportMode == "usb_only" || !strlen(configuredTelemetryToken()) ? " KB, OTA off" : " KB, OTA on"), SettingKind::Info);
  }
}

// Pictures belong to a look. After a change the lines are romaji until the PC has sent new ones.
void matchPictures() {
  static_assert((int)Look::BigType == 0 && (int)Look::Gauges == 1 && (int)Look::Levels == 2, "lyric_pictures.h numbers the looks");
  lyricPictures.use((uint8_t)displayConfig.look + 1);
}

// Collects everything the screen shows. The looks read nothing else.
void updateUi() {
  ui = UiState();
  const bool isStale = stale(), isLive = !isStale;
  ui.look = displayConfig.look; ui.layout = displayConfig.layout; ui.screen = (Screen)currentPage;
  ui.link = lastStatMillis == 0 ? Link::Waiting : isStale ? Link::Offline : Link::Live;
  ui.usb = mediaOverUsb; ui.offlineSeconds = (millis() - lastStatMillis) / 1000;
  strlcpy(ui.clock, clockText().c_str(), sizeof(ui.clock));
  strlcpy(ui.wifiText, (transportMode == "usb_only" ? String("Wi-Fi: off") : WiFi.status() == WL_CONNECTED ? "Wi-Fi: " + WiFi.localIP().toString() : String("Wi-Fi: connecting")).c_str(), sizeof(ui.wifiText));
  strlcpy(ui.usbText, serialAuthenticated ? "USB: connected" : "USB: waiting", sizeof(ui.usbText));
  strlcpy(ui.sender, lastSender.c_str(), sizeof(ui.sender));

  ui.cpu = stats.cpu; ui.cpuTemp = stats.cpuTemp; ui.gpu = stats.gpu; ui.gpuTemp = stats.gpuTemp; ui.memory = stats.memoryPct;
  ui.memoryUsed = stats.memoryUsed; ui.memoryTotal = stats.memoryTotal; ui.vramUsed = stats.gpuMemoryUsed; ui.vramTotal = stats.gpuMemoryTotal;
  ui.down = stats.networkRx; ui.up = stats.networkTx; ui.read = stats.diskRead; ui.write = stats.diskWrite;
  ui.cpuAlert = isLive && cpuAlertActive(); ui.gpuAlert = isLive && gpuLoadAlertActive();
  ui.gpuHot = isLive && gpuTempAlertActive(); ui.memoryAlert = isLive && memAlertActive();

  ui.weather = weather.available; ui.day = weather.isDay; ui.fahrenheit = weather.units == "fahrenheit";
  ui.temperature = weather.temperature; ui.weatherCode = weather.weatherCode; ui.weatherText = weather.description.c_str();

  ui.title = media.title.c_str(); ui.artist = media.artist.c_str(); ui.album = media.album.c_str(); ui.source = media.source.c_str();
  ui.playing = media.playing; ui.paused = media.state == "paused";
  ui.position = liveMediaPosition(); ui.duration = media.duration; ui.accent = media.accent;
  ui.cover = artworkReady() ? cover : nullptr; ui.coverVersion = coverVersion;

  ui.lyricsView = lyricsView; ui.lyricsMessage = lyricsState != LYRICS_READY;
  const LyricsSelection lines = lyrics.select(ui.position);
  ui.previousLine = lyrics.text(lines.previous); ui.nextLine = lyrics.text(lines.next);
  ui.currentLine = ui.lyricsMessage ? lyricsMessage() : lyrics.text(lines.current);
  matchPictures();
  ui.previousPicture = lyricPictures.find(lyrics.id(lines.previous), LyricPictures::kNeighbour);
  ui.currentPicture = lyricPictures.find(lyrics.id(lines.current), LyricPictures::kCurrent);
  ui.nextPicture = lyricPictures.find(lyrics.id(lines.next), LyricPictures::kNeighbour);
  ui.romaji = media.romaji;
  if (isLive && !displayConfig.reducedMotion) for (int i = 0; i < SpectrumBars::kBars; i++) ui.spectrum[i] = spectrum.level(i);
  ui.bars = mediaOverUsb && !displayConfig.reducedMotion;
  if (lyricsViewActive()) {
    const StageView view = currentStage();
    ui.stage = view.stage; ui.dots = view.dots;
  }

  const PluginSnapshot &snapshot = plugins.snapshot();
  ui.page = snapshot.page.present ? &snapshot.page : nullptr;
  ui.pluginMessage = pluginEmptyMessage(plugins.view());
  ui.banner = alertBanner.draw(snapshot.alert, pageHasBanner()) ? &snapshot.alert : nullptr;

  ui.section = settingsSection;
  if (currentPage == 3) fillSettings();
  motion.apply(ui, millis(), displayConfig.animations && !displayConfig.reducedMotion);
}

// Draws the screen in memory and sends the tiles that changed. The rows above top stay as they are.
void paintScreen(int top) {
  uint32_t startedAt = millis();
  const Stage before = ui.stage;
  updateUi();
  if (ui.stage != before) top = 0;  // The bottom rows alone cannot show a new stage.
  tft.startWrite();
  uint32_t sent = painter.paint(canvas, [](Canvas &c) { drawScreen(c, ui); },
    [](int x, int y, int width, int height, const uint16_t *pixels) {
      tft.setAddrWindow(x, y, width, height);
      for (int row = 0; row < height; row++) tft.pushPixels(pixels + row * Canvas::kWidth, width);
    }, top);
  tft.endWrite();
  // A partial paint leaves the lyric lines above as they were, and their movement unfinished.
  if (top) { inMotion |= motion.moving(); renderScheduler.recordSpectrum(millis() - startedAt); return; }
  inMotion = motion.moving();
  shownLyric = lyrics.select(ui.position).current;
  renderScheduler.record(millis() - startedAt, sent == Canvas::kWidth * Canvas::kHeight);
}

uint16_t readTouch(uint8_t command) {
  touchSPI.beginTransaction(SPISettings(2500000, MSBFIRST, SPI_MODE0));
  digitalWrite(TOUCH_CS_PIN, LOW); touchSPI.transfer(command);
  uint16_t value = ((touchSPI.transfer(0) << 8) | touchSPI.transfer(0)) >> 3;
  digitalWrite(TOUCH_CS_PIN, HIGH);
  touchSPI.endTransaction();
  return value & 0x0FFF;
}

uint16_t readFilteredTouch(uint8_t command) {
  uint16_t a = readTouch(command), b = readTouch(command), c = readTouch(command);
  if (a > b) { uint16_t t = a; a = b; b = t; }
  if (b > c) { uint16_t t = b; b = c; c = t; }
  if (a > b) { uint16_t t = a; a = b; b = t; }
  return b;
}

void requestMediaControl(const char *action);
void redrawNow() {
  renderScheduler.take();
  lastDisplayUpdate = millis(); paintScreen();
}
void setPage(uint8_t page) {
  if (page == currentPage) return;
  currentPage = page; redrawNow();
}
// In the dark the page changes without painting, and the light stays off.
void openPage(uint8_t page) {
  if (backlightOff) currentPage = page;
  else setPage(page);
}
// Asked after each packet, before it can wake the light, and on every loop pass.
void followMusic() {
  if (otaInProgress) return;  // Packets still arrive over USB during an update.
  const int page = musicFollow.update(millis(), !stale(), media.playing && media.follows, currentPage, displayConfig.followMusic);
  if (page != MusicFollow::kStay) openPage(page);
}

int nextPercentThreshold(int value) { value += 5; return value > 100 ? 50 : value; }
String addMinutes(String value, int increment) {
  int minutes = minutesFromText(value); if (minutes < 0) minutes = 0;
  minutes = (minutes + increment + 1440) % 1440;
  int hour = minutes / 60, minute = minutes % 60;
  return (hour < 10 ? "0" : "") + String(hour) + ":" + (minute < 10 ? "0" : "") + String(minute);
}

bool changeSetting(uint8_t row) {
  if (settingsSection == 0) {
    if (row == 0) displayConfig.look = (Look)(((int)displayConfig.look + 1) % 3);
    else if (row == 1) displayConfig.layout = (Layout)(((int)displayConfig.layout + 1) % 3);
    else if (row == 2) displayConfig.animations = !displayConfig.animations;
    else if (row == 3) displayConfig.reducedMotion = !displayConfig.reducedMotion;
    else if (row == 4) {
      if (displayConfig.autoBrightness) { displayConfig.autoBrightness = false; displayConfig.manualBrightness = 20; }
      else if (displayConfig.manualBrightness < 40) displayConfig.manualBrightness = 40;
      else if (displayConfig.manualBrightness < 60) displayConfig.manualBrightness = 60;
      else if (displayConfig.manualBrightness < 80) displayConfig.manualBrightness = 80;
      else if (displayConfig.manualBrightness < 100) displayConfig.manualBrightness = 100;
      else displayConfig.autoBrightness = true;
      updateBacklight(true);
    }
    else displayConfig.followMusic = !displayConfig.followMusic;
  } else if (settingsSection == 1) {
    if (row == 0) displayConfig.cpuAlert = nextPercentThreshold(displayConfig.cpuAlert);
    else if (row == 1) displayConfig.gpuAlert = nextPercentThreshold(displayConfig.gpuAlert);
    else if (row == 2) { displayConfig.gpuTempAlert += 5; if (displayConfig.gpuTempAlert > 100) displayConfig.gpuTempAlert = 50; }
    else if (row == 3) displayConfig.memoryAlert = nextPercentThreshold(displayConfig.memoryAlert);
    else { displayConfig.cpuAlert = 90; displayConfig.gpuAlert = 90; displayConfig.gpuTempAlert = 75; displayConfig.memoryAlert = 90; }
  } else {
    if (row == 0) displayConfig.sleepEnabled = !displayConfig.sleepEnabled;
    else if (row == 1) displayConfig.sleepStart = addMinutes(displayConfig.sleepStart, 30);
    else if (row == 2) displayConfig.sleepEnd = addMinutes(displayConfig.sleepEnd, 30);
    else return false;
  }
  return true;
}

void checkTouch() {
  if (!touchGate.ready(digitalRead(TOUCH_IRQ_PIN) == LOW, millis())) return;
  uint16_t rawX = readFilteredTouch(0xD0), rawY = readFilteredTouch(0x90); if (rawX < 250 || rawX > 3900 || rawY < 250 || rawY > 3900) return;
  touchGate.accept(); lastTouchMillis = millis();
  if (backlightOff) {
    if (!sleepDue()) setBacklight(true);
    return;
  }
  int x = constrain(map(rawY, 300, 3800, 0, 319), 0, 319), y = constrain(map(rawX, 300, 3800, 0, 239), 0, 239);
  const TouchAction action = touchAction(ui, x, y);  // Judged by what the user sees.
  switch (action.kind) {
    case TouchKind::Page: musicFollow.tabTapped(); setPage(action.index); break;
    case TouchKind::Banner: alertBanner.tap(); redrawNow(); break;
    case TouchKind::Previous: motion.press(0, millis()); redrawNow(); requestMediaControl("previous"); break;
    case TouchKind::PlayPause: motion.press(1, millis()); redrawNow(); requestMediaControl("play_pause"); break;
    case TouchKind::Next: motion.press(2, millis()); redrawNow(); requestMediaControl("next"); break;
    case TouchKind::Lyrics: setLyricsView(!lyricsView); redrawNow(); break;
    case TouchKind::Section: settingsSection = action.index; redrawNow(); break;
    case TouchKind::Setting: if (changeSetting(action.index)) { saveDisplayConfig(); redrawNow(); } break;
    case TouchKind::None: break;
  }
}

bool constantTimeEquals(const String &actual, const char *expected) {
  size_t expectedLength = strlen(expected), length = actual.length(); uint8_t difference = (uint8_t)(length ^ expectedLength);
  for (size_t index = 0; index < max(length, expectedLength); index++) difference |= (uint8_t)((index < length ? actual[index] : 0) ^ (index < expectedLength ? expected[index] : 0));
  return difference == 0;
}
bool hasBearerToken(const char *expected) {
  if (!expected || !strlen(expected) || !server.hasHeader("Authorization")) return false;
  String header = server.header("Authorization"); return header.startsWith("Bearer ") && constantTimeEquals(header.substring(7), expected);
}

bool validNumber(JsonVariantConst value, float minimum, float maximum, bool nullable = true) {
  if (value.isNull()) return nullable;
  if (!value.is<float>() && !value.is<double>() && !value.is<int>() && !value.is<long>()) return false;
  float number = value.as<float>(); return isfinite(number) && number >= minimum && number <= maximum;
}
bool validCounter(JsonVariantConst value) {
  if (value.isNull()) return true;
  if (!value.is<uint64_t>() && !value.is<unsigned long>() && !value.is<long>() && !value.is<int>()) return false;
  return value.as<double>() >= 0;
}
float jsonFloat(JsonVariantConst value) { return value.isNull() ? NAN : value.as<float>(); }
uint64_t jsonUInt(JsonVariantConst value) { return value.isNull() ? 0 : value.as<uint64_t>(); }

bool validTelemetry(JsonDocument &doc) {
  if (doc["version"].as<int>() != configuredProtocolVersion() || !doc["system"].is<JsonObject>() || !doc["gpu"].is<JsonObject>() || !doc["media"].is<JsonObject>()) return false;
  JsonObjectConst system = doc["system"], gpu = doc["gpu"], incomingMedia = doc["media"];
  if (!validNumber(system["cpu_percent"], 0, 100) || !validNumber(system["cpu_temperature_c"], -50, 150) || !validNumber(system["memory_percent"], 0, 100)) return false;
  if (!validCounter(system["memory_used_bytes"]) || !validCounter(system["memory_total_bytes"])) return false;
  for (const char *key : {"network_rx_bytes_per_sec", "network_tx_bytes_per_sec", "disk_read_bytes_per_sec", "disk_write_bytes_per_sec"}) if (!validNumber(system[key], 0, 1.0e12f)) return false;
  if (!validNumber(gpu["utilization_percent"], 0, 100) || !validNumber(gpu["temperature_c"], -50, 150) || !validNumber(gpu["fan_percent"], 0, 100) || !validNumber(gpu["power_watts"], 0, 5000)) return false;
  if (!validCounter(gpu["memory_used_bytes"]) || !validCounter(gpu["memory_total_bytes"])) return false;
  String state = incomingMedia["state"] | "none"; if (state != "playing" && state != "paused" && state != "stopped" && state != "none" && state != "unknown") return false;
  if (!validNumber(incomingMedia["position_s"], 0, 604800) || !validNumber(incomingMedia["duration_s"], 0, 604800)) return false;
  if (!incomingMedia["position_s"].isNull() && !incomingMedia["duration_s"].isNull() && incomingMedia["position_s"].as<float>() > incomingMedia["duration_s"].as<float>() + 10) return false;
  if (!doc["uptime_ms"].isNull() && !validCounter(doc["uptime_ms"])) return false;
  return true;
}

// Lines that cannot be used are skipped; they never reject the packet.
void applyLyrics(JsonVariantConst incoming) {
  const LyricsState before = lyricsState;
  lyrics.clear();
  if (!incoming.is<JsonArrayConst>()) { lyricsState = LYRICS_OFF; return; }
  for (JsonVariantConst line : incoming.as<JsonArrayConst>()) {
    if (validNumber(line["t"], -10, 604800, false)) lyrics.add(line["t"].as<float>(), line["text"].as<const char *>(), line["id"] | (uint32_t)0);
  }
  lyricsState = lyrics.count() ? LYRICS_READY : LYRICS_NONE;
  // A restarted app searches again for the same track.
  if (lyricsState == LYRICS_NONE && before != LYRICS_NONE) trackChangedAt = millis();
}

bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb) {
  if (!validTelemetry(doc)) return false;
  JsonObject system = doc["system"], gpu = doc["gpu"], incomingMedia = doc["media"];
  String nextTitle = incomingMedia["title"] | "", nextArtist = incomingMedia["artist"] | "", nextAlbum = incomingMedia["album"] | "";
  String nextSource = incomingMedia["source"] | "", nextState = incomingMedia["state"] | "none", nextArtworkId = incomingMedia["artwork_id"] | "";
  bool trackChanged = media.title != nextTitle || media.artist != nextArtist;
  if (trackChanged) trackChangedAt = millis();
  bool wasStale = stale();
  if (!pluginSessionValid || wasStale || pluginTelemetryOverUsb != fromUsb || (!fromUsb && lastSender != senderLabel)) {
    plugins.startSession();
    pluginSessionValid = true;
    pluginTelemetryOverUsb = fromUsb;
  }
  stats.cpu = jsonFloat(system["cpu_percent"]); stats.cpuTemp = jsonFloat(system["cpu_temperature_c"]); stats.memoryPct = jsonFloat(system["memory_percent"]);
  stats.memoryUsed = jsonUInt(system["memory_used_bytes"]); stats.memoryTotal = jsonUInt(system["memory_total_bytes"]);
  stats.networkRx = jsonFloat(system["network_rx_bytes_per_sec"]); stats.networkTx = jsonFloat(system["network_tx_bytes_per_sec"]);
  stats.diskRead = jsonFloat(system["disk_read_bytes_per_sec"]); stats.diskWrite = jsonFloat(system["disk_write_bytes_per_sec"]);
  stats.uptime = doc["uptime_ms"].isNull() ? 0 : doc["uptime_ms"].as<uint64_t>() / 1000;
  stats.gpu = jsonFloat(gpu["utilization_percent"]); stats.gpuTemp = jsonFloat(gpu["temperature_c"]); stats.gpuFan = jsonFloat(gpu["fan_percent"]); stats.gpuPower = jsonFloat(gpu["power_watts"]);
  stats.gpuMemoryUsed = jsonUInt(gpu["memory_used_bytes"]); stats.gpuMemoryTotal = jsonUInt(gpu["memory_total_bytes"]);
  media.title = nextTitle; media.artist = nextArtist; media.album = nextAlbum; media.source = nextSource;
  media.state = nextState; media.playing = media.state == "playing"; media.duration = jsonFloat(incomingMedia["duration_s"]); media.artworkId = nextArtworkId; media.receivedAt = millis();
  playback.receive(jsonFloat(incomingMedia["position_s"]), media.playing, trackChanged || wasStale, media.receivedAt);
  media.accent = incomingMedia["accent"] | (uint16_t)0;
  media.follows = incomingMedia["follow"] | false;
  media.romaji = incomingMedia["romaji"] | true;
  applyLyrics(incomingMedia["lyrics"]);
  JsonObject sender = doc["sender"].as<JsonObject>(); mediaCommandHost = sender["media_command_host"] | senderLabel; mediaCommandPort = constrain(sender["media_command_port"] | 8765, 1, 65535); mediaCommandPath = sender["media_command_path"] | "/media/command"; mediaOverUsb = fromUsb;
  JsonObject incomingWeather = doc["weather"].as<JsonObject>(); weather.available = !incomingWeather.isNull() && !incomingWeather["temperature"].isNull();
  weather.temperature = jsonFloat(incomingWeather["temperature"]); weather.apparentTemperature = jsonFloat(incomingWeather["apparent_temperature"]); weather.windKmh = jsonFloat(incomingWeather["wind_kmh"]);
  weather.weatherCode = incomingWeather["weather_code"] | -1; weather.description = incomingWeather["description"] | ""; weather.units = incomingWeather["units"] | "celsius"; weather.location = incomingWeather["location"] | ""; weather.isDay = incomingWeather["is_day"] | true;
  lastStatMillis = millis(); lastSender = senderLabel;
  followMusic();
  renderScheduler.request();
  if (backlightOff && !sleepDue()) setBacklight(true);
  return true;
}

// Every answer to telemetry says what the display is missing. start is an open JSON object.
String telemetryReply(const String &start) {
  matchPictures();
  lyricPictures.want(lyrics, lyrics.select(liveMediaPosition()).current);
  char order[LyricPictures::kMaxOrder];
  String reply = start;
  if (plugins.syncNeeded()) reply += ",\"plugin_sync\":true";
  if (lyricPictures.order(order, sizeof(order))) { reply += ","; reply += order; }
  return reply + "}";
}

bool receiveLyric(const uint8_t *data, size_t length) {
  if (!lyricPictures.receive(data, length)) return false;
  renderScheduler.request();
  return true;
}

void handleTelemetry() {
  if (!hasBearerToken(configuredTelemetryToken())) { server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; }
  DynamicJsonDocument doc(12288); DeserializationError error = deserializeJson(doc, server.arg("plain"));
  if (error || !applyTelemetry(doc, server.client().remoteIP().toString(), false)) { server.send(400, "application/json", "{\"error\":\"invalid telemetry schema\"}"); return; }
  server.send(200, "application/json", telemetryReply(String("{\"status\":\"ok\",\"protocol\":") + configuredProtocolVersion()));
}

void handleLyricRaw() {
  lyricUpload.take(server.raw(), hasBearerToken(configuredTelemetryToken()), RAW_START, RAW_WRITE);
}

void handleLyric() {
  const bool authorized = hasBearerToken(configuredTelemetryToken());
  const bool stored = authorized && lyricUpload.data() && receiveLyric(lyricUpload.data(), lyricUpload.length());
  lyricUpload.clear();
  if (!authorized) server.send(401, "application/json", "{\"error\":\"unauthorized\"}");
  else if (stored) server.send(200, "application/json", "{\"status\":\"ok\"}");
  else server.send(400, "application/json", "{\"error\":\"invalid lyric\"}");
}

void handlePlugin() {
  int status = pluginHttpStatus(server, hasBearerToken(configuredTelemetryToken()), [](const char *body, size_t length) {
    return receivePlugin(body, length, !pluginTelemetryOverUsb && server.client().remoteIP().toString() == lastSender);
  });
  if (status == 200) server.send(200, "application/json", "{\"status\":\"ok\",\"protocol\":2}");
  else if (status == 401) server.send(401, "application/json", "{\"error\":\"unauthorized\"}");
  else if (status == 413) server.send(413, "application/json", "{\"error\":\"too large\"}");
  else server.send(400, "application/json", "{\"error\":\"invalid plugin\"}");
}

// The looks keep the ids of the v5.0 themes, so older apps and firmware still understand each other.
bool parseTheme(String value, Look &result) { if (value == "cyberpunk") result = Look::BigType; else if (value == "dark_neon") result = Look::Gauges; else if (value == "monochrome") result = Look::Levels; else return false; return true; }
bool parseLayout(String value, Layout &result) { if (value == "balanced") result = Layout::Balanced; else if (value == "performance") result = Layout::Performance; else if (value == "media") result = Layout::Media; else return false; return true; }
bool applyDisplayConfig(JsonDocument &doc) {
  if (doc["version"].as<int>() != configuredProtocolVersion()) return false;
  Look newLook; Layout newLayout; if (!parseTheme(doc["theme"] | "", newLook) || !parseLayout(doc["layout"] | "", newLayout)) return false;
  JsonObject alerts = doc["alert_thresholds"].as<JsonObject>(); JsonObject sleep = doc["sleep"].as<JsonObject>(); String brightness = doc["brightness_mode"] | "auto";
  int cpuAlert = alerts["cpu_percent"] | 90, gpuAlert = alerts["gpu_percent"] | 90, tempAlert = alerts["gpu_temperature_c"] | 75, memoryAlert = alerts["memory_percent"] | 90;
  String sleepStart = sleep["start"] | "23:00", sleepEnd = sleep["end"] | "07:00";
  bool animations = doc["animations"] | true, reducedMotion = doc["reduced_motion"] | false, sleepEnabled = sleep["enabled"] | false;
  bool followMusic = doc["follow_music"] | displayConfig.followMusic;  // Absent from 5.1 apps.
  uint8_t manualBrightness = displayConfig.manualBrightness;
  if (!doc["manual_brightness"].isNull()) {
    if (!doc["manual_brightness"].is<int>()) return false;
    int mb = doc["manual_brightness"].as<int>();
    if (mb < 20 || mb > 100) return false;
    manualBrightness = (uint8_t)mb;
  }
  uint16_t trendSeconds = displayConfig.trendSeconds;
  if (!doc["trend_seconds"].isNull()) {
    if (!doc["trend_seconds"].is<int>()) return false;
    int ts = doc["trend_seconds"].as<int>();
    if (ts != 60 && ts != 300) return false;
    trendSeconds = (uint16_t)ts;
  }
  if (cpuAlert < 1 || cpuAlert > 100 || gpuAlert < 1 || gpuAlert > 100 || tempAlert < 1 || tempAlert > 120 || memoryAlert < 1 || memoryAlert > 100 || (brightness != "auto" && brightness != "manual") || minutesFromText(sleepStart) < 0 || minutesFromText(sleepEnd) < 0) return false;
  bool changed = displayConfig.look != newLook || displayConfig.layout != newLayout || displayConfig.animations != animations || displayConfig.reducedMotion != reducedMotion || displayConfig.autoBrightness != (brightness == "auto") ||
      displayConfig.manualBrightness != manualBrightness || displayConfig.followMusic != followMusic ||
      displayConfig.cpuAlert != cpuAlert || displayConfig.gpuAlert != gpuAlert || displayConfig.gpuTempAlert != tempAlert || displayConfig.memoryAlert != memoryAlert || displayConfig.sleepEnabled != sleepEnabled || displayConfig.sleepStart != sleepStart || displayConfig.sleepEnd != sleepEnd;
  displayConfig.look = newLook; displayConfig.layout = newLayout; displayConfig.animations = animations; displayConfig.reducedMotion = reducedMotion; displayConfig.autoBrightness = brightness == "auto";
  displayConfig.manualBrightness = manualBrightness; displayConfig.trendSeconds = trendSeconds; displayConfig.followMusic = followMusic;
  displayConfig.cpuAlert = cpuAlert; displayConfig.gpuAlert = gpuAlert; displayConfig.gpuTempAlert = tempAlert; displayConfig.memoryAlert = memoryAlert; displayConfig.sleepEnabled = sleepEnabled; displayConfig.sleepStart = sleepStart; displayConfig.sleepEnd = sleepEnd;
  if (changed) updateBacklight(true);
  saveDisplayConfig(); if (changed) renderScheduler.request(); return true;
}

void handleDisplayConfig() {
  if (!hasBearerToken(configuredTelemetryToken())) { server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; }
  DynamicJsonDocument doc(2048); if (deserializeJson(doc, server.arg("plain")) || !applyDisplayConfig(doc)) { server.send(400, "application/json", "{\"error\":\"invalid config\"}"); return; }
  server.send(200, "application/json", "{\"status\":\"saved\"}");
}

void resetIncomingArtwork() {
  if (incomingArtworkData) { free(incomingArtworkData); incomingArtworkData = nullptr; }
  incomingArtworkLength = 0; incomingArtworkError = false;
}

void handleArtworkRaw() {
  HTTPRaw &raw = server.raw();
  if (raw.status == RAW_START) {
    resetIncomingArtwork();
    if (!hasBearerToken(configuredTelemetryToken())) { incomingArtworkError = true; return; }
    incomingArtworkData = (uint8_t *)malloc(COVER_BYTES);
    incomingArtworkError = incomingArtworkData == nullptr;
  } else if (raw.status == RAW_WRITE) {
    if (!incomingArtworkError && incomingArtworkData && incomingArtworkLength + raw.currentSize <= COVER_BYTES) {
      memcpy(incomingArtworkData + incomingArtworkLength, raw.buf, raw.currentSize);
      incomingArtworkLength += raw.currentSize;
    } else incomingArtworkError = true;
  } else if (raw.status == RAW_ABORTED) {
    resetIncomingArtwork();
    incomingArtworkError = true;
  }
}

void handleArtwork() {
  if (!hasBearerToken(configuredTelemetryToken())) { resetIncomingArtwork(); server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; }
  String contentType = server.header("Content-Type"), artworkId = server.header("X-Artwork-ID");
  if (incomingArtworkError || !incomingArtworkData || !contentType.startsWith(incomingArtworkLength == COVER_BYTES ? "image/x-rgb565" : "image/jpeg") || !artworkId.length() || artworkId.length() > 40 || !validArtwork(incomingArtworkData, incomingArtworkLength)) {
    resetIncomingArtwork();
    server.send(400, "application/json", "{\"error\":\"invalid artwork\"}"); return;
  }
  saveArtwork(incomingArtworkData, incomingArtworkLength, artworkId);
  resetIncomingArtwork();
  server.send(200, "application/json", "{\"status\":\"cached\"}");
}

uint16_t readU16(const uint8_t *data) { return (uint16_t)data[0] | ((uint16_t)data[1] << 8); }
uint32_t readU32(const uint8_t *data) { return (uint32_t)data[0] | ((uint32_t)data[1] << 8) | ((uint32_t)data[2] << 16) | ((uint32_t)data[3] << 24); }
void writeU16(uint8_t *data, uint16_t value) { data[0] = value & 0xFF; data[1] = value >> 8; }
void writeU32(uint8_t *data, uint32_t value) { data[0] = value & 0xFF; data[1] = value >> 8; data[2] = value >> 16; data[3] = value >> 24; }
uint32_t updateSerialCrc(uint32_t crc, uint8_t value) {
  crc ^= value;
  for (uint8_t bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ (0xEDB88320 & (-(int32_t)(crc & 1)));
  return crc;
}

uint32_t serialCrc32(const uint8_t *data, size_t length) {
  uint32_t crc = 0xFFFFFFFF;
  for (size_t i = 0; i < length; i++) crc = updateSerialCrc(crc, data[i]);
  return ~crc;
}

void sendSerialFrame(uint8_t type, uint16_t sequence, const uint8_t *payload = nullptr, size_t length = 0) {
  uint8_t header[16] = {'C', 'Y', 'D', '2', 1, type, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0};
  writeU16(header + 6, sequence); writeU32(header + 8, length); writeU32(header + 12, serialCrc32(payload, length));
  Serial.write(header, sizeof(header)); if (payload && length) Serial.write(payload, length); Serial.flush();
}
void sendSerialText(uint8_t type, uint16_t sequence, const String &payload) { sendSerialFrame(type, sequence, (const uint8_t *)payload.c_str(), payload.length()); }
void sendSerialAck(uint16_t sequence) { sendSerialText(SERIAL_ACK, sequence, "{\"ok\":true}"); }
void sendSerialNack(uint16_t sequence, const char *message) { serialRejectedFrames++; sendSerialText(SERIAL_NACK, sequence, String(message)); }

void populateStatus(JsonDocument &doc) {
  doc["device"] = "CYD"; doc["model"] = DEVICE_MODEL; doc["protocol"] = configuredProtocolVersion(); doc["firmware"] = FIRMWARE_VERSION; doc["stale"] = stale();
  doc["ip"] = WiFi.status() == WL_CONNECTED ? WiFi.localIP().toString() : ""; doc["rssi"] = WiFi.status() == WL_CONNECTED ? WiFi.RSSI() : 0; doc["wifi_enabled"] = transportMode != "usb_only"; doc["transport_mode"] = transportMode; doc["active_transport"] = mediaOverUsb ? "usb" : "wifi";
  doc["free_heap"] = ESP.getFreeHeap(); doc["brightness"] = currentBrightness; doc["ldr_raw"] = lastLdrRaw; doc["cached_artwork_id"] = cachedArtworkId; doc["artwork_bytes"] = artworkLength; doc["jpeg_result"] = lastJpegResult; doc["jpeg_width"] = lastJpegWidth; doc["jpeg_height"] = lastJpegHeight; doc["jpeg_blocks"] = lastJpegBlocks;
  JsonObject performance = doc.createNestedObject("performance");
  performance["full_redraws"] = renderScheduler.fullRedraws; performance["partial_redraws"] = renderScheduler.partialRedraws;
  performance["last_render_ms"] = renderScheduler.lastRenderMs; performance["average_render_ms"] = renderScheduler.averageRenderMs(); performance["max_render_ms"] = renderScheduler.maxRenderMs;
  performance["last_spectrum_render_ms"] = renderScheduler.lastSpectrumRenderMs; performance["max_spectrum_render_ms"] = renderScheduler.maxSpectrumRenderMs;
  performance["max_loop_gap_ms"] = renderScheduler.maxLoopGapMs; performance["min_free_heap"] = renderScheduler.minFreeHeap;
  performance["serial_rejected_frames"] = serialRejectedFrames; performance["serial_crc_errors"] = serialCrcErrors;
  JsonObject display = doc.createNestedObject("display");
  display["theme"] = themeApiName(displayConfig.look);
  display["layout"] = layoutApiName(displayConfig.layout);
  display["animations"] = displayConfig.animations;
  display["reduced_motion"] = displayConfig.reducedMotion;
  display["brightness_mode"] = displayConfig.autoBrightness ? "auto" : "manual";
  display["manual_brightness"] = displayConfig.manualBrightness;
  display["trend_seconds"] = displayConfig.trendSeconds;
  display["follow_music"] = displayConfig.followMusic;
  JsonObject alerts = display.createNestedObject("alert_thresholds");
  alerts["cpu_percent"] = displayConfig.cpuAlert;
  alerts["gpu_percent"] = displayConfig.gpuAlert;
  alerts["gpu_temperature_c"] = displayConfig.gpuTempAlert;
  alerts["memory_percent"] = displayConfig.memoryAlert;
  JsonObject sleep = display.createNestedObject("sleep");
  sleep["enabled"] = displayConfig.sleepEnabled;
  sleep["start"] = displayConfig.sleepStart;
  sleep["end"] = displayConfig.sleepEnd;
  JsonArray capabilities = doc.createNestedArray("capabilities"); capabilities.add("display_config"); capabilities.add("media_artwork"); capabilities.add("animations"); capabilities.add("serial_transport"); capabilities.add("transport_mode");
  capabilities.add("media_lyrics"); capabilities.add("media_accent"); capabilities.add("audio_spectrum"); capabilities.add("cover_rgb565");
  capabilities.add("plugin_pages");
}

bool setTransportMode(const String &mode, bool persist) {
  if (mode != "wifi_only" && mode != "usb_only" && mode != "usb_preferred") return false;
  if ((mode == "wifi_only" && pluginTelemetryOverUsb) || (mode == "usb_only" && !pluginTelemetryOverUsb)) invalidatePluginSession();
  transportMode = mode; if (persist) saveTransportMode();
  if (mode == "usb_only") {
    if (serverStarted) { server.stop(); ArduinoOTA.end(); serverStarted = false; }
    WiFi.disconnect(true); WiFi.mode(WIFI_OFF);
    mediaOverUsb = true;
  } else {
    if (mode == "wifi_only") mediaOverUsb = false;
    WiFi.mode(WIFI_STA); WiFi.setAutoReconnect(true); if (strlen(ssid) && WiFi.status() != WL_CONNECTED) WiFi.begin(ssid, password);
  }
  renderScheduler.request(); return true;
}

void resetSerialReceiver() {
  if (serialReceiver.payload) free(serialReceiver.payload);
  serialReceiver.payload = nullptr; serialReceiver.headerLength = 0; serialReceiver.payloadLength = 0; serialReceiver.payloadRead = 0; serialReceiver.lastByteAt = 0;
}

void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length) {
  if (type == SERIAL_SPECTRUM) {
    if (serialAuthenticated && length == SpectrumBars::kBars) spectrum.receive(payload, millis());
    return;
  }
  if (type == SERIAL_HELLO) {
    DynamicJsonDocument doc(256); if (deserializeJson(doc, payload, length)) { sendSerialNack(sequence, "invalid hello"); return; }
    const char *expectedToken = configuredTelemetryToken();
    String token = doc["token"] | "";
    serialAuthenticated = expectedToken && strlen(expectedToken) && constantTimeEquals(token, expectedToken);
    if (!serialAuthenticated) sendSerialNack(sequence, "unauthorized");
    else {
      if (pluginTelemetryOverUsb) invalidatePluginSession();
      sendSerialAck(sequence);
    }
    return;
  }
  if (!serialAuthenticated) { sendSerialNack(sequence, "unauthorized"); return; }
  if (type == SERIAL_STATUS_REQUEST) {
    DynamicJsonDocument doc(3072); populateStatus(doc); String output; serializeJson(doc, output); sendSerialText(SERIAL_STATUS, sequence, output); return;
  }
  if (type == SERIAL_TELEMETRY) {
    DynamicJsonDocument doc(12288);
    if (deserializeJson(doc, payload, length) || !applyTelemetry(doc, "USB", true)) sendSerialNack(sequence, "invalid telemetry");
    else sendSerialText(SERIAL_ACK, sequence, telemetryReply("{\"ok\":true"));
    return;
  }
  if (type == SERIAL_LYRIC) {
    if (receiveLyric(payload, length)) sendSerialAck(sequence);
    else sendSerialNack(sequence, "invalid lyric");
    return;
  }
  if (type == SERIAL_PLUGIN) {
    if (receivePlugin((const char *)payload, length, pluginTelemetryOverUsb)) sendSerialAck(sequence);
    else sendSerialNack(sequence, "invalid plugin");
    return;
  }
  if (type == SERIAL_DISPLAY_CONFIG) {
    DynamicJsonDocument doc(2048); if (deserializeJson(doc, payload, length) || !applyDisplayConfig(doc)) sendSerialNack(sequence, "invalid display config"); else sendSerialAck(sequence); return;
  }
  if (type == SERIAL_ARTWORK) {
    if (length < 4) { sendSerialNack(sequence, "invalid artwork"); return; }
    size_t idLength = payload[0], artLength = length - idLength - 1;
    if (!idLength || idLength > 40 || length <= idLength + 2 || !validArtwork(payload + idLength + 1, artLength)) { sendSerialNack(sequence, "invalid artwork"); return; }
    saveArtwork(payload + idLength + 1, artLength, String((const char *)(payload + 1), idLength));
    sendSerialAck(sequence); return;
  }
  if (type == SERIAL_TIME_SYNC) {
    DynamicJsonDocument doc(128); if (deserializeJson(doc, payload, length) || !doc["epoch"].is<unsigned long>()) { sendSerialNack(sequence, "invalid time"); return; }
    time_t epoch = (time_t)doc["epoch"].as<unsigned long>();
    if (strlen(CYD_TIMEZONE_RULE)) { setenv("TZ", CYD_TIMEZONE_RULE, 1); }
    else {
      long totalOffset = gmtOffset_sec + daylightOffset_sec;
      long absOffset = labs(totalOffset);
      char tz[24];
      snprintf(tz, sizeof(tz), "UTC%c%ld:%02ld:%02ld", totalOffset >= 0 ? '-' : '+', absOffset / 3600, (absOffset % 3600) / 60, absOffset % 60);
      setenv("TZ", tz, 1);
    }
    tzset();
    timeval current = {epoch, 0}; settimeofday(&current, nullptr); timeSynced = true;
    renderScheduler.request();
    sendSerialAck(sequence); return;
  }
  if (type == SERIAL_SET_MODE) {
    String mode((const char *)payload, length); if (mode != "wifi_only" && mode != "usb_only" && mode != "usb_preferred") sendSerialNack(sequence, "invalid mode"); else { sendSerialAck(sequence); setTransportMode(mode, true); } return;
  }
  sendSerialNack(sequence, "unknown frame type");
}

// The sender never waits for an answer to a spectrum frame, so a bad one is dropped silently.
void rejectSerialFrame(const char *message) {
  if (serialReceiver.type != SERIAL_SPECTRUM) sendSerialNack(serialReceiver.sequence, message);
}

void handleSerial() {
  if (serialReceiver.headerLength && millis() - serialReceiver.lastByteAt > 1000) { serialRejectedFrames++; resetSerialReceiver(); }
  while (Serial.available()) {
    uint8_t value = Serial.read(); serialReceiver.lastByteAt = millis();
    if (serialReceiver.headerLength < 4) {
      if (value == SERIAL_MAGIC[serialReceiver.headerLength]) serialReceiver.header[serialReceiver.headerLength++] = value;
      else { serialReceiver.headerLength = value == SERIAL_MAGIC[0] ? 1 : 0; if (serialReceiver.headerLength) serialReceiver.header[0] = value; }
      continue;
    }
    if (serialReceiver.headerLength < sizeof(serialReceiver.header)) {
      serialReceiver.header[serialReceiver.headerLength++] = value;
      if (serialReceiver.headerLength == sizeof(serialReceiver.header)) {
        if (serialReceiver.header[4] != 1) { serialRejectedFrames++; resetSerialReceiver(); continue; }
        serialReceiver.type = serialReceiver.header[5]; serialReceiver.sequence = readU16(serialReceiver.header + 6); serialReceiver.payloadLength = readU32(serialReceiver.header + 8); serialReceiver.expectedCrc = readU32(serialReceiver.header + 12);
        if (serialReceiver.payloadLength > SERIAL_MAX_PAYLOAD) { rejectSerialFrame("payload too large"); resetSerialReceiver(); continue; }
        if (serialReceiver.type == SERIAL_PLUGIN && serialReceiver.payloadLength > PluginPageState::kMaxBytes) {
          // Drain the oversized frame without allocating or treating its contents as a new frame.
          serialReceiver.discardedCrc = 0xFFFFFFFF;
        }
        else if (serialReceiver.payloadLength) { serialReceiver.payload = (uint8_t *)malloc(serialReceiver.payloadLength); if (!serialReceiver.payload) { rejectSerialFrame("out of memory"); resetSerialReceiver(); continue; } }
        else {
          if (serialReceiver.expectedCrc != serialCrc32(nullptr, 0)) { serialCrcErrors++; rejectSerialFrame("CRC mismatch"); }
          else processSerialFrame(serialReceiver.type, serialReceiver.sequence, nullptr, 0);
          resetSerialReceiver();
        }
      }
      continue;
    }
    if (serialReceiver.payload) serialReceiver.payload[serialReceiver.payloadRead] = value;
    else serialReceiver.discardedCrc = updateSerialCrc(serialReceiver.discardedCrc, value);
    if (++serialReceiver.payloadRead == serialReceiver.payloadLength) {
      uint32_t crc = serialReceiver.payload ? serialCrc32(serialReceiver.payload, serialReceiver.payloadLength) : ~serialReceiver.discardedCrc;
      if (crc != serialReceiver.expectedCrc) { serialCrcErrors++; rejectSerialFrame("CRC mismatch"); }
      else processSerialFrame(serialReceiver.type, serialReceiver.sequence, serialReceiver.payload, serialReceiver.payloadLength);
      resetSerialReceiver();
    }
  }
}

void requestMediaControl(const char *action) {
  String command = String(action) == "play_pause" ? "play-pause" : String(action); if (command != "previous" && command != "play-pause" && command != "next") return;
  if (mediaOverUsb && serialAuthenticated) { sendSerialText(SERIAL_MEDIA_COMMAND, 0, command); return; }
  if (WiFi.status() != WL_CONNECTED || !mediaCommandHost.length() || !strlen(configuredMediaControlToken())) return;
  if (mediaCommandHost == WiFi.localIP().toString() || mediaCommandHost == "127.0.0.1" || mediaCommandHost == "localhost") return;
  HTTPClient http; String url = "http://" + mediaCommandHost + ":" + mediaCommandPort + mediaCommandPath;
  http.setConnectTimeout(400); http.setTimeout(500);
  if (!http.begin(url)) return;
  http.addHeader("Authorization", String("Bearer ") + configuredMediaControlToken()); http.addHeader("Content-Type", "application/json"); http.POST(String("{\"command\":\"") + command + "\"}"); http.end();
}
void handleMediaControl() { if (!hasBearerToken(configuredMediaControlToken())) { server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; } String action = server.arg("action"); if (action != "previous" && action != "play_pause" && action != "next") { server.send(400, "application/json", "{\"error\":\"unknown action\"}"); return; } requestMediaControl(action.c_str()); server.send(202, "application/json", "{\"status\":\"requested\"}"); }
void handleStatus() {
  DynamicJsonDocument doc(3072); populateStatus(doc);
  String output; serializeJson(doc, output); server.send(200, "application/json", output);
}
void sendNECCode(uint32_t code) { irsend.sendNEC(code, 32); }
void irHandler(uint32_t code) {
  if (!hasBearerToken(configuredMediaControlToken())) { server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; }
  sendNECCode(code); server.send(200, "text/plain", "OK");
}
struct IrCommand {
  const char *name;
  uint32_t code;
};
static const IrCommand LED_IR_COMMANDS[] = {
  {"bright_up", 0xFF3AC5}, {"bright_down", 0xFFBA45}, {"play_pause", 0xFF827D}, {"power", 0xFF02FD},
  {"red_1", 0xFF1AE5}, {"green_1", 0xFF9A65}, {"blue_1", 0xFFA25D}, {"white_1", 0xFF22DD},
  {"red_2", 0xFF2AD5}, {"green_2", 0xFFAA55}, {"blue_2", 0xFF926D}, {"white_2", 0xFF12ED},
  {"red_3", 0xFF0AF5}, {"green_3", 0xFF8A75}, {"blue_3", 0xFFB24D}, {"white_3", 0xFF32CD},
  {"red_4", 0xFF38C7}, {"green_4", 0xFFB847}, {"blue_4", 0xFF7887}, {"white_4", 0xFFF807},
  {"red_5", 0xFF18E7}, {"green_5", 0xFF9867}, {"blue_5", 0xFF58A7}, {"white_5", 0xFFD827},
  {"r_up", 0xFF28D7}, {"r_down", 0xFF08F7}, {"g_up", 0xFFA857}, {"g_down", 0xFF8877},
  {"b_up", 0xFF6897}, {"b_down", 0xFF48B7}, {"quick", 0xFFE817}, {"slow", 0xFFC837},
  {"diy_1", 0xFF30CF}, {"diy_2", 0xFFB04F}, {"diy_3", 0xFF708F},
  {"diy_4", 0xFF10EF}, {"diy_5", 0xFF906F}, {"diy_6", 0xFF50AF},
  {"auto", 0xFFF00F}, {"flash", 0xFFD02F}, {"jump_3", 0xFF20DF}, {"jump_7", 0xFFA05F},
  {"fade_3", 0xFF609F}, {"fade_7", 0xFFE01F},
};
bool findLedIrCode(const String &cmd, uint32_t &codeOut) {
  for (const IrCommand &entry : LED_IR_COMMANDS) {
    if (cmd.equalsIgnoreCase(entry.name)) { codeOut = entry.code; return true; }
  }
  return false;
}
void handleLedIr() {
  if (!hasBearerToken(configuredMediaControlToken())) { server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; }
  String cmd = server.arg("cmd");
  cmd.trim();
  uint32_t code = 0;
  if (!findLedIrCode(cmd, code)) { server.send(400, "application/json", "{\"error\":\"unknown command\"}"); return; }
  sendNECCode(code);
  server.send(200, "text/plain", "OK");
}
void handleRoot() { server.send(200, "text/html", String("<h1>CYD PC Monitor v") + FIRMWARE_VERSION + "</h1><p>Use /status for capabilities and diagnostics.</p>"); }
void handleNotFound() { server.send(404, "application/json", "{\"error\":\"not found\"}"); }

void syncNTPTime() { if (strlen(CYD_TIMEZONE_RULE)) configTzTime(CYD_TIMEZONE_RULE, ntpServer); else configTime(gmtOffset_sec, daylightOffset_sec, ntpServer); }
void setupWiFi() {
  if (transportMode == "usb_only") { WiFi.mode(WIFI_OFF); return; } if (!strlen(ssid)) return;
  WiFi.mode(WIFI_STA); WiFi.setAutoReconnect(true); WiFi.begin(ssid, password);
}
void setupOTA() {
  ArduinoOTA.setHostname(DEVICE_HOSTNAME);
  const char *otaSecret = configuredTelemetryToken();
  if (otaSecret && strlen(otaSecret)) {
    ArduinoOTA.setPassword(otaSecret);
    ElegantOTA.begin(&server, "admin", otaSecret);
  } else {
    // OTA is off without a token. ArduinoOTA still has to begin because it runs mDNS,
    // so lock it with a random password that is never shown anywhere.
    char lockedSecret[33];
    snprintf(lockedSecret, sizeof(lockedSecret), "%08lx%08lx%08lx%08lx",
             (unsigned long)esp_random(), (unsigned long)esp_random(),
             (unsigned long)esp_random(), (unsigned long)esp_random());
    ArduinoOTA.setPassword(lockedSecret);
  }
  ArduinoOTA.onStart([]() { otaInProgress = true; });
  ArduinoOTA.onEnd([]() { otaInProgress = false; });
  ArduinoOTA.onError([](ota_error_t) { otaInProgress = false; });
  ElegantOTA.onStart([]() { otaInProgress = true; });
  ElegantOTA.onEnd([](bool) { otaInProgress = false; });
}
void setupServer() {
  if (serverStarted) return;
  if (!handlersRegistered) {
    static const char *headers[] = {"Authorization", "X-Artwork-ID", "Content-Type", "Content-Length"}; server.collectHeaders(headers, 4);
    server.on("/", HTTP_GET, handleRoot); server.on("/status", HTTP_GET, handleStatus);
    server.on("/api/v2/telemetry", HTTP_POST, handleTelemetry); server.on("/api/v2/display/config", HTTP_PUT, handleDisplayConfig); server.on("/api/v2/media/artwork", HTTP_POST, handleArtwork, handleArtworkRaw); server.on("/api/v2/media/control", HTTP_GET, handleMediaControl);
    server.on("/api/v2/plugin", HTTP_POST, handlePlugin); server.on("/api/v2/media/lyric", HTTP_POST, handleLyric, handleLyricRaw);
    server.on("/ir/on_off", HTTP_GET, []() { irHandler(0x08E700FF); }); server.on("/ir/timer", HTTP_GET, []() { irHandler(0x08E7807F); }); server.on("/ir/fan", HTTP_GET, []() { irHandler(0x08E710EF); }); server.on("/ir/cool", HTTP_GET, []() { irHandler(0x08E728D7); }); server.on("/ir/temp_up", HTTP_GET, []() { irHandler(0x08E7A857); }); server.on("/ir/temp_down", HTTP_GET, []() { irHandler(0x08E7B04F); });
    server.on("/ir/led", HTTP_GET, handleLedIr); server.on("/ir/led", HTTP_POST, handleLedIr);
    server.onNotFound(handleNotFound); setupOTA(); handlersRegistered = true;
  }
  // ArduinoOTA owns mDNS for each Wi-Fi session, including after USB-only mode.
  ArduinoOTA.begin();
  MDNS.addService("http", "tcp", 80);
  server.begin(); serverStarted = true;
}

void reconnectWiFi() {
  static unsigned long lastReconnect = 0; if (transportMode == "usb_only" || WiFi.status() == WL_CONNECTED || millis() - lastReconnect < 10000 || !strlen(ssid)) return;
  lastReconnect = millis(); WiFi.disconnect(); WiFi.begin(ssid, password);
}

void setup() {
  Serial.setRxBufferSize(SERIAL_MAX_PAYLOAD + 64); Serial.begin(SERIAL_BAUD); loadDisplayConfig(); tft.init(); tft.setRotation(1); tft.invertDisplay(true); tft.setSwapBytes(true);
  cover = (uint16_t *)malloc(COVER_BYTES); TJpgDec.setCallback(jpgOutput);
  pinMode(TOUCH_CS_PIN, OUTPUT); digitalWrite(TOUCH_CS_PIN, HIGH); pinMode(TOUCH_IRQ_PIN, INPUT);
  touchSPI.begin(TOUCH_CLK_PIN, TOUCH_MISO_PIN, TOUCH_MOSI_PIN, TOUCH_CS_PIN); irsend.begin(); setupWiFi();
  setupBacklight();
}

void loop() {
  unsigned long now = millis(); renderScheduler.observeLoop(now, ESP.getFreeHeap());
  handleSerial();
  reconnectWiFi();
  if (WiFi.status() == WL_CONNECTED && !serverStarted) { setupServer(); syncNTPTime(); }
  if (serverStarted) { server.handleClient(); ArduinoOTA.handle(); ElegantOTA.loop(); handleSerial(); }
  if (stale()) invalidatePluginSession();
  if (otaInProgress) return;
  followMusic();
  checkTouch(); updateBacklight(); now = millis();
  if (!timeSynced && WiFi.status() == WL_CONNECTED && now - lastTimeSyncCheck > 5000) { lastTimeSyncCheck = now; struct tm info; if (getLocalTime(&info, 20)) timeSynced = true; }
  bool shouldSleep = sleepDue() || autoBacklightExpired(); if (!backlightOff && shouldSleep) setBacklight(false); else if (backlightOff && !shouldSleep && !stale()) setBacklight(true);
  // The clock, the track position, the age of old data and the Wi-Fi state all change by the second.
  if (now - lastTick >= 1000) { lastTick = now; renderScheduler.request(); }
  if (lyricsViewActive() && lyrics.select(liveMediaPosition()).current != shownLyric) renderScheduler.request();
  // A break ends shortly before its line, so no new line announces that.
  if (lyricsViewActive() && currentStage().stage != ui.stage) renderScheduler.request();
  // While something moves, frames follow each other quickly but leave a third of the time to the rest of the loop.
  const uint32_t pace = inMotion ? max((uint32_t)Motion::kFrameMs, renderScheduler.lastRenderMs * 3 / 2) : 80;
  if (!backlightOff && (inMotion || renderScheduler.hasPending()) && now - lastDisplayUpdate >= pace) { redrawNow(); handleSerial(); }
  if (millis() - lastSpectrumFade >= 50) { lastSpectrumFade = millis(); spectrum.fade(lastSpectrumFade); }
  // The spectrum repaints only the bottom of the screen, unless the lines above it are moving too.
  const uint32_t spectrumPace = max((uint32_t)Motion::kFrameMs, renderScheduler.lastSpectrumRenderMs * 3 / 2);
  if (lyricsViewActive() && !backlightOff && !inMotion && !displayConfig.reducedMotion && millis() - lastSpectrumStep >= spectrumPace && ui.bars) {
    lastSpectrumStep = millis(); paintScreen(spectrumTop(ui)); handleSerial();
  }
}
