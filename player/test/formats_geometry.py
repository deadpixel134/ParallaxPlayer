"""Verify rendered lens rays, short-file sampling, metadata, and interrupted probes."""

import argparse
import csv
import hashlib
import itertools
import json
import os
import shutil
import struct
import subprocess
from pathlib import Path

import cv2
import numpy as np
from formats import run


def orientation(exe, out, media):
    red = (15, 40, 225)
    yellow = (205, 190, 18)
    left = (30, 220, 20)
    right = (230, 60, 25)
    up = (40, 200, 220)
    down = (220, 30, 200)
    black = (0, 0, 0)
    cues = [
        "0 pause",
        "1.2 dump front",
        "1.3 dump left 60 0",
        "1.4 dump right -60 0",
        "1.5 dump up 0 60",
        "1.6 dump down 0 -60",
        "1.7 dump back 120 0",
        "1.8 fov 240",
        "1.9 dump wide 80 0",
        "2 swap on",
        "2.1 dump swapped",
        "2.2 projection Fisheye360",
        "2.3 swap off",
        "2.35 fov 180",
        "2.4 dump dualfront",
        "2.5 dump dualback 180 0",
        "2.6 dump dualside 120 0",
        "2.7 comfort on",
        "2.8 state",
        f"3 open {media / 'Walk_FISHEYE180_BT.mp4'}",
        "4.3 dump vertical",
        f"4.5 open {media / 'Walk_FISHEYE180_MONO.mp4'}",
        "5.8 dump mono",
        "6 quit",
    ]
    d, rows = run(exe, out, "rays", media / "Walk_FISHEYE180_SBS.mp4", cues)
    expected = {
        "front": [red, yellow],
        "left": [left] * 2,
        "right": [right] * 2,
        "up": [up] * 2,
        "down": [down] * 2,
        "back": [black] * 2,
        "wide": [left] * 2,
        "swapped": [yellow, red],
        "dualfront": [red] * 2,
        "dualback": [yellow] * 2,
        "dualside": [right] * 2,
        "vertical": [yellow, red],
        "mono": [red] * 2,
    }
    results = {}
    for shot, expected_colors in expected.items():
        measured = []
        for side, color in zip("LR", expected_colors):
            im = cv2.imread(str(d / (shot + "-" + side + ".ppm")))
            sample = np.median(im[254:258, 254:258], axis=(0, 1))
            # The decoder can select different YUV matrices for the tall TB raster.
            palette = (red, yellow, left, right, up, down, black)
            closest = min(palette, key=lambda c: np.linalg.norm(sample - np.array(c)))
            assert closest == color and max(abs(sample - np.array(color))) <= 55, (
                shot,
                side,
                color,
                sample,
            )
            measured.append(sample.tolist())
        results[shot] = measured
    state = next(r["data"] for r in rows if r["kind"] == "state")
    assert not state["comfortOn"] and not state["ComfortCapable"] and state["fisheyeFov"] == 180
    return results


def atom(kind, body):
    return struct.pack(">I4s", len(body) + 8, kind) + body


def insert_metadata(ff, source, dest):
    # Write moov last so adding the spatial boxes cannot change media chunk offsets.
    plain = dest.with_name("plain.mp4")
    subprocess.run(
        [str(ff), "-loglevel", "error", "-i", str(source), "-map", "0:v:0", "-c", "copy", str(plain)],
        check=True,
    )
    u32 = lambda x: struct.pack(">I", x)
    spatial = atom(
        b"sv3d",
        atom(b"svhd", u32(0) + b"test\0")
        + atom(
            b"proj", atom(b"prhd", bytes(16)) + atom(b"equi", bytes(12) + u32(1 << 30) + u32(1 << 30))
        ),
    ) + atom(b"st3d", bytes(4) + b"\x02")

    def rewrite(data):
        offset = 0
        result = b""
        while offset < len(data):
            n, kind = struct.unpack_from(">I4s", data, offset)
            assert 8 <= n <= len(data) - offset
            body = data[offset + 8 : offset + n]
            offset += n
            if kind in (b"moov", b"trak", b"mdia", b"minf", b"stbl"):
                body = rewrite(body)
            if kind == b"stsd":
                body = body[:8] + rewrite(body[8:])
            if kind == b"avc1":
                body += spatial
            result += atom(kind, body)
        return result

    dest.write_bytes(rewrite(plain.read_bytes()))


