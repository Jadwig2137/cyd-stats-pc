import copy
import json
import tempfile
import unittest
from pathlib import Path

import config_manager


def valid_settings():
    settings = config_manager.default_settings()
    settings["wifi"] = {"ssid": "test", "password": "secret-password"}
    settings["security"] = {
        "telemetry_token": "telemetry-token-12345",
        "media_control_token": "media-control-token-12345",
    }
    return settings


class ConfigManagerTests(unittest.TestCase):
    def test_display_defaults_are_valid(self):
        config_manager.validate_settings(valid_settings())

    def test_usb_only_does_not_require_wifi_credentials(self):
        settings = valid_settings()
        settings["connection"] = {"mode": "usb_only", "serial_port": "auto"}
        settings["wifi"] = {"ssid": "", "password": ""}
        config_manager.validate_settings(settings)

    def test_wifi_backup_requires_wifi_credentials(self):
        settings = valid_settings()
        settings["connection"]["mode"] = "usb_preferred"
        settings["wifi"] = {"ssid": "", "password": ""}
        with self.assertRaisesRegex(ValueError, "wifi.ssid"):
            config_manager.validate_settings(settings)

    def test_rejects_unknown_connection_mode(self):
        settings = valid_settings()
        settings["connection"]["mode"] = "bluetooth"
        with self.assertRaisesRegex(ValueError, "connection.mode"):
            config_manager.validate_settings(settings)

    def test_rejects_unknown_theme_and_layout(self):
        settings = valid_settings()
        settings["display"]["theme"] = "unknown"
        with self.assertRaisesRegex(ValueError, "display.theme"):
            config_manager.validate_settings(settings)
        settings = valid_settings()
        settings["display"]["layout"] = "unknown"
        with self.assertRaisesRegex(ValueError, "display.layout"):
            config_manager.validate_settings(settings)

    def test_rejects_bad_threshold_and_sleep_time(self):
        settings = valid_settings()
        settings["display"]["alert_thresholds"]["cpu_percent"] = 101
        with self.assertRaisesRegex(ValueError, "cpu_percent"):
            config_manager.validate_settings(settings)
        settings = valid_settings()
        settings["display"]["sleep"]["start"] = "7:00"
        with self.assertRaisesRegex(ValueError, "sleep.start"):
            config_manager.validate_settings(settings)

    def test_save_round_trip_keeps_display_settings(self):
        settings = valid_settings()
        settings["display"]["theme"] = "monochrome"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            settings_path = root / "config" / "settings.json"
            header_path = root / "src" / "config.local.h"
            config_manager.save_settings(settings, settings_path, header_path)
            saved = json.loads(settings_path.read_text(encoding="utf-8"))
            self.assertEqual(saved["display"]["theme"], "monochrome")
            header = header_path.read_text(encoding="utf-8")
            self.assertIn("telemetryToken", header)
            self.assertIn("#define CYD_TIMEZONE_RULE", header)
            self.assertIn('#define CYD_DEFAULT_TRANSPORT_MODE "wifi_only"', header)


if __name__ == "__main__":
    unittest.main()
