"""Exercise the published Windows player, its built-in estimator and its actual eye shader."""

import argparse
import bisect
import csv
import hashlib
import json
import os
import shutil
import subprocess
from pathlib import Path

import cv2
import numpy as np


def run(exe, movie, out, name, cues, markers=False, env=None):
    root = out / name
    root.mkdir()
    script = root / "cues.txt"
    script.write_text("\n".join(cues) + "\n")
    cmd = [
        str(exe),
        "--simulator",
        "--file",
        str(movie),
        "--log",
        str(root / "log.jsonl"),
        "--dump-dir",
        str(root),
        "--profile",
        str(root / "profile"),
        "--script",
        str(script),
    ]
    if markers:
        cmd.append("--fixture-markers")
    with (root / "console.txt").open("w") as console:
        subprocess.run(cmd, stdout=console, stderr=subprocess.STDOUT, timeout=110, check=True, env=env)
    rows = [json.loads(s) for s in (root / "log.jsonl").read_text(encoding="utf8").splitlines()]
    assert rows[-1]["kind"] == "exit" and not any(r["kind"] == "failure" for r in rows)
    return root, rows


def eye(root, name, side):
    pixels = cv2.imread(str(root / (name + "-" + side + ".ppm")))
    if pixels is None:
        raise ValueError(name)
    return pixels


def subpixel(a, b, c):
    return 0.5 * (float(c) - float(a)) / max(1e-6, 2 * float(b) - float(a) - float(c))


def measure(left, right, x, y, w=20, height=16, radius=43):
    # Coordinates in the native v2 720-pixel eye parameterization, scaled to the
    # final offscreen image. xLeft-xRight is positive. Capture is after the video shader.
    scale = left.shape[1] / 720
    x, y, w, height, radius = [round(n * scale) for n in (x, y, w, height, radius)]
    patch = left[y : y + height, x : x + w]
    region = right[y - 3 : y + height + 3, x - radius : x + w + radius]
    corr = cv2.matchTemplate(region, patch, cv2.TM_CCOEFF_NORMED)
    _, quality, _, (u, v) = cv2.minMaxLoc(corr)
    if u in (0, 2 * radius) or v in (0, 6) or quality < 0.57:
        return None
    dx = radius - u - subpixel(corr[v, u - 1], corr[v, u], corr[v, u + 1])
    dy = 3 - v - subpixel(corr[v - 1, u], corr[v, u], corr[v + 1, u])
    return [round(dx / scale, 5), round(dy / scale, 5), round(quality, 4)]


def marker_id(im):
    h, w = im.shape[:2]
    return sum(
        int(im[round((252 + 16) * h / 720), round((260 + 58 + 11 * b) * w / 720)].mean() > 128) << b
        for b in range(10)
    )


def edge_motion(a, b, x, y):
    scale = a.shape[1] / 720
    x, y = round(x * scale), round(y * scale)
    half = 5
    radius = 12
    patch = a[y - 3 : y + 4, x - half : x + half + 1]
    corr = cv2.matchTemplate(
        b[y - 3 : y + 4, x - half - radius : x + half + radius + 1], patch, cv2.TM_CCOEFF_NORMED
    )[0]
    k = int(corr.argmax())
    if k in (0, 2 * radius) or corr[k] < 0.65:
        return None
    return (k - radius + subpixel(corr[k - 1], corr[k], corr[k + 1])) / scale