def short_metadata(exe, out, media, ff):
    dest = out / "field.mp4"
    insert_metadata(ff, media / "terrace.mp4", dest)
    mkv = out / "river.mkv"
    subprocess.run([str(ff), "-loglevel", "error", "-i", str(dest), "-c", "copy", str(mkv)], check=True)
    short = out / "moment.mp4"
    subprocess.run(
        [
            str(ff),
            "-loglevel",
            "error",
            "-i",
            str(media / "evening.mp4"),
            "-an",
            "-frames:v",
            "2",
            "-c:v",
            "libx264",
            str(short),
        ],
        check=True,
    )
    partial = out / "field_FISHEYE.mp4"
    named = out / "field_FLAT_MONO.mp4"
    unsupported = out / "mesh.mp4"
    decoder_tagged = out / "stereo_VR180.mp4"
    sparse = out / "bridge.mkv"
    shutil.copyfile(dest, partial)
    shutil.copyfile(dest, named)
    source = dest.read_bytes()
    assert source.count(b"equi") == 1 and source.count(b"sv3d") == 1
    unsupported.write_bytes(source.replace(b"equi", b"mesh"))
    decoder_tagged.write_bytes(source.replace(b"sv3d", b"free"))
    subprocess.run([str(ff), "-loglevel", "error", "-i", str(media / "evening.mp4"), "-an",
                    "-vf", "select='lt(n,3)+eq(n,120)+eq(n,121)'", "-fps_mode", "vfr",
                    "-c:v", "libx264", str(sparse)], check=True)
    movies = [dest, mkv, short, partial, named, unsupported, decoder_tagged, sparse]
    cues = []
    for i, movie in enumerate(movies):
        if i:
            cues.append(f"{2.5 * i} open {movie}")
        cues.append(f"{2.5 * i + 2.2} state")
    cues.append(f"{2.5 * len(movies)} quit")
    _, rows = run(exe, out, "headers", dest, cues)
    states = [r["data"] for r in rows if r["kind"] == "state"]
    points = [r["data"] for r in rows if r["kind"] == "format-point"]
    result = [(s["projection"], s["layout"], s["formatStatus"]) for s in states]
    result_points = [(p["Generation"], p["pts"]) for p in points]
    print("headers", result, result_points, flush=True)
    assert result == [
        ("VR180", "SBS", "Metadata"), ("VR180", "SBS", "Metadata"), ("Flat", "Mono", "Uncertain"),
        ("Fisheye", "SBS", "Metadata"), ("Flat", "Mono", "Filename"), ("Flat", "SBS", "Unsupported"),
        ("VR180", "SBS", "Metadata"), ("Flat", "Mono", "Uncertain")
    ], result
    for g, count in enumerate([1, 1, 2, 1, 0, 1, 1], 1):
        samples = [p for p in points if p["Generation"] == g]
        assert len(samples) == len({p["pts"] for p in samples}) == count
        assert [p["attempt"] for p in samples] == list(range(1, count + 1))
        assert not any(r["kind"] == "format-repeat" and r["data"]["Generation"] == g for r in rows)
    sparse_requests = [r["data"] for r in rows if r["kind"] in ("format-point", "format-repeat")
                       and r["data"]["Generation"] == 8]
    assert 1 <= len(sparse_requests) <= 3
    assert len({p["requested"] for p in sparse_requests}) == len(sparse_requests)
    sparse_points = [p for p in sparse_requests if "decodeMs" in p]
    assert len({p["pts"] for p in sparse_points}) == len(sparse_points) >= 1
    assert all(p["Evidence"] == "held image" for p in sparse_points[1:])
    return {"states": result, "points": result_points, "sparse_requests": sparse_requests}


