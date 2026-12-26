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

#include "ui_fonts.h"
#include "render_scheduler.h"
#include "touch_gate.h"
#include "alert_banner.h"
#include "lyrics_window.h"
#include "playback_clock.h"
#include "plugin_page.h"
#include "plugin_http.h"
#include "spectrum_bars.h"
#include "text_fit.h"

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
static const char *FIRMWARE_VERSION = "5.0.0";
static const int PROTOCOL_VERSION = 2;
static const uint32_t AUTO_BACKLIGHT_OFF_AFTER_MS = 30000;
static const size_t MAX_ARTWORK_BYTES = 24 * 1024;
static const uint32_t LYRICS_SEARCH_MS = 9000;  // The app gives up on a lyrics request after 8 s.
static const uint32_t SERIAL_BAUD = 921600;
static const uint32_t SERIAL_MAX_PAYLOAD = 32 * 1024;
static const uint8_t SERIAL_MAGIC[4] = {'C', 'Y', 'D', '2'};
enum SerialMessageType : uint8_t { SERIAL_HELLO = 1, SERIAL_STATUS_REQUEST = 2, SERIAL_TELEMETRY = 3, SERIAL_DISPLAY_CONFIG = 4, SERIAL_ARTWORK = 5, SERIAL_TIME_SYNC = 6, SERIAL_SET_MODE = 7, SERIAL_ACK = 8, SERIAL_NACK = 9, SERIAL_STATUS = 10, SERIAL_MEDIA_COMMAND = 11, SERIAL_SPECTRUM = 12, SERIAL_PLUGIN = 13 };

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

enum ThemeId : uint8_t { THEME_CYBERPUNK, THEME_DARK_NEON, THEME_MONOCHROME };
enum LayoutId : uint8_t { LAYOUT_BALANCED, LAYOUT_PERFORMANCE, LAYOUT_MEDIA };
enum FontRole : uint8_t { FONT_NONE, FONT_SMALL, FONT_BODY, FONT_VALUE, FONT_HERO };

struct Theme {
  uint16_t background, panel, panelAlt, primary, secondary, tertiary;
  uint16_t text, muted, good, warning, danger, grid;
};

struct DisplayConfig {
  ThemeId theme = THEME_CYBERPUNK;
  LayoutId layout = LAYOUT_BALANCED;
  bool animations = true;
  bool reducedMotion = false;
  bool autoBrightness = true;
  uint8_t manualBrightness = 70;
  bool sleepEnabled = false;
  String sleepStart = "23:00", sleepEnd = "07:00";
  int cpuAlert = 90, gpuAlert = 90, gpuTempAlert = 75, memoryAlert = 90;
  uint16_t trendSeconds = 300;
} displayConfig;

struct Telemetry {
  float cpu = NAN, cpuTemp = NAN, memoryPct = NAN;
  float gpu = NAN, gpuTemp = NAN, gpuFan = NAN, gpuPower = NAN;
  float networkRx = NAN, networkTx = NAN, diskRead = NAN, diskWrite = NAN;
  uint64_t memoryUsed = 0, memoryTotal = 0, gpuMemoryUsed = 0, gpuMemoryTotal = 0;
  uint32_t uptime = 0;
} stats, displayed;

struct Media {
  String title, artist, album, source, state, artworkId;
  bool playing = false;
  float duration = NAN;
  uint16_t accent = 0;  // RGB565 taken from the cover, 0 = none.
  unsigned long receivedAt = 0;
} media;
PlaybackClock playback;

enum LyricsState : uint8_t { LYRICS_OFF, LYRICS_NONE, LYRICS_READY };
LyricsState lyricsState = LYRICS_OFF;
unsigned long trackChangedAt = 0;
LyricsWindow lyrics;
struct LyricRows { const char *text[3]; uint16_t color; uint32_t key[3]; };
uint32_t drawnLyricKeys[3] = {};  // Rows on the screen, 0 = nothing drawn yet.
bool lyricsView = false;          // Chosen by touch and kept on the device only.
SpectrumBars spectrum;
uint8_t drawnSpectrum[SpectrumBars::kBars] = {};  // Bar heights on the screen.

PluginPageState plugins;
// Several snapshots can arrive between display updates.
PluginPage drawnPluginPage{};
PluginView drawnPluginView = PluginView::Waiting;
bool pluginSessionValid = false, pluginTelemetryOverUsb = false;
AlertBanner alertBanner;

struct Weather {
  float temperature = NAN, apparentTemperature = NAN, windKmh = NAN;
  String description, units, location;
  int weatherCode = -1;
  bool available = false, isDay = true;
} weather;

uint8_t *artworkData = nullptr;
size_t artworkLength = 0;
String cachedArtworkId;
uint8_t *incomingArtworkData = nullptr;
size_t incomingArtworkLength = 0;
bool incomingArtworkError = false;
uint8_t lastJpegResult = 255;
uint16_t lastJpegWidth = 0, lastJpegHeight = 0, lastJpegBlocks = 0;
String mediaCommandHost, mediaCommandPath = "/media/command";
uint16_t mediaCommandPort = 8765;

unsigned long lastStatMillis = 0, lastStaleAgeRefresh = 0;
unsigned long lastClockUpdate = 0, lastDisplayUpdate = 0, lastBrightnessUpdate = 0;
unsigned long lastTimeSyncCheck = 0, lastTouchMillis = 0;
TouchGate touchGate;
unsigned long lastAnimationStep = 0, telemetryAnimationStarted = 0, lastSpectrumStep = 0;
bool timeSynced = false, backlightOff = false;
bool otaInProgress = false;
bool telemetryAnimationActive = false;
bool lastRenderedStale = true, lastRenderedBoot = true, lastRenderedUsb = false;
enum HomeViewState : uint8_t { HOME_VIEW_NONE, HOME_VIEW_BOOT, HOME_VIEW_STALE, HOME_VIEW_BALANCED, HOME_VIEW_PERFORMANCE, HOME_VIEW_MEDIA };
HomeViewState lastRenderedHomeState = HOME_VIEW_NONE;
String lastSender = "-", lastRenderedClock;
uint8_t currentPage = 0, settingsSection = 0;
int currentBrightness = 255, lastLdrRaw = 0, lastTargetBrightness = 255;
FontRole loadedFont = FONT_NONE;
RenderScheduler renderScheduler;
uint32_t serialRejectedFrames = 0, serialCrcErrors = 0;

int configuredProtocolVersion() { return telemetryProtocolVersion > 0 ? telemetryProtocolVersion : PROTOCOL_VERSION; }
uint32_t configuredStaleAfterMs() { return telemetryStaleAfterMs > 0 ? telemetryStaleAfterMs : 5000; }
const char *configuredTelemetryToken() { return telemetryToken ? telemetryToken : ""; }
const char *configuredMediaControlToken() { return mediaControlToken ? mediaControlToken : ""; }
const char *configuredDefaultTransportMode() { return CYD_DEFAULT_TRANSPORT_MODE; }

bool isMonochrome() { return displayConfig.theme == THEME_MONOCHROME; }

Theme theme() {
  if (displayConfig.theme == THEME_DARK_NEON) {
    return {0x0841, 0x10A3, 0x1904, 0x3FB2, 0xFD47, 0xD71B, 0xF7DE, 0x9D35, 0x3FB2, 0xFD47, 0xFB0E, 0x636E};
  }
  if (displayConfig.theme == THEME_MONOCHROME) {
    return {0xF7BD, 0xE73B, 0xD6B9, 0x1082, 0x39C6, 0x4A48, 0x1082, 0x4A48, 0x1082, 0x2965, 0x1082, 0x73AD};
  }
  return {0x0862, 0x10C4, 0x1926, 0x373F, 0xFDA6, 0xC6DC, 0xEFBE, 0x9D56, 0x4733, 0xFDA6, 0xFB2F, 0x63B1};
}

uint16_t mediaAccent(uint16_t fallback) { return media.accent && !isMonochrome() ? media.accent : fallback; }

const uint8_t *fontData(FontRole role) {
  if (role == FONT_SMALL) return RobotoCondensedRegular10;
  if (role == FONT_BODY) return RobotoCondensedRegular14;
  if (role == FONT_VALUE) return RobotoCondensedBold20;
  return RobotoCondensedBold30;
}

void useFont(FontRole role) {
  if (role == loadedFont) return;
  if (loadedFont != FONT_NONE) tft.unloadFont();
  loadedFont = role;
  if (role != FONT_NONE) tft.loadFont(fontData(role));
}

String fitText(String value, int width, FontRole role) {
  useFont(role);
  if (tft.textWidth(value) <= width) return value;
  String suffix = "...";
  value.remove(fitPrefix(value.c_str(), value.length(), width, [&](size_t bytes) { return (int)tft.textWidth(value.substring(0, bytes) + suffix); }));
  return value + suffix;
}

void drawText(String value, int x, int y, int width, FontRole role, uint16_t color, uint8_t datum = TL_DATUM, int32_t background = -1) {
  useFont(role);
  tft.setTextDatum(datum);
  uint16_t localBackground = background < 0 ? theme().background : (uint16_t)background;
  // Smooth-font bgfill paints a rectangular box around every string. Keep it
  // disabled and provide the actual surface colour only for edge antialiasing.
  tft.setTextColor(color, localBackground, false);
  String fitted = fitText(value, width, role);
  tft.drawString(fitted, x, y);
  tft.setTextDatum(TL_DATUM);
}

String number(float value, uint8_t decimals = 0) { return isnan(value) ? "--" : String(value, (unsigned int)decimals); }
int pct(float value) { return isnan(value) ? 0 : constrain((int)round(value), 0, 100); }
String formatRate(float bytesPerSecond) {
  if (isnan(bytesPerSecond)) return "--";
  float value = max(0.0f, bytesPerSecond); const char *unit = "B/s";
  if (value >= 1073741824.0f) { value /= 1073741824.0f; unit = "GiB/s"; }
  else if (value >= 1048576.0f) { value /= 1048576.0f; unit = "MiB/s"; }
  else if (value >= 1024.0f) { value /= 1024.0f; unit = "KiB/s"; }
  return String(value, value < 10 ? 1 : 0) + unit;
}
String formatMemoryGb(uint64_t bytes) {
  if (bytes >= 1073741824ULL) {
    float gb = bytes / 1073741824.0f;
    return String(gb, gb < 10.0f ? 1 : 0) + "G";
  }
  return String((unsigned long)(bytes / 1048576ULL)) + "M";
}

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
  if (currentPage == 1) renderScheduler.request(RENDER_PLUGIN);
}

