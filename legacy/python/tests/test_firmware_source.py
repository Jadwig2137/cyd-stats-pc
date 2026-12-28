import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[3]


class FirmwareSourceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source = (ROOT / "src" / "main.ino").read_text(encoding="utf-8")
        cls.scheduler_source = (ROOT / "src" / "render_scheduler.h").read_text(encoding="utf-8")
        cls.platformio_source = (ROOT / "platformio.ini").read_text(encoding="utf-8")

    def test_platformio_trims_irremote_to_nec(self):
        self.assertIn("-D_IR_ENABLE_DEFAULT_=false", self.platformio_source)
        self.assertIn("-DSEND_NEC=true", self.platformio_source)
        self.assertIn("extra_scripts = pre:tools/trim_ir_library.py", self.platformio_source)

    def test_top_processes_dropped_from_telemetry_struct_and_parser(self):
        self.assertNotIn("topProcesses", self.source)
        self.assertNotIn('system["top_processes"]', self.source)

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

    def test_page_changes_are_immediate(self):
        self.assertIn("lastDisplayUpdate = millis(); paintScreen();", self.function("void redrawNow()"))
        self.assertIn("currentPage = page; redrawNow();", self.function("void setPage(uint8_t page)"))

    def test_only_the_tile_painter_sends_pixels(self):
        for call in ("tft.fill", "tft.draw", "tft.pushImage", "tft.setTextColor", "tft.loadFont"):
            self.assertNotIn(call, self.source)
        self.assertEqual(self.source.count("tft.pushPixels("), 1)
        paint = self.function("void paintScreen(int top)")
        self.assertIn("updateUi();", paint)
        self.assertIn("painter.paint(canvas,", paint)
        # The first picture is ready before the backlight comes on.
        light = self.function("void setBacklight(bool on)")
        self.assertLess(light.index("paintScreen();"), light.index("updateBacklight(true)"))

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

    def test_all_movement_goes_through_the_motion_engine(self):
        update = self.function("void updateUi()")
        self.assertIn("ui.cpuTemp = stats.cpuTemp;", update)
        self.assertTrue(update.rstrip().endswith("motion.apply(ui, millis(), displayConfig.animations && !displayConfig.reducedMotion);"))
        # A partial paint must not end a movement above it.
        self.assertIn("if (top) { inMotion |= motion.moving(); renderScheduler.recordSpectrum(millis() - startedAt); return; }", self.function("void paintScreen(int top)"))
        self.assertIn("inMotion || renderScheduler.hasPending()", self.function("void loop()"))

    def test_plugins_replaced_trends(self):
        for token in ("HISTORY_SIZE", "trendGroup", '"TREND WINDOW"', "drawTrends", "extended_trends"):
            self.assertNotIn(token, self.source)

    def test_plugin_session_and_sync_follow_accepted_telemetry(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        self.assertLess(apply.index("if (!validTelemetry(doc)) return false;"), apply.index("plugins.startSession();"))
        self.assertIn("!pluginSessionValid || wasStale || pluginTelemetryOverUsb != fromUsb || (!fromUsb && lastSender != senderLabel)", apply)
        self.assertIn("if (stale()) invalidatePluginSession();", self.function("void loop()"))
        self.assertIn("plugins.markStale();", self.function("void invalidatePluginSession()"))
        self.assertIn("pluginSessionValid && !stale() && matchingSender", self.function("bool receivePlugin(const char *body, size_t length, bool matchingSender)"))
        wifi = self.function("void handleTelemetry()")
        self.assertIn('telemetryReply(String("{\\"status\\":\\"ok\\",\\"protocol\\":") + configuredProtocolVersion())', wifi)
        usb = self.function("void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length)")
        self.assertIn('else sendSerialText(SERIAL_ACK, sequence, telemetryReply("{\\"ok\\":true"));', usb)
        self.assertIn('if (plugins.syncNeeded()) reply += ",\\"plugin_sync\\":true";', self.function("String telemetryReply(const String &start)"))
        self.assertIn('capabilities.add("plugin_pages");', self.function("void populateStatus(JsonDocument &doc)"))

    def test_legacy_trend_seconds_still_validates_persists_and_reports(self):
        apply = self.function("bool applyDisplayConfig(JsonDocument &doc)")
        self.assertIn("uint16_t trendSeconds = displayConfig.trendSeconds;", apply)
        self.assertIn('if (!doc["trend_seconds"].is<int>()) return false;', apply)
        self.assertIn("if (ts != 60 && ts != 300) return false;", apply)
        self.assertIn("displayConfig.trendSeconds = trendSeconds;", apply)
        self.assertIn("saveDisplayConfig();", apply)
        self.assertIn('displayConfig.trendSeconds = preferences.getUShort("trend", 300);', self.source)
        self.assertIn('preferences.putUShort("trend", displayConfig.trendSeconds);', self.source)
        self.assertIn('display["trend_seconds"] = displayConfig.trendSeconds;', self.source)

    def test_manual_brightness_and_status_display(self):
        self.assertIn("uint8_t manualBrightness = 70;", self.source)
        self.assertIn('"manualBright"', self.source)
        self.assertIn('doc["manual_brightness"]', self.source)
        self.assertIn('doc.createNestedObject("display")', self.source)
        self.assertIn('display["manual_brightness"] = displayConfig.manualBrightness;', self.source)
        self.assertIn("DynamicJsonDocument doc(3072);", self.source)

    def test_ota_off_is_shown_without_a_telemetry_token(self):
        self.assertIn('!strlen(configuredTelemetryToken()) ? " KB, OTA off" : " KB, OTA on"', self.function("void fillSettings()"))

    def test_status_exposes_additive_performance_diagnostics(self):
        self.assertIn('doc.createNestedObject("performance")', self.source)
        for key in (
            "full_redraws", "partial_redraws", "average_render_ms",
            "max_loop_gap_ms", "min_free_heap", "serial_crc_errors",
        ):
            self.assertIn(f'performance["{key}"]', self.source)
        self.assertIn('performance["last_spectrum_render_ms"] = renderScheduler.lastSpectrumRenderMs;', self.source)
        self.assertIn('performance["max_spectrum_render_ms"] = renderScheduler.maxSpectrumRenderMs;', self.source)

    def test_spectrum_frames_are_measured_on_their_own(self):
        # lastRenderMs sets the pace of movements, so a spectrum frame must not touch it.
        spectrum = self.scheduler_source.split("void recordSpectrum(uint32_t durationMs) {", 1)[1].split("}", 1)[0]
        self.assertIn("lastSpectrumRenderMs = durationMs;", spectrum)
        self.assertIn("maxSpectrumRenderMs = max(maxSpectrumRenderMs, durationMs);", spectrum)
        self.assertNotIn("lastRenderMs", spectrum)
        self.assertNotIn("renderPasses", spectrum)

    def test_unchanged_pc_config_does_not_force_full_redraw(self):
        self.assertIn("bool changed = displayConfig.look != newLook", self.source)
        self.assertIn("saveDisplayConfig(); if (changed) renderScheduler.request();", self.source)

    def test_apply_display_config_uses_configured_protocol_version(self):
        self.assertIn('if (doc["version"].as<int>() != configuredProtocolVersion()) return false;', self.source)

    def test_firmware_version_is_single_source(self):
        self.assertIn('FIRMWARE_VERSION = "5.3.0"', self.source)
        self.assertIn('String("<h1>CYD PC Monitor v") + FIRMWARE_VERSION', self.source)
        self.assertNotIn("CYD PC Monitor v2.4.1", self.source)

    def test_looks_keep_the_theme_ids_of_older_versions(self):
        names = self.function("bool parseTheme(String value, Look &result)", one_line=True)
        for theme, look in (("cyberpunk", "BigType"), ("dark_neon", "Gauges"), ("monochrome", "Levels")):
            self.assertIn(f'if (value == "{theme}") result = Look::{look};', names)
        self.assertIn("(Look)min((int)preferences.getUChar(\"theme\", 0), 2)", self.source)

    def test_cover_is_decoded_once_and_checked(self):
        save = self.function("void saveArtwork(const uint8_t *data, size_t length, const String &id)")
        self.assertIn("if (!cover) return;", save)
        self.assertIn("coverReady = lastJpegResult == JDR_OK && lastJpegBlocks > 0;", save)
        self.assertEqual(self.source.count("TJpgDec.drawJpg("), 1)
        # Finished pixels are told apart from a JPEG by their size alone.
        self.assertIn("memcpy(cover, data, length);", save)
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

    def test_every_setting_row_has_a_matching_change(self):
        rows = self.function("void fillSettings()")
        changes = self.function("bool changeSetting(uint8_t row)")
        for label in (
            '"Look"', '"Home layout"', '"Animations"', '"Reduced motion"', '"Brightness"', '"Follow music"',
            '"CPU alert"', '"GPU alert"', '"GPU temperature"', '"RAM alert"', '"Defaults"',
            '"Scheduled sleep"', '"Sleep start"', '"Sleep end"', '"Connection"', '"Firmware"', '"Free memory"',
        ):
            self.assertIn(label, rows)
        self.assertIn("displayConfig.followMusic = !displayConfig.followMusic", changes)
        self.assertIn("displayConfig.sleepStart = addMinutes", changes)
        self.assertIn("if (changeSetting(action.index)) { saveDisplayConfig(); redrawNow(); }", self.source)

    def test_alerts_are_steady_and_only_for_live_data(self):
        self.assertNotIn("blinkState", self.source)
        for flag in ("cpuAlert", "gpuAlert", "gpuHot", "memoryAlert"):
            self.assertIn(f"ui.{flag} = isLive && ", self.source)

    def test_touch_is_clamped_and_judged_by_the_painted_screen(self):
        self.assertIn("constrain(map(rawY, 300, 3800, 0, 319), 0, 319)", self.source)
        self.assertIn("constrain(map(rawX, 300, 3800, 0, 239), 0, 239)", self.source)
        self.assertIn("touchAction(ui, x, y)", self.function("void checkTouch()"))

    def test_banner_counts_in_every_sleep_path(self):
        self.assertIn("alertBanner.draw(snapshot.alert, pageHasBanner())", self.function("void updateUi()"))
        self.assertIn("scheduledSleepActive() && !alertBanner.wakes(", self.function("bool sleepDue()"))
        self.assertEqual(self.source.count("scheduledSleepActive()"), 2)
        self.assertEqual(self.source.count("sleepDue()"), 4)

    def test_device_prompts_point_to_primary_client(self):
        self.assertNotIn("send_stats.exe", self.source)
        self.assertNotIn("pc_app", self.source)

    def test_waiting_offline_and_freeze_states(self):
        self.assertIn("ui.link = lastStatMillis == 0 ? Link::Waiting : isStale ? Link::Offline : Link::Live;", self.source)
        self.assertIn("!stale() ? (millis() - media.receivedAt) : configuredStaleAfterMs()", self.source)
        self.assertIn("if (now - lastTick >= 1000) { lastTick = now; renderScheduler.request(); }", self.function("void loop()"))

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

    def test_lyrics_are_optional_and_never_reject_a_packet(self):
        self.assertNotIn("lyrics", self.function("bool validTelemetry(JsonDocument &doc)"))
        self.assertNotIn("accent", self.function("bool validTelemetry(JsonDocument &doc)"))
        parser = self.function("void applyLyrics(JsonVariantConst incoming)")
        self.assertIn("if (!incoming.is<JsonArrayConst>()) { lyricsState = LYRICS_OFF; return; }", parser)
        self.assertIn('validNumber(line["t"], -10, 604800, false)', parser)
        self.assertIn("lyricsState = lyrics.count() ? LYRICS_READY : LYRICS_NONE;", parser)
        self.assertNotIn("String", parser)
        self.assertIn('applyLyrics(incomingMedia["lyrics"]);', self.source)
        self.assertIn("LyricsState lyricsState = LYRICS_OFF;", self.source)

    def test_lyric_pictures_are_ordered_with_every_answer(self):
        reply = self.function("String telemetryReply(const String &start)")
        # The look may have changed since the last packet.
        self.assertLess(reply.index("matchPictures();"), reply.index("lyricPictures.want(lyrics, lyrics.select(liveMediaPosition()).current);"))
        self.assertIn("lyricPictures.order(order, sizeof(order))", reply)
        self.assertIn('line["id"] | (uint32_t)0', self.function("void applyLyrics(JsonVariantConst incoming)"))
        self.assertIn('media.romaji = incomingMedia["romaji"] | true;', self.source)
        # Old sizes never reach the screen.
        update = self.function("void updateUi()")
        self.assertLess(update.index("matchPictures();"), update.index("lyricPictures.find("))
        self.assertEqual(update.count("lyricPictures.find("), 3)
        self.assertIn("ui.romaji = media.romaji;", update)

    def test_lyric_pictures_need_the_token_on_both_routes(self):
        frame = self.function("void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length)")
        self.assertIn("SERIAL_LYRIC = 14", self.source)
        self.assertLess(frame.index("if (!serialAuthenticated)"), frame.index("if (type == SERIAL_LYRIC)"))
        self.assertIn('sendSerialNack(sequence, "invalid lyric")', frame)
        self.assertIn('server.on("/api/v2/media/lyric", HTTP_POST, handleLyric, handleLyricRaw);', self.source)
        self.assertIn("lyricUpload.take(server.raw(), hasBearerToken(configuredTelemetryToken()), RAW_START, RAW_WRITE);", self.function("void handleLyricRaw()"))
        handler = self.function("void handleLyric()")
        self.assertIn("authorized && lyricUpload.data() && receiveLyric(", handler)
        self.assertIn("lyricUpload.clear();", handler)
        self.assertIn("renderScheduler.request();", self.function("bool receiveLyric(const uint8_t *data, size_t length)"))

    def test_lyrics_are_applied_only_after_validation(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        validated = apply.index("if (!validTelemetry(doc)) return false;")
        for change in ("trackChangedAt = millis();", "media.accent = ", "playback.receive(", "applyLyrics("):
            self.assertEqual(apply.count(change), 1)
            self.assertLess(validated, apply.index(change))
        self.assertEqual(self.source.count("applyLyrics("), 2)

    def test_lyrics_messages_do_not_mislead(self):
        message = self.function("const char *lyricsMessage()")
        waiting = message.index('if (lastStatMillis == 0) return "Waiting for the PC";')
        off = message.index('if (lyricsState == LYRICS_OFF) return "Enable lyrics in Sources";')
        searching = message.index('millis() - trackChangedAt < LYRICS_SEARCH_MS ? "" : "No synced lyrics"')
        self.assertLess(waiting, off)
        self.assertLess(off, searching)
        self.assertIn("LYRICS_SEARCH_MS = 9000;", self.source)
        self.assertIn("bool trackChanged = media.title != nextTitle || media.artist != nextArtist;", self.source)
        self.assertIn("if (trackChanged) trackChangedAt = millis();", self.source)

    def test_search_time_restarts_when_the_lyrics_go_away(self):
        # A restarted app sends an empty list for the same track until its lookup answers.
        parser = self.function("void applyLyrics(JsonVariantConst incoming)")
        remembered = parser.index("const LyricsState before = lyricsState;")
        # Only the change counts: repeated empty lists must not put off the large cover.
        restarted = parser.index("if (lyricsState == LYRICS_NONE && before != LYRICS_NONE) trackChangedAt = millis();")
        self.assertLess(remembered, parser.index("lyricsState = LYRICS_OFF;"))
        self.assertLess(parser.index("lyricsState = lyrics.count() ? LYRICS_READY : LYRICS_NONE;"), restarted)
        self.assertEqual(self.source.count("trackChangedAt = millis();"), 2)

    def test_playback_clock_restarts_on_track_change_and_after_stale(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        receive = 'playback.receive(jsonFloat(incomingMedia["position_s"]), media.playing, trackChanged || wasStale, media.receivedAt);'
        self.assertIn(receive, apply)
        self.assertLess(apply.index("bool wasStale = stale();"), apply.index(receive))
        self.assertLess(apply.index("bool trackChanged = "), apply.index("media.title = nextTitle;"))
        self.assertLess(apply.index(receive), apply.index("lastStatMillis = millis();"))

    def test_lyrics_switch_between_packets(self):
        # A spectrum step repaints only the bottom, so it must not mark a new line as shown.
        paint = self.function("void paintScreen(int top)")
        self.assertLess(paint.index("if (top) {"), paint.index("shownLyric = "))
        self.assertIn(
            "if (lyricsViewActive() && lyrics.select(liveMediaPosition()).current != shownLyric) renderScheduler.request();",
            self.function("void loop()"),
        )

    def test_lyrics_view_choice_is_kept_on_the_device_only(self):
        self.assertIn('lyricsView = preferences.getBool("lyricsView", false);', self.source)
        setter = self.function("void setLyricsView(bool enabled)")
        self.assertLess(setter.index("if (lyricsView == enabled) return;"), setter.index("putBool"))
        self.assertIn('preferences.begin("cyd-display", false); preferences.putBool("lyricsView", lyricsView);', setter)
        self.assertNotIn("lyricsView", self.function("bool applyDisplayConfig(JsonDocument &doc)"))
        self.assertNotIn("lyricsView", self.function("void saveDisplayConfig()"))
        self.assertNotIn("lyricsView", self.function("void populateStatus(JsonDocument &doc)"))

    def test_cover_accent_reaches_the_screen(self):
        self.assertIn('media.accent = incomingMedia["accent"] | (uint16_t)0;', self.source)
        self.assertIn("ui.accent = media.accent;", self.source)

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

    def test_spectrum_has_its_own_pace_and_yields_to_serial(self):
        self.assertIn("if (isLive && !displayConfig.reducedMotion)", self.function("void updateUi()"))
        loop = self.function("void loop()")
        self.assertIn("const uint32_t spectrumPace = max((uint32_t)Motion::kFrameMs, renderScheduler.lastSpectrumRenderMs * 3 / 2);", loop)
        # Without bars there is nothing to repaint. A full paint removes them and brings them back.
        step = loop.split(
            "if (lyricsViewActive() && !backlightOff && !inMotion && !displayConfig.reducedMotion && millis() - lastSpectrumStep >= spectrumPace && ui.bars) {", 1)[1]
        self.assertIn("paintScreen(spectrumTop(ui)); handleSerial();", step)
        self.assertNotIn("lastDisplayUpdate", step)
        self.assertIn("now - lastDisplayUpdate >= pace", loop)

    def test_stage_changes_between_packets(self):
        # A break ends one second before a line, so no new line announces it.
        self.assertIn("if (lyricsViewActive() && currentStage().stage != ui.stage) renderScheduler.request();", self.function("void loop()"))
        collect = self.function("void updateUi()")
        self.assertIn("ui.bars = mediaOverUsb && !displayConfig.reducedMotion;", collect)
        stage = self.function("StageView currentStage()")
        self.assertIn("lyrics.breakAt(liveMediaPosition())", stage)
        self.assertIn("millis() - trackChangedAt < LYRICS_SEARCH_MS", stage)

    def test_partial_paint_never_leaves_an_old_stage(self):
        # The loop picks the rows before the screen is collected, so they may belong to the stage before.
        paint = self.function("void paintScreen(int top)")
        remembered = paint.index("const Stage before = ui.stage;")
        collected = paint.index("updateUi();")
        widened = paint.index("if (ui.stage != before) top = 0;")
        self.assertLess(remembered, collected)
        self.assertLess(collected, widened)
        self.assertLess(widened, paint.index("painter.paint("))
        self.assertLess(widened, paint.index("if (top)"))

    def test_stage_is_collected_only_for_the_lyrics_view(self):
        collect = self.function("void updateUi()")
        guarded = collect.split("if (lyricsViewActive()) {", 1)[1].split("}", 1)[0]
        for field in ("ui.stage = ", "ui.dots = "):
            self.assertIn(field, guarded)
            self.assertEqual(self.source.count(field), 1)

    def test_status_lists_music_capabilities(self):
        status = self.function("void populateStatus(JsonDocument &doc)")
        for capability in ("media_lyrics", "media_accent", "audio_spectrum"):
            self.assertIn(f'capabilities.add("{capability}");', status)

    def test_music_opens_and_leaves_media(self):
        self.assertIn('media.follows = incomingMedia["follow"] | false;', self.source)
        follow = self.function("void followMusic()")
        self.assertIn("if (otaInProgress) return;", follow)
        self.assertIn("musicFollow.update(millis(), !stale(), media.playing && media.follows, currentPage, displayConfig.followMusic)", follow)
        self.assertEqual(self.source.count("musicFollow.update("), 1)
        loop = self.function("void loop()")
        self.assertLess(loop.index("if (otaInProgress) return;"), loop.index("followMusic();"))
        self.assertLess(loop.index("followMusic();"), loop.index("checkTouch();"))
        # After each packet too, so waking paints the right page at once.
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        self.assertLess(apply.index("lastStatMillis = millis();"), apply.index("followMusic();"))
        self.assertLess(apply.index("followMusic();"), apply.index("setBacklight(true)"))
        # Only tabs count as a choice of page.
        self.assertIn("case TouchKind::Page: musicFollow.tabTapped(); setPage(action.index); break;", self.function("void checkTouch()"))
        self.assertEqual(self.source.count("musicFollow.tabTapped()"), 1)
        # In the dark the page changes without painting, and the light stays off.
        opening = self.function("void openPage(uint8_t page)")
        self.assertIn("if (backlightOff) currentPage = page;", opening)
        self.assertNotIn("setBacklight", opening)

    def test_follow_music_setting_is_optional(self):
        self.assertIn('doc["follow_music"] | displayConfig.followMusic', self.function("bool applyDisplayConfig(JsonDocument &doc)"))
        self.assertIn('display["follow_music"] = displayConfig.followMusic;', self.function("void populateStatus(JsonDocument &doc)"))
        self.assertIn('preferences.getBool("follow", true)', self.source)


if __name__ == "__main__":
    unittest.main()
