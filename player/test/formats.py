"""Exercise filename hints, actual random decoder seeks, and the released eye shader."""

import argparse
import csv
import hashlib
import json
import shutil
import subprocess
import time
from pathlib import Path

import cv2
import numpy as np


def make(out, ff):
    rng = np.random.default_rng(134)
    texture = cv2.resize(
        rng.integers(30, 235, (70, 70, 3), dtype=np.uint8), (240, 240), interpolation=cv2.INTER_LINEAR
    )
    y, x = np.mgrid[:240, :240]
    circle = (x - 119.5) ** 2 + (y - 119.5) ** 2 < 120**2
    # BGR marker colors for straight ahead, left/right and up/down 60-deg rays.
    colors = [(15, 40, 225), (30, 220, 20), (230, 60, 25), (40, 200, 220), (220, 30, 200)]

    def eye(frame, right, lens=False, polar=False):
        im = np.roll(texture, (-8 if right else 0) + int(3 * np.sin(frame * 0.12)), axis=1).copy()
        if polar:
            # Smooth spherical longitude modulation vanishes at both poles.
            w = np.sin(np.pi * (y + 0.5) / 240)[..., None]
            im = (110 + (im.astype(float) - 110) * w).astype("uint8")
        if lens:
            im[~circle] = 0
            for (dx, dy), c in zip(((0, 0), (-80, 0), (80, 0), (0, -80), (0, 80)), colors):
                c = (205, 190, 18) if right and dx == dy == 0 else c
                cv2.circle(im, (120 + dx, 120 + dy), 10, c, -1)
        return im

    def encode(name, fn):
        f = fn(0)
        h, w = f.shape[:2]
        cmd = [
            str(ff),
            "-loglevel",
            "error",
            "-nostdin",
            "-f",
            "rawvideo",
            "-pixel_format",
            "bgr24",
            "-video_size",
            f"{w}x{h}",
            "-framerate",
            "30",
            "-i",
            "pipe:0",
            "-f",
            "lavfi",
            "-i",
            "sine=frequency=440:sample_rate=48000",
            "-t",
            "7",
            "-c:v",
            "libx264",
            "-threads",
            "2",
            "-preset",
            "veryfast",
            "-crf",
            "15",
            "-pix_fmt",
            "yuv420p",
            "-g",
            "30",
            "-c:a",
            "aac",
            "-movflags",
            "+faststart",
            str(out / name),
        ]
        proc = subprocess.Popen(cmd, stdin=subprocess.PIPE)
        for n in range(210):
            proc.stdin.write(fn(n).tobytes())
        proc.stdin.close()
        assert proc.wait() == 0

    def stereo(n, layout="SBS", lens=True, polar=False):
        pair = [eye(n, r, lens, polar) for r in (False, True)]
        return np.hstack(pair) if layout == "SBS" else np.vstack(pair)

    def title(n):
        if n < 65 or n >= 193:
            im = np.full((240, 480, 3), 4, np.uint8)
            cv2.putText(im, "OPENING" if n < 65 else "CREDITS", (100, 125), 0, 0.7, (170, 170, 170), 1)
            return im
        return stereo(n)

    encode("morning.mp4", stereo)
    encode("orchard.mp4", lambda n: stereo(n, "TB"))
    encode("ride.mp4", lambda n: eye(n, False, True))
    encode("winter.mp4", title)
    encode("spring.mp4", lambda n: title(n) if n < 65 else stereo(n))
    # Independent longitude strips with a continuous seam; polar variation falls to zero.
    globe_texture = cv2.resize(rng.integers(40, 210, (64, 128, 3), dtype=np.uint8), (480, 240))
    globe_texture[:, -4:] = globe_texture[:, :4]
    weight = np.sin(np.pi * (np.arange(240) + 0.5) / 240)[:, None, None]
    globe = (125 + (globe_texture.astype(float) - 125) * weight).astype("uint8")
    encode("horizon.mp4", lambda n: np.roll(globe, int(2 * np.sin(n * 0.1)), axis=1))
    shutil.copyfile(out / "morning.mp4", out / "Trip_FISHEYE360_SBS.mp4")
    encode("terrace.mp4", lambda n: stereo(n, "SBS", False, True))
    encode("travel.mp4", lambda n: stereo(n, "TB", False, True))
    # Periodic bars in both axes give many equally good matches.
    encode(
        "tiles.mp4",
        lambda n: np.repeat(
            (((x // 4 + y // 4 + n // 6) % 2) * 160 + 30).astype("uint8")[:, :, None], 3, axis=2
        ),
    )
    encode("garden.mp4", lambda n: eye(n, False))
    encode("evening.mp4", lambda n: np.zeros((128, 240, 3), np.uint8))
    shutil.copyfile(out / "morning.mp4", out / "Walk_FISHEYE180_SBS.mp4")
    shutil.copyfile(out / "orchard.mp4", out / "Walk_FISHEYE180_BT.mp4")
    shutil.copyfile(out / "ride.mp4", out / "Walk_FISHEYE180_MONO.mp4")


def run(exe, out, name, file, cues, seed=22, measure_cpu=False, timeout_ms=None):
    directory = out / name
    directory.mkdir()
    script = directory / "script.txt"
    script.write_text("\n".join(cues) + "\n", encoding="utf8")
    log = directory / "log.jsonl"
    cmd = [
        str(exe),
        "--simulator",
        "--file",
        str(file),
        "--profile",
        str(directory / "profile"),
        "--log",
        str(log),
        "--script",
        str(script),
        "--dump-dir",
        str(directory),
    ]
    if seed is not None:
        cmd += ["--format-seed", str(seed)]
    if timeout_ms is not None:
        cmd += ["--format-timeout-ms", str(timeout_ms)]
    with (directory / "console.txt").open("wb") as stream:
        if measure_cpu:
            import psutil

            with (
                subprocess.Popen(cmd, stdout=stream, stderr=subprocess.STDOUT) as child,
                (directory / "cpu.csv").open("w", newline="") as f,
            ):
                proc = psutil.Process(child.pid)
                writer = csv.writer(f)
                writer.writerow(("qpc_seconds", "process_cpu_seconds", "rss_bytes"))
                deadline = time.perf_counter() + 100
                while child.poll() is None:
                    if time.perf_counter() > deadline:
                        child.kill()
                        raise TimeoutError(name)
                    try:
                        clock = proc.cpu_times()
                        writer.writerow(
                            (time.perf_counter(), clock.user + clock.system, proc.memory_info().rss)
                        )
                    except psutil.NoSuchProcess:
                        break
                    time.sleep(0.05)
                assert child.wait() == 0
        else:
            subprocess.run(cmd, check=True, stdout=stream, stderr=subprocess.STDOUT, timeout=100)
    rows = [json.loads(line) for line in log.read_text(encoding="utf8").splitlines()]
    assert rows[-1]["kind"] == "exit" and not any(r["kind"] == "failure" for r in rows)
    return directory, rows


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--exe", type=Path, required=True)
    p.add_argument("--ffmpeg", type=Path, required=True)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--reuse", type=Path)
    p.add_argument("--photographic", type=Path)
    args = p.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True)
    media = args.reuse or out / "media"
    if not args.reuse:
        media.mkdir()
        make(media, args.ffmpeg)
    cases = [
        ("morning", "Fisheye", "SBS", 1),
        ("orchard", "Fisheye", "TB", 1),
        ("ride", "Fisheye", "Mono", 1),
        ("winter", "Fisheye", "SBS", 3),
        ("spring", "Fisheye", "SBS", 2),
        ("horizon", "VR360", "Mono", 1),
        ("Trip_FISHEYE360_SBS", "Fisheye360", "SBS", 0),
        ("terrace", "VR180", "SBS", 1),
        ("travel", "VR180", "TB", 1),
        ("tiles", "Flat", "Mono", 3),
        ("garden", "Flat", "Mono", 3),
        ("evening", "Flat", "Mono", 3),
        ("Walk_FISHEYE180_SBS", "Fisheye", "SBS", 0),
        ("Walk_FISHEYE180_BT", "Fisheye", "TB", 0),
        ("Walk_FISHEYE180_MONO", "Fisheye", "Mono", 0),
    ]
    if args.photographic:
        cases.append(("captured", "VR180", "SBS", 1))
    cues = []
    files = []
    for i, (name, *_) in enumerate(cases):
        movie = args.photographic if name == "captured" else media / (name + ".mp4")
        files.append(movie)
        t = 2.8 * i
        if i:
            cues += [f"{t:.2f} open {movie}"]
        cues += [f"{t + 2.0:.2f} state", f"{t + 2.4:.2f} state"]
    cues += [f"{2.8 * len(cases):.2f} quit"]
    _, rows = run(args.exe, out, "formats", files[0], cues)
    states = [r["data"] for r in rows if r["kind"] == "state"]
    report = {
        "exe_sha256": hashlib.sha256(args.exe.read_bytes()).hexdigest(),
        "assembly_sha256": hashlib.sha256(args.exe.with_suffix(".dll").read_bytes()).hexdigest(),
        "cases": [],
    }
    for i, (name, view, layout, attempts) in enumerate(cases):
        a, b = states[2 * i : 2 * i + 2]
        points = [
            r["data"] for r in rows if r["kind"] == "format-point" and r["data"]["Generation"] == i + 1
        ]
        initial = next(
            r["data"]["ms"]
            for r in rows
            if r["kind"] == "first-step-complete" and r["data"]["Generation"] == i + 1
        )
        actual = [b["projection"], b["layout"], len(points)]
        item = {
            "name": name,
            "actual": actual,
            "expected": [view, layout, attempts],
            "firstSubmitMs": initial,
            "points": points,
            "status": b["formatStatus"],
            "positionAdvance": b["media"]["Position"] - a["media"]["Position"],
            "audioAdvance": (b["media"]["AudioPts"] - a["media"]["AudioPts"])
            if b["media"]["AudioPts"] is not None and a["media"]["AudioPts"] is not None
            else None,
            "renderAdvance": b["Frames"] - a["Frames"],
            "source_sha256": hashlib.sha256(files[i].read_bytes()).hexdigest(),
        }
        report["cases"].append(item)
        print(name, actual, item["status"], flush=True)
        assert len({p["pts"] for p in points}) == len(points) <= 3
    (out / "results.json").write_text(json.dumps(report, indent=2) + "\n")
    assert all(
        v["expected"] == v["actual"]
        and v["renderAdvance"] > 0
        and v["positionAdvance"] > 0.20
        and (v["audioAdvance"] is None or v["audioAdvance"] > 0.20)
        for v in report["cases"]
    )
    return report


if __name__ == "__main__":
    main()
