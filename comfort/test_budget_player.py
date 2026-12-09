"""Measure the production D3D11 path. See RESULTS-budget.md for fixture sources and invocation."""

import argparse
import csv
import gzip
import hashlib
import itertools
import json
import subprocess
import threading
import time
import zipfile
from collections import Counter
from pathlib import Path

import cv2
import numpy as np
import psutil
from test_player import eye, paired, run, source_marker_ids


def p95(values):
    return (
        round(float(np.percentile(values, 95, method="inverted_cdf")), 4) if len(values) else None
    )


def kinds(rows, kind):
    return [r["data"] for r in rows if r["kind"] == kind]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def encode(path, frames, fps, ffmpeg):
    first = next(frames)
    h, w = first.shape[:2]
    command = [
        ffmpeg,
        "-loglevel",
        "error",
        "-y",
        "-f",
        "rawvideo",
        "-s",
        f"{w}x{h}",
        "-pix_fmt",
        "bgr24",
        "-r",
        str(fps),
        "-i",
        "-",
        "-an",
        "-c:v",
        "libx264",
        "-preset",
        "veryfast",
        "-crf",
        "14",
        "-pix_fmt",
        "yuv420p",
        str(path),
    ]
    with subprocess.Popen(command, stdin=subprocess.PIPE) as process:
        process.stdin.write(first.tobytes())
        for frame in frames:
            process.stdin.write(frame.tobytes())
        process.stdin.close()
        if process.wait():
            raise RuntimeError(command)