bool receivePlugin(const char *body, size_t length, bool matchingSender) {
  const bool matchingSession = pluginSessionValid && !stale() && matchingSender;
  const PluginView previous = plugins.view();
  if (!plugins.receive(body, length, matchingSession)) return false;
  const PluginPageChanges change = plugins.changes();
  if (matchingSession && currentPage == 1 &&
      (plugins.view() != previous || change.heading || change.rows || change.clearFrom < PluginPage::kEnd)) {
    renderScheduler.request(RENDER_PLUGIN);
  }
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
void setBacklight(bool on) { backlightOff = !on; if (on) updateBacklight(true); else writeBacklightPWM(0); }
void setupBacklight() {
  pinMode(LDR_PIN, INPUT); analogReadResolution(12);
  ledcSetup(TFT_BRIGHT_CHANNEL, TFT_BRIGHT_FREQ, TFT_BRIGHT_Bits);
  ledcAttachPin(TFT_BL, TFT_BRIGHT_CHANNEL); setBacklight(true);
}

void loadDisplayConfig() {
  preferences.begin("cyd-display", true);
  displayConfig.theme = (ThemeId)preferences.getUChar("theme", THEME_CYBERPUNK);
  displayConfig.layout = (LayoutId)preferences.getUChar("layout", LAYOUT_BALANCED);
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
  preferences.putUChar("theme", displayConfig.theme); preferences.putUChar("layout", displayConfig.layout);
  preferences.putBool("animations", displayConfig.animations); preferences.putBool("reduced", displayConfig.reducedMotion);
  preferences.putBool("autoBright", displayConfig.autoBrightness); preferences.putUChar("manualBright", displayConfig.manualBrightness); preferences.putBool("sleep", displayConfig.sleepEnabled);
  preferences.putString("sleepStart", displayConfig.sleepStart); preferences.putString("sleepEnd", displayConfig.sleepEnd);
  preferences.putInt("cpuAlert", displayConfig.cpuAlert); preferences.putInt("gpuAlert", displayConfig.gpuAlert);
  preferences.putInt("tempAlert", displayConfig.gpuTempAlert); preferences.putInt("memAlert", displayConfig.memoryAlert);
  preferences.putUShort("trend", displayConfig.trendSeconds); preferences.end();
}

void setLyricsView(bool enabled) {
  if (lyricsView == enabled) return;
  lyricsView = enabled;
  preferences.begin("cyd-display", false); preferences.putBool("lyricsView", lyricsView); preferences.end();
}

void drawBar(int x, int y, int width, int height, int value, uint16_t color, int32_t background = -1, int threshold = -1) {
  Theme colors = theme();
  uint16_t localBackground = background < 0 ? colors.background : (uint16_t)background;
  tft.drawRect(x, y, width, height, colors.grid);
  tft.fillRect(x + 1, y + 1, width - 2, height - 2, localBackground);
  int fill = (width - 2) * constrain(value, 0, 100) / 100;
  if (fill > 0) tft.fillRect(x + 1, y + 1, fill, height - 2, color);
  if (threshold >= 0 && threshold <= 100 && width > 4) {
    int tickX = x + 1 + ((width - 3) * constrain(threshold, 0, 100)) / 100;
    bool coveredByMonoFill = isMonochrome() && fill > (tickX - x - 1);
    tft.drawFastVLine(tickX, y - 1, height + 2, coveredByMonoFill ? colors.background : colors.text);
    if (coveredByMonoFill) {
      tft.drawPixel(tickX, y - 1, colors.text);
      tft.drawPixel(tickX, y + height, colors.text);
    }
  }
}

String currentHeaderTitle() {
  if (currentPage == 0) return "CYD // HOME";
  if (currentPage == 1) return "PLUGINS";
  if (currentPage == 2) return lyricsView ? "MEDIA // LYRICS" : "MEDIA // CONTROL";
  return "SETTINGS // " + String(settingsSection == 0 ? "DISPLAY" : settingsSection == 1 ? "ALERTS" : "DEVICE");
}

void drawHeaderContent(const String &title) {
  Theme colors = theme();
  // Cap title width at 124 px so long labels clear the centered clock at x=160.
  drawText(title, 8, 7, 124, FONT_BODY, colors.primary, TL_DATUM, colors.panel);
  drawText(clockText(), 160, 3, 56, FONT_VALUE, colors.text, TC_DATUM, colors.panel);
  bool isBoot = lastStatMillis == 0;
  bool isStale = stale();
  if (isBoot) {
    tft.fillRect(240, 5, 72, 17, colors.panelAlt);
    tft.drawRect(240, 5, 72, 17, colors.warning);
    drawText("BOOT WAIT", 276, 7, 66, FONT_SMALL, colors.warning, TC_DATUM, colors.panelAlt);
  } else if (isStale) {
    tft.fillRect(240, 5, 72, 17, colors.danger);
    drawText("! OFFLINE", 276, 7, 66, FONT_SMALL, colors.background, TC_DATUM, colors.danger);
  } else {
    tft.fillRect(240, 5, 72, 17, colors.panelAlt);
    tft.drawRect(240, 5, 72, 17, colors.grid);
    tft.fillRect(245, 11, 4, 4, colors.good);
    drawText(mediaOverUsb ? "USB LIVE" : "LAN LIVE", 253, 7, 56, FONT_SMALL, colors.text, TL_DATUM, colors.panelAlt);
  }
  lastRenderedStale = isStale;
  lastRenderedBoot = isBoot;
  lastRenderedUsb = mediaOverUsb;
  lastRenderedClock = clockText();
}

void drawHeader(String title) {
  Theme colors = theme();
  tft.fillRect(0, 0, 320, 27, colors.panel);
  tft.drawFastHLine(0, 27, 320, colors.grid);
  drawHeaderContent(title);
}

void drawHeaderDynamic() {
  Theme colors = theme();
  // Preserve the y=27 hairline drawn by drawHeader during partial header repaints.
  tft.fillRect(0, 0, 320, 27, colors.panel);
  drawHeaderContent(currentHeaderTitle());
}

void drawTabs() {
  Theme colors = theme();
  static const char *names[] = {"HOME", "PLUGINS", "MEDIA", "SETTINGS"};
  tft.drawFastHLine(0, 204, 320, colors.grid);
  tft.fillRect(0, 205, 320, 35, colors.panel);
  for (int i = 0; i < 4; i++) {
    if (i == currentPage) {
      if (isMonochrome()) {
        tft.fillRect(i * 80 + 2, 206, 76, 32, colors.primary);
        drawText(names[i], i * 80 + 40, 214, 72, FONT_BODY, colors.background, TC_DATUM, colors.primary);
      } else {
        tft.fillRect(i * 80 + 1, 205, 78, 35, colors.panelAlt);
        tft.fillRect(i * 80 + 8, 205, 64, 3, colors.primary);
        drawText(names[i], i * 80 + 40, 214, 72, FONT_BODY, colors.primary, TC_DATUM, colors.panelAlt);
      }
    } else {
      drawText(names[i], i * 80 + 40, 214, 72, FONT_BODY, colors.muted, TC_DATUM, colors.panel);
    }
  }
  for (int i = 1; i < 4; i++) tft.drawFastVLine(i * 80, 210, 25, colors.grid);
}

void drawPluginIcon(PluginIcon icon, int x, int y, uint16_t color);
void drawAlertBanner(const PluginAlert &alert) {
  Theme colors = theme();
  bool finished = alert.level == PluginAlertLevel::Finished, slow = alert.level == PluginAlertLevel::Slow;
  uint16_t fill = finished ? colors.good : slow ? colors.warning : colors.danger;
  PluginIcon icon = finished ? PluginIcon::Check : slow ? PluginIcon::Warning : PluginIcon::Agent;
  tft.fillRect(0, 204, 320, 36, fill);
  drawPluginIcon(icon, 8, 215, colors.background);
  // The tallest and lowest glyphs reach y=204 and y=239 here, so neither line can leave the band.
  drawText(alert.title, 28, alert.detail[0] ? 205 : 210, 284, FONT_VALUE, colors.background, TL_DATUM, fill);
  if (alert.detail[0]) drawText(alert.detail, 28, 227, 284, FONT_SMALL, colors.background, TL_DATUM, fill);
}

bool pageHasBanner() { return currentPage != 1; }

// The only way to paint y=204..239 after a clear.
void drawNav() {
  const PluginAlert &alert = plugins.snapshot().alert;
  if (alertBanner.draw(alert, pageHasBanner())) drawAlertBanner(alert);
  else drawTabs();
}

void drawWeatherIcon(int x, int y) {
  Theme colors = theme();
  int code = weather.weatherCode;
  if (!weather.available) {
    tft.drawCircle(x + 10, y + 10, 8, colors.muted);
    tft.drawLine(x + 4, y + 16, x + 16, y + 4, colors.muted);
    return;
  }
  bool rain = (code >= 51 && code <= 67) || (code >= 80 && code <= 82);
  bool snow = code >= 71 && code <= 77, storm = code >= 95;
  if (code <= 2) {
    tft.fillCircle(x + 7, y + 7, 5, weather.isDay ? colors.warning : colors.primary);
    if (code < 2) return;
  }
  uint16_t cloudColor = isMonochrome() ? colors.tertiary : colors.text;
  tft.fillCircle(x + 11, y + 10, 5, cloudColor);
  tft.fillCircle(x + 6, y + 12, 4, cloudColor);
  tft.fillRect(x + 4, y + 11, 13, 5, cloudColor);
  if (rain || snow) {
    for (int i = 0; i < 3; i++) tft.drawFastVLine(x + 5 + i * 4, y + 17, 3, snow ? colors.text : colors.primary);
  }
  if (storm) {
    tft.drawLine(x + 11, y + 15, x + 8, y + 20, colors.warning);
    tft.drawLine(x + 8, y + 20, x + 13, y + 18, colors.warning);
  }
}

bool jpgOutput(int16_t x, int16_t y, uint16_t width, uint16_t height, uint16_t *bitmap) {
  if (y >= tft.height() || x >= tft.width()) return false;
  lastJpegBlocks++; tft.pushImage(x, y, width, height, bitmap); return true;
}

bool artworkReady() { return artworkData && artworkLength && media.artworkId.length() && media.artworkId == cachedArtworkId; }

void drawArtworkFrame(int x, int y, int size) {
  Theme colors = theme();
  tft.drawRect(x, y, size, size, media.playing ? mediaAccent(colors.primary) : colors.grid);
}

void drawArtwork(int x, int y, int size) {
  Theme colors = theme();
  tft.fillRect(x, y, size, size, colors.panelAlt);
  bool rendered = false;
  if (artworkReady()) {
    uint8_t scale = size >= 112 ? 1 : 2; lastJpegBlocks = 0;
    lastJpegResult = TJpgDec.getJpgSize(&lastJpegWidth, &lastJpegHeight, artworkData, artworkLength);
    if (lastJpegResult == JDR_OK) { TJpgDec.setJpgScale(scale); lastJpegResult = TJpgDec.drawJpg(x, y, artworkData, artworkLength); TJpgDec.setJpgScale(1); }
    rendered = lastJpegResult == JDR_OK && lastJpegBlocks > 0;
  }
  if (!rendered) {
    int cx = x + size / 2, cy = y + size / 2 - 6;
    tft.drawCircle(cx, cy, size / 4, colors.grid);
    tft.drawCircle(cx, cy, size / 7, colors.muted);
    tft.fillCircle(cx, cy, 4, colors.primary);
    drawText("NO ART", cx, y + size - 18, size - 12, FONT_SMALL, colors.muted, TC_DATUM, colors.panelAlt);
  }
  drawArtworkFrame(x, y, size);
}

String tempRightLabel(float temp) { return isnan(temp) ? "--C" : number(temp) + "C"; }
int vramPercent() { return stats.gpuMemoryTotal > 0 ? constrain((int)round((double)stats.gpuMemoryUsed * 100.0 / (double)stats.gpuMemoryTotal), 0, 100) : 0; }
String vramValueLabel() { return stats.gpuMemoryTotal > 0 ? formatMemoryGb(stats.gpuMemoryUsed) : "--"; }
String vramRightLabel() { return stats.gpuMemoryTotal > 0 ? ("/" + formatMemoryGb(stats.gpuMemoryTotal)) : ""; }
String formatMemoryPair(uint64_t used, uint64_t total, bool spaced) {
  if (total == 0) return "";
  String usedText = formatMemoryGb(used), totalText = formatMemoryGb(total);
  if (usedText.endsWith("G") && totalText.endsWith("G")) usedText.remove(usedText.length() - 1);
  return usedText + (spaced ? " / " : "/") + totalText;
}
bool cpuAlertActive() { return !isnan(stats.cpu) && stats.cpu >= displayConfig.cpuAlert; }
bool gpuLoadAlertActive() { return !isnan(stats.gpu) && stats.gpu >= displayConfig.gpuAlert; }
bool gpuTempAlertActive() { return !isnan(stats.gpuTemp) && stats.gpuTemp >= displayConfig.gpuTempAlert; }
bool gpuAlertActive() { return gpuLoadAlertActive() || gpuTempAlertActive(); }
bool memAlertActive() { return !isnan(stats.memoryPct) && stats.memoryPct >= displayConfig.memoryAlert; }

void drawTempLabel(const String &tempText, int x, int y, int width, FontRole role, uint16_t normalColor, bool tempAlert, uint16_t panelBg) {
  Theme colors = theme();
  if (tempAlert && isMonochrome()) {
    useFont(role);
    int w = min(width, (int)tft.textWidth(tempText) + 6);
    int h = role == FONT_BODY ? 15 : 12;
    tft.fillRect(x - w, y - 1, w, h, colors.danger);
    drawText(tempText, x - 3, y, width - 4, role, colors.background, TR_DATUM, colors.danger);
  } else {
    drawText(tempText, x, y, width, role, tempAlert ? colors.danger : normalColor, TR_DATUM, panelBg);
  }
}

void drawFocalComputeBay(int x, int y, int w, int h, const char *label, const char *alertLabel,
                         float pctValue, float tempValue, int threshold, bool valueAlert,
                         bool tempAlert, uint16_t accent, bool mutedStyle = false) {
  Theme colors = theme();
  bool anyAlert = !mutedStyle && (valueAlert || tempAlert);
  tft.fillRoundRect(x, y, w, h, 2, colors.panel);
  tft.drawRoundRect(x, y, w, h, 2, anyAlert ? colors.danger : colors.grid);
  if (anyAlert) {
    tft.fillRect(x, y + 1, 2, h - 2, colors.danger);
    tft.fillRect(x + 7, y + 4, 62, 13, colors.danger);
    drawText(alertLabel, x + 10, y + 5, 56, FONT_SMALL, colors.background, TL_DATUM, colors.danger);
  } else {
    drawText(label, x + 7, y + 5, 82, FONT_SMALL, mutedStyle ? colors.muted : accent, TL_DATUM, colors.panel);
  }
  drawTempLabel(tempRightLabel(tempValue), x + w - 7, y + 3, 46, FONT_BODY, mutedStyle ? colors.muted : colors.text, !mutedStyle && tempAlert, colors.panel);
  uint16_t valColor = mutedStyle ? colors.muted : (valueAlert ? colors.danger : colors.text);
  drawText(number(pctValue) + "%", x + 7, y + 20, w - 14, FONT_HERO, valColor, TL_DATUM, colors.panel);
  uint16_t barColor = mutedStyle ? colors.muted : (valueAlert ? colors.danger : accent);
  drawBar(x + 7, y + h - 15, w - 14, 6, pct(pctValue), barColor, colors.background, mutedStyle ? -1 : threshold);
}

void drawSecondaryComputeStack(int x, int y, int w, int h, bool mutedStyle) {
  Theme colors = theme();
  tft.fillRoundRect(x, y, w, h, 2, colors.panel);
  tft.drawRoundRect(x, y, w, h, 2, colors.grid);
  tft.drawFastHLine(x + 1, y + 25, w - 2, colors.grid);
  tft.drawFastHLine(x + 1, y + 50, w - 2, colors.grid);

  bool gLoadAlert = !mutedStyle && gpuLoadAlertActive();
  bool gTempAlert = !mutedStyle && gpuTempAlertActive();
  bool gAlert = gLoadAlert || gTempAlert;
  bool mAlert = !mutedStyle && memAlertActive();

  int y0 = y + 1;
  if (gAlert) {
    tft.fillRect(x, y0, 2, 24, colors.danger);
    tft.fillRect(x + 6, y0 + 2, 29, 12, colors.danger);
    drawText("!GPU", x + 8, y0 + 3, 25, FONT_SMALL, colors.background, TL_DATUM, colors.danger);
  } else {
    drawText("GPU", x + 7, y0 + 4, 42, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  }
  drawTempLabel(tempRightLabel(mutedStyle ? stats.gpuTemp : displayed.gpuTemp), x + 94, y0 + 4, 48, FONT_SMALL, colors.muted, gTempAlert, colors.panel);
  drawText(number(mutedStyle ? stats.gpu : displayed.gpu) + "%", x + w - 7, y0 + 2, 46, FONT_BODY, mutedStyle ? colors.muted : (gLoadAlert ? colors.danger : colors.text), TR_DATUM, colors.panel);
  if (!mutedStyle) drawBar(x + 7, y0 + 18, w - 14, 4, pct(displayed.gpu), gAlert ? colors.danger : colors.secondary, colors.background);

  int y1 = y + 26;
  drawText("VRAM", x + 7, y1 + 4, 42, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  drawText(vramRightLabel(), x + 94, y1 + 4, 48, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText(vramValueLabel(), x + w - 7, y1 + 2, 46, FONT_BODY, mutedStyle ? colors.muted : colors.text, TR_DATUM, colors.panel);
  if (!mutedStyle) drawBar(x + 7, y1 + 18, w - 14, 4, vramPercent(), colors.tertiary, colors.background);

  int y2 = y + 51;
  if (mAlert) {
    tft.fillRect(x, y2, 2, h - 52, colors.danger);
    tft.fillRect(x + 6, y2 + 2, 31, 12, colors.danger);
    drawText("!MEM", x + 8, y2 + 3, 27, FONT_SMALL, colors.background, TL_DATUM, colors.danger);
  } else {
    drawText("MEM", x + 7, y2 + 4, 42, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  }
  drawText(formatMemoryPair(stats.memoryUsed, stats.memoryTotal, false), x + 94, y2 + 4, 48, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText(number(mutedStyle ? stats.memoryPct : displayed.memoryPct) + "%", x + w - 7, y2 + 2, 46, FONT_BODY, mutedStyle ? colors.muted : (mAlert ? colors.danger : colors.text), TR_DATUM, colors.panel);
  if (!mutedStyle) drawBar(x + 7, y2 + 18, w - 14, 4, pct(displayed.memoryPct), mAlert ? colors.danger : colors.tertiary, colors.background);
}

void drawIoStrip(int y) {
  Theme colors = theme();
  tft.fillRoundRect(8, y, 304, 32, 2, colors.panel);
  tft.drawRoundRect(8, y, 304, 32, 2, colors.grid);
  drawText("NET", 15, y + 3, 40, FONT_SMALL, colors.primary, TL_DATUM, colors.panel);
  drawText("RX " + formatRate(stats.networkRx), 60, y + 1, 120, FONT_BODY, colors.text, TL_DATUM, colors.panel);
  drawText("TX " + formatRate(stats.networkTx), 190, y + 1, 115, FONT_BODY, colors.text, TL_DATUM, colors.panel);
  drawText("DISK", 15, y + 18, 40, FONT_SMALL, colors.secondary, TL_DATUM, colors.panel);
  drawText("R " + formatRate(stats.diskRead), 60, y + 16, 120, FONT_BODY, colors.text, TL_DATUM, colors.panel);
  drawText("W " + formatRate(stats.diskWrite), 190, y + 16, 115, FONT_BODY, colors.text, TL_DATUM, colors.panel);
}

float liveMediaPosition() {
  // Freeze playback extrapolation at the stale boundary and cap at track duration.
  float livePosition = playback.position(!stale() ? (millis() - media.receivedAt) : configuredStaleAfterMs());
  if (!isnan(livePosition) && !isnan(media.duration) && media.duration > 0) livePosition = min(livePosition, media.duration);
  return livePosition;
}

void drawWeatherBay(int y) {
  Theme colors = theme();
  tft.fillRoundRect(8, y, 132, 53, 2, colors.panel);
  tft.drawRoundRect(8, y, 132, 53, 2, colors.grid);
  drawWeatherIcon(14, y + 12);
  drawText(weather.available ? "WEATHER" : "WEATHER // OFF", 42, y + 3, 92, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  String tempValue = weather.available ? (number(weather.temperature, 1) + (weather.units == "fahrenheit" ? "F" : "C")) : "--";
  drawText(tempValue, 42, y + 14, 92, FONT_VALUE, colors.text, TL_DATUM, colors.panel);
  String desc = weather.available ? (weather.description.length() ? weather.description : "Live") : "Enable in Sources";
  drawText(desc, 15, y + 36, 118, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
}

void drawMediaSummaryBay(int y) {
  Theme colors = theme();
  tft.fillRoundRect(146, y, 166, 53, 2, colors.panel);
  tft.drawRoundRect(146, y, 166, 53, 2, colors.grid);
  const char *statusText = media.playing ? "PLAYING" : (media.state == "paused" ? "PAUSED" : "MEDIA // IDLE");
  drawText(statusText, 153, y + 3, 74, FONT_SMALL, media.playing ? colors.good : colors.muted, TL_DATUM, colors.panel);
  if (media.source.length()) drawText(media.source, 305, y + 3, 74, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText(media.title.length() ? media.title : "No active track", 153, y + 15, 152, FONT_BODY, colors.text, TL_DATUM, colors.panel);
  drawText(media.artist.length() ? media.artist : "Play audio on PC to sync", 153, y + 31, 152, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  float livePos = liveMediaPosition();
  if (!isnan(livePos) && !isnan(media.duration) && media.duration > 0) {
    int prog = constrain((int)(livePos * 100 / media.duration), 0, 100);
    drawBar(153, y + 45, 152, 4, prog, isMonochrome() ? colors.primary : colors.secondary, colors.background);
  }
}

void drawHomeBalancedMetrics() {
  Theme colors = theme();
  drawFocalComputeBay(8, 32, 149, 75, "CPU LOAD", "! CPU ALERT", displayed.cpu, displayed.cpuTemp, displayConfig.cpuAlert, cpuAlertActive(), false, colors.primary);
  drawSecondaryComputeStack(162, 32, 150, 75, false);
}

void drawHomeBalanced() {
  drawHomeBalancedMetrics();
  drawIoStrip(112);
  drawWeatherBay(148);
  drawMediaSummaryBay(148);
}

void drawHomePerformanceMetrics() {
  Theme colors = theme();
  drawFocalComputeBay(8, 32, 149, 75, "CPU LOAD", "! CPU ALERT", displayed.cpu, displayed.cpuTemp, displayConfig.cpuAlert, cpuAlertActive(), false, colors.primary);
  drawFocalComputeBay(163, 32, 149, 75, "GPU LOAD", "! GPU ALERT", displayed.gpu, displayed.gpuTemp, displayConfig.gpuAlert, gpuLoadAlertActive(), gpuTempAlertActive(), colors.secondary);

  tft.fillRoundRect(8, 113, 149, 49, 2, colors.panel);
  tft.drawRoundRect(8, 113, 149, 49, 2, colors.grid);
  drawText("VRAM", 15, 117, 50, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  drawText(formatMemoryPair(stats.gpuMemoryUsed, stats.gpuMemoryTotal, true), 150, 117, 85, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText(stats.gpuMemoryTotal > 0 ? (String(vramPercent()) + "%") : "--", 15, 129, 135, FONT_VALUE, colors.text, TL_DATUM, colors.panel);
  drawBar(15, 152, 134, 5, vramPercent(), colors.secondary, colors.background);

  bool memAlert = memAlertActive();
  tft.fillRoundRect(163, 113, 149, 49, 2, colors.panel);
  tft.drawRoundRect(163, 113, 149, 49, 2, memAlert ? colors.danger : colors.grid);
  if (memAlert) {
    tft.fillRect(163, 114, 2, 47, colors.danger);
    tft.fillRect(170, 116, 60, 13, colors.danger);
    drawText("! MEM ALERT", 173, 117, 54, FONT_SMALL, colors.background, TL_DATUM, colors.danger);
  } else {
    drawText("MEMORY", 170, 117, 58, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  }
  drawText(formatMemoryPair(stats.memoryUsed, stats.memoryTotal, true), 305, 117, 74, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText(number(displayed.memoryPct) + "%", 170, 129, 135, FONT_VALUE, memAlert ? colors.danger : colors.text, TL_DATUM, colors.panel);
  drawBar(170, 152, 134, 5, pct(displayed.memoryPct), memAlert ? colors.danger : colors.tertiary, colors.background, displayConfig.memoryAlert);
}

void drawHomePerformance() {
  drawHomePerformanceMetrics();
  drawIoStrip(168);
}

void drawCompactBay(int x, int y, int w, int h, const char *label, const char *alertTag,
                    const String &rightLabel, const String &valLabel, int percent,
                    uint16_t barColor, bool valueAlert, bool tempAlert) {
  Theme colors = theme();
  bool anyAlert = valueAlert || tempAlert;
  tft.fillRoundRect(x, y, w, h, 2, colors.panel);
  tft.drawRoundRect(x, y, w, h, 2, anyAlert ? colors.danger : colors.grid);
  if (anyAlert) {
    tft.fillRect(x, y + 1, 2, h - 2, colors.danger);
    tft.fillRect(x + 4, y + 2, 28, 12, colors.danger);
    drawText(alertTag, x + 6, y + 3, 24, FONT_SMALL, colors.background, TL_DATUM, colors.danger);
  } else {
    drawText(label, x + 5, y + 3, 30, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  }
  drawTempLabel(rightLabel, x + w - 5, y + 3, 34, FONT_SMALL, colors.muted, tempAlert, colors.panel);
  drawText(valLabel, x + 5, y + 16, w - 10, FONT_VALUE, valueAlert ? colors.danger : colors.text, TL_DATUM, colors.panel);
  drawBar(x + 5, y + 39, w - 10, 4, percent, anyAlert ? colors.danger : barColor, colors.background);
}

void drawHomeMediaMetrics() {
  Theme colors = theme();
  String memRight = stats.memoryTotal > 0 ? ("/" + formatMemoryGb(stats.memoryTotal)) : "";
  drawCompactBay(8, 152, 71, 48, "CPU", "!CPU", tempRightLabel(displayed.cpuTemp), number(displayed.cpu) + "%", pct(displayed.cpu), colors.primary, cpuAlertActive(), false);
  drawCompactBay(85, 152, 71, 48, "GPU", "!GPU", tempRightLabel(displayed.gpuTemp), number(displayed.gpu) + "%", pct(displayed.gpu), colors.secondary, gpuLoadAlertActive(), gpuTempAlertActive());
  drawCompactBay(162, 152, 71, 48, "VRAM", "VRAM", vramRightLabel(), vramValueLabel(), vramPercent(), colors.tertiary, false, false);
  drawCompactBay(239, 152, 73, 48, "MEM", "!MEM", memRight, number(displayed.memoryPct) + "%", pct(displayed.memoryPct), colors.warning, memAlertActive(), false);
}

String timeText(float seconds) { if (isnan(seconds)) return "--:--"; int value = max(0, (int)seconds); return String(value / 60) + ":" + (value % 60 < 10 ? "0" : "") + String(value % 60); }

int mediaProgress(float livePosition) {
  return (!isnan(livePosition) && !isnan(media.duration) && media.duration > 0) ? constrain((int)(livePosition * 100 / media.duration), 0, 100) : 0;
}

void drawMediaProgressCard(int barY, int barH) {
  Theme colors = theme();
  tft.fillRect(133, 117, 172, 24, colors.panel);
  float livePosition = liveMediaPosition();
  drawBar(133, barY, 172, barH, mediaProgress(livePosition), mediaAccent(isMonochrome() ? colors.primary : colors.secondary), colors.background);
  drawText(timeText(livePosition), 133, 129, 75, FONT_SMALL, colors.text, TL_DATUM, colors.panel);
  drawText(timeText(media.duration), 305, 129, 75, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
}

void drawMediaTrackCard(int barY, int barH) {
  Theme colors = theme();
  tft.fillRoundRect(126, 34, 186, 112, 2, colors.panel);
  tft.drawRoundRect(126, 34, 186, 112, 2, colors.grid);
  if (isMonochrome() && media.playing) {
    tft.fillRect(133, 38, 48, 13, colors.primary);
    drawText("PLAYING", 137, 39, 42, FONT_SMALL, colors.background, TL_DATUM, colors.primary);
  } else if (media.playing) {
    tft.fillRect(133, 42, 4, 4, colors.good);
    drawText("PLAYING", 141, 39, 74, FONT_SMALL, colors.good, TL_DATUM, colors.panel);
  } else {
    const char *st = media.state == "paused" ? "PAUSED" : (media.title.length() ? "STOPPED" : "IDLE");
    drawText(st, 133, 39, 74, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  }
  if (media.source.length()) drawText(media.source, 305, 39, 74, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText(media.title.length() ? media.title : "No active track", 133, 55, 172, FONT_VALUE, colors.text, TL_DATUM, colors.panel);
  drawText(media.artist.length() ? media.artist : "Play audio on PC to sync", 133, 82, 172, FONT_BODY, colors.text, TL_DATUM, colors.panel);
  drawText(media.album, 133, 100, 172, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  drawMediaProgressCard(barY, barH);
}

void drawHomeMediaProgress() { drawMediaProgressCard(120, 5); }
void drawMediaProgress() { drawMediaProgressCard(119, 6); }
void drawMediaDetails() { drawMediaTrackCard(119, 6); }

void drawHomeMedia(bool includeArtwork = true) {
  if (includeArtwork) drawArtwork(8, 34, 112);
  drawMediaTrackCard(120, 5);
  drawHomeMediaMetrics();
}

void drawHomeBoot() {
  Theme colors = theme();
  tft.fillRoundRect(8, 32, 304, 108, 2, colors.panel);
  tft.drawRoundRect(8, 32, 304, 108, 2, colors.warning);
  drawText("WAITING FOR TELEMETRY", 16, 39, 288, FONT_SMALL, colors.warning, TL_DATUM, colors.panel);
  drawText("Link Ready", 16, 54, 288, FONT_HERO, colors.text, TL_DATUM, colors.panel);
  String wifiLink = transportMode == "usb_only" ? "Wi-Fi: Off" : (WiFi.status() == WL_CONNECTED ? ("Wi-Fi IP: " + WiFi.localIP().toString()) : "Wi-Fi: Connecting");
  String usbLink = serialAuthenticated ? "USB: Auth" : "USB: Listening";
  drawText(wifiLink + " | " + usbLink, 16, 92, 288, FONT_BODY, colors.tertiary, TL_DATUM, colors.panel);
  drawText("Launch CydStats.exe on PC", 16, 114, 288, FONT_BODY, colors.primary, TL_DATUM, colors.panel);
  drawWeatherBay(148);
  drawMediaSummaryBay(148);
}

void drawHomeStale() {
  Theme colors = theme();
  unsigned long ageSeconds = lastStatMillis > 0 ? (millis() - lastStatMillis) / 1000 : 0;
  tft.fillRoundRect(8, 32, 304, 38, 2, colors.danger);
  drawText("! TELEMETRY STALE (" + String(ageSeconds) + "S AGO)", 15, 36, 290, FONT_SMALL, colors.background, TL_DATUM, colors.danger);
  drawText("Check CYD Stats or USB/Wi-Fi link", 15, 50, 290, FONT_BODY, colors.background, TL_DATUM, colors.danger);

  drawFocalComputeBay(8, 75, 149, 74, "LAST CPU", "! CPU ALERT", stats.cpu, stats.cpuTemp, displayConfig.cpuAlert, false, false, colors.muted, true);
  drawSecondaryComputeStack(162, 75, 150, 74, true);

  tft.fillRoundRect(8, 155, 304, 46, 2, colors.panel);
  tft.drawRoundRect(8, 155, 304, 46, 2, colors.grid);
  drawText("LAST SENDER", 15, 160, 190, FONT_SMALL, colors.muted, TL_DATUM, colors.panel);
  drawText(lastSender + " (" + transportMode + ")", 15, 175, 205, FONT_BODY, colors.text, TL_DATUM, colors.panel);
  drawText("TIMEOUT", 305, 160, 80, FONT_SMALL, colors.muted, TR_DATUM, colors.panel);
  drawText("> " + String(configuredStaleAfterMs() / 1000.0f, 1) + "s", 305, 175, 80, FONT_BODY, colors.text, TR_DATUM, colors.panel);
  lastStaleAgeRefresh = millis();
}

HomeViewState targetHomeViewState() {
  if (lastStatMillis == 0) return HOME_VIEW_BOOT;
  if (stale()) return HOME_VIEW_STALE;
  if (displayConfig.layout == LAYOUT_PERFORMANCE) return HOME_VIEW_PERFORMANCE;
  if (displayConfig.layout == LAYOUT_MEDIA) return HOME_VIEW_MEDIA;
  return HOME_VIEW_BALANCED;
}

void drawHomeMetrics() {
  if (lastStatMillis == 0 || stale()) return;
  if (displayConfig.layout == LAYOUT_PERFORMANCE) drawHomePerformanceMetrics();
  else if (displayConfig.layout == LAYOUT_MEDIA) drawHomeMediaMetrics();
  else drawHomeBalancedMetrics();
}

void drawHome() {
  drawHeader("CYD // HOME");
  HomeViewState nextState = targetHomeViewState();
  lastRenderedHomeState = nextState;
  if (nextState == HOME_VIEW_BOOT) drawHomeBoot();
  else if (nextState == HOME_VIEW_STALE) drawHomeStale();
  else if (nextState == HOME_VIEW_PERFORMANCE) drawHomePerformance();
  else if (nextState == HOME_VIEW_MEDIA) drawHomeMedia(true);
  else drawHomeBalanced();
  drawNav();
}

uint16_t pluginColor(PluginColor role, const Theme &colors) {
  switch (role) {
    case PluginColor::Good: return colors.good;
    case PluginColor::Warning: return colors.warning;
    case PluginColor::Danger: return colors.danger;
    case PluginColor::Muted: return colors.muted;
    default: return colors.primary;
  }
}

void drawPluginIcon(PluginIcon icon, int x, int y, uint16_t color) {
  switch (icon) {
    case PluginIcon::Cpu:
      tft.drawRect(x + 2, y + 2, 10, 10, color);
      tft.drawRect(x + 5, y + 5, 4, 4, color);
      for (int i = 3; i <= 10; i += 3) {
        tft.drawFastVLine(x + i, y, 2, color);
        tft.drawFastVLine(x + i, y + 12, 2, color);
      }
      break;
    case PluginIcon::Gpu:
      tft.drawRect(x, y + 2, 14, 10, color);
      tft.drawCircle(x + 7, y + 6, 3, color);
      break;
    case PluginIcon::Memory:
      tft.drawRect(x, y + 3, 14, 8, color);
      for (int i = 3; i <= 10; i += 3) tft.drawFastVLine(x + i, y + 5, 4, color);
      break;
    case PluginIcon::Agent:
      tft.drawRoundRect(x, y + 3, 14, 10, 2, color);
      tft.drawFastVLine(x + 7, y, 3, color);
      tft.fillCircle(x + 4, y + 7, 1, color);
      tft.fillCircle(x + 9, y + 7, 1, color);
      break;
    case PluginIcon::Check:
      tft.drawLine(x + 1, y + 7, x + 5, y + 11, color);
      tft.drawLine(x + 5, y + 11, x + 12, y + 2, color);
      break;
    case PluginIcon::Warning:
      tft.drawTriangle(x, y + 13, x + 13, y + 13, x + 6, y, color);
      tft.drawFastVLine(x + 6, y + 4, 4, color);
      tft.drawPixel(x + 6, y + 10, color);
      break;
    case PluginIcon::Clock:
      tft.drawCircle(x + 6, y + 6, 6, color);
      tft.drawFastVLine(x + 6, y + 3, 4, color);
      tft.drawFastHLine(x + 6, y + 6, 4, color);
      break;
    case PluginIcon::Music:
      tft.drawFastVLine(x + 6, y + 1, 10, color);
      tft.drawLine(x + 6, y + 1, x + 11, y + 4, color);
      tft.fillCircle(x + 4, y + 10, 2, color);
      break;
    case PluginIcon::None: break;
  }
}

void drawPluginRow(const PluginRow &row, const Theme &colors) {
  int y = row.y, x = 8, width = 304;
  uint16_t color = pluginColor(row.color, colors);
  tft.fillRect(x - 1, y, width + 1, row.height, colors.background); // j starts left of its position.
  if (row.icon != PluginIcon::None) {
    drawPluginIcon(row.icon, x, y + (row.height - 14) / 2, color);
    x += 20;
    width -= 20;
  }
  int right = x + width - 1, half = width / 2 - 3;
  switch (row.type) {
    case PluginRowType::Text:
      drawText(row.text(), x, y + 2, width, FONT_BODY, color);
      break;
    case PluginRowType::Number:
      drawText(row.label(), x, y + 10, half, FONT_BODY, colors.text);
      drawText(row.value(), right, y + 1, half, FONT_HERO, color, TR_DATUM); // Accented capitals rise one pixel.
      break;
    case PluginRowType::Progress:
      drawText(row.label(), x, y + 2, half, FONT_BODY, colors.text);
      drawText(String(row.percent) + "%", right, y + 2, half, FONT_BODY, color, TR_DATUM);
      drawBar(x, y + 20, width, 6, row.percent, color);
      break;
    case PluginRowType::Pair:
      drawText(row.label(), x, y + 2, half, FONT_BODY, colors.text);
      drawText(row.value(), right, y + 2, half, FONT_BODY, color, TR_DATUM);
      break;
    case PluginRowType::Chart: {
      int lastX = x, lastY = y + 39 - row.sample(0) * 39 / 100;
      for (uint8_t i = 1; i < row.sampleCount; i++) {
        int nextX = x + (width - 1) * i / (row.sampleCount - 1);
        int nextY = y + 39 - row.sample(i) * 39 / 100;
        tft.drawLine(lastX, lastY, nextX, nextY, color);
        lastX = nextX; lastY = nextY;
      }
      break;
    }
    case PluginRowType::Divider:
      tft.drawFastHLine(x, y + 4, width, color);
      break;
  }
}

const char *pluginEmptyMessage(PluginView view) {
  switch (view) {
    case PluginView::Waiting: return "Waiting for the PC";
    case PluginView::NeedsApp: return "Use the latest Windows app";
    case PluginView::Offline: return "Offline";
    default: return "No plugins installed";
  }
}

void drawPluginContent(bool full) {
  Theme colors = theme();
  const PluginPage &page = plugins.snapshot().page;
  PluginView view = plugins.view();
  if (page.present) {
    PluginPageChanges change = page.changesFrom(drawnPluginPage);
    if (!full && !drawnPluginPage.present) tft.fillRect(8, 96, 304, 20, colors.background);
    if (full || change.heading) {
      tft.fillRect(7, 28, 305, 24, colors.background);
      drawText(page.title, 8, 32, 240, FONT_BODY, colors.text);
      drawText(String(page.position) + "/" + String(page.count), 311, 32, 64, FONT_BODY, colors.muted, TR_DATUM);
    }
    if (!full && change.clearFrom < PluginPage::kEnd) {
      tft.fillRect(7, change.clearFrom, 305, PluginPage::kEnd - change.clearFrom, colors.background);
    }
    for (uint8_t i = 0; i < page.rowCount; i++) {
      if (full || (change.rows & (1u << i))) drawPluginRow(page.rows[i], colors);
    }
  } else if (full || drawnPluginPage.present || view != drawnPluginView) {
    if (!full) {
      if (drawnPluginPage.present) tft.fillRect(7, 28, 305, drawnPluginPage.endY() - 28, colors.background);
      else tft.fillRect(8, 96, 304, 20, colors.background);
    }
    drawText(pluginEmptyMessage(view), 160, 96, 304, FONT_BODY, colors.muted, TC_DATUM, colors.background);
  }
  drawnPluginPage = page;
  drawnPluginView = view;
}

void drawPlugins() {
  drawHeader(currentHeaderTitle());
  drawPluginContent(true);
  drawNav();
}

void drawMediaControls() {
  Theme colors = theme();
  uint16_t accent = mediaAccent(colors.primary);
  const char *buttons[] = {"PREV", media.playing ? "PAUSE" : "PLAY", "NEXT"};
  for (int i = 0; i < 3; i++) {
    int bx = 8 + i * 104;
    bool center = (i == 1);
    uint16_t bg = (center && isMonochrome()) ? colors.primary : (center ? colors.panelAlt : colors.panel);
    uint16_t border = center ? accent : colors.grid;
    uint16_t fg = (center && isMonochrome()) ? colors.background : (center ? accent : colors.text);
    tft.fillRoundRect(bx, 154, 96, 44, 2, bg);
    tft.drawRoundRect(bx, 154, 96, 44, 2, border);
    if (center && !isMonochrome()) tft.fillRect(bx + 12, 154, 72, 2, accent);
    drawText(buttons[i], bx + 48, 168, 84, FONT_BODY, fg, TC_DATUM, bg);
  }
}

bool lyricsViewActive() { return currentPage == 2 && lyricsView; }

void drawLyricsTrack() {
  Theme colors = theme();
  tft.fillRect(71, 31, 241, 42, colors.background);
  drawText(media.title.length() ? media.title : "No active track", 72, 32, 240, FONT_VALUE, colors.text, TL_DATUM, colors.background);
  drawText(media.artist.length() ? media.artist : "Play audio on PC to sync", 72, 56, 240, FONT_BODY, colors.muted, TL_DATUM, colors.background);
}

void drawLyricsProgress() {
  Theme colors = theme();
  float livePosition = liveMediaPosition();
  drawBar(72, 80, 160, 5, mediaProgress(livePosition), mediaAccent(isMonochrome() ? colors.primary : colors.secondary), colors.background);
  tft.fillRect(236, 76, 76, 13, colors.background);
  drawText(timeText(livePosition) + " / " + timeText(media.duration), 311, 76, 75, FONT_SMALL, colors.muted, TR_DATUM, colors.background);
}

// FNV-1a. Never 0, which stands for a row that is not drawn yet.
uint32_t lyricKey(const char *text, uint16_t color) {
  uint32_t key = 2166136261u ^ color;
  while (*text) key = (key ^ (uint8_t)*text++) * 16777619u;
  return key | 1;
}

// Takes the place of the current line while there are no lyrics.
const char *lyricsMessage() {
  if (lastStatMillis == 0) return "Waiting for telemetry";
  if (lyricsState == LYRICS_OFF) return "Enable lyrics in Sources";
  // The app also sends an empty list while it is still searching.
  return millis() - trackChangedAt < LYRICS_SEARCH_MS ? "" : "No synced lyrics";
}

// Previous, current and next line for the present moment.
LyricRows lyricRows() {
  Theme colors = theme();
  LyricsSelection shown = lyrics.select(liveMediaPosition());
  LyricRows rows;
  rows.text[0] = lyrics.text(shown.previous); rows.text[1] = lyrics.text(shown.current); rows.text[2] = lyrics.text(shown.next);
  rows.color = mediaAccent(colors.primary);
  if (lyricsState != LYRICS_READY) {
    rows.text[1] = lyricsMessage();
    rows.color = colors.muted;
  }
  for (int i = 0; i < 3; i++) rows.key[i] = lyricKey(rows.text[i], i == 1 ? rows.color : colors.muted);
  return rows;
}

bool lyricRowsChanged() {
  LyricRows rows = lyricRows();
  return memcmp(rows.key, drawnLyricKeys, sizeof(drawnLyricKeys)) != 0;
}

void drawCurrentLyric(const char *text, uint16_t color) {
  Theme colors = theme();
  useFont(FONT_VALUE);
  size_t rest = 0;
  size_t length = wrapLine(text, 304, [text](size_t bytes) { return (int)tft.textWidth(String(text, bytes)); }, rest);
  String firstLine(text, length);
  if (!text[rest]) { drawText(firstLine, 8, 124, 304, FONT_VALUE, color, TL_DATUM, colors.background); return; }
  drawText(firstLine, 8, 112, 304, FONT_VALUE, color, TL_DATUM, colors.background);
  drawText(text + rest, 8, 136, 304, FONT_VALUE, color, TL_DATUM, colors.background);
}

void drawLyricRows() {
  static const int rowTop[] = {91, 111, 161}, rowHeight[] = {18, 50, 18};
  Theme colors = theme();
  LyricRows rows = lyricRows();
  for (int i = 0; i < 3; i++) {
    if (rows.key[i] == drawnLyricKeys[i]) continue;
    drawnLyricKeys[i] = rows.key[i];
    tft.fillRect(7, rowTop[i], 305, rowHeight[i], colors.background);
    if (i == 1) drawCurrentLyric(rows.text[i], rows.color);
    else drawText(rows.text[i], 8, rowTop[i] + 1, 304, FONT_BODY, colors.muted, TL_DATUM, colors.background);
  }
}

int spectrumX(int bar) { return 17 + bar * 9; }

// Paints only the part of each bar that grew or shrank, so nothing flickers.
void drawSpectrum() {
  Theme colors = theme();
  uint16_t color = mediaAccent(colors.primary);
  bool hidden = stale() || displayConfig.reducedMotion;
  for (int i = 0; i < SpectrumBars::kBars; i++) {
    int height = hidden ? 0 : spectrum.height(i), drawn = drawnSpectrum[i];
    if (height == drawn) continue;
    if (height > drawn) tft.fillRect(spectrumX(i), 201 - height, 7, height - drawn, color);
    else tft.fillRect(spectrumX(i), 201 - drawn, 7, drawn - height, colors.background);
    drawnSpectrum[i] = height;
  }
}

void recolorSpectrum() {
  uint16_t color = mediaAccent(theme().primary);
  for (int i = 0; i < SpectrumBars::kBars; i++) if (drawnSpectrum[i]) tft.fillRect(spectrumX(i), 201 - drawnSpectrum[i], 7, drawnSpectrum[i], color);
}

// Expects a cleared content area.
void drawLyricsView() {
  drawArtwork(8, 32, 56);
  drawLyricsTrack();
  drawLyricsProgress();
  memset(drawnLyricKeys, 0, sizeof(drawnLyricKeys));
  drawLyricRows();
  memset(drawnSpectrum, 0, sizeof(drawnSpectrum));
}

void drawMedia() {
  drawHeader(currentHeaderTitle());
  if (lyricsView) drawLyricsView();
  else {
    drawArtwork(8, 34, 112);
    drawMediaDetails();
    drawMediaControls();
  }
  drawNav();
}

const char *themeApiName(ThemeId id) { return id == THEME_DARK_NEON ? "dark_neon" : id == THEME_MONOCHROME ? "monochrome" : "cyberpunk"; }
const char *layoutApiName(LayoutId id) { return id == LAYOUT_PERFORMANCE ? "performance" : id == LAYOUT_MEDIA ? "media" : "balanced"; }
String themeName() { return displayConfig.theme == THEME_CYBERPUNK ? "CYBERPUNK" : displayConfig.theme == THEME_DARK_NEON ? "DARK NEON" : "MONOCHROME"; }
String layoutName() { return displayConfig.layout == LAYOUT_BALANCED ? "BALANCED" : displayConfig.layout == LAYOUT_PERFORMANCE ? "PERFORMANCE" : "MEDIA"; }
String heapText() { return String(ESP.getFreeHeap() / 1024) + (transportMode == "usb_only" || !strlen(configuredTelemetryToken()) ? " KB // OTA OFF" : " KB // OTA READY"); }

void drawSettingsTabs() {
  Theme colors = theme();
  static const char *tabs[] = {"DISPLAY", "ALERTS", "DEVICE"};
  static const int tabX[3] = {8, 110, 214};
  static const int tabW[3] = {98, 100, 98};
  for (int i = 0; i < 3; i++) {
    bool active = (i == settingsSection);
    uint16_t bg = active ? (isMonochrome() ? colors.primary : colors.panelAlt) : colors.panel;
    uint16_t border = active ? colors.primary : colors.grid;
    uint16_t fg = active ? (isMonochrome() ? colors.background : colors.primary) : colors.muted;
    tft.fillRoundRect(tabX[i], 32, tabW[i], 28, 2, bg);
    tft.drawRoundRect(tabX[i], 32, tabW[i], 28, 2, border);
    if (active && !isMonochrome()) tft.fillRect(tabX[i] + 10, 32, tabW[i] - 20, 2, colors.primary);
    drawText(tabs[i], tabX[i] + tabW[i] / 2, 39, tabW[i] - 8, FONT_BODY, fg, TC_DATUM, bg);
  }
}

void drawSettingsContent() {
  Theme colors = theme();
  tft.fillRect(0, 28, 320, 176, colors.background);
  drawSettingsTabs();
  struct Row { String label; String value; bool editable; } rows[6];
  if (settingsSection == 0) {
    rows[0] = {"THEME", themeName(), true}; rows[1] = {"HOME LAYOUT", layoutName(), true};
    rows[2] = {"VALUE SMOOTHING", displayConfig.animations ? "ON" : "OFF", true}; rows[3] = {"REDUCED MOTION", displayConfig.reducedMotion ? "ON" : "OFF", true};
    rows[4] = {"BRIGHTNESS", displayConfig.autoBrightness ? "AUTO" : ("MANUAL " + String(displayConfig.manualBrightness) + "%"), true};
  } else if (settingsSection == 1) {
    rows[0] = {"CPU ALERT", String(displayConfig.cpuAlert) + "%", true}; rows[1] = {"GPU ALERT", String(displayConfig.gpuAlert) + "%", true};
    rows[2] = {"GPU TEMP ALERT", String(displayConfig.gpuTempAlert) + "C", true}; rows[3] = {"MEMORY ALERT", String(displayConfig.memoryAlert) + "%", true};
    rows[4] = {"ALERT STYLE", "STEADY + TAG", false}; rows[5] = {"RESET THRESHOLDS", "TAP TO RESET", true};
  } else {
    rows[0] = {"SCHEDULED SLEEP", displayConfig.sleepEnabled ? (timeSynced ? "ON" : "ON (WAIT TIME)") : "OFF", true};
    rows[1] = {"SLEEP START", displayConfig.sleepStart, true}; rows[2] = {"SLEEP END", displayConfig.sleepEnd, true};
    String connectionText = mediaOverUsb ? "USB  " + transportMode : (WiFi.status() == WL_CONNECTED ? WiFi.localIP().toString() + "  " + String(WiFi.RSSI()) + "dBm" : "RECONNECTING  " + transportMode);
    rows[3] = {"CONNECTION", connectionText, false}; rows[4] = {"FIRMWARE", String(FIRMWARE_VERSION), false}; rows[5] = {"MEMORY / UPDATE", heapText(), false};
  }
  int rowCount = settingsSection == 0 ? 5 : 6;
  for (int i = 0; i < rowCount; i++) {
    int ry = 65 + i * 23;
    uint16_t rowBackground = i % 2 ? colors.panelAlt : colors.panel;
    tft.fillRect(8, ry, 304, 22, rowBackground);
    if (i < rowCount - 1) tft.drawFastHLine(8, ry + 22, 304, colors.grid);
    drawText(rows[i].label, 14, ry + 5, 130, FONT_SMALL, rows[i].editable ? colors.primary : colors.muted, TL_DATUM, rowBackground);
    String displayValue = rows[i].editable ? (rows[i].value + "  >") : rows[i].value;
    drawText(displayValue, 305, ry + 3, 188, FONT_BODY, colors.text, TR_DATUM, rowBackground);
  }
}

void drawSettings() {
  drawHeader(currentHeaderTitle());
  drawSettingsContent();
  drawNav();
}

void redrawFull() {
  Theme colors = theme(); tft.fillScreen(colors.background);
  if (currentPage == 0) drawHome(); else if (currentPage == 1) drawPlugins(); else if (currentPage == 2) drawMedia(); else drawSettings();
}

bool redrawDynamicHome() {
  HomeViewState nextState = targetHomeViewState();
  bool stateChanged = nextState != lastRenderedHomeState;
  if (stateChanged) {
    // Clear the full content viewport when switching between boot, stale, or live layouts.
    tft.fillRect(0, 28, 320, 176, theme().background);
    lastRenderedHomeState = nextState;
  }
  if (nextState == HOME_VIEW_BOOT) { drawHomeBoot(); return false; }
  if (nextState == HOME_VIEW_STALE) { drawHomeStale(); return false; }
  if (nextState == HOME_VIEW_PERFORMANCE) { drawHomePerformance(); return false; }
  if (nextState == HOME_VIEW_MEDIA) { drawHomeMedia(stateChanged); return stateChanged; }
  drawHomeBalanced();
  return false;
}

void renderFrame(uint16_t dirty) {
  bool full = dirty & RENDER_FULL;
  uint32_t startedAt = millis();
  if (full) redrawFull();
  else {
    if (dirty & RENDER_HEADER) drawHeaderDynamic();
    if (dirty & RENDER_NAV) drawNav();
    if (currentPage == 0) {
      bool artworkDrawn = false;
      if (dirty & RENDER_HOME) artworkDrawn = redrawDynamicHome();
      if ((dirty & RENDER_MEDIA_ARTWORK) && !artworkDrawn && targetHomeViewState() == HOME_VIEW_MEDIA) drawArtwork(8, 34, 112);
      else if ((dirty & RENDER_MEDIA_FRAME) && !artworkDrawn && targetHomeViewState() == HOME_VIEW_MEDIA) drawArtworkFrame(8, 34, 112);
      if (!(dirty & RENDER_HOME) && (dirty & RENDER_HOME_METRICS) && lastStatMillis > 0 && !stale()) drawHomeMetrics();
      if (!(dirty & RENDER_HOME) && (dirty & RENDER_MEDIA_PROGRESS) && targetHomeViewState() == HOME_VIEW_MEDIA && media.playing && !stale()) drawHomeMediaProgress();
    } else if (currentPage == 1 && (dirty & RENDER_PLUGIN)) drawPluginContent(false);
    else if (lyricsViewActive()) {
      if (dirty & RENDER_MEDIA_ARTWORK) drawArtwork(8, 32, 56);
      else if (dirty & RENDER_MEDIA_FRAME) drawArtworkFrame(8, 32, 56);
      if (dirty & RENDER_MEDIA_DETAILS) drawLyricsTrack();
      if (dirty & (RENDER_MEDIA_DETAILS | RENDER_MEDIA_PROGRESS)) drawLyricsProgress();
      if (dirty & RENDER_MEDIA_LYRICS) drawLyricRows();
      if (dirty & RENDER_MEDIA_SPECTRUM) recolorSpectrum();
    } else if (currentPage == 2) {
      if (dirty & RENDER_MEDIA_ARTWORK) drawArtwork(8, 34, 112);
      else if (dirty & RENDER_MEDIA_FRAME) drawArtworkFrame(8, 34, 112);
      if (dirty & RENDER_MEDIA_DETAILS) { drawMediaDetails(); drawMediaControls(); }
      else if (dirty & RENDER_MEDIA_PROGRESS) drawMediaProgress();
    } else if (currentPage == 3 && (dirty & RENDER_SETTINGS)) drawSettingsContent();
  }
  renderScheduler.record(millis() - startedAt, full);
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
  renderFrame(RENDER_FULL); lastDisplayUpdate = millis();
}
void setPage(uint8_t page) {
  if (page == currentPage) return;
  currentPage = page; redrawNow();
}

int nextPercentThreshold(int value) { value += 5; return value > 100 ? 50 : value; }
String addMinutes(String value, int increment) {
  int minutes = minutesFromText(value); if (minutes < 0) minutes = 0;
  minutes = (minutes + increment + 1440) % 1440;
  int hour = minutes / 60, minute = minutes % 60;
  return (hour < 10 ? "0" : "") + String(hour) + ":" + (minute < 10 ? "0" : "") + String(minute);
}

void checkTouch() {
  if (!touchGate.ready(digitalRead(TOUCH_IRQ_PIN) == LOW, millis())) return;
  uint16_t rawX = readFilteredTouch(0xD0), rawY = readFilteredTouch(0x90); if (rawX < 250 || rawX > 3900 || rawY < 250 || rawY > 3900) return;
  touchGate.accept(); lastTouchMillis = millis();
  if (backlightOff) {
    if (!sleepDue()) { setBacklight(true); renderScheduler.request(RENDER_FULL); }
    return;
  }
  int x = constrain(map(rawY, 300, 3800, 0, 319), 0, 319), y = constrain(map(rawX, 300, 3800, 0, 239), 0, 239);
  if (y < 28) return;
  if (y >= 204) { if (!alertBanner.tap()) setPage(constrain(x / 80, 0, 3)); return; }
  if (currentPage == 1) return;
  if (currentPage == 2 && (lyricsView || y < 150)) { setLyricsView(!lyricsView); redrawNow(); return; }
  if (currentPage == 2) {
    const char *action = x < 108 ? "previous" : (x < 212 ? "play_pause" : "next");
    requestMediaControl(action); return;
  }
  if (currentPage == 3) {
    if (y <= 62) { settingsSection = constrain(x / 106, 0, 2); renderScheduler.request(RENDER_FULL); return; }
    int row = constrain((y - 63) / 23, 0, 5);
    if (settingsSection == 0) {
      if (row == 0) displayConfig.theme = (ThemeId)((displayConfig.theme + 1) % 3);
      else if (row == 1) displayConfig.layout = (LayoutId)((displayConfig.layout + 1) % 3);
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
      } else return;
    } else if (settingsSection == 1) {
      if (row == 0) displayConfig.cpuAlert = nextPercentThreshold(displayConfig.cpuAlert);
      else if (row == 1) displayConfig.gpuAlert = nextPercentThreshold(displayConfig.gpuAlert);
      else if (row == 2) { displayConfig.gpuTempAlert += 5; if (displayConfig.gpuTempAlert > 100) displayConfig.gpuTempAlert = 50; }
      else if (row == 3) displayConfig.memoryAlert = nextPercentThreshold(displayConfig.memoryAlert);
      else if (row == 5) { displayConfig.cpuAlert = 90; displayConfig.gpuAlert = 90; displayConfig.gpuTempAlert = 75; displayConfig.memoryAlert = 90; }
      else return;
    } else {
      if (row == 0) displayConfig.sleepEnabled = !displayConfig.sleepEnabled;
      else if (row == 1) displayConfig.sleepStart = addMinutes(displayConfig.sleepStart, 30);
      else if (row == 2) displayConfig.sleepEnd = addMinutes(displayConfig.sleepEnd, 30);
      else return;
    }
    saveDisplayConfig(); renderScheduler.request(RENDER_FULL);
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
  lyrics.clear();
  if (!incoming.is<JsonArrayConst>()) { lyricsState = LYRICS_OFF; return; }
  for (JsonVariantConst line : incoming.as<JsonArrayConst>()) {
    if (validNumber(line["t"], -10, 604800, false)) lyrics.add(line["t"].as<float>(), line["text"].as<const char *>());
  }
  lyricsState = lyrics.count() ? LYRICS_READY : LYRICS_NONE;
}

bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb) {
  if (!validTelemetry(doc)) return false;
  JsonObject system = doc["system"], gpu = doc["gpu"], incomingMedia = doc["media"];
  String nextTitle = incomingMedia["title"] | "", nextArtist = incomingMedia["artist"] | "", nextAlbum = incomingMedia["album"] | "";
  String nextSource = incomingMedia["source"] | "", nextState = incomingMedia["state"] | "none", nextArtworkId = incomingMedia["artwork_id"] | "";
  bool mediaDetailsChanged = media.title != nextTitle || media.artist != nextArtist || media.album != nextAlbum || media.source != nextSource || media.state != nextState;
  bool mediaArtworkChanged = media.artworkId != nextArtworkId, playingChanged = media.playing != (nextState == "playing");
  uint16_t previousAccent = mediaAccent(0);
  bool trackChanged = media.title != nextTitle || media.artist != nextArtist;
  if (trackChanged) trackChangedAt = millis();
  bool wasStale = stale();
  bool wasBoot = lastStatMillis == 0;
  bool prevUsb = mediaOverUsb;
  if (!pluginSessionValid || wasStale || pluginTelemetryOverUsb != fromUsb || (!fromUsb && lastSender != senderLabel)) {
    plugins.startSession();
    pluginSessionValid = true;
    pluginTelemetryOverUsb = fromUsb;
    if (currentPage == 1) renderScheduler.request(RENDER_PLUGIN);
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
  applyLyrics(incomingMedia["lyrics"]);
  bool accentChanged = mediaAccent(0) != previousAccent;
  JsonObject sender = doc["sender"].as<JsonObject>(); mediaCommandHost = sender["media_command_host"] | senderLabel; mediaCommandPort = constrain(sender["media_command_port"] | 8765, 1, 65535); mediaCommandPath = sender["media_command_path"] | "/media/command"; mediaOverUsb = fromUsb;
  JsonObject incomingWeather = doc["weather"].as<JsonObject>(); weather.available = !incomingWeather.isNull() && !incomingWeather["temperature"].isNull();
  weather.temperature = jsonFloat(incomingWeather["temperature"]); weather.apparentTemperature = jsonFloat(incomingWeather["apparent_temperature"]); weather.windKmh = jsonFloat(incomingWeather["wind_kmh"]);
  weather.weatherCode = incomingWeather["weather_code"] | -1; weather.description = incomingWeather["description"] | ""; weather.units = incomingWeather["units"] | "celsius"; weather.location = incomingWeather["location"] | ""; weather.isDay = incomingWeather["is_day"] | true;
  lastStatMillis = millis(); lastSender = senderLabel;
  if (wasBoot || !displayConfig.animations || displayConfig.reducedMotion) displayed = stats;
  if (currentPage == 0) {
    renderScheduler.request(RENDER_HOME);
    if (mediaArtworkChanged && displayConfig.layout == LAYOUT_MEDIA) renderScheduler.request(RENDER_MEDIA_ARTWORK);
  } else if (currentPage == 2) {
    renderScheduler.request(RENDER_MEDIA_PROGRESS);
    if (mediaDetailsChanged || wasStale) renderScheduler.request(RENDER_MEDIA_DETAILS);
    if (mediaArtworkChanged) renderScheduler.request(RENDER_MEDIA_ARTWORK);
  }
  if (accentChanged && currentPage == 2) renderScheduler.request(lyricsView ? RENDER_MEDIA_SPECTRUM : RENDER_MEDIA_DETAILS);
  if ((accentChanged || playingChanged) && (currentPage == 2 || (currentPage == 0 && displayConfig.layout == LAYOUT_MEDIA))) renderScheduler.request(RENDER_MEDIA_FRAME);
  if (wasStale || prevUsb != mediaOverUsb) renderScheduler.request(RENDER_HEADER | RENDER_SETTINGS);
  telemetryAnimationStarted = millis(); telemetryAnimationActive = displayConfig.animations && !displayConfig.reducedMotion;
  if (backlightOff && !sleepDue()) setBacklight(true);
  return true;
}

void handleTelemetry() {
  if (!hasBearerToken(configuredTelemetryToken())) { server.send(401, "application/json", "{\"error\":\"unauthorized\"}"); return; }
  DynamicJsonDocument doc(12288); DeserializationError error = deserializeJson(doc, server.arg("plain"));
  if (error || !applyTelemetry(doc, server.client().remoteIP().toString(), false)) { server.send(400, "application/json", "{\"error\":\"invalid telemetry schema\"}"); return; }
  server.send(200, "application/json", String("{\"status\":\"ok\",\"protocol\":") + configuredProtocolVersion() +
              (plugins.syncNeeded() ? ",\"plugin_sync\":true}" : "}"));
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

bool parseTheme(String value, ThemeId &result) { if (value == "cyberpunk") result = THEME_CYBERPUNK; else if (value == "dark_neon") result = THEME_DARK_NEON; else if (value == "monochrome") result = THEME_MONOCHROME; else return false; return true; }
bool parseLayout(String value, LayoutId &result) { if (value == "balanced") result = LAYOUT_BALANCED; else if (value == "performance") result = LAYOUT_PERFORMANCE; else if (value == "media") result = LAYOUT_MEDIA; else return false; return true; }
bool applyDisplayConfig(JsonDocument &doc) {
  if (doc["version"].as<int>() != configuredProtocolVersion()) return false;
  ThemeId newTheme; LayoutId newLayout; if (!parseTheme(doc["theme"] | "", newTheme) || !parseLayout(doc["layout"] | "", newLayout)) return false;
  JsonObject alerts = doc["alert_thresholds"].as<JsonObject>(); JsonObject sleep = doc["sleep"].as<JsonObject>(); String brightness = doc["brightness_mode"] | "auto";
  int cpuAlert = alerts["cpu_percent"] | 90, gpuAlert = alerts["gpu_percent"] | 90, tempAlert = alerts["gpu_temperature_c"] | 75, memoryAlert = alerts["memory_percent"] | 90;
  String sleepStart = sleep["start"] | "23:00", sleepEnd = sleep["end"] | "07:00";
  bool animations = doc["animations"] | true, reducedMotion = doc["reduced_motion"] | false, sleepEnabled = sleep["enabled"] | false;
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
  bool changed = displayConfig.theme != newTheme || displayConfig.layout != newLayout || displayConfig.animations != animations || displayConfig.reducedMotion != reducedMotion || displayConfig.autoBrightness != (brightness == "auto") ||
      displayConfig.manualBrightness != manualBrightness ||
      displayConfig.cpuAlert != cpuAlert || displayConfig.gpuAlert != gpuAlert || displayConfig.gpuTempAlert != tempAlert || displayConfig.memoryAlert != memoryAlert || displayConfig.sleepEnabled != sleepEnabled || displayConfig.sleepStart != sleepStart || displayConfig.sleepEnd != sleepEnd;
  displayConfig.theme = newTheme; displayConfig.layout = newLayout; displayConfig.animations = animations; displayConfig.reducedMotion = reducedMotion; displayConfig.autoBrightness = brightness == "auto";
  displayConfig.manualBrightness = manualBrightness; displayConfig.trendSeconds = trendSeconds;
  displayConfig.cpuAlert = cpuAlert; displayConfig.gpuAlert = gpuAlert; displayConfig.gpuTempAlert = tempAlert; displayConfig.memoryAlert = memoryAlert; displayConfig.sleepEnabled = sleepEnabled; displayConfig.sleepStart = sleepStart; displayConfig.sleepEnd = sleepEnd;
  if (changed) updateBacklight(true);
  saveDisplayConfig(); if (changed) renderScheduler.request(RENDER_FULL); return true;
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
    incomingArtworkData = (uint8_t *)malloc(MAX_ARTWORK_BYTES);
    incomingArtworkError = incomingArtworkData == nullptr;
  } else if (raw.status == RAW_WRITE) {
    if (!incomingArtworkError && incomingArtworkData && incomingArtworkLength + raw.currentSize <= MAX_ARTWORK_BYTES) {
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
  if (incomingArtworkError || !incomingArtworkData || !contentType.startsWith("image/jpeg") || !artworkId.length() || artworkId.length() > 40 || incomingArtworkLength < 2 || incomingArtworkLength > MAX_ARTWORK_BYTES || incomingArtworkData[0] != 0xFF || incomingArtworkData[1] != 0xD8) {
    resetIncomingArtwork();
    server.send(400, "application/json", "{\"error\":\"invalid artwork\"}"); return;
  }
  uint8_t *shrunk = (uint8_t *)realloc(incomingArtworkData, incomingArtworkLength);
  uint8_t *saved = shrunk ? shrunk : incomingArtworkData;
  if (artworkData) free(artworkData); artworkData = saved; artworkLength = incomingArtworkLength; cachedArtworkId = artworkId;
  incomingArtworkData = nullptr; incomingArtworkLength = 0; incomingArtworkError = false;
  if (currentPage == 2 || (currentPage == 0 && displayConfig.layout == LAYOUT_MEDIA)) renderScheduler.request(RENDER_MEDIA_ARTWORK);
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
  performance["max_loop_gap_ms"] = renderScheduler.maxLoopGapMs; performance["min_free_heap"] = renderScheduler.minFreeHeap;
  performance["serial_rejected_frames"] = serialRejectedFrames; performance["serial_crc_errors"] = serialCrcErrors;
  JsonObject display = doc.createNestedObject("display");
  display["theme"] = themeApiName(displayConfig.theme);
  display["layout"] = layoutApiName(displayConfig.layout);
  display["animations"] = displayConfig.animations;
  display["reduced_motion"] = displayConfig.reducedMotion;
  display["brightness_mode"] = displayConfig.autoBrightness ? "auto" : "manual";
  display["manual_brightness"] = displayConfig.manualBrightness;
  display["trend_seconds"] = displayConfig.trendSeconds;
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
  capabilities.add("media_lyrics"); capabilities.add("media_accent"); capabilities.add("audio_spectrum");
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
  renderScheduler.request(RENDER_HEADER | RENDER_SETTINGS); return true;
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
    else if (plugins.syncNeeded()) sendSerialText(SERIAL_ACK, sequence, "{\"ok\":true,\"plugin_sync\":true}");
    else sendSerialAck(sequence);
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
    size_t idLength = payload[0], jpegLength = length - idLength - 1;
    if (!idLength || idLength > 40 || length <= idLength + 2 || jpegLength > MAX_ARTWORK_BYTES || payload[idLength + 1] != 0xFF || payload[idLength + 2] != 0xD8) { sendSerialNack(sequence, "invalid artwork"); return; }
    uint8_t *copy = (uint8_t *)malloc(jpegLength); if (!copy) { sendSerialNack(sequence, "out of memory"); return; }
    memcpy(copy, payload + idLength + 1, jpegLength); if (artworkData) free(artworkData); artworkData = copy; artworkLength = jpegLength; cachedArtworkId = String((const char *)(payload + 1), idLength);
    if (currentPage == 2 || (currentPage == 0 && displayConfig.layout == LAYOUT_MEDIA)) renderScheduler.request(RENDER_MEDIA_ARTWORK);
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
    renderScheduler.request(RENDER_HEADER | RENDER_SETTINGS);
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
    server.on("/api/v2/plugin", HTTP_POST, handlePlugin);
    server.on("/ir/on_off", HTTP_GET, []() { irHandler(0x08E700FF); }); server.on("/ir/timer", HTTP_GET, []() { irHandler(0x08E7807F); }); server.on("/ir/fan", HTTP_GET, []() { irHandler(0x08E710EF); }); server.on("/ir/cool", HTTP_GET, []() { irHandler(0x08E728D7); }); server.on("/ir/temp_up", HTTP_GET, []() { irHandler(0x08E7A857); }); server.on("/ir/temp_down", HTTP_GET, []() { irHandler(0x08E7B04F); });
    server.on("/ir/led", HTTP_GET, handleLedIr); server.on("/ir/led", HTTP_POST, handleLedIr);
    server.onNotFound(handleNotFound); setupOTA(); handlersRegistered = true;
  }
  // ArduinoOTA owns mDNS for each Wi-Fi session, including after USB-only mode.
  ArduinoOTA.begin();
  MDNS.addService("http", "tcp", 80);
  server.begin(); serverStarted = true;
}

float approach(float current, float target, float fraction) { if (isnan(target)) return NAN; if (isnan(current)) return target; return current + (target - current) * fraction; }
void advanceAnimations() {
  if (!displayConfig.animations || displayConfig.reducedMotion) { displayed = stats; return; }
  displayed.cpu = approach(displayed.cpu, stats.cpu, 0.35f); displayed.cpuTemp = approach(displayed.cpuTemp, stats.cpuTemp, 0.35f);
  displayed.gpu = approach(displayed.gpu, stats.gpu, 0.35f); displayed.gpuTemp = approach(displayed.gpuTemp, stats.gpuTemp, 0.35f); displayed.memoryPct = approach(displayed.memoryPct, stats.memoryPct, 0.35f);
}

void reconnectWiFi() {
  static unsigned long lastReconnect = 0; if (transportMode == "usb_only" || WiFi.status() == WL_CONNECTED || millis() - lastReconnect < 10000 || !strlen(ssid)) return;
  lastReconnect = millis(); WiFi.disconnect(); WiFi.begin(ssid, password);
}

void setup() {
  Serial.setRxBufferSize(SERIAL_MAX_PAYLOAD + 64); Serial.begin(SERIAL_BAUD); loadDisplayConfig(); tft.init(); tft.setRotation(1); tft.invertDisplay(true); TJpgDec.setSwapBytes(true); TJpgDec.setCallback(jpgOutput);
  setupBacklight(); pinMode(TOUCH_CS_PIN, OUTPUT); digitalWrite(TOUCH_CS_PIN, HIGH); pinMode(TOUCH_IRQ_PIN, INPUT);
  touchSPI.begin(TOUCH_CLK_PIN, TOUCH_MISO_PIN, TOUCH_MOSI_PIN, TOUCH_CS_PIN); irsend.begin(); setupWiFi();
  renderScheduler.take(); renderFrame(RENDER_FULL);
}

void loop() {
  unsigned long now = millis(); renderScheduler.observeLoop(now, ESP.getFreeHeap());
  handleSerial();
  reconnectWiFi();
  if (WiFi.status() == WL_CONNECTED && !serverStarted) { setupServer(); syncNTPTime(); renderScheduler.request(RENDER_HEADER | RENDER_SETTINGS | (lastStatMillis == 0 ? RENDER_HOME : RENDER_NONE)); }
  if (serverStarted) { server.handleClient(); ArduinoOTA.handle(); ElegantOTA.loop(); handleSerial(); }
  if (stale()) invalidatePluginSession();
  if (otaInProgress) return;
  checkTouch(); updateBacklight(); now = millis();
  bool wasTimeSynced = timeSynced;
  if (!timeSynced && WiFi.status() == WL_CONNECTED && now - lastTimeSyncCheck > 5000) { lastTimeSyncCheck = now; struct tm info; if (getLocalTime(&info, 20)) timeSynced = true; }
  if (!wasTimeSynced && timeSynced) renderScheduler.request(RENDER_HEADER | RENDER_SETTINGS);
  bool shouldSleep = sleepDue() || autoBacklightExpired(); if (!backlightOff && shouldSleep) setBacklight(false); else if (backlightOff && !shouldSleep && !stale()) setBacklight(true);
  if (telemetryAnimationActive && now - lastAnimationStep >= 50) {
    lastAnimationStep = now; advanceAnimations();
    if (currentPage == 0 && lastStatMillis > 0 && !stale()) renderScheduler.request(RENDER_HOME_METRICS);
    if (now - telemetryAnimationStarted >= 250) { displayed = stats; telemetryAnimationActive = false; }
  } else if (!telemetryAnimationActive && (!displayConfig.animations || displayConfig.reducedMotion)) displayed = stats;
  bool isStale = stale();
  if (isStale && currentPage == 0 && lastStatMillis > 0 && now - lastStaleAgeRefresh >= 5000) renderScheduler.request(RENDER_HOME);
  if (isStale != lastRenderedStale) {
    renderScheduler.request(RENDER_HEADER);
    if (currentPage == 0) renderScheduler.request(RENDER_HOME);
    else if (currentPage == 2) renderScheduler.request(RENDER_MEDIA_DETAILS);
    else if (currentPage == 3) renderScheduler.request(RENDER_SETTINGS);
  }
  if (now - lastClockUpdate >= 1000) {
    lastClockUpdate = now; String currentClock = clockText();
    if (currentClock != lastRenderedClock || isStale != lastRenderedStale || mediaOverUsb != lastRenderedUsb) renderScheduler.request(RENDER_HEADER);
    if (!isStale && media.playing && (currentPage == 2 || (currentPage == 0 && displayConfig.layout == LAYOUT_MEDIA))) renderScheduler.request(RENDER_MEDIA_PROGRESS);
  }
  if (alertBanner.needsDraw(plugins.snapshot().alert, pageHasBanner())) renderScheduler.request(RENDER_NAV);
  if (lyricsViewActive() && !backlightOff && lyricRowsChanged()) renderScheduler.request(RENDER_MEDIA_LYRICS);
  if (!backlightOff && renderScheduler.hasPending() && now - lastDisplayUpdate >= 80) {
    lastDisplayUpdate = now; renderFrame(renderScheduler.take()); handleSerial();
  }
  // The spectrum has its own pace; every other region keeps the 80 ms limit above.
  if (millis() - lastSpectrumStep >= 50) {
    lastSpectrumStep = millis(); spectrum.fade(lastSpectrumStep);
    if (lyricsViewActive() && !backlightOff) { drawSpectrum(); handleSerial(); }
  }
}
