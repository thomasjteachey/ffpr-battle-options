"""Build the NES and SNES menu fonts from the games' own 8x8 menu tiles.

    python tools/retro_menu_fonts.py --ff1 <FF1 (USA) .nes> --ff2 <FF2 English .nes> --ff3 <FF3 English .nes>
                                     --ff4 <FF4 J2e .sfc> --ff5 <FF5 RPGe .sfc> --ff6 <FF III (USA) .sfc>
                                     [--preview out.png]

This is a maintainer tool. It writes plugin/BattleOptionsPlugin/Fonts/<font>.ttf, which are then baked
into retro-fonts.bundle (see Fonts/README.md). Players never run it and never need a ROM.

Each font is the menu font as the console stores it: 8x8 tiles indexed by the game's text code. On the
SNES (2bpp) colour 3 is the letter and colour 2 its drop shadow; on the NES the letter is the first
plane. Only the letter pixels become the outline, because the Pixel Remaster draws its own shadow.
The pixels are the console's; the spacing is not. The consoles give every character an 8-pixel cell,
but the Pixel Remaster's menus are laid out for proportional text (a fixed cell runs "Lv. 10" into
"Next Level in"), so each glyph is spaced like the FontStruct faces these replaced: its own width plus
one pixel, and 3 pixels for a space. One pixel is 256 font units and the em is 8 pixels, the same scale
as those faces, so labels keep their size.

Games whose letters are the same tiles share a font. FF V's English (RPGe) menu letters and digits are
FF III (USA)'s, and FF II's English patch has FF I's: those fonts are built from the official release,
the build checks that the letters still match, and the second game adds the punctuation the first lacks.
"""
import argparse
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

ROOT = Path(__file__).resolve().parents[1]
FONTS = ROOT / "plugin" / "BattleOptionsPlugin" / "Fonts"
PX = 256
CELL = 8
SPACE = 3          # pixels, as the FontStruct faces

UPPER = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
LOWER = UPPER.lower()
DIGITS = "0123456789"


def run(first, text):
    """Codes from `first` on, one per character of `text`."""
    return {ch: first + i for i, ch in enumerate(text)}


# The NES games share FF I's text codes for digits and letters.
NES_ALNUM = {**run(0x80, DIGITS), **run(0x8A, UPPER), **run(0xA4, LOWER)}

# game: (console, file offset of text code 0, {character: code}, source)
GAMES = {
    # Final Fantasy (USA): PRG bank 9, $8000.
    "ff1": ("nes", 0x24000, {**NES_ALNUM, "'": 0xBE, ",": 0xBF, ".": 0xC0, "-": 0xC2, "…": 0xC3,
                             "!": 0xC4, "?": 0xC5}, "Final Fantasy (USA)"),
    # Final Fantasy II, English patch: PRG bank 9, $8A00 holds codes $6E on.
    "ff2": ("nes", 0x24A00 - 0x6E * 16, {**NES_ALNUM, "'": 0xBE, ",": 0xBF, ".": 0xC0, ":": 0xC1, "-": 0xC2,
                                         "…": 0xC3, "!": 0xC4, "?": 0xC5, "%": 0xC6},
            "Final Fantasy II (English translation)"),
    # Final Fantasy III, English translation: PRG offset 0x1B000 (found by its tiles).
    "ff3": ("nes", 0x1B000, {**NES_ALNUM, "‘": 0xBE, "'": 0xBF, ",": 0xC0, ".": 0xC1, "-": 0xC2,
                             "~": 0xC3, "!": 0xC4, "?": 0xC5, "%": 0xC6, "/": 0xC7, ":": 0xC8, "…": 0xC9,
                             '"': 0xCA, "”": 0xCB}, "Final Fantasy III (English translation)"),
    # Final Fantasy IV, J2e English translation: $0AF000 (LoROM file 0x57000).
    "ff4": ("snes", 0x57000, {**run(0x42, UPPER), **run(0x5C, LOWER), **run(0x80, DIGITS),
                              ".": 0xC1, "-": 0xC2, "…": 0xC3, "%": 0xC6, "/": 0xC7, ":": 0xC8, "'": 0xCA,
                              ",": 0xA6, "!": 0xB4, "?": 0xF3}, "Final Fantasy IV (J2e translation)"),
    # Final Fantasy V, RPGe English translation: $D1F000. Its ligature tiles (il, it, ti, fi...) are left
    # out: Unity's text has no ligatures.
    "ff5": ("snes", 0x11F000, {**run(0x53, DIGITS), **run(0x60, UPPER), **run(0x7A, LOWER),
                               "'": 0x99, '"': 0x9A, ":": 0x9B, ";": 0x9C, ",": 0x9D, "(": 0x9E, ")": 0x9F,
                               "/": 0xA0, "!": 0xA1, "?": 0xA2, ".": 0xA3, "-": 0xC5, "%": 0xCD},
            "Final Fantasy V (RPGe translation)"),
    # Final Fantasy III (USA), the SNES FF VI: $C47FC0.
    "ff6": ("snes", 0x47FC0, {**run(0x80, UPPER), **run(0x9A, LOWER), **run(0xB4, DIGITS),
                              **run(0xBE, "!?/:\"'-.,…;#+()%~"), "*": 0xCF, "=": 0xD2},
            "Final Fantasy III (USA)"),
}

