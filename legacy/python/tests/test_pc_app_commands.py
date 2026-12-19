import json
import subprocess
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

if "customtkinter" not in sys.modules:
    fake = types.ModuleType("customtkinter")
    fake.CTk = object
    sys.modules["customtkinter"] = fake

import config_manager
import pc_app


class FakeVar:
    def __init__(self, value=None):
        self._value = value

    def get(self):
        return self._value

    def set(self, value):
        self._value = value


def _build_headless_panel(settings=None):
    panel = object.__new__(pc_app.PcControlPanel)
    panel.settings = settings or config_manager.default_settings()
    panel.command_queue = pc_app.queue.Queue()
    panel.sender_process = None
    panel.command_process = None
    panel.running_command = False
    panel.command_success_callback = None
    panel.restart_sender_after_command = False
    panel._suppress_sender_restart = False
    panel._closing = False
    panel.status_var = FakeVar("Ready")
    panel.output_lines = []
    panel._append_output = lambda text: panel.output_lines.append(text)
    panel._set_command_buttons = lambda state: None
    panel.destroy = mock.Mock()

    panel.ssid_var = FakeVar("MyWiFi")
    panel.password_var = FakeVar("MySecretPass")
    panel.ntp_var = FakeVar("pool.ntp.org")
    panel.timezone_var = FakeVar("Warsaw")
    panel.gmt_offset_var = FakeVar("3600")
    panel.daylight_offset_var = FakeVar("0")
    panel.ip_var = FakeVar("192.168.1.22")
    panel.telemetry_token_var = FakeVar("telemetry-token-12345")
    panel.media_token_var = FakeVar("media-control-token-12345")
    panel.connection_mode_var = FakeVar("Wi-Fi only")
    panel.serial_port_var = FakeVar("auto")
    panel.weather_enabled_var = FakeVar(False)
    panel.weather_location_var = FakeVar("Warsaw, Poland")
    panel.weather_units_var = FakeVar("celsius")
    panel.weather_refresh_var = FakeVar("10")
    panel.lhm_enabled_var = FakeVar(True)
    panel.lhm_url_var = FakeVar("http://localhost:8085/data.json")
    panel.theme_var = FakeVar("cyberpunk")
    panel.layout_var = FakeVar("balanced")
    panel.animations_var = FakeVar(True)
    panel.reduced_motion_var = FakeVar(False)
    panel.brightness_mode_var = FakeVar("auto")
    panel.manual_brightness_var = FakeVar("70")
    panel.cpu_alert_var = FakeVar("90")
    panel.gpu_alert_var = FakeVar("90")
    panel.temp_alert_var = FakeVar("75")
    panel.memory_alert_var = FakeVar("90")
    panel.sleep_enabled_var = FakeVar(False)
    panel.sleep_start_var = FakeVar("23:00")
    panel.sleep_end_var = FakeVar("07:00")
    panel.serial_port_menu = mock.Mock()
    panel.wifi_widgets = [mock.Mock(), mock.Mock()]
    return panel


