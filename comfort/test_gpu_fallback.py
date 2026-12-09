"""Check initialization and runtime failures through normal opt-in player commands."""

import argparse
import json
import os
import shutil
from pathlib import Path

import numpy as np
from test_player import eye, run


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("exe", "fault", "finite", "out"):
        parser.add_argument("--" + key, required=True, type=Path)
    args = parser.parse_args()
    args.out.mkdir(parents=True)
    staged = args.out / "player"
    shutil.copytree(args.exe.parent, staged, ignore=shutil.ignore_patterns("parallax_comfort.dll"))
    shutil.copyfile(args.fault, staged / "parallax_comfort.dll")
    results = {}
    for phase in ("memory", "unsupported", "update"):
        root, rows = run(
            staged / args.exe.name,
            args.finite,
            args.out,
            phase,
            ["0 pause", "1.5 comfort on", "1.8 state", "2 pair current", "2.2 play",
             "3.4 state", "3.5 pause", "3.7 seek 2", "4.7 state", "4.8 quit"],
            env=dict(os.environ, PARALLAX_TEST_FAULT=phase),
        )
        state, playing, sought = [r["data"] for r in rows if r["kind"] == "state"]
        same = [
            bool(np.array_equal(eye(root, "current-off", s), eye(root, "current-on", s)))
            for s in "LR"
        ]
        results[phase] = {
            "status": state["ComfortStatus"],
            "requested": state["comfortOn"],
            "original_exact": same,
            "new_playing_frames": playing["Frames"] - state["Frames"],
            "playing_position": playing["media"]["Position"],
            "paused_seek_position": sought["media"]["Position"],
            "errors": [
                r["data"] for r in rows if r["kind"] in ("comfort-unavailable", "comfort-gpu-error")
            ],
        }
        assert state["ComfortStatus"] == "Unavailable" and not state["comfortOn"] and all(same)
        assert results[phase]["new_playing_frames"] > 0 and playing["media"]["Position"] > 0
        assert sought["media"]["Paused"] and abs(sought["media"]["Position"] - 2) < .1
    (args.out / "faults.json").write_text(json.dumps(results, indent=2) + "\n")


if __name__ == "__main__":
    main()
