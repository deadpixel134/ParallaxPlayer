"""Decode the V2 finite-far fixture's marker in two submitted OpenXR views."""

import argparse
import csv
import hashlib
import json
import math
from pathlib import Path

import cv2
import numpy as np


GLYPHS = {
    "L": ("100", "100", "100", "100", "111"),
    "R": ("110", "101", "110", "101", "101"),
}


def sha(path):
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").hexdigest()


def read_marker(image, coordinate):
    def measure(x, y):
        px, py = coordinate(260 + x, 252 + y)
        row, col = round(py), round(px)
        if not (2 <= row < image.shape[0] - 2 and 2 <= col < image.shape[1] - 2):
            raise ValueError("marker sample falls outside the view")
        return int(np.median(image[row - 1:row + 2, col - 1:col + 2]))

    black = measure(41, 18)
    white = measure(179, 11)
    if white - black < 80:
        raise ValueError(f"insufficient marker contrast: {black=}, {white=}")
    threshold = (black + white) / 2
    bits = [measure(58 + i * 11, 16) for i in range(10)]
    margin = min(abs(level - threshold) for level in bits)
    if margin < (white - black) * 0.22:
        raise ValueError(f"ambiguous frame bits: {bits=}, {threshold=}")
    glyph = tuple("".join("1" if measure(179 + x * 3, 11 + y * 3) > threshold else "0"
                          for x in range(3)) for y in range(5))
    labels = [eye for eye, pattern in GLYPHS.items() if glyph == pattern]
    frame = sum(1 << i for i, bit in enumerate(bits) if bit > threshold)
    if len(labels) != 1 or frame >= 480:
        raise ValueError(f"unrecognized marker: {glyph=}, {bits=}, {frame=}")
    return {"eye": labels[0], "frame": frame, "black": black, "white": white,
            "bit_threshold_margin": margin, "bits": bits}


def projector(view, offset_x=0, offset_y=0):
    orientation = np.array([float(view[k]) for k in ("qx", "qy", "qz", "qw")])
    if not np.allclose(orientation, [0, 0, 0, 1], atol=0.001):
        raise ValueError("the decoder expects the simulator's default unrotated pose")
    left, right, up, down = (math.tan(float(view[f"fov_{side}"])) for side in ("left", "right", "up", "down"))
    width, height = (int(view[k]) for k in ("w", "h"))
    # Video shader maps the inside of a 30 m cube to an equirectangular image.
    # At this marker both rays hit the front face 15 m from the centered anchor.
    eye_x = float(view["eye_x"])

    def project(x, y):
        yaw = math.pi * ((x + 0.5) / 720 - 0.5)
        pitch = math.pi * (0.5 - (y + 0.5) / 720)
        tx = math.tan(yaw) - eye_x / 15
        ty = math.tan(pitch) / math.cos(yaw)
        return ((tx - left) / (right - left) * width - 0.5 + offset_x,
                (up - ty) / (up - down) * height - 0.5 + offset_y)

    return project


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path)
    parser.add_argument("source", type=Path)
    parser.add_argument("--layout", choices=["sbs", "tb"], default="sbs")
    parser.add_argument("--swap", action="store_true")
    parser.add_argument("--offsets", type=int, nargs=4, default=[0, 0, 0, 0],
                        metavar=("L_DX", "L_DY", "R_DX", "R_DY"),
                        help="recorded fixture registration correction in captured pixels")
    parser.add_argument("--marker-strip", type=Path)
    args = parser.parse_args()
    with (args.capture / "submitted.csv").open() as data:
        views = list(csv.DictReader(data))
    if len(views) != 2 or [row["view"] for row in views] != ["0", "1"] or any(
            row["xr_result"] != "0" for row in views):
        raise SystemExit("expected the two views of one successful xrEndFrame")
    if views[0]["display_time"] != views[1]["display_time"]:
        raise SystemExit("views belong to different submissions")
    if [row["array_index"] for row in views] != ["0", "1"]:
        raise SystemExit("the selected views did not use the expected separate array slices")

    results, strips = [], []
    for index, view in enumerate(views):
        path = args.capture / f"view-{index}.ppm"
        image = cv2.imread(str(path))
        if image is None or image.shape[:2] != (int(view["h"]), int(view["w"])):
            raise SystemExit(f"capture dimensions differ from submitted rect: {path}")
        project = projector(view, *args.offsets[index * 2:index * 2 + 2])
        marker = read_marker(cv2.cvtColor(image, cv2.COLOR_BGR2GRAY), project)
        results.append({"submission": view, "sha256": sha(path), "marker": marker})
        if args.marker_strip:
            yy, xx = np.indices((36, 200), dtype=np.float32)
            samples = np.array([project(x + 260, y + 252) for x, y in zip(xx.ravel(), yy.ravel())],
                               dtype=np.float32).reshape(36, 200, 2)
            strips.append(cv2.remap(image, samples[:, :, 0], samples[:, :, 1], cv2.INTER_LINEAR))

    ids = [row["marker"]["frame"] for row in results]
    observed_labels = [row["marker"]["eye"] for row in results]
    if ids[0] != ids[1]:
        raise SystemExit(f"stereo views carry different source frame IDs: {ids}")
    video = cv2.VideoCapture(str(args.source))
    try:
        video.set(cv2.CAP_PROP_POS_FRAMES, ids[0])
        ok, decoded = video.read()
        if not ok:
            raise SystemExit("could not decode the reference frame from source")
        source_pts_ms = video.get(cv2.CAP_PROP_POS_MSEC)
        source = cv2.cvtColor(decoded, cv2.COLOR_BGR2GRAY)
    finally:
        video.release()
    expected_shape = (720, 1440) if args.layout == "sbs" else (1440, 720)
    if source.shape != expected_shape:
        raise SystemExit(f"expected the V2 {args.layout} dimensions, got {source.shape}")
    reference = [read_marker(source, lambda x, y, i=i: (x + 720 * i, y) if args.layout == "sbs"
                             else (x, y + 720 * i)) for i in range(2)]
    if args.swap:
        reference.reverse()
    if [(row["eye"], row["frame"]) for row in reference] != list(zip(observed_labels, ids)):
        raise SystemExit(f"submitted markers differ from source: {observed_labels=}, {ids=}, {reference=}")
    if args.marker_strip and not cv2.imwrite(str(args.marker_strip), np.vstack(strips)):
        raise SystemExit("could not save marker strips")
    print(json.dumps({"source_sha256": sha(args.source), "layout": args.layout, "swap": args.swap,
                      "source_frame": ids[0], "source_pts_ms": source_pts_ms,
                      "expected": reference, "views": results}, indent=2))


if __name__ == "__main__":
    main()
