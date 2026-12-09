"""Check whole-eye alignment at the center and at zero-disparity background patches."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile

import cv2
import numpy as np


def verify(exe, folder):
    rng = np.random.default_rng(42)
    left = cv2.resize(rng.integers(0, 255, (160, 160), np.uint8), (512, 512))
    right = left.copy()
    right[:, 160:352] = left[:, 172:364]
    frame = cv2.cvtColor(np.hstack([left, right]), cv2.COLOR_GRAY2BGR)
    movie = folder / "target_VR180_SBS.avi"
    writer = cv2.VideoWriter(str(movie), cv2.VideoWriter_fourcc(*"MJPG"), 24, (1024, 512))
    assert writer.isOpened()
    for _ in range(96):
        writer.write(frame)
    writer.release()
    script = folder / "steps.txt"
    script.write_text("1 pause\n1.3 comfort off\n1.6 unwrap orig\n2 comfort on\n"
                      "3.6 unwrap gentle\n3.8 comfort-strength 100\n3.8 comfort-sensitivity 2\n"
                      "4.6 unwrap aligned\n4.8 swap on\n5.2 comfort off\n5.5 unwrap swapped\n"
                      "5.8 comfort on\n7 unwrap reverse\n7.2 quit\n", encoding="utf-8")
    profile = folder / "profile"
    subprocess.run([str(exe), "--simulator", "--file", str(movie), "--script", str(script),
                    "--profile", str(profile), "--dump-dir", str(folder), "--seconds", "10"],
                   check=True, timeout=30, stdout=subprocess.DEVNULL)
    magnitudes = {}
    for baseline, corrected, direction in [("orig", "gentle", 1), ("orig", "aligned", 1), ("swapped", "reverse", -1)]:
        for eye, sign in [("L", -direction), ("R", direction)]:
            orig, aligned = [cv2.imread(str(folder / f"{name}-{eye}.ppm"), cv2.IMREAD_GRAYSCALE)
                             for name in (baseline, corrected)]
            shifts = []
            for x in (50, 236, 420):
                patch = orig[215:270, x:x + 36]
                scores = cv2.matchTemplate(aligned[215:270, x-18:x+54], patch, cv2.TM_CCOEFF_NORMED)
                _, confidence, _, (peak, _) = cv2.minMaxLoc(scores)
                shifts.append(peak-18)
                assert confidence > .85
            minimum = 1 if corrected == "gentle" else 3
            assert all(minimum <= sign * shift <= 10 for shift in shifts), (corrected, eye, shifts)
            assert max(shifts)-min(shifts) <= 1, shifts
            magnitudes[corrected, eye] = abs(shifts[1])
            print(corrected, eye, shifts)
    for eye in ("L", "R"):
        assert abs(magnitudes["gentle", eye] - .2 * magnitudes["aligned", eye]) <= .5
    log = folder / "relaunch.jsonl"
    subprocess.run([str(exe), "--simulator", "--seconds", "1", "--profile", str(profile), "--log", str(log)],
                   check=True, timeout=30, stdout=subprocess.DEVNULL)
    metrics = next(event["data"]["metrics"] for event in map(json.loads, log.read_text(encoding="utf-8-sig").splitlines())
                   if event["kind"] == "exit")
    assert (metrics["ComfortStrength"], metrics["ComfortSensitivity"]) == (100, 2)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    args = parser.parse_args()
    exe = args.exe.resolve(strict=True)
    with tempfile.TemporaryDirectory(dir=exe.parent.parent) as work:
        verify(exe, Path(work))

