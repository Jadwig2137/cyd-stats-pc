import pathlib
import unittest


ROOT = pathlib.Path(__file__).resolve().parents[1]


class PlatformIoConfigTests(unittest.TestCase):
    def test_esp32_platform_is_pinned_for_raw_artwork_api(self):
        config = (ROOT / "platformio.ini").read_text(encoding="utf-8")

        self.assertIn("platform = espressif32@7.0.1", config)


if __name__ == "__main__":
    unittest.main()
