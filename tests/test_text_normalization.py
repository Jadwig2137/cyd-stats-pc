import unittest
import sys
import types

media_control = types.ModuleType("winrt.windows.media.control")
media_control.GlobalSystemMediaTransportControlsSessionManager = object
sys.modules.setdefault("winrt", types.ModuleType("winrt"))
sys.modules.setdefault("winrt.windows", types.ModuleType("winrt.windows"))
sys.modules.setdefault("winrt.windows.media", types.ModuleType("winrt.windows.media"))
sys.modules.setdefault("winrt.windows.media.control", media_control)

original_platform = sys.platform
sys.platform = "linux"
import send_stats  # noqa: E402
sys.platform = original_platform


class FakeKakasi:
    def convert(self, text):
        parts = {
            "夜": "yo",
            "に": "ni",
            "駆": "ka",
            "け": "ke",
            "る": "ru",
        }
        return [{"orig": char, "hepburn": parts[char]} for char in text]


class TextNormalizationTests(unittest.TestCase):
    def setUp(self):
        send_stats._romanizer = None
        send_stats._romanizer_checked = False

    def test_preserves_supported_latin_accents(self):
        self.assertEqual(
            send_stats.normalize_display_text("Mötley Crüe – déjà vu"),
            "Mötley Crüe - déjà vu",
        )

    def test_preserves_polish_characters(self):
        self.assertEqual(
            send_stats.normalize_display_text("Żółć gęślą jaźń"),
            "Żółć gęślą jaźń",
        )

    def test_romanizes_japanese_when_romanizer_is_available(self):
        send_stats._romanizer = FakeKakasi()
        send_stats._romanizer_checked = True

        self.assertEqual(
            send_stats.normalize_display_text("夜に駆ける"),
            "yo ni ka ke ru",
        )

    def test_real_dictionary_romanizes_japanese_title(self):
        converted = send_stats.normalize_display_text(
            "\u591c\u306b\u99c6\u3051\u308b"
        )

        self.assertIn("yoru", converted.lower())
        self.assertFalse(send_stats.JAPANESE_TEXT_RE.search(converted))

    def test_detects_half_width_katakana(self):
        self.assertTrue(send_stats.JAPANESE_TEXT_RE.search("\uff71\uff72\uff84\uff9e\uff99"))

    def test_replaces_unhandled_characters_with_placeholder(self):
        self.assertEqual(send_stats.normalize_display_text("Song ♫"), "Song ?")


if __name__ == "__main__":
    unittest.main()
