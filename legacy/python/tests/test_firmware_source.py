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

    def test_smooth_fonts_do_not_fill_rectangular_backgrounds(self):
        self.assertIn("tft.setTextColor(color, localBackground, false);", self.source)
        self.assertNotIn("tft.setTextColor(color, theme().background, true);", self.source)

    def test_page_changes_are_immediate_and_force_destination_redraw(self):
        self.assertNotIn("animateTransition", self.source)
        self.assertNotIn("tft.readRect(", self.source)
        self.assertIn("renderFrame(RENDER_FULL); lastDisplayUpdate = millis();", self.source)
        self.assertNotIn("displayNeedsUpdate = currentPage == 0", self.source)

    def test_normal_updates_use_dirty_regions_without_full_screen_clear(self):
        self.assertNotIn("displayNeedsUpdate", self.source)
        self.assertNotIn("dynamicHomeUpdate", self.source)
        self.assertIn("void drawHeaderDynamic()", self.source)
        self.assertIn("drawHeaderContent(currentHeaderTitle());", self.source)
        self.assertIn("drawText(title, 8, 7, 124, FONT_BODY, colors.primary, TL_DATUM, colors.panel);", self.source)
        self.assertIn("void drawMediaProgress()", self.source)
        self.assertIn("renderScheduler.request(RENDER_MEDIA_PROGRESS)", self.source)
        self.assertEqual(self.source.count("tft.fillScreen("), 1)
        self.assertNotIn("drawInitScreen", self.source)

    def test_render_scheduler_header_defines_dirty_flags_and_metrics(self):
        for symbol in (
            "enum RenderDirty",
            "RENDER_NONE",
            "RENDER_HEADER",
            "RENDER_HOME",
            "RENDER_HOME_METRICS",
            "RENDER_PLUGIN",
            "RENDER_MEDIA_DETAILS",
            "RENDER_MEDIA_ARTWORK",
            "RENDER_MEDIA_PROGRESS",
            "RENDER_SETTINGS",
            "RENDER_MEDIA_LYRICS = 1 << 8",
            "RENDER_MEDIA_FRAME = 1 << 9",
            "RENDER_MEDIA_SPECTRUM = 1 << 10",
            "RENDER_FULL",
            "class RenderScheduler",
            "void request(uint16_t regions)",
            "uint16_t take()",
            "void record(uint32_t durationMs, bool full)",
            "void observeLoop(uint32_t now, uint32_t freeHeap)",
            "uint32_t averageRenderMs()",
        ):
            self.assertIn(symbol, self.scheduler_source)

    def test_vram_cards_and_cpu_gpu_temperatures(self):
        self.assertIn("String formatMemoryGb(uint64_t bytes)", self.source)
        self.assertIn('drawText("VRAM", x + 7, y1 + 4, 42, FONT_SMALL', self.source)
        self.assertIn('drawText("VRAM", 15, 117, 50, FONT_SMALL', self.source)
        self.assertIn("vramValueLabel()", self.source)
        self.assertIn("vramPercent()", self.source)
        self.assertIn("vramRightLabel()", self.source)
        self.assertIn("tempRightLabel(displayed.cpuTemp)", self.source)
        self.assertIn("tempRightLabel(displayed.gpuTemp)", self.source)
        self.assertIn("displayed.cpuTemp = approach(", self.source)

    def test_plugins_replaces_trends_in_the_four_tab_navigation(self):
        nav = self.function("void drawTabs()")
        self.assertIn('{"HOME", "PLUGINS", "MEDIA", "SETTINGS"}', nav)
        self.assertIn("i < 4", nav)
        self.assertIn('if (currentPage == 1) return "PLUGINS";', self.function("String currentHeaderTitle()"))
        self.assertIn("else if (currentPage == 1) drawPlugins();", self.function("void redrawFull()"))
        self.assertIn("drawNav();", self.function("void drawPlugins()"))
        self.assertIn("if (currentPage == 1) return;", self.function("void checkTouch()"))
        for token in ("HISTORY_SIZE", "trendGroup", '"TREND WINDOW"', "drawTrends", "extended_trends"):
            self.assertNotIn(token, self.source)

    def test_plugins_partial_render_uses_the_last_drawn_page(self):
        content = self.function("void drawPluginContent(bool full)")
        self.assertIn("page.changesFrom(drawnPluginPage)", content)
        self.assertIn("if (full || (change.rows & (1u << i))) drawPluginRow", content)
        self.assertIn("drawnPluginPage = page;", content)
        frame = self.function("void renderFrame(uint16_t dirty)")
        self.assertIn("currentPage == 1 && (dirty & RENDER_PLUGIN)) drawPluginContent(false);", frame)

    def test_plugin_session_and_sync_follow_accepted_telemetry(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        self.assertLess(apply.index("if (!validTelemetry(doc)) return false;"), apply.index("plugins.startSession();"))
        self.assertIn("!pluginSessionValid || wasStale || pluginTelemetryOverUsb != fromUsb || (!fromUsb && lastSender != senderLabel)", apply)
        self.assertIn("if (stale()) invalidatePluginSession();", self.function("void loop()"))
        self.assertIn("plugins.markStale();", self.function("void invalidatePluginSession()"))
        self.assertIn("pluginSessionValid && !stale() && matchingSender", self.function("bool receivePlugin(const char *body, size_t length, bool matchingSender)"))
        wifi = self.function("void handleTelemetry()")
        self.assertIn('plugins.syncNeeded() ? ",\\"plugin_sync\\":true}"', wifi)
        usb = self.function("void processSerialFrame(uint8_t type, uint16_t sequence, uint8_t *payload, size_t length)")
        self.assertIn('else if (plugins.syncNeeded()) sendSerialText(SERIAL_ACK, sequence, "{\\"ok\\":true,\\"plugin_sync\\":true}");', usb)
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

    def test_manual_brightness_dynamic_play_pause_ota_off_and_status_display(self):
        self.assertIn("uint8_t manualBrightness = 70;", self.source)
        self.assertIn('"manualBright"', self.source)
        self.assertIn('doc["manual_brightness"]', self.source)
        self.assertIn('"MANUAL " + String(displayConfig.manualBrightness) + "%"', self.source)
        self.assertIn('media.playing ? "PAUSE" : "PLAY"', self.source)
        self.assertIn("{ drawMediaDetails(); drawMediaControls(); }", self.source)
        self.assertIn('" KB // OTA OFF" : " KB // OTA READY"', self.source)
        self.assertIn('doc.createNestedObject("display")', self.source)
        self.assertIn('display["manual_brightness"] = displayConfig.manualBrightness;', self.source)
        self.assertIn("DynamicJsonDocument doc(3072);", self.source)

    def test_ota_off_is_shown_without_a_telemetry_token(self):
        heap_text = self.source.split("String heapText()", 1)[1].split("\n", 1)[0]
        self.assertIn("!strlen(configuredTelemetryToken())", heap_text)

    def test_status_exposes_additive_performance_diagnostics(self):
        self.assertIn('doc.createNestedObject("performance")', self.source)
        for key in (
            "full_redraws", "partial_redraws", "average_render_ms",
            "max_loop_gap_ms", "min_free_heap", "serial_crc_errors",
        ):
            self.assertIn(f'performance["{key}"]', self.source)

    def test_unchanged_pc_config_does_not_force_full_redraw(self):
        self.assertIn("bool changed = displayConfig.theme != newTheme", self.source)
        self.assertIn("saveDisplayConfig(); if (changed) renderScheduler.request(RENDER_FULL);", self.source)

    def test_apply_display_config_uses_configured_protocol_version(self):
        self.assertIn('if (doc["version"].as<int>() != configuredProtocolVersion()) return false;', self.source)

    def test_firmware_version_is_single_source(self):
        self.assertIn('FIRMWARE_VERSION = "5.0.0"', self.source)
        self.assertIn('String("<h1>CYD PC Monitor v") + FIRMWARE_VERSION', self.source)
        self.assertNotIn("CYD PC Monitor v2.4.1", self.source)

    def test_transparent_dynamic_text_regions_are_cleared(self):
        self.assertIn("tft.fillRect(0, 0, 320, 27, colors.panel);", self.source)
        self.assertIn("tft.fillRect(0, 28, 320, 176, colors.background);", self.source)
        self.assertIn("tft.fillRect(133, 117, 172, 24, colors.panel);", self.source)

    def test_jpeg_rendering_has_byte_swap_diagnostics_and_fallback(self):
        self.assertIn("TJpgDec.setSwapBytes(true);", self.source)
        self.assertIn('doc["cached_artwork_id"]', self.source)
        self.assertIn("lastJpegResult == JDR_OK && lastJpegBlocks > 0", self.source)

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

    def test_settings_expose_display_alert_and_device_sections_and_partial_redraw(self):
        for label in (
            '"DISPLAY"', '"ALERTS"', '"DEVICE"', '"REDUCED MOTION"',
            '"CPU ALERT"', '"GPU TEMP ALERT"', '"SLEEP START"',
            '"MEMORY / UPDATE"', '"ALERT STYLE"', '"STEADY + TAG"',
            '"ON (WAIT TIME)"',
        ):
            self.assertIn(label, self.source)
        self.assertIn("void drawSettingsContent()", self.source)
        self.assertIn("else if (currentPage == 3 && (dirty & RENDER_SETTINGS)) drawSettingsContent();", self.source)
        self.assertIn("if (wasStale || prevUsb != mediaOverUsb) renderScheduler.request(RENDER_HEADER | RENDER_SETTINGS);", self.source)
        self.assertIn("settingsSection = constrain(x / 106, 0, 2)", self.source)
        self.assertIn("displayConfig.sleepStart = addMinutes", self.source)

    def test_media_home_uses_native_artwork_size(self):
        self.assertIn("drawArtwork(8, 34, 112)", self.source)
        self.assertIn('drawCompactBay(8, 152, 71, 48, "CPU"', self.source)
        self.assertIn('String memRight = stats.memoryTotal > 0 ? ("/" + formatMemoryGb(stats.memoryTotal)) : "";', self.source)

    def test_precision_instrument_palettes_and_steady_alerts(self):
        for hex_val in (
            "0x0862", "0x373F", "0xFB2F",
            "0x0841", "0x3FB2", "0xFB0E",
            "0xF7BD", "0xE73B", "0x1082",
        ):
            self.assertIn(hex_val, self.source)
        self.assertNotIn("blinkState", self.source)
        self.assertNotIn("lastBlinkMillis", self.source)
        self.assertIn('"! CPU ALERT"', self.source)
        self.assertIn('"! GPU ALERT"', self.source)
        self.assertIn('"! MEM ALERT"', self.source)
        self.assertIn("bool gpuTempAlertActive()", self.source)
        self.assertIn("void drawTempLabel(", self.source)

    def test_clamped_touch_bounds_and_header_guard(self):
        self.assertIn("constrain(map(rawY, 300, 3800, 0, 319), 0, 319)", self.source)
        self.assertIn("constrain(map(rawX, 300, 3800, 0, 239), 0, 239)", self.source)
        self.assertIn("if (y < 28) return;", self.source)
        self.assertIn("if (y >= 204) { if (!alertBanner.tap()) setPage(constrain(x / 80, 0, 3)); return; }", self.source)

    def test_banner_shares_every_tab_and_sleep_path(self):
        self.assertEqual(self.source.count("drawTabs();"), 1)
        self.assertIn("else drawTabs();", self.function("void drawNav()"))
        self.assertIn("if (dirty & RENDER_NAV) drawNav();", self.function("void renderFrame(uint16_t dirty)"))
        self.assertIn("scheduledSleepActive() && !alertBanner.wakes(", self.function("bool sleepDue()"))
        self.assertEqual(self.source.count("scheduledSleepActive()"), 2)
        self.assertEqual(self.source.count("sleepDue()"), 4)

    def test_device_prompts_point_to_primary_client(self):
        self.assertIn('"Launch CydStats.exe on PC"', self.source)
        self.assertIn('"Enable in Sources"', self.source)
        self.assertNotIn("send_stats.exe", self.source)
        self.assertNotIn("pc_app", self.source)

    def test_boot_wait_offline_stale_and_freeze_states(self):
        for token in (
            '"BOOT WAIT"', '"WAITING FOR TELEMETRY"', '"Link Ready"',
            '"! OFFLINE"', '"! TELEMETRY STALE ("',
            '"Check CYD Stats or USB/Wi-Fi link"', '"LAST CPU"', '"LAST SENDER"',
            '"WEATHER // OFF"', '"MEDIA // IDLE"', '"NO ART"', '"No active track"',
        ):
            self.assertIn(token, self.source)
        self.assertIn("if (lastStatMillis == 0 || stale()) return;", self.source)
        self.assertIn("if (!isStale && media.playing &&", self.function("void loop()"))
        self.assertIn("!stale() ? (millis() - media.receivedAt) : configuredStaleAfterMs()", self.source)
        self.assertIn("if (isStale != lastRenderedStale)", self.source)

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

    def function(self, signature):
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

    def test_lyrics_are_applied_only_after_validation(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        validated = apply.index("if (!validTelemetry(doc)) return false;")
        for change in ("trackChangedAt = millis();", "media.accent = ", "playback.receive(", "applyLyrics("):
            self.assertEqual(apply.count(change), 1)
            self.assertLess(validated, apply.index(change))
        self.assertEqual(self.source.count("applyLyrics("), 2)

    def test_render_frame_handles_the_lyrics_regions(self):
        frame = self.function("void renderFrame(uint16_t dirty)")
        view = frame.split("else if (lyricsViewActive()) {", 1)[1].split("} else if (currentPage == 2) {", 1)[0]
        for action in (
            "if (dirty & RENDER_MEDIA_ARTWORK) drawArtwork(8, 32, 56);",
            "else if (dirty & RENDER_MEDIA_FRAME) drawArtworkFrame(8, 32, 56);",
            "if (dirty & RENDER_MEDIA_DETAILS) drawLyricsTrack();",
            "if (dirty & RENDER_MEDIA_LYRICS) drawLyricRows();",
            "if (dirty & RENDER_MEDIA_SPECTRUM) recolorSpectrum();",
        ):
            self.assertIn(action, view)

    def test_lyrics_messages_do_not_mislead(self):
        message = self.function("const char *lyricsMessage()")
        waiting = message.index('if (lastStatMillis == 0) return "Waiting for telemetry";')
        off = message.index('if (lyricsState == LYRICS_OFF) return "Enable lyrics in Sources";')
        searching = message.index('millis() - trackChangedAt < LYRICS_SEARCH_MS ? "" : "No synced lyrics"')
        self.assertLess(waiting, off)
        self.assertLess(off, searching)
        self.assertIn("LYRICS_SEARCH_MS = 9000;", self.source)
        self.assertIn("bool trackChanged = media.title != nextTitle || media.artist != nextArtist;", self.source)
        self.assertIn("if (trackChanged) trackChangedAt = millis();", self.source)

    def test_playback_clock_restarts_on_track_change_and_after_stale(self):
        apply = self.function("bool applyTelemetry(JsonDocument &doc, const String &senderLabel, bool fromUsb)")
        receive = 'playback.receive(jsonFloat(incomingMedia["position_s"]), media.playing, trackChanged || wasStale, media.receivedAt);'
        self.assertIn(receive, apply)
        self.assertLess(apply.index("bool wasStale = stale();"), apply.index(receive))
        self.assertLess(apply.index("bool trackChanged = "), apply.index("media.title = nextTitle;"))
        self.assertLess(apply.index(receive), apply.index("lastStatMillis = millis();"))

    def test_text_fitting_does_not_measure_once_per_character(self):
        fit = self.function("String fitText(String value, int width, FontRole role)")
        self.assertIn("fitPrefix(value.c_str(), value.length(), width,", fit)
        self.assertNotIn("while", fit)

    def test_lyrics_view_geometry_and_messages(self):
        view = self.function("void drawLyricsView()")
        self.assertIn("drawArtwork(8, 32, 56);", view)
        self.assertIn("memset(drawnLyricKeys, 0, sizeof(drawnLyricKeys));", view)
        self.assertIn("memset(drawnSpectrum, 0, sizeof(drawnSpectrum));", view)
        self.assertNotIn("drawMediaControls", view)
        track = self.function("void drawLyricsTrack()")
        self.assertIn("tft.fillRect(71, 31, 241, 42, colors.background);", track)
        self.assertIn("72, 32, 240, FONT_VALUE, colors.text", track)
        self.assertIn("72, 56, 240, FONT_BODY, colors.muted", track)
        progress = self.function("void drawLyricsProgress()")
        self.assertIn("drawBar(72, 80, 160, 5,", progress)
        self.assertIn("311, 76, 75, FONT_SMALL, colors.muted, TR_DATUM", progress)
        rows = self.function("void drawLyricRows()")
        self.assertIn("rowTop[] = {91, 111, 161}, rowHeight[] = {18, 50, 18};", rows)
        self.assertIn("tft.fillRect(7, rowTop[i], 305, rowHeight[i], colors.background);", rows)
        self.assertLess(rows.index("continue;"), rows.index("tft.fillRect("))
        current = self.function("void drawCurrentLyric(const char *text, uint16_t color)")
        for row in ("8, 112, 304, FONT_VALUE", "8, 124, 304, FONT_VALUE", "8, 136, 304, FONT_VALUE"):
            self.assertIn(row, current)
        self.assertIn("wrapLine(text, 304,", current)
        self.assertIn('lyricsView ? "MEDIA // LYRICS" : "MEDIA // CONTROL"', self.source)

    def test_lyrics_switch_between_packets_and_repaint_only_on_change(self):
        rows = self.function("LyricRows lyricRows()")
        self.assertIn("lyrics.select(liveMediaPosition())", rows)
        self.assertIn(
            "if (lyricsViewActive() && !backlightOff && lyricRowsChanged()) renderScheduler.request(RENDER_MEDIA_LYRICS);",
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

    def test_lyrics_view_touches_never_send_media_commands(self):
        touch = self.function("void checkTouch()")
        toggle = "if (currentPage == 2 && (lyricsView || y < 150)) { setLyricsView(!lyricsView); redrawNow(); return; }"
        self.assertIn(toggle, touch)
        self.assertLess(touch.index("if (y >= 204)"), touch.index(toggle))
        self.assertLess(touch.index(toggle), touch.index("requestMediaControl(action)"))

    def test_cover_accent_is_validated_and_limited_to_media(self):
        accent = self.function("uint16_t mediaAccent(uint16_t fallback)")
        self.assertIn("media.accent && !isMonochrome() ? media.accent : fallback", accent)
        self.assertIn('media.accent = incomingMedia["accent"] | (uint16_t)0;', self.source)
        for signature in (
            "void drawArtworkFrame(int x, int y, int size)",
            "void drawMediaProgressCard(int barY, int barH)",
            "void drawMediaControls()",
            "void drawLyricsProgress()",
            "LyricRows lyricRows()",
            "void drawSpectrum()",
        ):
            self.assertIn("mediaAccent(", self.function(signature))
        for signature in (
            "void drawMediaSummaryBay(int y)", "void drawTabs()", "void drawAlertBanner(const PluginAlert &alert)", "void drawHeaderContent(const String &title)",
            "void drawHomeMediaMetrics()", "void drawWeatherBay(int y)",
        ):
            self.assertNotIn("mediaAccent(", self.function(signature))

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

    def test_spectrum_draws_only_changed_parts_and_yields_to_serial(self):
        draw = self.function("void drawSpectrum()")
        self.assertIn("stale() || displayConfig.reducedMotion", draw)
        self.assertIn("if (height == drawn) continue;", draw)
        self.assertEqual(self.source.count("int spectrumX(int bar) { return 17 + bar * 9; }"), 1)
        loop = self.function("void loop()")
        step = loop.split("if (millis() - lastSpectrumStep >= 50) {", 1)[1]
        self.assertIn("if (lyricsViewActive() && !backlightOff) { drawSpectrum(); handleSerial(); }", step)
        self.assertNotIn("lastDisplayUpdate", step)
        self.assertIn("now - lastDisplayUpdate >= 80", loop)

    def test_status_lists_music_capabilities(self):
        status = self.function("void populateStatus(JsonDocument &doc)")
        for capability in ("media_lyrics", "media_accent", "audio_spectrum"):
            self.assertIn(f'capabilities.add("{capability}");', status)


if __name__ == "__main__":
    unittest.main()