def load_tests(exe, out, src):
    movie = out / "hills.mp4"
    shutil.copyfile(src, movie)
    # Identical bytes and geometry baseline use a fully specified filename. The app
    # independently samples the neutral name while the original decode/audio advance.
    tagged = out / "hills_FLAT_MONO.mp4"
    shutil.copyfile(src, tagged)
    cues = []
    for i in range(6):
        t = i * 6
        source = movie if i % 2 else tagged
        trial = out / (source.stem + f"_{i}.mp4")
        os.link(source, trial)
        if i:
            cues.append(f"{t} open {trial}")
        cues += [f"{t + 2.0} state", f"{t + 3.0} state"]
    cues += ["36 quit"]
    d, rows = run(exe, out, "load", out / "hills_FLAT_MONO_0.mp4", cues, seed=None, measure_cpu=True)
    hz = next(r["data"]["clockHz"] for r in rows if r["kind"] == "display")
    with (d / "cpu.csv").open() as f:
        cpu = [(float(v["qpc_seconds"]), float(v["process_cpu_seconds"])) for v in csv.DictReader(f)]
    stats = []
    for i in range(6):
        g = i + 1
        points = [r["data"] for r in rows if r["kind"] == "format-point" and r["data"]["Generation"] == g]
        states = [
            r["data"] for r in rows if r["kind"] == "state" and r["data"]["media"]["Generation"] == g
        ]
        a, b = states
        samples = [
            r["data"]["metrics"]
            for r in rows
            if r["kind"] == "sample" and r["data"]["metrics"]["media"]["Generation"] == g
        ]
        clocks = [
            x["media"]["AudioPts"]
            for x in samples
            if x["media"]["AudioPts"] is not None and x["media"]["Status"] == "Playing"
        ]
        start = next(
            r for r in rows if r["kind"] == "first-step-complete" and r["data"]["Generation"] == g
        )
        done = next(
            (r for r in rows if r["kind"] == "format-probe-finished" and r["data"]["Generation"] == g),
            None,
        )
        edge = start["clock"] / hz
        window = [(t, c) for t, c in cpu if edge <= t <= edge + 3]
        effective = (window[-1][1] - window[0][1]) / (window[-1][0] - window[0][0])
        stats.append(
            {
                "processCpuCoresFirst3s": effective,
                "probe": bool(i % 2),
                "samples": len(points),
                "firstSubmitMs": start["data"]["ms"],
                "probeWallMs": done["data"]["elapsedMs"] if done else None,
                "points": points,
                "positionAdvance": b["media"]["Position"] - a["media"]["Position"],
                "audioAdvance": b["media"]["AudioPts"] - a["media"]["AudioPts"],
                "newFrames": b["Frames"] - a["Frames"],
                "decoderDrops": b["media"]["DecoderDrops"],
                "rendererDrops": b["media"]["Drops"],
                "audioMonotonic": all(y >= x for x, y in itertools.pairwise(clocks)),
            }
        )
        assert bool(points) == bool(i % 2) and len(points) <= 3
        assert (
            stats[-1]["audioMonotonic"]
            and stats[-1]["newFrames"] >= 30
            and 0.80 <= stats[-1]["audioAdvance"] <= 1.2
        )
    return stats


