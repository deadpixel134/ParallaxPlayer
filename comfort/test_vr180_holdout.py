"""Measure the published player's actual eye output on an independently supplied VR180 clip."""

import argparse
import json
import zipfile
from pathlib import Path

import cv2
import numpy as np
from test_budget_player import digest, encode, kinds, measure
from test_player import eye, paired, run


def encode_eth3d(mono, stereo, ffmpeg, movie):
    # ETH3D labels rgb2 "left" and rgb "right". T_1_2 transforms left into right.
    with zipfile.ZipFile(mono) as right, zipfile.ZipFile(stereo) as left:
        prefix = next(n.rsplit("/", 1)[0] for n in right.namelist() if n.endswith("/calibration.txt"))
        extrinsics = np.loadtxt(left.open(prefix + "/extrinsics_1_2.txt"))
        times = sorted(Path(n).stem for n in right.namelist() if "/rgb/" in n and n.endswith(".png"))
        assert times == sorted(Path(n).stem for n in left.namelist() if "/rgb2/" in n and n.endswith(".png"))

        def read_pair(stamp):
            paths = [(left, "rgb2"), (right, "rgb")]
            return [cv2.imdecode(np.frombuffer(z.read(f"{prefix}/{eye}/{stamp}.png"), np.uint8),
                                 cv2.IMREAD_COLOR) for z, eye in paths]

        h, w = read_pair(times[0])[0].shape[:2]
        intrinsics = []
        for archive, filename in [(left, "calibration2.txt"), (right, "calibration.txt")]:
            fx, fy, cx, cy = np.loadtxt(archive.open(f"{prefix}/{filename}"))
            intrinsics.append(np.array([[fx, 0, cx], [0, fy, cy], [0, 0, 1]]))
        kl, kr = intrinsics
        rl, rr, pl, pr, *_ = cv2.stereoRectify(
            kl, None, kr, None, (w, h), extrinsics[:, :3], extrinsics[:, 3], alpha=0)
        maps = [cv2.initUndistortRectifyMap(k, None, r, p, (w, h), cv2.CV_32FC1)
                for k, r, p in [(kl, rl, pl), (kr, rr, pr)]]

        def frames():
            for stamp in times:
                yield np.hstack([cv2.remap(im, *mapping, cv2.INTER_LINEAR)
                                 for im, mapping in zip(read_pair(stamp), maps)])

        fps = round(1 / np.median(np.diff(np.asarray(times, dtype=float))))
        encode(movie, frames(), fps, ffmpeg)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("exe", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--movie", type=Path)
    source.add_argument("--eth3d", type=Path, nargs=2, metavar=("MONO_ZIP", "STEREO_ZIP"))
    parser.add_argument("--ffmpeg", type=Path)
    args = parser.parse_args()
    args.out.mkdir(parents=True)
    if args.eth3d:
        if not args.ffmpeg:
            parser.error("--eth3d requires --ffmpeg")
        args.movie = args.out / "Rectified_180_SBS.mp4"
        encode_eth3d(*args.eth3d, args.ffmpeg, args.movie)
    video = cv2.VideoCapture(str(args.movie))
    frames = round(video.get(cv2.CAP_PROP_FRAME_COUNT))
    fps = video.get(cv2.CAP_PROP_FPS)
    if not video.isOpened() or frames < 3 or not np.isfinite(fps) or fps <= 0:
        raise ValueError(f"Cannot read a timed moving sequence from {args.movie}")
    duration = frames / fps
    size = [round(video.get(prop)) for prop in (cv2.CAP_PROP_FRAME_WIDTH, cv2.CAP_PROP_FRAME_HEIGHT)]
    video.release()
    labels = ["a", "b", "c"]
    captures = [f"{2 + duration * f:.3f} pair {label}" for f, label in zip((.2, .5, .8), labels)]
    root, rows = run(args.exe, args.movie, args.out, "playback", [
        "0 pause", "1 projection VR180", "1.1 layout SBS", "1.5 comfort on", "1.8 state",
        "2 play", *captures, f"{2.3 + duration:.3f} quit",
    ])
    state = kinds(rows, "state")[0]
    assert state["comfortOn"] and state["projection"] == "VR180" and state["layout"] == "SBS"
    stats = measure(rows, None, "playback")
    originals = [eye(root, label + "-off", "L") for label in labels]
    motion = [int(np.any(a != b, axis=2).sum()) for a, b in zip(originals, originals[1:])]
    assert min(motion) > 0
    assert stats["action"].get("issue", 0) and stats["max_outstanding"] <= 2
    report = dict(
        source=args.movie.name, frames=frames, fps=fps, dimensions=size,
        hashes={p.name: digest(p) for p in (*(args.eth3d or []), args.movie, args.exe.with_suffix(".dll"),
                                             args.exe.parent / "parallax_comfort.dll")},
        motion_changed_pixels=motion, pairs={label: paired(root, label) for label in labels},
        measurements=stats,
    )
    (args.out / "holdout.json").write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    main()