class PcAppCommandTests(unittest.TestCase):
    def test_warsaw_offsets_match_default_config(self):
        defaults = config_manager.default_settings()["time"]
        self.assertEqual(
            pc_app.WARSAW_OFFSETS,
            (defaults["gmt_offset_sec"], defaults["daylight_offset_sec"]),
        )

    def test_sender_does_not_start_when_save_fails(self):
        panel = object.__new__(pc_app.PcControlPanel)
        panel.save_config = lambda: False
        with mock.patch.object(pc_app.subprocess, "Popen") as popen:
            panel.run_sender()
        popen.assert_not_called()

    def test_ota_command_uses_selected_ip_and_optional_auth_token(self):
        command = pc_app.firmware_ota_upload_command("192.168.1.55")
        self.assertEqual(command[-2:], ["--upload-port", "192.168.1.55"])
        self.assertIn(pc_app.PLATFORMIO_OTA_ENV, command)
        self.assertFalse(any(arg.startswith("--upload-flags") for arg in command))
        self.assertIsNone(pc_app.firmware_ota_upload_env(""))

        authed = pc_app.firmware_ota_upload_command("192.168.1.55", auth_token="secret-1234567890")
        self.assertEqual(authed[-2:], ["--upload-port", "192.168.1.55"])
        self.assertFalse(any(arg.startswith("--upload-flags") for arg in authed))
        env = pc_app.firmware_ota_upload_env("secret-1234567890")
        self.assertIsNotNone(env)
        self.assertIn("--auth=secret-1234567890", env["PLATFORMIO_UPLOAD_FLAGS"])

    def test_usb_upload_command_uses_manual_port(self):
        command = pc_app.firmware_usb_upload_command("COM8")
        self.assertEqual(command[-2:], ["--upload-port", "COM8"])

    def test_usb_upload_command_leaves_auto_detection_to_platformio(self):
        self.assertNotIn("--upload-port", pc_app.firmware_usb_upload_command("auto"))

    def test_build_and_sender_commands(self):
        self.assertEqual(pc_app.firmware_build_command(), ["platformio", "run", "-e", pc_app.PLATFORMIO_ENV])
        self.assertEqual(pc_app.sender_run_command()[-1], "send_stats.py")
        self.assertIn("PyInstaller", pc_app.sender_exe_build_command())

    def test_load_fields_handles_bad_ints_tokens_lhm_and_manual_brightness(self):
        settings = config_manager.default_settings()
        settings["time"]["gmt_offset_sec"] = True
        settings["time"]["daylight_offset_sec"] = "not-an-int"
        settings["sensors"] = {"lhm_enabled": False, "lhm_url": "http://127.0.0.1:9000/data.json"}
        settings["display"]["manual_brightness"] = 40
        settings["security"] = {
            "telemetry_token": "tok-1234567890123456",
            "media_control_token": "med-1234567890123456",
        }
        panel = _build_headless_panel(settings)
        with mock.patch.object(pc_app.device_transport, "serial_ports", return_value=["COM7"]):
            panel._load_fields()
        self.assertEqual(panel.gmt_offset_var.get(), "3600")
        self.assertEqual(panel.daylight_offset_var.get(), "0")
        self.assertEqual(panel.lhm_enabled_var.get(), False)
        self.assertEqual(panel.lhm_url_var.get(), "http://127.0.0.1:9000/data.json")
        self.assertEqual(panel.manual_brightness_var.get(), "40")
        self.assertEqual(panel.telemetry_token_var.get(), "tok-1234567890123456")
        self.assertEqual(panel.media_token_var.get(), "med-1234567890123456")

    def test_settings_from_fields_reads_lhm_manual_brightness_and_auto_tokens(self):
        panel = _build_headless_panel()
        panel.lhm_enabled_var.set(False)
        panel.lhm_url_var.set("http://localhost:8086/data.json")
        panel.manual_brightness_var.set("80")
        panel.telemetry_token_var.set("")
        panel.media_token_var.set("")
        result = panel._settings_from_fields()
        self.assertEqual(result["sensors"], {"lhm_enabled": False, "lhm_url": "http://localhost:8086/data.json"})
        self.assertEqual(result["display"]["manual_brightness"], 80)
        tel = result["security"]["telemetry_token"]
        med = result["security"]["media_control_token"]
        self.assertGreaterEqual(len(tel), config_manager.MIN_TOKEN_LENGTH)
        self.assertGreaterEqual(len(med), config_manager.MIN_TOKEN_LENGTH)
        self.assertNotEqual(tel, med)

    def test_save_config_does_not_mutate_settings_on_validation_failure(self):
        original = config_manager.default_settings()
        original["esp32"]["ip"] = "192.168.1.99"
        panel = _build_headless_panel(original)
        panel.ip_var.set("bad ip with spaces")
        with mock.patch.object(pc_app.config_manager, "save_settings", side_effect=ValueError("invalid ip")):
            ok = panel.save_config()
        self.assertFalse(ok)
        self.assertEqual(panel.settings["esp32"]["ip"], "192.168.1.99")

    def test_save_config_restarts_running_sender_and_run_sender_uses_devnull(self):
        panel = _build_headless_panel()
        fake_proc = mock.Mock()
        fake_proc.poll.return_value = None
        fake_proc.stdout = mock.Mock()
        panel.sender_process = fake_proc

        new_proc = mock.Mock()
        new_proc.poll.return_value = None
        with mock.patch.object(pc_app.config_manager, "save_settings"), mock.patch.object(
            pc_app.subprocess, "Popen", return_value=new_proc
        ) as popen:
            self.assertTrue(panel.save_config())

        fake_proc.terminate.assert_called_once()
        fake_proc.stdout.close.assert_called_once()
        popen.assert_called_once()
        kwargs = popen.call_args.kwargs
        self.assertEqual(kwargs["stdout"], subprocess.DEVNULL)
        self.assertEqual(kwargs["stderr"], subprocess.DEVNULL)

        panel._on_close()
        new_proc.terminate.assert_called_once()
        panel.destroy.assert_called_once()

    def test_diagnostics_worker_closes_usb_even_when_status_fails(self):
        panel = _build_headless_panel()
        fake_usb = mock.Mock()
        fake_usb.status.side_effect = RuntimeError("timeout")
        fake_transport_cls = mock.Mock()
        fake_transport_cls.return_value.connect.return_value = fake_usb

        with mock.patch.object(pc_app.device_transport, "SerialTransport", fake_transport_cls):
            panel._diagnostics_worker("usb_only", "tok", "COM7", "192.168.1.22")

        fake_usb.close.assert_called_once()
        msg_type, payload = panel.command_queue.get_nowait()
        self.assertEqual(msg_type, "error")
        self.assertIn("timeout", payload)

    def test_sync_uses_current_connection_without_saving_form(self):
        panel = _build_headless_panel()
        panel.connection_mode_var.set("USB preferred, Wi-Fi backup")
        panel.serial_port_var.set("COM9")
        panel.ip_var.set(" 192.168.1.88 ")
        panel.telemetry_token_var.set(" draft-token ")
        with mock.patch.object(pc_app.threading, "Thread") as thread, mock.patch.object(
            config_manager, "save_settings"
        ) as save:
            panel.sync_from_cyd()
        self.assertEqual(thread.call_args.kwargs["args"], ("usb_preferred", "draft-token", "COM9", "192.168.1.88"))
        save.assert_not_called()

    def test_sync_write_failure_cannot_report_success(self):
        panel = _build_headless_panel()
        panel.running_command = True
        panel.after = mock.Mock()
        with mock.patch.object(panel, "_fetch_device_status", return_value={"display": {"theme": "monochrome"}}), mock.patch.object(
            config_manager, "save_settings", side_effect=OSError("disk full")
        ):
            panel._sync_from_cyd_worker("wifi_only", "tok", "auto", "192.168.1.22")
            panel._poll_command_queue()
        self.assertFalse(panel.running_command)
        self.assertEqual(panel.status_var.get(), "Command failed")
        self.assertIn("disk full", panel.output_lines[-1])

    def test_sync_reports_partial_save_when_digest_write_fails(self):
        panel = _build_headless_panel()
        panel.after = mock.Mock()
        panel.command_queue.put(("sync_display", {"theme": "monochrome"}))
        with mock.patch.object(config_manager, "save_settings"), mock.patch.object(
            config_manager, "save_display_sync", return_value=False
        ):
            panel._poll_command_queue()
        self.assertEqual(panel.theme_var.get(), "monochrome")
        self.assertEqual(panel.status_var.get(), "Command failed")
        self.assertIn(".display_sync.json", panel.output_lines[-1])

    def test_sync_from_cyd_worker_and_apply_synced_display(self):
        settings = config_manager.default_settings()
        settings["wifi"] = {"ssid": "HomeWiFi", "password": "secret-password"}
        settings["security"] = {
            "telemetry_token": "telemetry-token-12345",
            "media_control_token": "media-control-token-12345",
        }
        panel = _build_headless_panel(settings)
        device_display = {
            "theme": "monochrome",
            "layout": "media",
            "animations": False,
            "reduced_motion": True,
            "brightness_mode": "manual",
            "manual_brightness": 60,
            "trend_seconds": 60,
            "alert_thresholds": {"cpu_percent": 85, "gpu_percent": 80, "gpu_temperature_c": 70, "memory_percent": 88},
            "sleep": {"enabled": True, "start": "22:30", "end": "06:30"},
        }

        with mock.patch.object(panel, "_fetch_device_status", return_value={"display": device_display}):
            panel._sync_from_cyd_worker("wifi_only", "tok", "auto", "192.168.1.22")
        self.assertEqual(panel.command_queue.get_nowait(), ("sync_display", device_display))
        self.assertTrue(panel.command_queue.empty())

        with mock.patch.object(panel, "_fetch_device_status", return_value={"firmware": "2.5.0"}):
            panel._sync_from_cyd_worker("wifi_only", "tok", "auto", "192.168.1.22")
        err_type, err_msg = panel.command_queue.get_nowait()
        self.assertEqual(err_type, "error")
        self.assertIn("display", err_msg)

        with tempfile.TemporaryDirectory() as tmpdir:
            root = Path(tmpdir)
            settings_file = root / "config" / "settings.json"
            header_file = root / "src" / "config.local.h"
            sync_file = root / "config" / ".display_sync.json"
            running_proc = mock.Mock()
            running_proc.poll.return_value = None
            running_proc.stdout = None
            panel.sender_process = running_proc
            restarted_proc = mock.Mock()
            restarted_proc.poll.return_value = None

            real_save = config_manager.save_settings

            def _save_to_temp(candidate):
                real_save(candidate, settings_file, header_file)

            with mock.patch.object(config_manager, "SETTINGS_PATH", settings_file), mock.patch.object(
                config_manager, "FIRMWARE_HEADER_PATH", header_file
            ), mock.patch.object(config_manager, "DISPLAY_SYNC_PATH", sync_file), mock.patch.object(
                pc_app.config_manager, "save_settings", side_effect=_save_to_temp
            ), mock.patch.object(
                pc_app.device_transport, "serial_ports", return_value=[]
            ), mock.patch.object(
                pc_app.subprocess, "Popen", return_value=restarted_proc
            ):
                panel.ssid_var.set("Unsaved network")
                panel.after = mock.Mock()
                panel.command_queue.put(("sync_display", device_display))
                panel._poll_command_queue()

            saved = json.loads(settings_file.read_text(encoding="utf-8"))
            self.assertEqual(panel.ssid_var.get(), "Unsaved network")
            self.assertEqual(saved["wifi"]["ssid"], "HomeWiFi")
            self.assertEqual(panel.status_var.get(), "Command finished with exit code 0")
            self.assertEqual(saved["display"]["theme"], "monochrome")
            self.assertEqual(saved["display"]["manual_brightness"], 60)
            self.assertEqual(saved["display"]["trend_seconds"], 60)
            self.assertEqual(panel.theme_var.get(), "monochrome")
            self.assertEqual(panel.manual_brightness_var.get(), "60")
            self.assertEqual(
                config_manager.load_display_sync(sync_file),
                config_manager.display_config_digest(saved["display"]),
            )
            running_proc.terminate.assert_called_once()

    def test_responsive_layout_switches_between_two_and_one_column(self):
        panel = _build_headless_panel()
        panel._layout_columns = None
        panel.scroll_frame = mock.Mock()
        panel.left_column = mock.Mock()
        panel.right_column = mock.Mock()

        panel._apply_responsive_layout(1080)
        self.assertEqual(panel._layout_columns, 2)
        panel.left_column.grid.assert_called_with(row=0, column=0, padx=(0, 6), pady=0, sticky="new")
        panel.right_column.grid.assert_called_with(row=0, column=1, padx=(6, 0), pady=0, sticky="new")

        # Calling again within the same breakpoint is a no-op
        panel.left_column.grid.reset_mock()
        panel._apply_responsive_layout(860)
        panel.left_column.grid.assert_not_called()

        panel._apply_responsive_layout(800)
        self.assertEqual(panel._layout_columns, 1)
        panel.left_column.grid.assert_called_with(row=0, column=0, padx=0, pady=(0, 8), sticky="new")
        panel.right_column.grid.assert_called_with(row=1, column=0, padx=0, pady=0, sticky="new")


if __name__ == "__main__":
    unittest.main()