def interrupt(exe, out, movie, media, actions=("projection", "seek", "open", "close")):
    results = {}
    for kind in actions:
        arg = {
            "projection": "projection Flat",
            "seek": "seek 3.1",
            "open": f"open {media / 'Walk_FISHEYE180_BT.mp4'}",
            "close": "close",
        }[kind]
        for retry, delay in enumerate((1.35, 1.85, 2.35)):
            _d, rows = run(
                exe,
                out,
                f"interrupt-{kind}-{retry}",
                movie,
                [f"{delay} {arg}", f"{delay + 2.5} state", f"{delay + 2.6} quit"],
            )
            start = next((r for r in rows if r["kind"] == "format-probe-start"), None)
            command = next(
                r
                for r in rows
                if r["kind"] == "command"
                and r["data"]["command"] == kind
                and (kind != "open" or r["data"]["argument"].endswith("Walk_FISHEYE180_BT.mp4"))
            )
            completion = next(
                (
                    r
                    for r in rows
                    if r["kind"] == "format-probe-finished" and r["data"]["Generation"] == 1
                ),
                None,
            )
            if not (start and completion and start["clock"] < command["clock"] < completion["clock"]):
                continue
            state = next(r["data"] for r in rows if r["kind"] == "state")
            assert completion["data"]["cancelled"] and not any(
                r["kind"] == "format-selected" and r["data"]["generation"] == 1 for r in rows
            )
            if kind == "open":
                assert (state["projection"], state["layout"], state["swap"]) == ("Fisheye", "TB", True)
            if kind == "close":
                assert not state["media"]["Loaded"]
            if kind in ("projection", "seek"):
                assert state["projection"] == "Flat" and state["formatStatus"] == (
                    "Manual" if kind == "projection" else "Seek"
                )
            results[kind] = {
                "start": start["seconds"],
                "input": command["seconds"],
                "finished": completion["seconds"],
                "finalStatus": state["formatStatus"],
                "projection": state["projection"],
                "layout": state["layout"],
            }
            break
        assert kind in results, f"Did not overlap {kind} with a live probe"
    return results


def opposed_pair(exe, out, media, ff):
    # Turn the second eye's image a quarter revolution, destroying horizontal
    # stereo correspondence while retaining two independent, valid lens disks.
    generic = out / "clouds.mp4"
    subprocess.run(
        [
            str(ff),
            "-loglevel",
            "error",
            "-i",
            str(media / "morning.mp4"),
            "-filter_complex",
            "[0:v]split[a][b];[a]crop=iw/2:ih:0:0[l];[b]crop=iw/2:ih:iw/2:0,transpose=1[r];[l][r]hstack[v]",
            "-map",
            "[v]",
            "-an",
            "-c:v",
            "libx264",
            "-threads",
            "2",
            "-crf",
            "15",
            str(generic),
        ],
        check=True,
    )
    raw = out / "clouds_FISHEYE.mp4"
    opposed = out / "clouds_FISHEYE360.mp4"
    shutil.copyfile(generic, raw)
    shutil.copyfile(generic, opposed)
    _, rows = run(
        exe,
        out,
        "opposed",
        generic,
        ["2 state", f"2.3 open {raw}", "4.3 state", f"4.6 open {opposed}", "6.6 state", "6.8 quit"],
    )
    states = [r["data"] for r in rows if r["kind"] == "state"]
    data = [(s["projection"], s["layout"], s["formatStatus"]) for s in states]
    assert data == [
        ("Flat", "Mono", "Uncertain"),
        ("Flat", "Mono", "Uncertain"),
        ("Fisheye360", "SBS", "Image"),
    ], data
    return data


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for k in ("exe", "out", "media", "ffmpeg", "production"):
        p.add_argument("--" + k, required=True, type=Path)
    args = p.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True)
    result = {
        "assembly_sha256": hashlib.sha256(args.exe.with_suffix(".dll").read_bytes()).hexdigest(),
        "production_sha256": hashlib.sha256(args.production.read_bytes()).hexdigest(),
    }
    result["rays"] = orientation(args.exe, out, args.media)
    result["metadata_and_short"] = short_metadata(args.exe, out, args.media, args.ffmpeg)
    result["load"] = load_tests(args.exe, out, args.production)
    result["opposed_pair"] = opposed_pair(args.exe, out, args.media, args.ffmpeg)
    result["interruptions"] = interrupt(args.exe, out, out / "hills.mp4", args.media)
    (out / "results.json").write_text(json.dumps(result, indent=2) + "\n")


if __name__ == "__main__":
    main()
