"""Compare two completed Meta XR eye-layer captures of the same paused stereo source."""

import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def compare(original, enabled):
    result = {}
    for mode, root in (("original", original), ("enabled", enabled)):
        decoded = read(root / "decoded.json")
        journal = [json.loads(line) for line in (root / "events.jsonl").read_text(
            encoding="utf-8-sig").splitlines()]
        states = [row["data"]["metrics"] for row in journal if row["kind"] == "sample"]
        assert [v["marker"]["eye"] for v in decoded["views"]] == ["L", "R"]
        assert all(v["marker"]["frame"] == 135 for v in decoded["views"])
        result[mode] = dict(decoded=decoded, hashes=read(root / "inputs.json"),
                            runtime=read(root / "result.json"), status=states[-1]["ComfortStatus"],
                            observations=[row["data"] for row in journal if row["kind"] == "comfort-gpu-frame"])
    counts = []
    for i in range(2):
        a, b = (cv2.imread(str(p / f"view-{i}.ppm")) for p in (original, enabled))
        assert a is not None and b is not None and a.shape == b.shape
        counts.append(int(np.any(a != b, axis=2).sum()))
    result["changed_pixels"] = counts
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("original", "enabled", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    result = compare(args.original, args.enabled)
    args.out.write_text(json.dumps(result, indent=2) + "\n")
    assert result["enabled"]["status"] == "Applied" and min(result["changed_pixels"]) > 0


if __name__ == "__main__":
    main()
