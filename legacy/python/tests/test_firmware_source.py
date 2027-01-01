import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[3]


class FirmwareSourceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source = (ROOT / "src" / "main.ino").read_text(encoding="utf-8")
        cls.display = (ROOT / "src" / "display.h").read_text(encoding="utf-8")
        cls.scheduler_source = (ROOT / "src" / "render_scheduler.h").read_text(encoding="utf-8")
        cls.platformio_source = (ROOT / "platformio.ini").read_text(encoding="utf-8")

    def test_the_display_part_is_free_of_the_board(self):
        self.assertNotRegex(self.display, r'#include\s*[<"](Arduino|ArduinoJson|WiFi|config\.local)')
        for name in ("void updateUi()", "bool changeSetting(", "StageView currentStage()", "motion.apply("):
            self.assertNotIn(name, self.source)
            self.assertEqual(self.display.count(name), 1)

    def test_packets_are_checked_before_they_count(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        self.assertLess(apply.index("if (!validTelemetry(doc)) return false;"), apply.index("display.receive("))
        # A null pointer would crash std::string.
        self.assertNotIn("as<const char *>()", apply)
        for key in ("title", "artist", "album", "source", "artwork_id"):
            self.assertIn(f'incomingMedia["{key}"] | ""', apply)

    def test_loop_keeps_its_order(self):
        loop = self.function("void loop()")
        steps = ["handleSerial();", "display.expire();", "if (otaInProgress) return;", "display.followMusic();", "checkTouch();", "updateBacklight();", "display.step();"]
        self.assertEqual(sorted(steps, key=loop.index), steps)

    def test_the_board_does_what_the_display_asks(self):
        self.assertIn("Display display(board, configuredStaleAfterMs());", self.source)
        self.assertIn("if (display.backlightOff) return;", self.function("void updateBacklight(bool force = false)"))
        self.assertIn("if (on) updateBacklight(true); else writeBacklightPWM(0);", self.function("void CydBoard::light(bool on)"))
        self.assertIn("void CydBoard::brightnessChanged() { updateBacklight(true); }", self.source)
        # Asked several times per pass, so it may neither wait for a time nor miss one: getLocalTime() waits
        # up to 5 s by default, and with a limit of 0 it fails whenever a millisecond ends inside it.
        local_time = self.function("bool CydBoard::localTime(LocalTime &out)")
        self.assertIn("if (!timeSynced) return false;", local_time)
        self.assertIn("if (info.tm_year <= 2016 - 1900) return false;", local_time)
        self.assertEqual(self.source.count("getLocalTime(&info"), 1)
        self.assertIn("if (getLocalTime(&info, 20)) timeSynced = true;", self.source)
        # Asked on every paint, so the signal strength is read only where it is shown.
        texts = self.function("void CydBoard::texts(BoardTexts &out)")
        only = texts.index("if (display.currentPage != 3 || display.settingsSection != 2) return;")
        self.assertLess(only, texts.index("WiFi.RSSI()"))
        self.assertLess(only, texts.index("ESP.getFreeHeap()"))
        self.assertIn("void CydBoard::painted() { handleSerial(); }", self.source)

    def test_updates_hold_the_page(self):
        setup = self.function("void setupOTA()")
        self.assertEqual(setup.count("otaInProgress = display.updating = true;"), 2)
        self.assertEqual(setup.count("otaInProgress = display.updating = false;"), 3)

    def test_platformio_trims_irremote_to_nec(self):
        self.assertIn("-D_IR_ENABLE_DEFAULT_=false", self.platformio_source)
        self.assertIn("-DSEND_NEC=true", self.platformio_source)
        self.assertIn("extra_scripts = pre:tools/trim_ir_library.py", self.platformio_source)

    def test_top_processes_dropped_from_telemetry_struct_and_parser(self):
        self.assertNotIn("topProcesses", self.source + self.display)
        self.assertNotIn('system["top_processes"]', self.source + self.display)

    def test_http_server_state_cannot_skip_late_wifi_startup(self):
        self.assertIn("bool serverStarted = false;", self.source)
        self.assertNotIn(
            "static bool serverStarted = WiFi.status() == WL_CONNECTED;",
            self.source,
        )
        self.assertIn("if (serverStarted) return;", self.source)
        self.assertIn("bool handlersRegistered = false;", self.source)
        self.assertIn("server.begin(); serverStarted = true;", self.source)

    def test_ota_and_http_discovery_restart_after_usb_only(self):
        startup = self.source.split("void setupServer() {", 1)[1].split("\n}", 1)[0]
        registration, restart = startup.split("handlersRegistered = true;", 1)
        self.assertIn("setupOTA();", registration)
        self.assertLess(restart.index("}"), restart.index("ArduinoOTA.begin();"))
        self.assertLess(restart.index('ArduinoOTA.begin();'), restart.index('MDNS.addService("http", "tcp", 80)'))
        self.assertNotIn("MDNS.begin(", startup)
        shutdown = self.source.split("bool setTransportMode(const String &mode, bool persist) {", 1)[1]
        self.assertIn("ArduinoOTA.end();", shutdown.split("WiFi.disconnect(true)", 1)[0])

    def test_only_the_tile_painter_sends_pixels(self):
        for call in ("tft.fill", "tft.draw", "tft.pushImage", "tft.setTextColor", "tft.loadFont"):
            self.assertNotIn(call, self.source)
        self.assertEqual(self.source.count("tft.pushPixels("), 1)
        self.assertIn("tft.pushPixels(", self.function("void CydBoard::pixels(int x, int y, int width, int height, const uint16_t *rows)"))
        paint = self.method("void paintScreen(Part part = Part::Whole)")
        self.assertIn("updateUi();", paint)
        self.assertIn("painter.paint(canvas,", paint)
        # The first picture is ready before the backlight comes on.
        light = self.method("void setBacklight(bool on)")
        self.assertLess(light.index("paintScreen();"), light.index("board.light(on);"))

    def test_render_scheduler_header_defines_requests_and_metrics(self):
        for symbol in (
            "class RenderScheduler",
            "void request()",
            "void take()",
            "void record(uint32_t durationMs, bool full)",
            "void recordSpectrum(uint32_t durationMs)",
            "void observeLoop(uint32_t now, uint32_t freeHeap)",
            "uint32_t averageRenderMs()",
        ):
            self.assertIn(symbol, self.scheduler_source)

    def test_plugins_replaced_trends(self):
        for token in ("HISTORY_SIZE", "trendGroup", '"TREND WINDOW"', "drawTrends", "extended_trends"):
            self.assertNotIn(token, self.source + self.display)

    def test_plugin_session_and_sync_follow_accepted_telemetry(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        self.assertLess(apply.index("if (!validTelemetry(doc)) return false;"), apply.index("display.receive("))
        receive = self.method("void receive(const Packet &packet, bool lyricsOn, AddLines addLines)")
        self.assertIn("!pluginSessionValid || wasStale || pluginTelemetryOverUsb != packet.overUsb || (!packet.overUsb && lastSender != packet.sender)", receive)
        self.assertIn("plugins.startSession();", receive)
        self.assertIn("if (stale()) invalidatePluginSession();", self.method("void expire()"))
        self.assertIn("plugins.markStale();", self.method("void invalidatePluginSession()"))
        self.assertIn("pluginSessionValid && !stale() && matchingSender", self.method("bool receivePlugin(const char *body, size_t length, bool matchingSender)"))
        wifi = self.function("void handleTelemetry()")
        self.assertIn('telemetryReply(String("{\\"status\\":\\"ok\\",\\"protocol\\":") + configuredProtocolVersion())', wifi)
        usb = self.function("void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length)")
        self.assertIn('else sendSerialText(SERIAL_ACK, sequence, telemetryReply("{\\"ok\\":true"));', usb)
        self.assertIn('if (display.plugins.syncNeeded()) reply += ",\\"plugin_sync\\":true";', self.function("String telemetryReply(const String &start)"))
        self.assertIn('capabilities.add("plugin_pages");', self.function("void populateStatus(JsonDocument &doc)"))

    def test_legacy_trend_seconds_still_validates_persists_and_reports(self):
        apply = self.function("bool applyDisplayConfig(JsonDocument &doc)")
        self.assertIn("DisplayConfig next = display.config;", apply)
        self.assertIn('if (!doc["trend_seconds"].is<int>()) return false;', apply)
        self.assertIn("if (ts != 60 && ts != 300) return false;", apply)
        self.assertIn("next.trendSeconds = (uint16_t)ts;", apply)
        self.assertIn("display.configure(next);", apply)
        self.assertIn("board.saveConfig(config);", self.method("void configure(const DisplayConfig &next)"))
        self.assertIn('display.config.trendSeconds = preferences.getUShort("trend", 300);', self.source)
        self.assertIn('preferences.putUShort("trend", config.trendSeconds);', self.source)
        self.assertIn('display["trend_seconds"] = config.trendSeconds;', self.source)

    def test_manual_brightness_and_status_display(self):
        self.assertIn("uint8_t manualBrightness = 70;", self.display)
        self.assertIn('"manualBright"', self.source)
        self.assertIn('doc["manual_brightness"]', self.source)
        self.assertIn('doc.createNestedObject("display")', self.source)
        self.assertIn('display["manual_brightness"] = config.manualBrightness;', self.source)
        self.assertIn("DynamicJsonDocument doc(3072);", self.source)

    def test_ota_off_is_shown_without_a_telemetry_token(self):
        self.assertIn('!strlen(configuredTelemetryToken()) ? " KB, OTA off" : " KB, OTA on"', self.function("void CydBoard::texts(BoardTexts &out)"))

    def test_status_exposes_additive_performance_diagnostics(self):
        self.assertIn('doc.createNestedObject("performance")', self.source)
        for key in (
            "full_redraws", "partial_redraws", "average_render_ms",
            "max_loop_gap_ms", "min_free_heap", "serial_crc_errors",
        ):
            self.assertIn(f'performance["{key}"]', self.source)
        self.assertIn('performance["last_spectrum_render_ms"] = display.scheduler.lastSpectrumRenderMs;', self.source)
        self.assertIn('performance["max_spectrum_render_ms"] = display.scheduler.maxSpectrumRenderMs;', self.source)

    def test_spectrum_frames_are_measured_on_their_own(self):
        # lastRenderMs sets the pace of movements, so a spectrum frame must not touch it.
        spectrum = self.scheduler_source.split("void recordSpectrum(uint32_t durationMs) {", 1)[1].split("}", 1)[0]
        self.assertIn("lastSpectrumRenderMs = durationMs;", spectrum)
        self.assertIn("maxSpectrumRenderMs = max(maxSpectrumRenderMs, durationMs);", spectrum)
        self.assertNotIn("lastRenderMs", spectrum)
        self.assertNotIn("renderPasses", spectrum)

    def test_apply_display_config_uses_configured_protocol_version(self):
        self.assertIn('if (doc["version"].as<int>() != configuredProtocolVersion()) return false;', self.source)

    def test_firmware_version_is_single_source(self):
        self.assertIn('FIRMWARE_VERSION = "5.6.0"', self.display)
        self.assertNotIn("FIRMWARE_VERSION =", self.source)
        self.assertIn('String("<h1>CYD PC Monitor v") + FIRMWARE_VERSION', self.source)
        self.assertNotIn("CYD PC Monitor v2.4.1", self.source)

    def test_looks_keep_the_theme_ids_of_older_versions(self):
        names = self.function("bool parseTheme(String value, Look &result)", one_line=True)
        for theme, look in (("cyberpunk", "BigType"), ("dark_neon", "Gauges"), ("monochrome", "Levels")):
            self.assertIn(f'if (value == "{theme}") result = Look::{look};', names)
        self.assertIn("(Look)min((int)preferences.getUChar(\"theme\", 0), 2)", self.source)

    def test_cover_is_decoded_once_and_checked(self):
        save = self.function("void saveArtwork(const uint8_t *data, size_t length, const String &id)")
        self.assertIn("if (!display.cover) { display.coverArrived(name, false); return; }", save)
        self.assertIn("display.coverArrived(name, lastJpegResult == JDR_OK && lastJpegBlocks > 0);", save)
        self.assertEqual(self.source.count("TJpgDec.drawJpg("), 1)
        # Finished pixels are told apart from a JPEG by their size alone.
        self.assertIn("memcpy(display.cover, data, length);", save)
        self.assertLess(24 * 1024, 112 * 112 * 2)
        self.assertLess(1 + 40 + 112 * 112 * 2, 32 * 1024)
        self.assertEqual(self.source.count("!validArtwork("), 2)
        self.assertIn('capabilities.add("cover_rgb565");', self.source)
        self.assertNotIn("TJpgDec.setSwapBytes", self.source)  # The canvas uses the native order,
        self.assertIn("tft.setSwapBytes(true);", self.source)  # and the panel gets it swapped.
        self.assertIn('doc["cached_artwork_id"]', self.source)

    def test_artwork_upload_is_binary_safe_and_authenticated(self):
        self.assertIn("HTTPRaw &raw = server.raw();", self.source)
        self.assertIn("handleArtwork, handleArtworkRaw", self.source)
        self.assertIn("memcpy(incomingArtworkData + incomingArtworkLength, raw.buf", self.source)
        self.assertIn("resetIncomingArtwork();", self.source)
        self.assertIn("if (!hasBearerToken(configuredTelemetryToken())) { incomingArtworkError = true; return; }", self.source)

    def test_usb_transport_is_framed_and_wifi_independent(self):
        self.assertIn("static const uint32_t SERIAL_BAUD = 921600", self.source)
        self.assertIn("void handleSerial()", self.source)
        self.assertIn("serialCrc32", self.source)
        self.assertIn("Serial.setRxBufferSize(SERIAL_MAX_PAYLOAD + 64)", self.source)
        self.assertIn("millis() - serialReceiver.lastByteAt > 1000", self.source)
        self.assertIn('WiFi.mode(WIFI_OFF)', self.source)
        self.assertIn('applyTelemetry(doc, "USB", true)', self.source)
        self.assertNotIn('if (WiFi.status() != WL_CONNECTED) { if (now - lastInitScreenUpdate', self.source)

    def test_serial_hello_requires_non_empty_token_and_zero_length_crc_checked(self):
        self.assertIn("serialAuthenticated = expectedToken && strlen(expectedToken) && constantTimeEquals(token, expectedToken);", self.source)
        self.assertIn("if (serialReceiver.expectedCrc != serialCrc32(nullptr, 0))", self.source)

    def test_ntp_sync_timer_updates_and_unknown_media_state_accepted(self):
        self.assertIn("if (!timeSynced && WiFi.status() == WL_CONNECTED && now - lastTimeSyncCheck > 5000) { lastTimeSyncCheck = now;", self.source)
        self.assertIn('state != "none" && state != "unknown"', self.source)

    def test_ota_is_never_open_without_token(self):
        setup = self.source.split("void setupOTA() {", 1)[1].split("\n}", 1)[0]
        self.assertNotIn("ElegantOTA.begin(&server);", setup)
        self.assertIn("esp_random()", setup)
        self.assertEqual(setup.count("ArduinoOTA.setPassword("), 2)

    def test_ota_and_ir_require_auth_and_ota_pauses_loop_work(self):
        self.assertIn("ArduinoOTA.setPassword(otaSecret);", self.source)
        self.assertIn('ElegantOTA.begin(&server, "admin", otaSecret);', self.source)
        self.assertIn("ArduinoOTA.onError(", self.source)
        self.assertIn("ElegantOTA.onStart(", self.source)
        self.assertIn("ElegantOTA.onEnd(", self.source)
        self.assertIn("if (otaInProgress) return;", self.source)
        self.assertIn("if (!hasBearerToken(configuredMediaControlToken()))", self.source)

    def test_touch_is_clamped_and_judged_by_the_painted_screen(self):
        self.assertIn("constrain(map(rawY, 300, 3800, 0, 319), 0, 319)", self.source)
        self.assertIn("constrain(map(rawX, 300, 3800, 0, 239), 0, 239)", self.source)
        self.assertIn("display.touch(x, y);", self.function("void checkTouch()"))
        self.assertIn("touchAction(ui, x, y)", self.method("void touch(int x, int y)"))

    def test_device_prompts_point_to_primary_client(self):
        self.assertNotIn("send_stats.exe", self.source + self.display)
        self.assertNotIn("pc_app", self.source + self.display)

    def test_led_ir_endpoint_and_commands_registered(self):
        self.assertIn('server.on("/ir/led", HTTP_GET, handleLedIr);', self.source)
        self.assertIn('server.on("/ir/led", HTTP_POST, handleLedIr);', self.source)
        self.assertIn("if (!hasBearerToken(configuredMediaControlToken()))", self.source)
        for cmd, code in (
            ("bright_up", "0xFF3AC5"), ("bright_down", "0xFFBA45"),
            ("play_pause", "0xFF827D"), ("power", "0xFF02FD"),
            ("red_1", "0xFF1AE5"), ("green_1", "0xFF9A65"),
            ("blue_1", "0xFFA25D"), ("white_1", "0xFF22DD"),
            ("r_up", "0xFF28D7"), ("b_down", "0xFF48B7"),
            ("diy_1", "0xFF30CF"), ("diy_6", "0xFF50AF"),
            ("auto", "0xFFF00F"), ("fade_7", "0xFFE01F"),
        ):
            self.assertIn(f'{{"{cmd}", {code}}}', self.source)

    def function(self, signature, one_line=False):
        if one_line:
            return self.source.split(signature + " {", 1)[1].split("\n", 1)[0]
        return self.source.split(signature + " {", 1)[1].split("\n}", 1)[0]

    # A function of Display.
    def method(self, signature):
        return self.display.split(signature + " {", 1)[1].split("\n  }", 1)[0]

    def test_lyrics_are_optional_and_never_reject_a_packet(self):
        self.assertNotIn("lyrics", self.function("bool validTelemetry(JsonDocument &doc)"))
        self.assertNotIn("accent", self.function("bool validTelemetry(JsonDocument &doc)"))
        parser = self.function("void addLyrics(JsonVariantConst incoming, LyricsWindow &lyrics)")
        self.assertIn('validNumber(line["t"], -10, 604800, false)', parser)
        self.assertNotIn("String", parser)
        self.assertNotIn("std::string", parser)
        self.assertIn('display.receive(packet, incomingLyrics.is<JsonArrayConst>(), ', self.source)
        apply = self.method("void applyLyrics(bool lyricsOn, AddLines addLines)")
        self.assertIn("if (!lyricsOn) { lyricsState = LYRICS_OFF; return; }", apply)
        self.assertIn("lyricsState = lyrics.count() ? LYRICS_READY : LYRICS_NONE;", apply)
        self.assertIn("LyricsState lyricsState = LYRICS_OFF;", self.display)

    def test_lyric_pictures_are_ordered_with_every_answer(self):
        reply = self.function("String telemetryReply(const String &start)")
        self.assertIn("char order[LyricPictures::kMaxOrder];", reply)
        self.assertIn('if (display.orderPictures(order, sizeof(order))) { reply += ","; reply += order; }', reply)
        self.assertIn('line["id"] | (uint32_t)0', self.function("void addLyrics(JsonVariantConst incoming, LyricsWindow &lyrics)"))
        self.assertIn('media.romaji = incomingMedia["romaji"] | true;', self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)"))

    def test_lyric_pictures_need_the_token_on_both_routes(self):
        frame = self.function("void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length)")
        self.assertIn("SERIAL_LYRIC = 14", self.source)
        self.assertLess(frame.index("if (!serialAuthenticated)"), frame.index("if (type == SERIAL_LYRIC)"))
        self.assertIn('sendSerialNack(sequence, "invalid lyric")', frame)
        self.assertIn('server.on("/api/v2/media/lyric", HTTP_POST, handleLyric);', self.source)
        self.assertIn("lyricHttpStatus(server, hasBearerToken(configuredTelemetryToken()), ", self.function("void handleLyric()"))
        # The raw way of WebServer blocks the loop for seconds, so only the cover still uses it.
        self.assertEqual(self.source.count("server.raw()"), 1)

    def test_lyrics_are_applied_only_after_validation(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        validated = apply.index("if (!validTelemetry(doc)) return false;")
        for change in ("media.accent = ", "addLyrics(", "display.receive("):
            self.assertEqual(apply.count(change), 1)
            self.assertLess(validated, apply.index(change))
        self.assertEqual(self.source.count("addLyrics("), 2)
        self.assertEqual(self.source.count("display.receive("), 1)
        receive = self.method("void receive(const Packet &packet, bool lyricsOn, AddLines addLines)")
        for change in ("trackChangedAt = millis();", "playback.receive(", "applyLyrics("):
            self.assertEqual(receive.count(change), 1)
        self.assertEqual(self.display.count("applyLyrics("), 2)

    def test_lyrics_view_choice_is_kept_on_the_device_only(self):
        self.assertIn('display.lyricsView = preferences.getBool("lyricsView", false);', self.source)
        setter = self.method("void setLyricsView(bool enabled)")
        self.assertLess(setter.index("if (lyricsView == enabled) return;"), setter.index("board.saveLyricsView(lyricsView);"))
        self.assertIn('preferences.begin("cyd-display", false); preferences.putBool("lyricsView", enabled);', self.function("void CydBoard::saveLyricsView(bool enabled)"))
        self.assertNotIn("lyricsView", self.function("bool applyDisplayConfig(JsonDocument &doc)"))
        self.assertNotIn("lyricsView", self.function("void CydBoard::saveConfig(const DisplayConfig &config)"))
        self.assertNotIn("lyricsView", self.function("void populateStatus(JsonDocument &doc)"))

    def test_cover_accent_reaches_the_screen(self):
        self.assertIn('media.accent = incomingMedia["accent"] | (uint16_t)0;', self.source)
        self.assertIn("ui.accent = media.accent;", self.display)

    def test_spectrum_frames_are_never_answered(self):
        self.assertIn("SERIAL_SPECTRUM = 12", self.source)
        frame = self.function("void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length)")
        spectrum = frame.split("if (type == SERIAL_SPECTRUM) {", 1)[1].split("return;", 1)[0]
        self.assertIn("serialAuthenticated && length == SpectrumBars::kBars", spectrum)
        self.assertNotIn("sendSerial", spectrum)
        self.assertNotIn("serialRejectedFrames", spectrum)
        self.assertLess(frame.index("SERIAL_SPECTRUM"), frame.index("if (!serialAuthenticated)"))
        receiver = self.function("void handleSerial()")
        self.assertNotIn("sendSerialNack(", receiver)
        self.assertEqual(receiver.count('rejectSerialFrame("CRC mismatch")'), 2)
        self.assertIn(
            "if (serialReceiver.type != SERIAL_SPECTRUM) sendSerialNack(serialReceiver.sequence, message);",
            self.function("void rejectSerialFrame(const char *message)"),
        )

    def test_status_lists_music_capabilities(self):
        status = self.function("void populateStatus(JsonDocument &doc)")
        for capability in ("media_lyrics", "media_accent", "audio_spectrum"):
            self.assertIn(f'capabilities.add("{capability}");', status)

    def test_the_lock_is_optional_and_the_clock_has_its_date(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        self.assertIn('packet.locked = doc["locked"] | false;', apply)
        self.assertNotIn("locked", self.function("bool validTelemetry(JsonDocument &doc)"))
        # struct tm counts the months from 0.
        self.assertIn(
            "out = {info.tm_hour, info.tm_min, info.tm_sec, info.tm_wday, info.tm_mday, info.tm_mon + 1};",
            self.function("bool CydBoard::localTime(LocalTime &out)"),
        )

    def test_follow_music_setting_is_optional(self):
        self.assertIn('media.follows = incomingMedia["follow"] | false;', self.source)
        self.assertIn('doc["follow_music"] | next.followMusic', self.function("bool applyDisplayConfig(JsonDocument &doc)"))
        self.assertIn('display["follow_music"] = config.followMusic;', self.function("void populateStatus(JsonDocument &doc)"))
        self.assertIn('preferences.getBool("follow", true)', self.source)


if __name__ == "__main__":
    unittest.main()
