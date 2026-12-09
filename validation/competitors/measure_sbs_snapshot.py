"""Identify eye markers and frame IDs in a LibVLC SBS video snapshot."""

import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def video_snapshot(path):
    image = cv2.imdecode(np.frombuffer(path.read_bytes(), dtype=np.uint8), cv2.IMREAD_GRAYSCALE)
    if image is None or image.shape != (720, 1440):
        raise ValueError("expected a flat 1440 by 720 v2 SBS snapshot")
    left, right = np.split(image, 2, axis=1)
    readings = {}
    for eye, pixels in (("left", left), ("right", right)):
        frame = sum((int(pixels[268, 318 + bit * 11]) > 128) << bit for bit in range(10))
        flash = bool(pixels[270, 277] > 160)
        if (pixels[270, 301] >= 32 or pixels[263, 439] <= 155
                or (pixels[263, 442] > 155) != (eye == "right")
                or frame >= 480 or flash != (frame % 60 < 3)):
            raise ValueError(f"v2 eye/flash/reference validation failed in {eye} eye")
        readings[eye] = frame
    if readings["left"] != readings["right"]:
        raise ValueError("stereo frame IDs differ")
    return readings


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("snapshot", type=Path)
    args = parser.parse_args()
    try:
        print(json.dumps(video_snapshot(args.snapshot), indent=2))
    except ValueError as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