def paired(root, name, expected=None, truth=None):
    al, ar, bl, br = [
        eye(root, name + "-" + mode, side)
        for mode, side in (("off", "L"), ("off", "R"), ("on", "L"), ("on", "R"))
    ]
    row = {"changed_pixels": [int(np.any(a != b, axis=2).sum()) for a, b in ((al, bl), (ar, br))]}
    if expected is not None:
        ids = [marker_id(im) for im in (al, ar, bl, br)]
        assert len(set(ids)) == 1 and abs(ids[0] - expected) <= 1, (name, expected, ids)
        row["frame"] = ids[0]
        x0, x1, y0, y1 = [round(p * 512 / 720) for p in (260, 460, 252, 288)]
        row["counter_changed_pixels"] = [
            int(np.any(a[y0:y1, x0:x1] != b[y0:y1, x0:x1], axis=2).sum())
            for a, b in ((al, bl), (ar, br))
        ]
        yy, xx = np.mgrid[:512, :512]
        gx = np.floor((xx * 720 / 512 - 350) / 6).astype(int)
        gy = np.floor((yy * 720 / 512 - 190) / 6).astype(int)
        glyph = (
            (gx >= 0)
            & (gx < 3)
            & (gy >= 0)
            & (gy < 5)
            & ((gx == 0) | (gy == 0) | ((gy == 2) & (gx < 2)))
        )
        row["direction_glyph_changed"] = [
            int(np.any(a[glyph] != b[glyph], axis=1).sum()) for a, b in ((al, bl), (ar, br))
        ]
        for layer, x, y in (("subject", 326, 325), ("far", 362, 451), ("occluder", 376, 365)):
            if (
                layer == "subject"
                and ids[0] >= 300
                or layer == "occluder"
                and not 66 <= ids[0] < 120
            ):
                continue
            row[layer] = [measure(al, ar, x, y), measure(bl, br, x, y)]
        far = [
            measure(bl, br, x, y, 28, 22) for x in range(75, 660, 90) for y in (78, 160, 530, 615)
        ]
        row["sampled_far_min_px"] = min(v[0] for v in far if v is not None)
        if truth:
            far_truth = float(truth[ids[0]]["far_l_minus_r_px"])
            original = [
                measure(al, ar, x, y, 28, 22)
                for x in range(75, 660, 90)
                for y in (78, 160, 530, 615)
            ]
            row["sampled_far_off_max_error_px"] = max(
                abs(v[0] - far_truth) for v in original if v is not None
            )
        if truth and ids[0] < 300:
            info = truth[ids[0]]
            for layer in ("target", "occluder"):
                widths = []
                bows = []
                for side, base, warped in (("l", al, bl), ("r", ar, br)):
                    box = info[layer + "_" + side + "_xyxy"]
                    if not box:
                        continue
                    x0, y0, x1, y1 = map(int, box.split())
                    moves = []
                    for fy in (0.20, 0.50, 0.80):
                        y = y0 + fy * (y1 - y0)
                        v = [edge_motion(base, warped, x, y) for x in (x0, x1)]
                        if None not in v:
                            moves.append(v)
                            widths.append(abs(v[0] - v[1]))
                    if moves:
                        bows.append(float(np.ptp(moves, axis=0).max()))
                if widths:
                    row[layer + "_edge_width_max_px"] = max(widths)
                if bows:
                    row[layer + "_edge_bow_max_px"] = max(bows)
    else:
        row["center"] = [
            measure(al, ar, 353, 352, 30, 25, 70),
            measure(bl, br, 353, 352, 30, 25, 70),
        ]
    return row


def quant(values):
    v = np.asarray(values)
    return {
        "n": len(v),
        "min": round(float(v.min()), 5),
        "p95": round(float(np.percentile(v, 95, method="inverted_cdf")), 5),
        "max": round(float(v.max()), 5),
    }


def fixtures(args):
    finite = args.v2 / "FiniteFar_180_SBS.mp4"
    ordinary = args.out / "afternoon.mp4"
    shutil.copyfile(finite, ordinary)
    tb = args.out / "portrait.mp4"
    subprocess.run(
        [
            args.ffmpeg,
            "-nostdin",
            "-loglevel",
            "error",
            "-i",
            str(finite),
            "-filter_complex",
            "[0:v]split[a][b];[a]crop=iw/2:ih:0:0[l];[b]crop=iw/2:ih:iw/2:0[r];[l][r]vstack[v]",
            "-map",
            "[v]",
            "-an",
            "-c:v",
            "libx264",
            "-preset",
            "ultrafast",
            "-crf",
            "15",
            str(tb),
        ],
        check=True,
    )
    cones = args.cones
    images = [cv2.imread(str(cones / f"im{i}.ppm")) for i in (2, 4)]
    assert all(im is not None for im in images)
    captured = args.out / "room.mp4"

    def encode(im, path):
        png = path.with_suffix(".png")
        cv2.imwrite(str(png), im)
        subprocess.run(
            [
                args.ffmpeg,
                "-nostdin",
                "-loglevel",
                "error",
                "-loop",
                "1",
                "-framerate",
                "30",
                "-i",
                str(png),
                "-t",
                "7",
                "-pix_fmt",
                "yuv420p",
                "-c:v",
                "libx264",
                "-preset",
                "ultrafast",
                "-crf",
                "15",
                str(path),
            ],
            check=True,
        )

    encode(np.hstack([im[:374] for im in images]), captured)
    # Same repeated horizontal feature at many disparities. Both eyes have ample texture.
    stripe = np.tile(np.uint8([30] * 6 + [220] * 6), (720, 60))
    ambiguous = args.out / "blinds.mp4"
    encode(np.hstack([stripe, np.roll(stripe, 3, axis=1)]), ambiguous)
    return ordinary, tb, captured, ambiguous


