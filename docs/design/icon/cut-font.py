#!/usr/bin/env python3
"""Cuts Google Sans to the scripts Curio ships it for. The rest of Unicode comes from the Windows fonts.

    python3 -I docs/design/icon/cut-font.py OUT_DIR SOURCE.ttf...

The sources are the static TTF files Google Fonts serves (THIRD-PARTY.md gives their SHA-256). They come from
https://fonts.googleapis.com/css2?family=Google+Sans:wght@400;500;600;700 asked with an old, plain user agent. Each result is
OUT_DIR/GoogleSans-<weight>.ttf; names, weight classes, kerning and ligatures stay. The licence reserves no font name, so a
cut file may keep it. Needs fontTools (the Google Sans files here were cut with 4.69.1).
"""
import sys
from pathlib import Path

from fontTools import subset
from fontTools.otlLib.optimize.gpos import compact

# Latin, Greek and Cyrillic with their extensions, combining marks, punctuation, money, letter-like signs, numbers,
# arrows, mathematics, shapes, ligatures and the replacement character.
UNICODES = (
    "U+0000-036F,U+0370-03FF,U+0400-052F,U+1C80-1C8F,U+1D00-1DBF,U+1E00-1FFF,U+2000-22FF,U+2300-23FF,U+25A0-25FF,"
    "U+2600-26FF,U+2700-27BF,U+2C60-2C7F,U+2DE0-2DFF,U+A640-A69F,U+A720-A7FF,U+FB00-FB06,U+FE20-FE2F,U+FEFF,U+FFFD"
)


def cut(source: Path, out: Path) -> Path:
    options = subset.Options()
    options.layout_features = ["*"]
    options.name_IDs = ["*"]
    options.name_languages = ["*"]
    options.notdef_outline = True
    # The same input gives the same bytes: the date in the file is the source's.
    options.recalc_timestamp = False
    font = subset.load_font(str(source), options)
    cutter = subset.Subsetter(options)
    cutter.populate(unicodes=subset.parse_unicodes(UNICODES))
    cutter.subset(font)
    # The kerning tables packed as closely as they go: the same adjustments in fewer bytes.
    compact(font, 9)
    result = out / f"GoogleSans-{font['OS/2'].usWeightClass}.ttf"
    subset.save_font(font, str(result), options)
    return result


def main() -> None:
    if len(sys.argv) < 3:
        sys.exit(__doc__)
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    for source in sys.argv[2:]:
        result = cut(Path(source), out)
        print(f"{result.name}: {result.stat().st_size} bytes")


if __name__ == "__main__":
    main()