# font file: (name, base game, game adding the punctuation the base lacks)
FONTS_OUT = {
    "ff1-nes-menu": ("FF1 NES Menu", "ff1", "ff2"),
    "ff3-nes-menu": ("FF3 NES Menu", "ff3", None),
    "ff4-snes-menu": ("FF4 SNES Menu", "ff4", None),
    "ff6-snes-menu": ("FF6 SNES Menu", "ff6", "ff5"),
}

# Typographic characters the game text uses for ones the fonts have.
ALIASES = {"’": "'", "‘": "'", "“": '"', "”": '"', "‐": "-", "–": "-",
           "−": "-", "％": "%", "！": "!", "？": "?"}


def load(game, path):
    raw = Path(path).read_bytes()
    if GAMES[game][0] == "nes":
        if raw[:4] != b"NES\x1a":
            raise SystemExit(f"{path} is not an iNES file")
        start = 16 + (512 if raw[6] & 4 else 0)
        return raw[start:start + raw[4] * 0x4000]
    return raw[len(raw) % 1024:]                                # drop a copier header


def glyphs(game, rom):
    """{character: 8 rows of 8 booleans}, the letter pixels of each tile."""
    console, base, table, _ = GAMES[game]
    out = {}
    for ch, code in table.items():
        b = rom[base + code * 16: base + code * 16 + 16]
        if console == "nes":
            out[ch] = [[bool((b[y] >> (7 - x)) & 1) for x in range(8)] for y in range(8)]
        else:
            out[ch] = [[bool((b[2 * y] >> (7 - x)) & (b[2 * y + 1] >> (7 - x)) & 1) for x in range(8)] for y in range(8)]
    return out


def columns(pixels):
    """The first and last columns with ink."""
    used = [x for x in range(CELL) if any(row[x] for row in pixels)]
    return used[0], used[-1]


def outline(pixels, baseline):
    """One rectangle per horizontal run of pixels, rows counted down from the top of the cell, the glyph
    moved left to its first column of ink."""
    left = columns(pixels)[0]
    pen = TTGlyphPen(None)
    for y, row in enumerate(pixels):
        x = 0
        while x < CELL:
            if not row[x]:
                x += 1
                continue
            end = x
            while end < CELL and row[end]:
                end += 1
            top, bottom = (baseline - y) * PX, (baseline - y - 1) * PX
            pen.moveTo(((x - left) * PX, bottom))
            pen.lineTo(((x - left) * PX, top))
            pen.lineTo(((end - left) * PX, top))
            pen.lineTo(((end - left) * PX, bottom))
            pen.closePath()
            x = end
    return pen.glyph()


def advance(pixels):
    """The glyph's width plus one pixel of space, as the FontStruct faces were spaced."""
    left, right = columns(pixels)
    return (right - left + 2) * PX


