import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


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

    def test_mdns_is_registered_when_server_starts(self):
        self.assertIn("if (MDNS.begin(DEVICE_HOSTNAME))", self.source)
        self.assertIn('MDNS.addService("http", "tcp", 80)', self.source)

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
        self.assertIn("drawText(currentHeaderTitle(), 7, 5, 150", self.source)
        self.assertIn("void drawTrendsContent()", self.source)
        self.assertIn("void drawMediaProgress()", self.source)
        self.assertIn("renderScheduler.request(RENDER_TRENDS)", self.source)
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
            "RENDER_TRENDS",
            "RENDER_MEDIA_DETAILS",
            "RENDER_MEDIA_ARTWORK",
            "RENDER_MEDIA_PROGRESS",
            "RENDER_SETTINGS",
            "RENDER_FULL",
            "class RenderScheduler",
            "void request(uint16_t regions)",
            "uint16_t take()",
            "void record(uint32_t durationMs, bool full)",
            "void observeLoop(uint32_t now, uint32_t freeHeap)",
            "uint32_t averageRenderMs()",
        ):
            self.assertIn(symbol, self.scheduler_source)

    def test_vram_cards_cpu_gpu_temp_and_dual_temp_trends(self):
        self.assertIn("String formatMemoryGb(uint64_t bytes)", self.source)
        self.assertIn('drawMetricCard(163, 33, 75, 52, "VRAM", vramValueLabel(), vramPercent()', self.source)
        self.assertIn("tempRightLabel(displayed.cpuTemp)", self.source)
        self.assertIn("tempRightLabel(displayed.gpuTemp)", self.source)
        self.assertIn("displayed.cpuTemp = approach(", self.source)
        self.assertIn("cpuTempHistory[HISTORY_SIZE]", self.source)
        self.assertIn("cpuTempHistory[historyHead] = stats.cpuTemp;", self.source)
        self.assertIn("void drawDualTempGraph(int y)", self.source)
        self.assertIn("drawDualTempGraph(120);", self.source)

    def test_manual_brightness_dynamic_play_pause_ota_off_and_status_display(self):
        self.assertIn("uint8_t manualBrightness = 70;", self.source)
        self.assertIn('"manualBright"', self.source)
        self.assertIn('doc["manual_brightness"]', self.source)
        self.assertIn('doc["trend_seconds"]', self.source)
        self.assertIn('"MANUAL " + String(displayConfig.manualBrightness) + "%"', self.source)
        self.assertIn('media.playing ? "PAUSE" : "PLAY"', self.source)
        self.assertIn("{ drawMediaDetails(); drawMediaControls(); }", self.source)
        self.assertIn('" KB // OTA OFF" : " KB // OTA READY"', self.source)
        self.assertIn('doc.createNestedObject("display")', self.source)
        self.assertIn('display["manual_brightness"] = displayConfig.manualBrightness;', self.source)
        self.assertIn('display["trend_seconds"] = displayConfig.trendSeconds;', self.source)
        self.assertIn("DynamicJsonDocument doc(3072);", self.source)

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
        self.assertIn('FIRMWARE_VERSION = "3.0.0"', self.source)
        self.assertIn('String("<h1>CYD PC Monitor v") + FIRMWARE_VERSION', self.source)
        self.assertNotIn("CYD PC Monitor v2.4.1", self.source)

    def test_transparent_dynamic_text_regions_are_cleared(self):
        self.assertIn("tft.fillRect(0, 161, 320, 54, colors.background);", self.source)
        self.assertIn("tft.fillRect(121, 32, 194, 114, colors.background);", self.source)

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

    def test_ota_and_ir_require_auth_and_ota_pauses_loop_work(self):
        self.assertIn("ArduinoOTA.setPassword(otaSecret);", self.source)
        self.assertIn('ElegantOTA.begin(&server, "admin", otaSecret);', self.source)
        self.assertIn("ArduinoOTA.onError(", self.source)
        self.assertIn("ElegantOTA.onStart(", self.source)
        self.assertIn("ElegantOTA.onEnd(", self.source)
        self.assertIn("if (otaInProgress) return;", self.source)
        self.assertIn("if (!hasBearerToken(configuredMediaControlToken()))", self.source)

    def test_settings_expose_display_alert_and_device_sections(self):
        for label in (
            '"DISPLAY"', '"ALERTS"', '"DEVICE"', '"REDUCED MOTION"',
            '"CPU ALERT"', '"GPU TEMP ALERT"', '"SLEEP START"',
            '"MEMORY / UPDATE"',
        ):
            self.assertIn(label, self.source)
        self.assertIn("settingsSection = constrain(x / 106, 0, 2)", self.source)
        self.assertIn("displayConfig.sleepStart = addMinutes", self.source)

    def test_media_home_uses_native_artwork_size(self):
        self.assertIn("drawArtwork(6, 34, 112)", self.source)
        self.assertIn('drawMetricCard(5, 150, 75, 58, "CPU"', self.source)


if __name__ == "__main__":
    unittest.main()
