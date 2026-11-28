import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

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
        settings["esp32"]["ip"] = ""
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

    def test_validates_sensors_manual_brightness_and_trend_seconds(self):
        settings = valid_settings()
        settings["sensors"] = {"lhm_enabled": True, "lhm_url": "https://127.0.0.1:8085/data.json"}
        settings["display"]["manual_brightness"] = 20
        settings["display"]["trend_seconds"] = 60
        config_manager.validate_settings(settings)

        settings["sensors"]["lhm_url"] = ""
        config_manager.validate_settings(settings)

        for bad_url in ("ftp://localhost/data.json", "localhost:8085/data.json"):
            bad = valid_settings()
            bad["sensors"]["lhm_url"] = bad_url
            with self.assertRaisesRegex(ValueError, "sensors.lhm_url"):
                config_manager.validate_settings(bad)

        for bad_mb in (19, 101, True):
            bad = valid_settings()
            bad["display"]["manual_brightness"] = bad_mb
            with self.assertRaisesRegex(ValueError, "manual_brightness"):
                config_manager.validate_settings(bad)

        bad_ts = valid_settings()
        bad_ts["display"]["trend_seconds"] = 120
        with self.assertRaisesRegex(ValueError, "trend_seconds"):
            config_manager.validate_settings(bad_ts)

    def test_display_sync_digest_and_round_trip(self):
        display = valid_settings()["display"]
        digest1 = config_manager.display_config_digest(display)
        digest2 = config_manager.display_config_digest({**display, "theme": "monochrome"})
        self.assertNotEqual(digest1, digest2)
        with tempfile.TemporaryDirectory() as directory:
            sync_file = config_manager.display_sync_path(Path(directory) / "settings.json")
            self.assertIsNone(config_manager.load_display_sync(sync_file))
            self.assertTrue(config_manager.save_display_sync(digest1, sync_file))
            self.assertEqual(config_manager.load_display_sync(sync_file), digest1)
            sync_file.write_text("{corrupt", encoding="utf-8")
            self.assertIsNone(config_manager.load_display_sync(sync_file))

    def test_rejects_bad_threshold_and_sleep_time(self):
        settings = valid_settings()
        settings["display"]["alert_thresholds"]["cpu_percent"] = 101
        with self.assertRaisesRegex(ValueError, "cpu_percent"):
            config_manager.validate_settings(settings)
        for bad_time in ("7:00", "+1:00", " 1:00", "24:00", "12:60"):
            self.assertFalse(config_manager.re_time(bad_time), bad_time)
            settings = valid_settings()
            settings["display"]["sleep"]["start"] = bad_time
            with self.assertRaisesRegex(ValueError, "sleep.start"):
                config_manager.validate_settings(settings)

    def test_rejects_invalid_ip_ports_bool_ints_and_identical_tokens(self):
        settings = valid_settings()
        settings["esp32"]["ip"] = "bad ip"
        with self.assertRaisesRegex(ValueError, "esp32.ip"):
            config_manager.validate_settings(settings)

        settings = valid_settings()
        settings["connection"] = {"mode": "usb_only", "serial_port": ""}
        with self.assertRaisesRegex(ValueError, "serial_port"):
            config_manager.validate_settings(settings)

        settings = valid_settings()
        settings["display"]["alert_thresholds"]["cpu_percent"] = True
        with self.assertRaisesRegex(ValueError, "integer"):
            config_manager.validate_settings(settings)

        settings = valid_settings()
        settings["protocol"]["stale_after_ms"] = None
        with self.assertRaisesRegex(ValueError, "integer"):
            config_manager.validate_settings(settings)

        settings = valid_settings()
        settings["media"] = {"command_port": 70000}
        with self.assertRaisesRegex(ValueError, "command_port"):
            config_manager.validate_settings(settings)

        settings = valid_settings()
        settings["security"]["media_control_token"] = settings["security"]["telemetry_token"]
        with self.assertRaisesRegex(ValueError, "different"):
            config_manager.validate_settings(settings)

    def test_load_settings_falls_back_merges_and_rejects_non_dict(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            missing = root / "settings.json"
            example = root / "settings.example.json"
            example.write_text(json.dumps({"esp32": {"ip": "10.0.0.5"}}), encoding="utf-8")

            loaded = config_manager.load_settings(missing, example)
            self.assertEqual(loaded["esp32"]["ip"], "10.0.0.5")
            self.assertEqual(loaded["display"]["theme"], "cyberpunk")

            missing.write_text("[1, 2, 3]", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "JSON object"):
                config_manager.load_settings(missing, example)

    def test_cpp_string_and_header_escape_special_characters(self):
        self.assertEqual(config_manager._cpp_string('a\\b"c\n\r\t'), '"a\\\\b\\"c\\n\\r\\t"')
        settings = valid_settings()
        settings["wifi"]["ssid"] = 'Lab "1"\\2'
        header = config_manager.generate_firmware_header(settings)
        self.assertIn('const char *ssid = "Lab \\"1\\"\\\\2";', header)

    def test_save_round_trip_and_atomic_write_failure_preserves_existing(self):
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

            updated = valid_settings()
            updated["display"]["theme"] = "dark_neon"
            with mock.patch.object(config_manager.os, "replace", side_effect=OSError("disk full")):
                with self.assertRaises(OSError):
                    config_manager.save_settings(updated, settings_path, header_path)
            still_saved = json.loads(settings_path.read_text(encoding="utf-8"))
            self.assertEqual(still_saved["display"]["theme"], "monochrome")
            leftovers = list(settings_path.parent.glob("*.tmp"))
            self.assertEqual(leftovers, [])

    def test_show_settings_redacts_secrets(self):
        stdout = io.StringIO()
        with mock.patch.object(config_manager, "load_settings", return_value=valid_settings()):
            with contextlib.redirect_stdout(stdout):
                config_manager.show_settings()
        rendered = json.loads(stdout.getvalue())
        self.assertEqual(rendered["wifi"]["password"], "********")
        self.assertEqual(rendered["security"]["telemetry_token"], "********")
        self.assertEqual(rendered["security"]["media_control_token"], "********")


if __name__ == "__main__":
    unittest.main()