def stills(args, ordinary, tb, captured, ambiguous):
    results = {}
    cases = [
        ("finite", ordinary, "SBS", (48, 90, 138, 183, 234, 318)),
        ("tb", tb, "TB", (183,)),
        ("infinity", args.v2 / "InfinityVeto_180_SBS.mp4", "SBS", (183,)),
        ("production", args.extra / "Active_5.7K60_180_SBS.mp4", "SBS", (183,)),
        ("captured", captured, "SBS", ()),
        ("ambiguous", ambiguous, "SBS", ()),
    ]
    for name, movie, layout, frames in cases:
        cues = [
            "0 pause",
            "1.5 projection VR180",
            f"1.51 layout {layout}",
            "1.52 subtitle no",
            "1.53 comfort on",
        ]
        names = []
        for k, f in enumerate(frames):
            t = 2 + 3 * k
            cues += [f"{t} seek {f / 60:.8f}", f"{t + 2.65} pair f{f}"]
            names.append(("f" + str(f), f))
        if not frames:
            cues += ["2.5 pair still"]
            names = [("still", None)]
        end = 2 + 3 * len(frames) if frames else 3
        if name == "finite":
            cues += [
                f"{end} seek 0.8",
                f"{end + 2.4} comfort off",
                f"{end + 2.5} dump normal-off",
                f"{end + 2.55} unwrap user-off",
                f"{end + 2.6} comfort on",
                f"{end + 2.95} dump normal-on",
                f"{end + 3.0} unwrap user-on",
                f"{end + 3.1} comfort off",
                f"{end + 3.2} unwrap restored",
                f"{end + 3.3} comfort on",
                f"{end + 3.5} layout Mono",
                f"{end + 3.6} state",
                f"{end + 3.7} layout SBS",
                f"{end + 3.8} state",
                f"{end + 3.9} quit",
            ]
        else:
            cues += [f"{end + 0.1} state", f"{end + 0.2} quit"]
        root, rows = run(args.exe, movie, args.out, name, cues)
        truth_path = args.v2 / (
            "InfinityVeto.truth.csv" if name == "infinity" else "FiniteFar.truth.csv"
        )
        with truth_path.open() as f:
            truth = list(csv.DictReader(f))
        results[name] = [paired(root, n, f, truth) for n, f in names]
        if name == "finite":
            restored = [
                np.array_equal(eye(root, "user-off", s), eye(root, "restored", s)) for s in "LR"
            ]
            diffs = [
                np.count_nonzero(
                    np.any(eye(root, "normal-off", s) != eye(root, "normal-on", s), axis=2)
                )
                for s in "LR"
            ]
            results["user_toggle"] = {
                "restored_exactly": restored,
                "vr180_changed_pixels": [int(d) for d in diffs],
            }
            assert all(restored) and min(diffs) > 0
            assert not any(r["data"]["comfortOn"] for r in rows if r["kind"] == "state")
        print(name, results[name], flush=True)
    return results


def source_marker_ids(rows):
    """Join submissions to the GPU marker issued later in the same display callback."""
    markers = sorted((r["data"]["Clock"], r["data"]["id"]) for r in rows if r["kind"] == "fixture-marker")
    ticks = [r["data"] for r in rows if r["kind"] == "comfort-display"]
    ids = {}
    for i, tick in enumerate(ticks):
        if not tick["newFrame"]:
            continue
        start = tick["stamp"]
        end = ticks[i + 1]["stamp"] if i + 1 < len(ticks) else rows[-1]["clock"]
        pos = bisect.bisect_left(markers, (start, -1))
        if pos < len(markers) and markers[pos][0] < end:
            ids[start] = markers[pos][1]
    return ids