def write(stem, name, description, pixels):
    for ch, other in ALIASES.items():
        if ch not in pixels and other in pixels:
            pixels[ch] = pixels[other]
    baseline = max(y for y, row in enumerate(pixels["A"]) if any(row)) + 1     # under the capital A
    names = {ch: f"uni{ord(ch):04X}" for ch in pixels}
    order = [".notdef", "space"] + [names[ch] for ch in sorted(pixels)]
    empty = TTGlyphPen(None).glyph()
    shapes = {".notdef": empty, "space": empty, **{names[ch]: outline(p, baseline) for ch, p in pixels.items()}}

    fb = FontBuilder(CELL * PX, isTTF=True)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({ord(" "): "space", 0xA0: "space", **{ord(ch): names[ch] for ch in pixels}})
    fb.setupGlyf(shapes)
    fb.setupHorizontalMetrics({".notdef": (SPACE * PX, 0), "space": (SPACE * PX, 0),
                               **{names[ch]: (advance(p), 0) for ch, p in pixels.items()}})
    fb.setupHorizontalHeader(ascent=11 * PX, descent=-3 * PX)                 # as the FontStruct faces
    fb.setupOS2(sTypoAscender=7 * PX, sTypoDescender=-PX, sTypoLineGap=0, usWinAscent=11 * PX,
                usWinDescent=3 * PX, sxHeight=5 * PX, sCapHeight=7 * PX, achVendID="NONE")
    fb.setupNameTable({"familyName": name, "styleName": "Regular", "uniqueFontIdentifier": f"{name} Regular",
                       "fullName": name, "psName": name.replace(" ", ""), "version": "Version 1.000",
                       "description": description})
    fb.setupPost()
    fb.setupHead(unitsPerEm=CELL * PX)
    out = FONTS / f"{stem}.ttf"
    fb.save(out)
    print(f"{out.name}: {len(pixels)} characters, baseline row {baseline}")
    return out


def build(stem, roms):
    name, base, extra = FONTS_OUT[stem]
    pixels = glyphs(base, load(base, roms[base]))
    description = f"The 8x8 menu font of {GAMES[base][3]}"
    if extra:
        more = glyphs(extra, load(extra, roms[extra]))
        differ = [ch for ch in UPPER + LOWER + DIGITS if more[ch] != pixels[ch]]
        if differ:
            raise SystemExit(f"{extra}'s letters are no longer {base}'s ({''.join(differ)}): give it a font of its own")
        added = sorted(ch for ch in more if ch not in pixels)
        pixels.update({ch: more[ch] for ch in added})
        description += f", with the punctuation {GAMES[extra][3]} adds ({''.join(added)})"
        print(f"  {extra} has {base}'s letters and digits; adds {''.join(added) or 'nothing'}")
    return write(stem, name, description + ".", pixels)


def preview(paths, out):
    from PIL import Image, ImageDraw, ImageFont
    lines = [UPPER, LOWER, DIGITS + " .,:;'\"!?/-%()~…", "Item Magic Equip Status Config"]
    img = Image.new("RGB", (8 * 40 + 16, len(paths) * (len(lines) * 12 + 16) + 8), (0, 0, 120))
    d = ImageDraw.Draw(img)
    y = 4
    for stem, path in paths.items():
        d.text((4, y), stem, fill=(255, 220, 0))
        y += 12
        font = ImageFont.truetype(str(path), 8)
        for line in lines:
            d.text((8, y), line, font=font, fill=(255, 255, 255))
            y += 12
        y += 4
    img.resize((img.width * 3, img.height * 3), Image.NEAREST).save(out)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    for game, (_, _, _, source) in GAMES.items():
        ap.add_argument(f"--{game}", help=f"{source} ROM")
    ap.add_argument("--preview", help="also draw the fonts into this PNG")
    args = ap.parse_args()
    roms = {game: getattr(args, game) for game in GAMES if getattr(args, game)}
    paths = {stem: build(stem, roms) for stem, (_, base, extra) in FONTS_OUT.items()
             if base in roms and (extra is None or extra in roms)}
    if args.preview and paths:
        preview(paths, args.preview)


if __name__ == "__main__":
    main()
