import struct
import unittest
import re
from pathlib import Path

from tools.generate_fonts import FONTS, make_vlw


class FontAssetTests(unittest.TestCase):
    def test_each_font_has_valid_vlw_header_and_polish_glyphs(self):
        for name, size, weight in FONTS:
            data = make_vlw(name, size, weight)
            glyph_count, version, encoded_size, _, ascent, descent = struct.unpack(">6I", data[:24])
            self.assertGreater(glyph_count, 300)
            self.assertEqual(version, 11)
            self.assertEqual(encoded_size, size)
            self.assertGreater(ascent, 0)
            self.assertGreater(descent, 0)
            codes = [struct.unpack(">I", data[24 + index * 28:28 + index * 28])[0] for index in range(glyph_count)]
            self.assertIn(ord("Ł"), codes)
            self.assertIn(ord("ż"), codes)

    def test_committed_arrays_match_the_generator(self):
        header = (Path(__file__).resolve().parents[1] / "src" / "ui_fonts.h").read_text(encoding="ascii")
        for name, size, weight in FONTS:
            match = re.search(rf"const uint8_t {name}\[\] PROGMEM = \{{(.*?)\n\}};", header, re.S)
            self.assertIsNotNone(match, name)
            committed = bytes(int(value, 16) for value in re.findall(r"0x([0-9A-F]{2})", match.group(1)))
            self.assertEqual(committed, make_vlw(name, size, weight), name)


if __name__ == "__main__":
    unittest.main()
