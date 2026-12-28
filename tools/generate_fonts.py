"""Generate src/ui_fonts.h: the fonts and icons of the three display looks.

Run from anywhere with Pillow installed. The format is described in src/font.h.
"""

from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parents[1]
FONTS_PATH = ROOT / "assets" / "fonts"
OUTPUT_PATH = ROOT / "src" / "ui_fonts.h"
FALLBACK = ("RobotoCondensed-wght.ttf", [500])

# The order must match glyphIndex() in src/canvas.h.
CODEPOINTS = [*range(0x20, 0x180), 0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2026, 0x20AC]
DIGITS = [*range(0x30, 0x3A), 0x2D]

MEDIUM, SEMIBOLD = ("BarlowCondensed-Medium.ttf", None), ("BarlowCondensed-SemiBold.ttf", None)
RUBIK, ARCHIVO = "Rubik-wght.ttf", "Archivo-wdth-wght.ttf"
FONTS = (
    ("Barlow13", 13, MEDIUM, False),
    ("Barlow16", 16, MEDIUM, False),
    ("Barlow17", 17, SEMIBOLD, False),
    ("Barlow22", 22, SEMIBOLD, False),
    ("Barlow30", 30, SEMIBOLD, False),
    ("Barlow44", 44, SEMIBOLD, True),
    ("Barlow80", 80, SEMIBOLD, True),
    ("Barlow140", 140, SEMIBOLD, True),
    ("Rubik13", 13, (RUBIK, [400]), False),
    ("Rubik15", 15, (RUBIK, [500]), False),
    ("Rubik17", 17, (RUBIK, [500]), False),
    ("Rubik21", 21, (RUBIK, [500]), False),
    ("Rubik34", 34, (RUBIK, [500]), True),
    ("Rubik58", 58, (RUBIK, [500]), True),
    ("Archivo13", 13, (ARCHIVO, [500, 100]), False),
    ("Archivo15", 15, (ARCHIVO, [700, 100]), False),
    ("Archivo22", 22, (ARCHIVO, [700, 100]), False),
    ("Archivo26", 26, (ARCHIVO, [700, 100]), False),
    ("Archivo36", 36, (ARCHIVO, [700, 100]), True),
    ("Archivo100", 100, (ARCHIVO, [700, 100]), True),
)
ICON_SIZES = (14, 20, 28)


def font_at(source, size):
    name, axes = source
    font = ImageFont.truetype(FONTS_PATH / name, size=size, layout_engine=ImageFont.Layout.BASIC)
    if axes:
        font.set_variation_by_axes([float(value) for value in axes])
    return font


def raster(font, character):
    left, top, right, bottom = font.getbbox(character, anchor="ls")
    width, height = right - left, bottom - top
    if width <= 0 or height <= 0:
        return Image.new("L", (0, 0)), 0, 0
    image = Image.new("L", (width, height), 0)
    ImageDraw.Draw(image).text((-left, -top), character, font=font, fill=255, anchor="ls")
    return image, left, -top


