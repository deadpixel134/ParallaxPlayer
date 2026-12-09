"""Read the R glyph and frame bits from the Parallax desktop capture series."""

import argparse
import json
from pathlib import Path

from PIL import Image


def observations(directory):
    results = []
    # Measured on the 984x661 simulator view in the Windows client capture.
    columns = [413, 434, 454, 475, 495, 516, 536, 557, 578, 599]
    for path in sorted(directory.glob("frame-*.png")):
        with Image.open(path) as capture:
            eye = capture.convert("L")
        if eye.width < 658 or eye.height < 10:
            continue
        if eye.getpixel((380, 9)) >= 32 or min(eye.getpixel((644, 9)), eye.getpixel((657, 9))) < 200:
            continue
        bits = [eye.getpixel((x, 9)) for x in columns]
        if any(32 <= bit <= 200 for bit in bits):
            continue
        frame_id = sum((value > 200) << index for index, value in enumerate(bits))
        if frame_id < 480:
            results.append({"capture": path.name, "source_eye": "R", "frame_id": frame_id})
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    results = observations(args.directory)
    frame_ids = [result["frame_id"] for result in results]
    if len(set(frame_ids)) < 3 or frame_ids != sorted(frame_ids) or frame_ids[-1] != 479:
        raise SystemExit(f"Expected progressing right-eye IDs ending at 479, got {frame_ids}")
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    main()