def kitti_frames(archive):
    with zipfile.ZipFile(archive) as z:
        left = sorted(n for n in z.namelist() if "/image_02/data/" in n and n.endswith(".png"))
        for name in left:
            eyes = [
                cv2.imdecode(np.frombuffer(z.read(n), np.uint8), cv2.IMREAD_COLOR)
                for n in (name, name.replace("image_02", "image_03"))
            ]
            # Drop the last odd scanline and column for 4:2:0. Preserve the stereo registrations.
            yield np.hstack([im[: im.shape[0] // 2 * 2, : im.shape[1] // 2 * 2] for im in eyes])


def viewpoint_frames(cones):
    images = [cv2.imread(str(cones / f"im{i}.ppm"))[:374] for i in range(9)]
    for serial, i in enumerate((0, 1, 2, 3, 4, 5, 6, 5, 4, 3, 2, 1) * 8):
        pair = [im.copy() for im in (images[i], images[i + 2])]
        for im in pair:
            cv2.rectangle(im, (70, 50), (161, 81), (12, 12, 12), -1)
            cv2.putText(
                im,
                f"ID {serial:02}",
                (77, 73),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.63,
                (250, 250, 250),
                2,
            )
        yield np.hstack(pair)


def edge_frames(cones):
    left, right = [cv2.imread(str(cones / f"im{i}.ppm"))[:374] for i in (2, 4)]
    for a, b in (
        (left, right),
        (left, 255 - right),
        (left, right),
        (255 - left, right),
        (left, right),
    ):
        for _ in range(30):
            yield np.hstack((a, b))


def measure(rows, output, name):
    metrics = kinds(rows, "comfort-gpu-frame")
    by_token = {m["Token"]: m for m in metrics}
    ticks = kinds(rows, "comfort-display")
    hz = kinds(rows, "display")[0]["clockHz"]
    markers = kinds(rows, "fixture-marker")
    markers = sorted(markers, key=lambda m: m["Clock"])
    clocks = [m["Clock"] for m in markers]
    display_clocks = [
        d["Clock"]
        for d in kinds(rows, "fixture-display")
        if clocks and clocks[0] <= d["Clock"] <= clocks[-1]
    ]
    ms = lambda a, b: (b - a) * 1000 / hz
    ids_by_stamp = source_marker_ids(rows)
    cost = []
    source_cost = []
    seq = {}
    action = Counter()
    temporal = []
    activity = []
    positive_samples = []
    reasons = {}
    tick_times = []
    last_serial = None
    repeated_issues = 0
    write_stamps = []
    positive_playing_serials = set()
    center_history = []
    for t in ticks:
        written = t["newFrame"] or t["sourceFrame"] != last_serial
        last_serial = t["sourceFrame"]
        if t["paused"]:
            continue
        action[t["action"]] += 1
        tkn = t["token"]
        m = by_token.get(tkn, {})
        work = t["action"] in ("issue", "probe")
        repeated_issues += int(work and not written)
        dt = m.get("gpuMs") if work else 0
        if dt is not None:
            cost.append(dt)
            if written:
                source_cost.append(dt)
        tick_times.append(t["stamp"])
        if written:
            write_stamps.append(t["stamp"])
            fid = ids_by_stamp.get(t["stamp"])
            shift = (
                m["centerBinocularUV"] * 720
                if m and t["verified"]
                else None
                if t["verified"]
                else 0
            )
            peak = (
                m["peakBinocularUV"] * 720 if m and t["verified"] else None if t["verified"] else 0
            )
            center_history.append(shift)
            if fid is not None:
                seq[fid] = (shift, peak, t["stamp"])
                reasons[fid] = (
                    "cut"
                    if m.get("status") == 2 and t["verified"]
                    else "unsampled"
                    if not t["verified"]
                    else t["mode"]
                )
            if shift is not None and shift > 0 and m.get("timingValid"):
                positive_samples.append(m)
            if peak is not None:
                activity.append((t["stamp"], peak > 0))
                if peak > 0:
                    positive_playing_serials.add(t["sourceFrame"])
            temporal.append(
                (
                    name,
                    t["sourceFrame"],
                    fid,
                    t["stamp"],
                    t["action"],
                    t["mode"],
                    shift,
                    peak,
                    dt,
                )
            )
    if output:
        output.writerows(temporal)
    ids = sorted({m["id"] for m in markers})
    positive = sorted(i for i, s in seq.items() if s[0] is not None and s[0] > 0)
    changes = [
        (abs(s[0] - seq[i - 1][0]), i, reasons[i])
        for i, s in seq.items()
        if i - 1 in seq and s[0] is not None and seq[i - 1][0] is not None
    ]
    flips = sum(a[1] != b[1] for a, b in itertools.pairwise(activity))
    span = ms(activity[0][0], activity[-1][0]) if len(activity) > 1 else 0
    first_zero = next((i for i in range(66, 120) if i in seq and seq[i][0] == 0), None)
    pending = 0
    max_pending = 0
    for event in rows:
        if event["kind"] == "comfort-gpu-frame":
            pending -= 1
        elif event["kind"] == "comfort-display" and event["data"]["action"] in ("issue", "probe"):
            pending += 1
            max_pending = max(max_pending, pending)
    valid = [m for m in metrics if m["timingValid"]]
    return {
        "continuous_source_updates": len(write_stamps),
        "continuous_repeat_issues": repeated_issues,
        "positive_playing_serials": len(positive_playing_serials),
        "max_playing_center_step_px": max(
            (abs(b - a) for a, b in itertools.pairwise(center_history)
             if a is not None and b is not None), default=None),
        "positive_timing_p95_ms": {
            key: p95([m[key] for m in positive_samples])
            for key in ("CpuMs", "PrepareMs", "MatchMs", "FieldMs", "gpuMs", "issuedToPollMs")
        },
        "max_outstanding": max_pending,
        "timed": len(valid),
        "gpu_over_1ms": sum(m["gpuMs"] > 1 for m in valid),
        "gpu_max_ms": max((m["gpuMs"] for m in valid), default=None),
        "stage_p95_ms": {
            key: p95([m[key] for m in valid]) for key in ("PrepareMs", "MatchMs", "FieldMs")
        },
        "markers": len(ids),
        "first_marker": ids[0] if ids else None,
        "last_marker": ids[-1] if ids else None,
        "gap_events": sum(b - a > 1 for a, b in itertools.pairwise(ids)),
        "marker_missing_between": 0 if not ids else ids[-1] - ids[0] + 1 - len(ids),
        "unobserved_markers": max((m["Unobserved"] for m in markers), default=0),
        "action": dict(action),
        "positive_source_ids": len(positive),
        "positive_ids": positive,
        "before_cut": sum(i < 150 for i in positive),
        "after_cut": sum(i >= 150 for i in positive),
        "activity_flips": flips,
        "observed_motion_seconds": round(span / 1000, 4),
        "activity_flips_per_minute": round(flips * 60000 / span, 3) if span else None,
        "positive_render_serials": len(
            {m["SourceFrame"] for m in metrics if m["Coverage"] > 0 and not m["Probe"]}
        ),
        "positive_submissions": sum(m["Coverage"] > 0 and not m["Probe"] for m in metrics),
        "gpu_issue_p95_ms": p95([m["gpuMs"] for m in metrics if m["timingValid"]]),
        "cpu_issue_p95_ms": p95([m["CpuMs"] for m in metrics]),
        "poll_p95_ms": p95([m["issuedToPollMs"] for m in metrics]),
        "gpu_per_display_p95_ms": p95(cost),
        "gpu_per_source_p95_ms": p95(source_cost),
        "display_interval_p95_ms": p95(np.diff(display_clocks or tick_times) * 1000 / hz),
        "source_interval_p95_ms": p95(np.diff(clocks or write_stamps) * 1000 / hz),
        "cut_150": seq.get(150, [None, None])[:2],
        "low_positive": [i for i, s in seq.items() if i >= 300 and s[1] is not None and s[1] > 0],
        "max_step_px": max((v[0] for v in changes), default=None),
        "largest_steps": sorted(changes, reverse=True)[:5],
        "veto_66_first_zero": first_zero,
        "veto_66_delay_ms": ms(seq[66][2], seq[first_zero][2])
        if 66 in seq and first_zero
        else None,
        "veto_transition": {i: seq[i][0] for i in range(63, 79) if i in seq},
        "invalid": sum(not m["timingValid"] for m in metrics),
        "overflow": sum(t["action"] == "query-overflow" for t in ticks),
        "unreturned": sum(t["action"] in ("issue", "probe") for t in ticks) - len(metrics),
    }


def viewpoint_trial(args):
    movie = args.out / "viewpoint_180_SBS.mp4"
    encode(movie, viewpoint_frames(args.cones), 12, args.ffmpeg)
    root, rows = run(
        args.exe,
        movie,
        args.out,
        "viewpoint",
        [
            "0 pause",
            "1.7 comfort on",
            "2 play",
            "3.4 pair a",
            "5.3 pair b",
            "7.2 pair c",
            "10.4 quit",
        ],
    )
    result = measure(rows, None, "viewpoint")
    w = cv2.imread(str(args.cones / "im0.ppm")).shape[1]
    h = 374

    def box_counts(label, x0, y0, x1, y1):
        counts = []
        for side in "LR":
            a = eye(root, label + "-off", side)
            b = eye(root, label + "-on", side)
            sl = np.s_[
                round(y0 * 512 / h) : round(y1 * 512 / h),
                round((x0 - (w - h) / 2) * 512 / h) : round((x1 - (w - h) / 2) * 512 / h),
            ]
            # Confirm the ROI contains the visible dark plate and bright characters.
            assert np.mean(a[sl] < 40) > 0.4 and np.count_nonzero(a[sl] > 200) > 40
            counts.append(int(np.any(a[sl] != b[sl], axis=2).sum()))
        return counts

    result["pairs"] = {
        label: dict(
            paired(root, label),
            counter_glyph_changes=box_counts(label, 75, 53, 156, 77),
            whole_plate_changes=box_counts(label, 70, 50, 162, 82),
        )
        for label in "abc"
    }
    return result


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for key in ("exe", "active", "finite", "cones", "out", "ffmpeg"):
        p.add_argument("--" + key, type=Path, required=True)
    p.add_argument("--kitti", type=Path, nargs="*", default=[])
    p.add_argument("--runs", type=int, default=5)
    args = p.parse_args()
    args.out.mkdir(parents=True)
    rec = {
        "hashes": {
            str(path.name): digest(path)
            for path in [
                args.active,
                args.exe,
                args.exe.with_suffix(".dll"),
                args.exe.parent / "parallax_comfort.dll",
                *args.kitti,
            ]
        }
    }

    def save():
        (args.out / "budget.json").write_text(json.dumps(rec, indent=2) + "\n")

    with (
        gzip.open(args.out / "source.csv.gz", "wt", newline="") as f,
        gzip.open(args.out / "trials.jsonl.gz", "wt") as traces,
    ):
        writer = csv.writer(f)
        writer.writerow(
            [
                "run",
                "source",
                "marker",
                "stamp",
                "action",
                "mode",
                "center720",
                "peak720",
                "gpu_ms",
            ]
        )
        for n in range(args.runs):
            for mode in ("off", "on") if n % 2 == 0 else ("on", "off"):
                name = f"{n + 1}-{mode}"
                before = subprocess.check_output(
                    [
                        "nvidia-smi",
                        "--query-gpu=utilization.gpu,memory.used",
                        "--format=csv,noheader,nounits",
                    ],
                    text=True,
                ).strip()
                players = []
                stop = threading.Event()

                def sample_players():
                    while not stop.is_set():
                        running = sorted(proc.pid for proc in psutil.process_iter(["name"])
                                         if (proc.info["name"] or "").lower() == "parallaxplayer.exe")
                        players.append([round(time.time(), 3), running])
                        stop.wait(1)

                observer = threading.Thread(target=sample_players)
                observer.start()
                try:
                    _, rows = run(
                        args.exe,
                        args.active,
                        args.out,
                        name,
                        ["0 pause", "1.8 comfort " + mode, "2 play", "10.5 quit"],
                        markers=True,
                    )
                finally:
                    stop.set()
                    observer.join()
                for event in rows:
                    if event["kind"] in (
                        "display",
                        "fixture-display",
                        "fixture-marker",
                        "comfort-display",
                        "comfort-gpu-frame",
                        "command",
                        "exit",
                    ):
                        traces.write(json.dumps([name, event], separators=(",", ":")) + "\n")
                rec[name] = measure(rows, writer, name)
                rec[name]["host_util_pct_memory_MiB_before"] = before
                rec[name]["host_player_pid_samples"] = players
                save()
        for archive in args.kitti:
            name = archive.stem
            movie = args.out / (name + "_180_SBS.mp4")
            encode(movie, kitti_frames(archive), 10, args.ffmpeg)
            _, rows = run(
                args.exe,
                movie,
                args.out,
                name,
                ["0 pause", "1.7 comfort on", "2 play", "14 quit"],
            )
            rec[name] = measure(rows, writer, name)
            save()
    rec["viewpoint"] = viewpoint_trial(args)
    movie = args.out / "eye-change_180_SBS.mp4"
    encode(movie, edge_frames(args.cones), 30, args.ffmpeg)
    _, rows = run(
        args.exe,
        movie,
        args.out,
        "eye-change",
        ["0 pause", "1.7 comfort on", "2 play", "7.5 quit"],
    )
    rec["eye-change"] = measure(rows, None, "eye-change")
    rec["eye-change"]["cut_reports"] = [
        {"pts": m["Pts"], "coverage": m["Coverage"], "shift": m["centerBinocularUV"]}
        for m in kinds(rows, "comfort-gpu-frame")
        if m["status"] == 2
    ]
    root, rows = run(
        args.exe,
        args.finite,
        args.out,
        "toggle",
        [
            "0 pause",
            "1.5 subtitle no",
            "1.6 seek 0.8",
            "3 unwrap original",
            "3.3 comfort on",
            "3.6 pair hold",
            "3.8 comfort off",
            "4 unwrap restored",
            "4.3 quit",
        ],
    )
    rec["paused"] = paired(root, "hold", 48)
    rec["paused"]["restored"] = [
        bool(np.array_equal(eye(root, "original", side), eye(root, "restored", side)))
        for side in "LR"
    ]
    cmd = next(
        r
        for r in rows
        if r["kind"] == "command" and r["data"] == {"command": "comfort", "argument": "on"}
    )
    first = kinds(rows, "comfort-gpu-frame")[0]
    rec["paused"]["first_center_px"] = first["centerBinocularUV"] * 720
    rec["paused"]["command_to_first_issue_ms"] = (
        (first["Stamp"] - cmd["clock"]) * 1000 / kinds(rows, "display")[0]["clockHz"]
    )
    root, rows = run(
        args.exe,
        args.finite,
        args.out,
        "playing-toggle",
        [
            "0 pause",
            "1.6 subtitle no",
            "2 play",
            "2.45 comfort on",
            "2.94 comfort off",
            "3.02 pair bypass",
            "3.25 quit",
        ],
        markers=True,
    )
    on = next(
        r
        for r in rows
        if r["kind"] == "command" and r["data"] == {"command": "comfort", "argument": "on"}
    )
    off = next(
        r
        for r in rows
        if r["kind"] == "command" and r["data"] == {"command": "comfort", "argument": "off"}
    )
    period = 1000 / kinds(rows, "display")[0]["clockHz"]
    samples = [
        m
        for m in kinds(rows, "comfort-gpu-frame")
        if on["clock"] <= m["Stamp"] <= off["clock"] and not m["Probe"]
    ]

    def delay(level):
        return next(
            (
                round((m["Stamp"] - on["clock"]) * period, 3)
                for m in samples
                if m["centerBinocularUV"] * 720 >= level
            ),
            None,
        )

    rec["playing_toggle"] = {
        "first_changed_ms": delay(0.01),
        "to_95_percent_of_paused_ms": delay(0.95 * rec["paused"]["first_center_px"]),
        "bypass_exact": [
            bool(np.array_equal(eye(root, "bypass-off", e), eye(root, "bypass-on", e)))
            for e in "LR"
        ],
    }
    save()
    assert min(rec["paused"]["changed_pixels"]) > 0 and all(rec["paused"]["restored"])
    assert (
        rec["paused"]["counter_changed_pixels"]
        == rec["paused"]["direction_glyph_changed"]
        == [0, 0]
    )
    assert rec["paused"]["first_center_px"] > 0
    assert all(rec["playing_toggle"]["bypass_exact"])
    assert rec["viewpoint"]["positive_submissions"] > 0
    assert all(
        pair["counter_glyph_changes"] == pair["whole_plate_changes"] == [0, 0]
        for pair in rec["viewpoint"]["pairs"].values()
    )
    for n in range(args.runs):
        r = rec[f"{n + 1}-on"]
        assert r["positive_source_ids"] > 0 and r["action"].get("skip", 0) > 0
        assert not r["low_positive"] and r["cut_150"] == (0, 0)
        assert r["max_outstanding"] <= 2
        assert r["continuous_repeat_issues"] == 0
    assert all(c["coverage"] == 0 for c in rec["eye-change"]["cut_reports"])


if __name__ == "__main__":
    main()
