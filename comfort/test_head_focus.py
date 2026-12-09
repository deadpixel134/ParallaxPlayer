"""Replay a near object on each side against a textured far layer on the D3D11 player backend."""
import argparse
import csv
import io
from pathlib import Path
import struct
import subprocess
import tempfile

import numpy as np


def stereo_frame(background, foreground, center_x):
    eyes = []
    for sign in (1, -1):
        eye = np.roll(background, sign * 4, axis=1)
        region = slice(center_x + sign * 10 - 46, center_x + sign * 10 + 46)
        eye[80:160, region] = np.roll(foreground, sign * 10, axis=1)[80:160, region]
        eyes.append(eye)
    rgba = np.repeat(np.concatenate(eyes, axis=1)[:, :, None], 4, axis=2)
    rgba[:, :, 3] = 255
    return rgba.tobytes()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("replay", type=Path)
    args = parser.parse_args()
    rng = np.random.default_rng(731)
    width, height = 480, 240
    background, foreground = [rng.integers(20, 235, (height, width), dtype=np.uint8) for _ in range(2)]
    with tempfile.TemporaryDirectory() as directory:
        source = Path(directory) / "source.bin"
        track = Path(directory) / "focus.txt"
        expected = []
        with source.open("wb") as stream, track.open("w") as poses:
            stream.write(struct.pack("<III", width * 2, height, 8))
            for subject in (.25, .75):
                pixels = stereo_frame(background, foreground, round(subject * width))
                for focus in (.25, .5, .75, -1):
                    expected.append(subject == focus)
                    poses.write(f"{focus} {0.5 if focus >= 0 else -1}\n")
                    stream.write(struct.pack("<I", 2) + pixels)
        result = subprocess.run([args.replay.resolve(), source, track], capture_output=True, text=True,
                                timeout=30, check=True)
        rows = list(csv.DictReader(io.StringIO(result.stdout)))
        for row, near in zip(rows, expected, strict=True):
            if near:
                assert float(row["center720"]) > 2, row
            else:
                assert float(row["peak720"]) < .1, row
        print(result.stdout, end="")


if __name__ == "__main__":
    main()
