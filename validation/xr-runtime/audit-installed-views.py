"""Independently reread the four captured projection-view pairs from a normal installation."""

import argparse
import hashlib
import json
import subprocess
import sys
from pathlib import Path

import cv2
import numpy as np


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def verify_view_pair(folder, player, decoder, output, mode):
    request = read(folder / "request.json")
    capture = read(folder / "result.json")
    hashes = read(folder / "inputs.json")
    assert Path(request["player"]).resolve() == player.resolve()
    assert capture["exit"] == 0 and not capture["timeout"] and capture["submittedManifest"]
    assert any("Meta XR Simulator" in line for line in capture["runtime"])
    for name in ("ParallaxPlayer.exe", "ParallaxPlayer.dll", "parallax_comfort.dll"):
        assert hashes[name] == digest(player.parent / name)
    assert hashes["video.hlsl.sks"] == digest(player.parent / "Assets/video.hlsl.sks")
    media = Path(request["media"])
    manifest = Path(request["manifest"])
    assert digest(media) == hashes[media.name] and digest(manifest) == hashes[manifest.name]

    order = ["R", "L"] if mode == "swap" else ["L", "R"]
    layout = "tb" if mode == "tb" else "sbs"
    command = [sys.executable, "-B", str(decoder), str(folder), str(media), "--layout", layout]
    if mode == "swap":
        command.append("--swap")
    # The decoder samples the eight original PPMs using the submitted FOV and pose,
    # then checks each result against a fresh decode of the source video.
    decoded = json.loads(subprocess.check_output(command, text=True))
    assert decoded["source_frame"] == 135 and abs(decoded["source_pts_ms"] - 2250) < .01
    assert [v["marker"]["eye"] for v in decoded["views"]] == order
    for i, view in enumerate(decoded["views"]):
        assert view["marker"]["frame"] == 135 and view["submission"]["xr_frame"] == "160"
        path = folder / f"view-{i}.ppm"
        pixels = cv2.imread(str(path))
        archive = output / f"{mode}-view-{i}.png"
        assert cv2.imwrite(str(archive), pixels, [cv2.IMWRITE_PNG_COMPRESSION, 6])
        assert np.array_equal(pixels, cv2.imread(str(archive)))
        view["lossless_png"] = {"file": archive.name, "sha256": digest(archive)}

    journal = [json.loads(line) for line in (folder / "events.jsonl").read_text(
        encoding="utf-8-sig").splitlines()]
    metrics = next(r["data"]["metrics"] for r in reversed(journal) if r["kind"] == "sample")
    tracked = ("ComfortStatus", "comfortOn", "projection", "layout", "swap", "presentedOffset")
    last = {key: metrics[key] for key in tracked}
    enabled = mode == "comfort"
    assert last["projection"] == "VR180" and last["layout"].lower() == layout
    assert last["swap"] == (mode == "swap") and last["comfortOn"] == enabled
    assert last["ComfortStatus"] == ("Applied" if enabled else "Off")
    assert last["presentedOffset"]["LocalWarp"] == enabled
    return dict(decoded=decoded, inputs=hashes, runtime=capture, last_state=last,
                gpu=[r["data"] for r in journal if r["kind"] == "comfort-gpu-frame"],
                journal_sha256=digest(folder / "events.jsonl"),
                submission_sha256=digest(folder / "submitted.csv"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("captures", "player", "decoder", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=False)
    cv2.setNumThreads(1)
    cases = {mode: verify_view_pair(args.captures / mode, args.player, args.decoder, args.out, mode)
             for mode in ("normal", "comfort", "tb", "swap")}
    assert cases["normal"]["decoded"]["source_sha256"] == cases["comfort"]["decoded"]["source_sha256"]
    assert cases["comfort"]["gpu"][-1]["Coverage"] > 0
    counts = []
    for i in range(2):
        original, corrected = (cv2.imread(str(args.out / f"{mode}-view-{i}.png"))
                               for mode in ("normal", "comfort"))
        a, b = (cases[mode]["decoded"]["views"][i]["submission"] for mode in ("normal", "comfort"))
        for key in ("x", "y", "w", "h", "eye_x", "eye_y", "eye_z", "qx", "qy", "qz", "qw",
                    "fov_left", "fov_right", "fov_up", "fov_down"):
            assert a[key] == b[key], (i, key, a[key], b[key])
        counts.append(int(np.count_nonzero(np.any(original != corrected, axis=2))))
    assert min(counts) > 0
    report = dict(installed_player=str(args.player.resolve()), captured_at=str(args.captures.resolve()),
                  build=read(args.player.parent / "build-info.json"), decoder_sha256=digest(args.decoder),
                  runs=cases, changed_rgb_pixels_per_view=counts)
    (args.out / "submitted-eyes.json").write_text(json.dumps(report, indent=2) + "\n")
    print("Changed RGB pixels in submitted views 0 and 1:", *counts)


if __name__ == "__main__":
    main()