def pack(image):
    out = bytearray()
    width, height = image.size
    pixels = image.tobytes()
    for y in range(height):
        row = [(value * 15 + 127) // 255 for value in pixels[y * width:(y + 1) * width]]
        if width % 2:
            row.append(0)
        out.extend(row[i] << 4 | row[i + 1] for i in range(0, len(row), 2))
    return bytes(out)


def make_font(size, source, digits_only):
    font, fallback = font_at(source, size), font_at(FALLBACK, size)
    missing = raster(font, "\uffff")[0].tobytes()
    digit_advance = max(round(font.getlength(chr(code))) for code in range(0x30, 0x3A))
    # The 1 of Rubik is so narrow that equal widths tear small numbers apart.
    tabular = digits_only or source[0] != RUBIK
    glyphs, bits, replaced = [], bytearray(), []
    for code in DIGITS if digits_only else CODEPOINTS:
        character, used = chr(code), font
        if 0x7F <= code < 0xA0:
            glyphs.append((len(bits), 0, 0, 0, 0, 0))
            continue
        image, left, top = raster(font, character)
        if code not in (0x20, 0xA0, 0xAD) and (not image.width or image.tobytes() == missing):
            used = fallback
            image, left, top = raster(used, character)
            replaced.append(character)
        advance = round(used.getlength(character))
        if tabular and 0x30 <= code <= 0x39:
            left += (digit_advance - advance) // 2
            advance = digit_advance
        glyphs.append((len(bits), image.width, image.height, advance, left, top))
        bits.extend(pack(image))
    ascent, descent = font.getmetrics()
    baseline = round((size - ascent - descent) / 2 + ascent)
    return glyphs, bytes(bits), baseline, replaced


def make_icon(name, size):
    """Draws on a 24-unit grid with 8 samples per pixel."""
    scale = size * 8 / 24
    image = Image.new("L", (size * 8, size * 8), 0)
    draw = ImageDraw.Draw(image)

    def points(values):
        return [(values[i] * scale, values[i + 1] * scale) for i in range(0, len(values), 2)]

    def poly(*values, fill=255):
        draw.polygon(points(values), fill=fill)

    def box(x0, y0, x1, y1, fill=255):
        draw.rectangle((x0 * scale, y0 * scale, x1 * scale - 1, y1 * scale - 1), fill=fill)

    def disc(x, y, radius, fill=255):
        draw.ellipse(((x - radius) * scale, (y - radius) * scale, (x + radius) * scale, (y + radius) * scale), fill=fill)

    def line(*values, width=3, fill=255):
        draw.line(points(values), fill=fill, width=round(width * scale), joint="curve")

    def cloud(dy=0):
        disc(8, 13 + dy, 5)
        disc(13, 10 + dy, 6)
        disc(18, 14 + dy, 4)
        box(8, 12 + dy, 18, 18 + dy)

    if name == "Home":
        poly(1.5, 12, 12, 2.5, 22.5, 12, 20, 12, 20, 21, 14.5, 21, 14.5, 15, 9.5, 15, 9.5, 21, 4, 21, 4, 12)
    elif name == "Plugins":
        box(3, 3, 11, 11); box(13, 3, 21, 11); box(3, 13, 11, 21)
        box(15.8, 13, 18.2, 21); box(13, 15.8, 21, 18.2)
    elif name == "Media":
        poly(9, 4, 20.5, 2, 20.5, 17, 18, 17, 18, 7, 11.5, 8.2, 11.5, 19, 9, 19)
        disc(8, 18.5, 3.4); disc(17, 16.5, 3.4)
    elif name == "Settings":
        for y, x in ((5.5, 15), (12, 8), (18.5, 16)):
            box(2.5, y - 1.1, 21.5, y + 1.1)
            disc(x, y, 4.2, 0)
            disc(x, y, 3)
    elif name == "Previous":
        box(4, 4, 7.4, 20); poly(20, 4, 20, 20, 8.4, 12)
    elif name == "Next":
        box(16.6, 4, 20, 20); poly(4, 4, 15.6, 12, 4, 20)
    elif name == "Play":
        poly(6, 3, 21, 12, 6, 21)
    elif name == "Pause":
        box(5, 3, 10, 21); box(14, 3, 19, 21)
    elif name == "Down":
        line(12, 3, 12, 19); line(5, 12, 12, 19, 19, 12)
    elif name == "Up":
        line(12, 21, 12, 5); line(5, 12, 12, 5, 19, 12)
    elif name == "Warning":
        poly(12, 1.5, 23.5, 22, 0.5, 22); box(10.7, 8.5, 13.3, 15.5, 0); box(10.7, 17, 13.3, 19.6, 0)
    elif name == "Check":
        line(3, 12.5, 9, 18.5, 21, 5.5, width=3.4)
    elif name == "Agent":
        box(2.5, 8, 21.5, 20.5); box(10.8, 3, 13.2, 8); disc(12, 3.4, 2)
        disc(8.5, 14.2, 2.1, 0); disc(15.5, 14.2, 2.1, 0)
    elif name == "Cpu":
        box(5, 5, 19, 19); box(8, 8, 16, 16, 0); box(10, 10, 14, 14)
        for at in (7, 11, 15):
            box(at, 1.5, at + 2, 5); box(at, 19, at + 2, 22.5)
            box(1.5, at, 5, at + 2); box(19, at, 22.5, at + 2)
    elif name == "Gpu":
        box(1.5, 5, 22.5, 18); disc(9, 11.5, 4.6, 0); disc(9, 11.5, 2.2); box(16, 8, 19.5, 15, 0); box(4, 18, 14, 21)
    elif name == "Memory":
        box(1.5, 6, 22.5, 17); box(4, 17, 20, 20)
        for at in (5, 10.500, 16):
            box(at, 8.500, at + 3, 14.500, 0)
    elif name == "Clock":
        disc(12, 12, 10.5); disc(12, 12, 7.8, 0); box(10.8, 6.5, 13.2, 13.2); box(10.8, 10.8, 17, 13.2)
    elif name == "Sun":
        disc(12, 12, 5)
        for values in ((12, 1, 12, 5), (12, 19, 12, 23), (1, 12, 5, 12), (19, 12, 23, 12),
                       (4.2, 4.2, 7, 7), (17, 17, 19.8, 19.8), (4.2, 19.8, 7, 17), (17, 7, 19.8, 4.2)):
            line(*values, width=2.4)
    elif name == "Moon":
        disc(11, 12, 9.5); disc(16, 9, 8.5, 0)
    elif name == "Cloud":
        cloud(1)
    elif name == "Rain":
        cloud(-3)
        for x in (7, 12, 17):
            line(x + 1, 17, x - 1, 22.5, width=2.2)
    elif name == "Snow":
        cloud(-3)
        for x in (7, 12, 17):
            disc(x, 19.8, 1.7)
    elif name == "Storm":
        cloud(-3)
        poly(13.5, 14, 8, 20, 11.5, 20, 10, 24, 16.500, 17.500, 12.800, 17.500, fill=255)
    else:
        raise ValueError(name)
    return image.resize((size, size), Image.Resampling.BOX)


def icon_names():
    header = (ROOT / "src" / "font.h").read_text(encoding="utf-8")
    body = header.split("enum class Icon", 1)[1].split("{", 1)[1].split("}", 1)[0]
    return [name.strip() for name in body.split(",") if name.strip()]


def as_bytes(name, data):
    rows = [",".join(map(str, data[at:at + 40])) for at in range(0, len(data), 40)]
    return f"const uint8_t {name}[] = {{\n" + ",\n".join(rows) + "};"


def main():
    sections = [
        "#pragma once",
        "// Generated by tools/generate_fonts.py. Do not edit.",
        "// Barlow Condensed, Rubik, Archivo and Roboto Condensed: OFL-1.1, see assets/fonts.",
        '#include "font.h"',
        "",
    ]
    total = 0
    for name, size, source, digits_only in FONTS:
        glyphs, bits, baseline, replaced = make_font(size, source, digits_only)
        total += len(bits) + len(glyphs) * 12
        sections.append(as_bytes(f"k{name}Bits", bits))
        rows = [",".join("{%d,%d,%d,%d,%d,%d}" % glyph for glyph in glyphs[at:at + 8]) for at in range(0, len(glyphs), 8)]
        sections.append(f"const Glyph k{name}Glyphs[] = {{\n" + ",\n".join(rows) + "};")
        sections.append(f"const Font k{name} = {{k{name}Glyphs, k{name}Bits, {size}, {baseline}, {str(digits_only).lower()}}};\n")
        if replaced:
            print(f"{name}: {len(replaced)} glyphs from {FALLBACK[0]}: {''.join(replaced)}".encode("ascii", "backslashreplace").decode())
    names = icon_names()
    for size in ICON_SIZES:
        bits = b"".join(pack(make_icon(name, size)) for name in names)
        total += len(bits)
        sections.append(as_bytes(f"kIcons{size}", bits) + "\n")
    OUTPUT_PATH.write_text("\n".join(sections), encoding="ascii", newline="\n")
    print(f"{OUTPUT_PATH.name}: {total} bytes of flash")


if __name__ == "__main__":
    main()
