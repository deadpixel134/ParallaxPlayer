"""Replay current and changed stereo images synchronously through the production D3D11 DLL."""

import argparse
import csv
import io
import itertools
import json
import struct
import subprocess
import tempfile
from pathlib import Path

import cv2


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("exe", "finite", "out"):
        parser.add_argument("--" + arg, type=Path, required=True)
    parser.add_argument(
        "--low-only",
        action="store_true",
        help="Use three independent source IDs for a full-resolution disappearance test",
    )
    args = parser.parse_args()
    cap = cv2.VideoCapture(str(args.finite))
    frames = {}
    wanted = [299, 300, 301] if args.low_only else [*range(65, 88), 135, 300, 301]
    previous = -2
    for i in wanted:
        if i != previous + 1:
            cap.set(cv2.CAP_PROP_POS_FRAMES, i)
        ok, im = cap.read()
        assert ok
        frames[i] = cv2.cvtColor(im, cv2.COLOR_BGR2RGBA)
        previous = i
    cap.release()
    stable = frames[299 if args.low_only else 65]
    records = []

    def add(name, frame, flags=0):
        records.append((name, frame, flags))

    add("initial-paused", stable, 3)
    if args.low_only:
        for i in (300, 301):
            add(f"low-{i}", frames[i])
    else:
        add("unchanged", stable)
        for i in range(66, 88):
            add(f"veto-{i}", frames[i])
        add("reset-paused", stable, 3)
        for i in range(10):
            add(f"budget-release-{i}", stable, 4)
        add("low-reset", stable, 3)
        for i in (300, 301):
            add(f"low-{i}", frames[i])
        # Make the outer quarters of the two eyes coincide, keeping the central
        # foreground intact. Alternate the peripheral constraint on single frames.
        infinity = stable.copy()
        half = infinity.shape[1] // 2
        for begin, end in [(0, half // 4), (3 * half // 4, half)]:
            infinity[:, half + begin : half + end] = stable[:, begin:end]
        add("far-reset", stable, 3)
        for i in range(3):
            add(f"far-unsafe-{i}", infinity)
            add(f"far-unconfirmed-{i}", stable)
        add("far-confirmed", stable)
        # The installed XR trace issued flags 3, then 6 on a paused repaint after a
        # 1.491 ms cold timing. A completed, admitted repaint must still use its geometry.
        add("paused-135-on", frames[135], 3)
        add("paused-135-repaint-release", frames[135], 6)
        add("paused-invalid-repaint-release", frames[300], 6)
        for side in ("right", "left"):
            add("reset-" + side, stable, 3)
            image = stable.copy()
            half = image.shape[1] // 2
            eye = image[:, half:] if side == "right" else image[:, :half]
            eye[:, :, :3] = 255 - eye[:, :, :3]
            add("change-" + side, image)
    with tempfile.TemporaryDirectory() as td:
        raw = Path(td) / "replay.rgba"
        with raw.open("wb") as f:
            f.write(struct.pack("<III", stable.shape[1], stable.shape[0], len(records)))
            for _, im, flags in records:
                f.write(struct.pack("<I", flags))
                f.write(im.tobytes())
        output = subprocess.check_output([args.exe, raw], text=True)
    rows = [
        dict(case=r[0], **{k: float(v) for k, v in obs.items()})
        for r, obs in zip(records, csv.DictReader(io.StringIO(output)), strict=True)
    ]
    args.out.write_text(json.dumps(rows, indent=2) + "\n")
    assert rows[0]["center720"] > 5
    release_cases = [] if args.low_only else ["budget-release", "veto"]
    for prefix in release_cases:
        transition = [r for r in rows if r["case"].startswith(prefix)]
        series = [rows[0]["center720"], *(r["center720"] for r in transition)]
        assert 0 < series[1] < series[0] and series[-1] == 0, (prefix, series)
        assert all(a >= b for a, b in itertools.pairwise(series)), (prefix, series)
        assert max(a - b for a, b in itertools.pairwise(series)) < 2, (prefix, series)
        assert max(r["max_tile_step720"] for r in transition) < 2, prefix
        # Six 60 Hz source periods, measured from the last full frame.
        assert series.index(0) <= 6, (prefix, series)
    for r in rows:
        if r["case"] in ("low-300", "low-301"):
            assert r["peak720"] == 0, r
        if r["case"].startswith("change-"):
            assert r["status"] == 2 and r["peak720"] == 0, r
        if r["case"].startswith(("far-unsafe-", "far-unconfirmed-")):
            assert r["status"] != 2 and r["peak720"] == 0, r
        if r["case"] == "far-confirmed":
            assert 0 < r["center720"] < 2, r
        if r["case"].startswith("paused-135"):
            assert r["center720"] > 9 and r["coverage"] > .8, r
        if r["case"] == "paused-invalid-repaint-release":
            assert r["peak720"] == 0, r


if __name__ == "__main__":
    main()
