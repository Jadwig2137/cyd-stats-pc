import sys
import types
import unittest
from unittest import mock

if "customtkinter" not in sys.modules:
    fake = types.ModuleType("customtkinter")
    fake.CTk = object
    sys.modules["customtkinter"] = fake

import pc_app


class PcAppCommandTests(unittest.TestCase):
    def test_sender_does_not_start_when_save_fails(self):
        panel = object.__new__(pc_app.PcControlPanel)
        panel.save_config = lambda: False
        with mock.patch.object(pc_app.subprocess, "Popen") as popen:
            panel.run_sender()
        popen.assert_not_called()

    def test_ota_command_uses_selected_ip(self):
        command = pc_app.firmware_ota_upload_command("192.168.1.55")
        self.assertEqual(command[-1], "192.168.1.55")
        self.assertIn(pc_app.PLATFORMIO_OTA_ENV, command)

    def test_usb_upload_command_uses_manual_port(self):
        command = pc_app.firmware_usb_upload_command("COM8")
        self.assertEqual(command[-2:], ["--upload-port", "COM8"])

    def test_usb_upload_command_leaves_auto_detection_to_platformio(self):
        self.assertNotIn("--upload-port", pc_app.firmware_usb_upload_command("auto"))


if __name__ == "__main__":
    unittest.main()
