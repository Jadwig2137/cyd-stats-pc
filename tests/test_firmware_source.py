import unittest
from pathlib import Path


class FirmwareSourceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source = (
            Path(__file__).resolve().parents[1] / "src" / "main.ino"
        ).read_text(encoding="utf-8")

    def test_http_server_state_cannot_skip_late_wifi_startup(self):
        self.assertIn("bool serverStarted = false;", self.source)
        self.assertNotIn(
            "static bool serverStarted = WiFi.status() == WL_CONNECTED;",
            self.source,
        )
        self.assertIn("if (serverStarted) return;", self.source)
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
        self.assertEqual(self.source.count("tft.fillScreen("), 2)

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

    def test_artwork_upload_is_binary_safe(self):
        self.assertIn("HTTPRaw &raw = server.raw();", self.source)
        self.assertIn("handleArtwork, handleArtworkRaw", self.source)
        self.assertIn("memcpy(incomingArtworkData + incomingArtworkLength, raw.buf", self.source)

    def test_usb_transport_is_framed_and_wifi_independent(self):
        self.assertIn("static const uint32_t SERIAL_BAUD = 921600", self.source)
        self.assertIn("void handleSerial()", self.source)
        self.assertIn("serialCrc32", self.source)
        self.assertIn("Serial.setRxBufferSize(SERIAL_MAX_PAYLOAD + 64)", self.source)
        self.assertIn("millis() - serialReceiver.lastByteAt > 1000", self.source)
        self.assertIn('WiFi.mode(WIFI_OFF)', self.source)
        self.assertIn('applyTelemetry(doc, "USB", true)', self.source)
        self.assertNotIn('if (WiFi.status() != WL_CONNECTED) { if (now - lastInitScreenUpdate', self.source)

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
