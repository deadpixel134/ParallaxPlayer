"""Measure the normal player's post-shader eye images across every v2 stable interval."""

import argparse
import csv
import json
import subprocess
from pathlib import Path

from test_player import eye, marker_id, paired, quant, run


def measured_gates(report):
    return {
        "stable_relief": report["relief_p95_percent"] >= 20
        and report["on_abs_p95_degrees_canonical"] <= 3,
        "sampled_far_and_references": report["far_min_after_error_px"] >= 0
        and report["counter_changed_pixels_max"] == 0
        and report["direction_changed_pixels_max"] == 0,
        "vertical": report["induced_vertical_abs_px"]["p95"] <= 1
        and report["induced_vertical_abs_px"]["max"] <= 2,
        "sampled_subject_boundaries": max(
            report[k]["max"] for k in ("target_edge_width_max_px", "target_edge_bow_max_px")
        )
        <= 1,
        "consecutive_stable_changes": None
        if report["successive_induced_delta_px"] is None
        else report["successive_induced_delta_px"]["p95"] <= 1,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("exe", "v2", "out", "ffmpeg"):
        parser.add_argument("--" + arg, type=Path, required=True)
    parser.add_argument("--time-scale", type=int, choices=(1, 5), default=1)
    args = parser.parse_args()
    args.out.mkdir(parents=True)
    source = args.v2 / "FiniteFar_180_SBS.mp4"
    replay = args.out / "replay_180_SBS.mp4"
    # Remux video alone. An optional slower timeline gives diagnostic disk captures more headroom.
    subprocess.run(
        [
            str(args.ffmpeg),
            "-loglevel",
            "error",
            "-itsscale",
            str(args.time_scale),
            "-i",
            str(source),
            "-map",
            "0:v:0",
            "-c:v",
            "copy",
            str(replay),
        ],
        check=True,
    )
    intervals = ((30, 65), (120, 143), (165, 191), (210, 287))
    required = {i for a, b in intervals for i in range(a, b + 1)}
    with (args.v2 / "FiniteFar.truth.csv").open() as stream:
        truth = list(csv.DictReader(stream))
    rows = {}

    def collect(directory, shots, mode):
        for shot in shots:
            frame = marker_id(eye(directory, shot + "-off", "L"))
            if frame in required and frame not in rows:
                row = paired(directory, shot, frame, truth)
                row["mode"] = mode
                rows[frame] = row
                row["capture_run"] = directory.name

    for trial in range(1 if args.time_scale == 5 else 9):
        start = 1.6 if args.time_scale == 5 else 2.1 + 0.009 * trial
        # Four readbacks per cue are synchronous diagnostics. Allow display callbacks
        # between captures, then vary capture phase across normal-speed playback runs.
        spacing = 0.05 if args.time_scale == 5 else 0.067
        shots = [f"s{i:03d}" for i in range(495 if args.time_scale == 5 else 80)]
        cues = ["0.05 comfort on", "0.30 subtitle no", "0.75 comfort on"]
        if args.time_scale == 1:
            cues += ["0 pause", "1.6 comfort on", "2 play"]
        cues += [f"{start + i * spacing:.4f} pair {shot}" for i, shot in enumerate(shots)]
        root, _ = run(
            args.exe,
            replay,
            args.out,
            f"continuous{trial}",
            cues + [f"{start + len(shots) * spacing + 0.20:.4f} quit"],
        )
        collect(root, shots, "continuous")
        if rows.keys() == required:
            break
    absent = sorted(required - rows.keys())
    for group in range(0, len(absent), 24):
        ids = absent[group : group + 24]
        cues = ["0 pause", "1.5 subtitle no", "1.6 comfort on"]
        for k, i in enumerate(ids):
            cues += [f"{2 + k} seek {i / 60:.8f}", f"{2.82 + k:.2f} pair f{i}"]
        root, _ = run(args.exe, source, args.out, f"seek{group}", cues + [f"{2 + len(ids)} quit"])
        collect(root, [f"f{i}" for i in ids], "paused")
    assert rows.keys() == required, sorted(required - rows.keys())
    values = [rows[i] for i in sorted(rows)]
    assert all(all(v is not None for v in r["subject"]) for r in values)
    off, on = [quant([abs(r["subject"][j][0]) for r in values]) for j in (0, 1)]
    changes = [
        abs(
            (rows[i]["subject"][1][0] - rows[i]["subject"][0][0])
            - (rows[i - 1]["subject"][1][0] - rows[i - 1]["subject"][0][0])
        )
        for i in required
        if i - 1 in required
        and rows[i]["mode"] == "continuous"
        and rows[i]["capture_run"] == rows[i - 1]["capture_run"]
    ]
    report = {
        "stable_intervals": intervals,
        "unique_frames": len(rows),
        "time_scale": args.time_scale,
        "continuous": len(rows) - len(absent),
        "paused": len(absent),
        "units": "720-pixel-wide eye, normalized from 512-square post-shader renders",
        "off_abs_px": off,
        "on_abs_px": on,
        "relief_p95_percent": 100 * (1 - on["p95"] / off["p95"]),
        "on_abs_p95_degrees_canonical": on["p95"] / 4,
        "induced_vertical_abs_px": quant(
            [abs(r["subject"][1][1] - r["subject"][0][1]) for r in values]
        ),
        "successive_induced_delta_px": quant(changes) if changes else None,
        "far_min_px": min(r["sampled_far_min_px"] for r in values),
        "far_off_max_error_px": max(r["sampled_far_off_max_error_px"] for r in values),
        "counter_changed_pixels_max": max(max(r["counter_changed_pixels"]) for r in values),
        "direction_changed_pixels_max": max(max(r["direction_glyph_changed"]) for r in values),
    }
    report["far_min_after_error_px"] = report["far_min_px"] - report["far_off_max_error_px"]
    for key in ("target_edge_width_max_px", "target_edge_bow_max_px"):
        report[key] = quant([r[key] for r in values if key in r])
    report["measured_gates"] = measured_gates(report)
    with (args.out / "frames.csv").open("w", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(
            (
                "id",
                "mode",
                "off_dx",
                "on_dx",
                "off_dy",
                "on_dy",
                "far_min",
                "width_error",
                "bow",
                "counter_changed_l",
                "counter_changed_r",
                "direction_changed_l",
                "direction_changed_r",
            )
        )
        for r in values:
            a, b = r["subject"]
            writer.writerow(
                (
                    r["frame"],
                    r["mode"],
                    a[0],
                    b[0],
                    a[1],
                    b[1],
                    r["sampled_far_min_px"],
                    r.get("target_edge_width_max_px"),
                    r.get("target_edge_bow_max_px"),
                    *r["counter_changed_pixels"],
                    *r["direction_glyph_changed"],
                )
            )
    (args.out / "summary.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
