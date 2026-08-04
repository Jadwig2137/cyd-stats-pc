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
        self.assertIn("redraw(); lastDisplayUpdate = millis();", self.source)
        self.assertNotIn("displayNeedsUpdate = currentPage == 0", self.source)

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
