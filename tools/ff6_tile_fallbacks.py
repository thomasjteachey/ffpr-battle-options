"""Apply FFVI field tile fallbacks to a version 4 SNES Tiles table.

The atlas data is kept byte for byte, including the look indexes shared with
the baked tile art. Use the result with the input table's art file.
"""

import argparse
import gzip
import io
from pathlib import Path
import struct


# Thamasa's burning house draws the floor on BG3. The existing renderer
# cannot reproduce that layer, so keep the PR art and its chest animations.
KEEP_PR = {"Map_30541#416", "Map_30541#418", "Map_30541#419"}


def remove_atlases(table):
    stream = io.BytesIO(gzip.decompress(table))

    def take(fmt):
        return struct.unpack(fmt, stream.read(struct.calcsize(fmt)))

    if stream.read(10) != b"SNESCELL\x04\x06":
        raise ValueError("Expected a version 4 FFVI SNES Tiles table")
    stream.seek(take("<B")[0] * 12, io.SEEK_CUR)  # ROM checks
    for _ in range(take("<H")[0]):
        stream.seek(take("<B")[0] * 2 + 8, io.SEEK_CUR)  # look key and checksums
    header = stream.getvalue()[:stream.tell()]
    count, = take("<H")
    rows, removed = [], set()
    for _ in range(count):
        start = stream.tell()
        name = stream.read(take("<B")[0]).decode("utf-8")
        for _ in range(take("<HHHHH")[-1]):
            stream.seek(take("<HBHHHBB")[-1] * 2, io.SEEK_CUR)
        for _ in range(take("<B")[0]):
            stream.seek(take("<B")[0] + 4, io.SEEK_CUR)  # layer name and checksum
            stream.seek(take("<I")[0] * 6, io.SEEK_CUR)  # cell redirects
        stream.seek(take("<BH")[1] * 4, io.SEEK_CUR)  # hidden effect coordinates
        if name in KEEP_PR:
            removed.add(name)
        else:
            rows.append(stream.getvalue()[start:stream.tell()])
    if stream.tell() != len(stream.getvalue()) or count - len(rows) != len(removed):
        raise ValueError("Unexpected atlas data")
    if removed != KEEP_PR:
        raise ValueError(f"Missing atlases: {sorted(KEEP_PR - removed)}")
    return gzip.compress(header + struct.pack("<H", len(rows)) + b"".join(rows), mtime=0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.input.resolve() == args.output.resolve():
        parser.error("Use a separate output path")
    args.output.write_bytes(remove_atlases(args.input.read_bytes()))
