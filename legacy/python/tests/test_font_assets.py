import re
import struct
import unittest
from pathlib import Path

from tools.generate_fonts import CODEPOINTS, FONTS, make_vlw


def parse_vlw(data):
    """Parse a VLW binary blob and verify its structural integrity."""
    if len(data) < 24:
        raise ValueError("VLW data shorter than 24-byte header")
    glyph_count, version, encoded_size, reserved, ascent, descent = struct.unpack(">6I", data[:24])
    offset = 24
    metrics_end = offset + glyph_count * 28
    if metrics_end > len(data):
        raise ValueError("VLW truncated inside glyph metrics table")

    glyphs = {}
    ordered_codes = []
    for _ in range(glyph_count):
        codepoint, height, width, advance, top, left, pad = struct.unpack(
            ">7i", data[offset:offset + 28]
        )
        offset += 28
        glyphs[codepoint] = (height, width, advance, top, left, pad)
        ordered_codes.append(codepoint)

    bitmaps = {}
    for codepoint in ordered_codes:
        height, width, _, _, _, _ = glyphs[codepoint]
        bitmap_size = width * height
        if width < 1 or height < 1 or offset + bitmap_size > len(data):
            raise ValueError(f"VLW invalid bitmap bounds for codepoint {codepoint}")
        bitmaps[codepoint] = data[offset:offset + bitmap_size]
        offset += bitmap_size

    if offset >= len(data):
        raise ValueError("VLW missing font name trailer")
    name_len1 = data[offset]
    offset += 1
    name1 = data[offset:offset + name_len1 + 1]
    offset += name_len1 + 1

    if offset >= len(data):
        raise ValueError("VLW missing second font name trailer")
    name_len2 = data[offset]
    offset += 1
    name2 = data[offset:offset + name_len2 + 2]
    offset += name_len2 + 2

    if offset != len(data):
        raise ValueError(f"VLW trailing bytes: parsed {offset}, total {len(data)}")

    return {
        "header": (glyph_count, version, encoded_size, reserved, ascent, descent),
        "glyphs": glyphs,
        "bitmaps": bitmaps,
        "name1": name1,
        "name2": name2,
    }


class FontAssetTests(unittest.TestCase):
    def test_each_font_has_valid_vlw_header_and_polish_glyphs(self):
        for name, size, weight in FONTS:
            data = make_vlw(name, size, weight)
            parsed = parse_vlw(data)
            glyph_count, version, encoded_size, reserved, ascent, descent = parsed["header"]
            self.assertGreater(glyph_count, 300)
            self.assertEqual(version, 11)
            self.assertEqual(encoded_size, size)
            self.assertEqual(reserved, 0)
            self.assertGreater(ascent, 0)
            self.assertGreater(descent, 0)
            self.assertIn(ord("Ł"), parsed["glyphs"])
            self.assertIn(ord("ż"), parsed["glyphs"])
            expected_name = name.encode("ascii")
            self.assertEqual(parsed["name1"], expected_name + b"\x00")
            self.assertEqual(parsed["name2"], expected_name + b"\x00\x01")

    def test_committed_arrays_match_generator_structure(self):
        header = (Path(__file__).resolve().parents[3] / "src" / "ui_fonts.h").read_text(encoding="ascii")
        for name, size, weight in FONTS:
            match = re.search(rf"const uint8_t {name}\[\] PROGMEM = \{{(.*?)\n\}};", header, re.S)
            self.assertIsNotNone(match, name)
            committed_bytes = bytes(int(value, 16) for value in re.findall(r"0x([0-9A-F]{2})", match.group(1)))
            generated_bytes = make_vlw(name, size, weight)

            committed = parse_vlw(committed_bytes)
            generated = parse_vlw(generated_bytes)

            self.assertEqual(committed["header"], generated["header"], name)
            self.assertEqual(committed["name1"], generated["name1"], name)
            self.assertEqual(committed["name2"], generated["name2"], name)
            self.assertEqual(set(committed["glyphs"]), set(generated["glyphs"]), name)
            self.assertTrue(set(committed["glyphs"]).issubset(set(CODEPOINTS)), name)

            for codepoint, metrics in committed["glyphs"].items():
                height, width, advance, _, _, _ = metrics
                self.assertGreaterEqual(width, 1)
                self.assertGreaterEqual(height, 1)
                self.assertGreaterEqual(advance, 1)
                self.assertEqual(len(committed["bitmaps"][codepoint]), width * height)
                if chr(codepoint).isalnum():
                    self.assertTrue(any(committed["bitmaps"][codepoint]), (name, codepoint))


if __name__ == "__main__":
    unittest.main()
