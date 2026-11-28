import sys
import types
import unittest
from unittest import mock

import send_stats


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
        self.addCleanup(mock.patch.object(send_stats, "_romanizer", send_stats._romanizer).stop)
        patch_romanizer = mock.patch.object(send_stats, "_romanizer", None)
        patch_checked = mock.patch.object(send_stats, "_romanizer_checked", False)
        patch_romanizer.start()
        patch_checked.start()
        self.addCleanup(patch_checked.stop)
        self.addCleanup(patch_romanizer.stop)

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

    def test_collapses_control_whitespace_without_placeholders(self):
        self.assertEqual(
            send_stats.normalize_display_text("Line 1\r\nLine\t2"),
            "Line 1 Line 2",
        )

    def test_romanizes_japanese_when_romanizer_is_available(self):
        with mock.patch.object(send_stats, "_romanizer", FakeKakasi()), mock.patch.object(
            send_stats, "_romanizer_checked", True
        ):
            self.assertEqual(
                send_stats.normalize_display_text("夜に駆ける"),
                "yo ni ka ke ru",
            )

    def test_romanizer_isolated_from_winrt_sys_modules(self):
        media_control = types.ModuleType("winrt.windows.media.control")
        media_control.GlobalSystemMediaTransportControlsSessionManager = object
        with mock.patch.dict(
            sys.modules,
            {
                "winrt": types.ModuleType("winrt"),
                "winrt.windows": types.ModuleType("winrt.windows"),
                "winrt.windows.media": types.ModuleType("winrt.windows.media"),
                "winrt.windows.media.control": media_control,
            },
        ):
            self.assertEqual(send_stats.normalize_display_text("Test\nTrack"), "Test Track")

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
