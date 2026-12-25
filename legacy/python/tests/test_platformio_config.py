import pathlib
import unittest


ROOT = pathlib.Path(__file__).resolve().parents[3]


class PlatformIoConfigTests(unittest.TestCase):
    def test_esp32_platform_is_pinned_for_raw_artwork_api(self):
        config = (ROOT / "platformio.ini").read_text(encoding="utf-8")

        self.assertIn("platform = espressif32@7.0.1", config)

    def test_tft_library_is_pinned(self):
        config = (ROOT / "platformio.ini").read_text(encoding="utf-8")
        self.assertIn("bodmer/TFT_eSPI @ 2.5.43", config)


if __name__ == "__main__":
    unittest.main()