def summarize_active(rows, trace_writer=None, trial=None):
    ids = source_marker_ids(rows)
    frames = {r["data"]["Token"]: r["data"] for r in rows if r["kind"] == "comfort-gpu-frame"}
    distinct = {}
    first = {}
    for r in rows:
        if r["kind"] != "comfort-display":
            continue
        tick = r["data"]
        frame = ids.get(tick["stamp"])
        if frame is None:
            continue
        work = tick["action"] in ("issue", "probe")
        sample = frames.get(tick["token"]) if work else None
        if tick["verified"] and sample is None:
            continue
        d = dict(sample) if sample else dict(SourceFrame=tick["sourceFrame"], Pts=None,
            CpuMs=None, PrepareMs=None, MatchMs=None, FieldMs=None, gpuMs=None, issuedToPollMs=None)
        if not tick["verified"]:
            d.update(status=-1, Coverage=0, centerBinocularUV=0, peakBinocularUV=0)
        distinct[frame] = d
        first.setdefault(frame, d)
    stable = lambda i: any(a <= i <= b for a, b in ((30, 65), (120, 143), (165, 191), (210, 287)))
    applied = {i: d for i, d in distinct.items() if d["centerBinocularUV"] > 0 and i < 300}
    if trace_writer:
        for frame, d in sorted(distinct.items()):
            trace_writer.writerow(
                (
                    trial,
                    frame,
                    d["SourceFrame"],
                    d["Pts"],
                    first[frame]["status"],
                    first[frame]["Coverage"],
                    d["Coverage"],
                    d["centerBinocularUV"] * 720,
                    d["peakBinocularUV"] * 720,
                    d["CpuMs"],
                    d["PrepareMs"],
                    d["MatchMs"],
                    d["FieldMs"],
                    d["gpuMs"],
                    d["issuedToPollMs"],
                )
            )
    stable_changes = [
        720 * abs(d["centerBinocularUV"] - distinct[i - 1]["centerBinocularUV"])
        for i, d in distinct.items()
        if stable(i) and stable(i - 1) and i - 1 in distinct
    ]
    summary = {
        "observed_ids": len(distinct),
        "active_unique_ids": len(applied),
        "pre_cut": sum(i < 150 for i in applied),
        "post_cut": sum(i >= 150 for i in applied),
        "cut_first_status": first[150]["status"],
        "cut_first_coverage": first[150]["Coverage"],
        "stable_successive_center_delta_px": quant(stable_changes),
        "low_observed_ids": sum(i >= 300 for i in distinct),
        "low_active_since_300": sum(d["Coverage"] > 0 for i, d in first.items() if i >= 300),
        "max_peak_binocular_px": max(d["peakBinocularUV"] * 720 for d in distinct.values()),
        "low_texture_active": sum(d["Coverage"] > 0 for i, d in distinct.items() if i >= 330),
        "stable_center_shift_720px": quant(
            [d["centerBinocularUV"] * 720 for i, d in applied.items() if stable(i)]
        ),
    }
    for key in ("CpuMs", "PrepareMs", "MatchMs", "FieldMs", "gpuMs", "issuedToPollMs"):
        summary[key] = quant([d[key] for d in frames.values() if d.get("timingValid", True) and d[key] is not None])
    summary["cpu_issue_at_most_1ms_p95"] = summary["CpuMs"]["p95"] <= 1
    summary["gpu_passes_at_most_1ms_p95"] = summary["gpuMs"]["p95"] <= 1
    assert (
        summary["active_unique_ids"] >= 120 and min(summary["pre_cut"], summary["post_cut"]) >= 30
    )
    assert summary["cut_first_coverage"] == 0
    assert summary["low_texture_active"] == 0
    return summary


def active(args, trace_writer):
    runs = []
    for trial in range(args.active_runs):
        _, rows = run(
            args.exe,
            args.extra / "Active_5.7K60_180_SBS.mp4",
            args.out,
            "active" + str(trial),
            ["1.15 comfort on", "8.8 quit"],
            markers=True,
        )
        summary = summarize_active(rows, trace_writer, trial + 1)
        runs.append(summary)
        print("active", trial, summary, flush=True)
    return runs


