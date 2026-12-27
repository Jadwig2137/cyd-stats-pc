import re
import unittest
from pathlib import Path

from tools.generate_fonts import CODEPOINTS, DIGITS, FONTS, ICON_SIZES, icon_names, make_font


ROOT = Path(__file__).resolve().parents[3]


class FontAssetTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.header = (ROOT / "src" / "ui_fonts.h").read_text(encoding="ascii")

    def test_generated_header_matches_the_generator(self):
        for name, size, source, digits_only in FONTS:
            glyphs, bits, baseline, _ = make_font(size, source, digits_only)
            self.assertEqual(len(glyphs), len(DIGITS if digits_only else CODEPOINTS))
            self.assertIn(
                f"const Font k{name} = {{k{name}Glyphs, k{name}Bits, {size}, {baseline}, {str(digits_only).lower()}}};",
                self.header,
            )
            offset, width, height = glyphs[-1][:3]
            self.assertEqual(len(bits), offset + (width + 1) // 2 * height)

    def test_every_latin_character_has_a_shape(self):
        for name, size, source, digits_only in FONTS:
            glyphs = make_font(size, source, digits_only)[0]
            for code, glyph in zip(DIGITS if digits_only else CODEPOINTS, glyphs):
                if code in (0x20, 0xA0, 0xAD) or 0x7F <= code < 0xA0:
                    continue
                self.assertGreater(glyph[1] * glyph[2], 0, f"{name} U+{code:04X}")

    def test_icons_follow_the_enum(self):
        self.assertEqual(len(icon_names()), len(set(icon_names())))
        for size in ICON_SIZES:
            body = re.search(rf"kIcons{size}\[\] = \{{(.*?)\}};", self.header, re.S).group(1)
            self.assertEqual(body.count(",") + 1, len(icon_names()) * size * size // 2)


if __name__ == "__main__":
    unittest.main()