def controls(args):
    movie = args.v2 / "FiniteFar_180_SBS.mp4"
    cues = ["0 pause", "1.5 subtitle no", "1.6 seek 0.800", "3 unwrap original"]
    for i in range(20):
        mode = "on" if i % 2 == 0 else "off"
        at = 3.5 + i * 0.24
        cues.extend([f"{at:.3f} comfort {mode}", f"{at + 0.06:.3f} unwrap t{i}"])
    cues.extend(
        [
            "8.5 comfort on",
            "8.7 state",
            f"8.8 open {movie}",
            "8.85 state",
            "10 comfort on",
            "10.15 close",
            "10.2 state",
            "10.4 quit",
        ]
    )
    root, rows = run(args.exe, movie, args.out, "controls", cues)
    base = [eye(root, "original", s) for s in "LR"]
    capture = []
    for i in range(20):
        im = [eye(root, f"t{i}", s) for s in "LR"]
        assert all(marker_id(a) == marker_id(b) == 48 for a, b in zip(im, base))
        changed = [int(np.any(a != b, axis=2).sum()) for a, b in zip(im, base)]
        assert all(bool(n) == (i % 2 == 0) for n in changed), (i, changed)
        capture.append(changed)
    states = [r["data"] for r in rows if r["kind"] == "state"]
    assert [r["comfortOn"] for r in states] == [True, False, False]
    assert [r["ComfortStatus"] for r in states] == ["Applied", "Off", "Incompatible"]
    # Make a fresh published application tree with the optional native DLL absent.
    alternate = args.out / "missing-native"

    def link_or_copy(source, target):
        try:
            os.link(source, target)
        except OSError:
            shutil.copy2(source, target)

    shutil.copytree(
        args.exe.parent,
        alternate,
        copy_function=link_or_copy,
        ignore=shutil.ignore_patterns("parallax_comfort.dll"),
    )
    root, rows = run(
        alternate / args.exe.name,
        movie,
        args.out,
        "fallback",
        ["0 pause", "1.5 comfort on", "1.7 state", "1.8 pair frame", "2 quit"],
    )
    s = next(r["data"] for r in rows if r["kind"] == "state")
    assert s["ComfortStatus"] == "Unavailable" and not s["comfortOn"] and not s["ComfortCapable"]
    assert any(r["kind"] == "comfort-unavailable" for r in rows)
    exact = [
        np.array_equal(eye(root, "frame-off", side), eye(root, "frame-on", side)) for side in "LR"
    ]
    assert all(exact)
    return {
        "toggles": len(capture),
        "paused_source_id": 48,
        "changed_pixels": capture,
        "capture_delay_requested_ms": 60,
        "reopen_status": states[1]["ComfortStatus"],
        "close_status": states[2]["ComfortStatus"],
        "missing_dll_status": s["ComfortStatus"],
        "missing_dll_original_exact": exact,
    }


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for arg in ("exe", "v2", "extra", "cones", "out"):
        p.add_argument("--" + arg, type=Path, required=True)
    p.add_argument("--ffmpeg", required=True)
    p.add_argument("--active-runs", type=int, default=5)
    args = p.parse_args()
    args.exe = args.exe.resolve()
    args.out = args.out.resolve()
    args.out.mkdir(parents=True)
    result = {
        "binary_sha256": hashlib.sha256(args.exe.read_bytes()).hexdigest(),
        "dll_sha256": hashlib.sha256(
            (args.exe.parent / "parallax_comfort.dll").read_bytes()
        ).hexdigest(),
        "player_assembly_sha256": hashlib.sha256(
            args.exe.with_suffix(".dll").read_bytes()
        ).hexdigest(),
        "active_clip_sha256": hashlib.sha256(
            (args.extra / "Active_5.7K60_180_SBS.mp4").read_bytes()
        ).hexdigest(),
    }
    result["stills"] = stills(args, *fixtures(args))
    result["controls"] = controls(args)
    with (args.out / "active-frames.csv").open("w", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(ACTIVE_COLUMNS)
        result["active_runs"] = active(args, writer)
    (args.out / "result.json").write_text(json.dumps(result, indent=2) + "\n")
    for row in result["stills"]["infinity"] + result["stills"]["ambiguous"]:
        assert row["changed_pixels"] == [0, 0]
    for row in result["stills"]["finite"] + result["stills"]["production"] + result["stills"]["tb"]:
        assert row["counter_changed_pixels"] == [0, 0]
        assert row["direction_glyph_changed"] == [0, 0]
        if row["frame"] < 300 and not 66 <= row["frame"] < 120:
            assert min(row["changed_pixels"]) > 0
            before, after = row["subject"]
            assert 0 <= after[0] < before[0]
        elif row["frame"] >= 300:
            assert row["changed_pixels"] == [0, 0]
    captured = result["stills"]["captured"][0]
    assert min(captured["changed_pixels"]) > 0
    before, after = captured["center"]
    assert abs(after[0]) < abs(before[0])


ACTIVE_COLUMNS = (
    "trial",
    "marker_id",
    "render",
    "media_clock_s",
    "first_status",
    "first_coverage",
    "last_coverage",
    "last_center_720px",
    "last_peak_720px",
    "cpu_ms",
    "prepare_ms",
    "match_ms",
    "field_ms",
    "gpu_ms",
    "issue_to_poll_ms",
)


if __name__ == "__main__":
    main()
