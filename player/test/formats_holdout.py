"""Release checks for withheld camera footage, false positives, failure recovery and texture identity."""

import argparse
import csv
import hashlib
import json
import os
import shutil
import subprocess
import time
from pathlib import Path

import cv2
import numpy as np
from formats import run
from formats_geometry import interrupt


def cases(exe, out, name, movies, seconds=3):
    cues = []
    for i, movie in enumerate(movies):
        if i:
            cues.append(f"{i * seconds} open {movie}")
        cues.append(f"{(i + 1) * seconds - .3} state")
    _, rows = run(exe, out, name, movies[0], cues + [f"{seconds * len(movies)} quit"])
    states = [r["data"] for r in rows if r["kind"] == "state"]
    assert len(states) == len(movies)
    result = []
    for g, (movie, state) in enumerate(zip(movies, states), 1):
        assert state["media"]["Generation"] == g and state["media"]["Loaded"]
        requests = [r["data"] for r in rows if r["kind"] in ("format-point", "format-repeat")
                    and r["data"]["Generation"] == g]
        assert len({p["requested"] for p in requests}) == len(requests) <= 3
        points = [p for p in requests if "decodeMs" in p]
        assert len({p["pts"] for p in points}) == len(points)
        assert state["formatStatus"] not in ("Inspecting", "Unavailable")
        result.append(dict(file=movie.name, sha256=hashlib.sha256(movie.read_bytes()).hexdigest(),
                           geometry=[state["projection"], state["layout"]], status=state["formatStatus"],
                           fov=state["fisheyeFov"], width=state["media"]["Width"], height=state["media"]["Height"],
                           requests=requests))
    return result


def holdouts(args, out):
    def encode(*options):
        subprocess.run([str(args.ffmpeg), "-nostdin", "-loglevel", "error", *map(str, options)], check=True)

    # Preserve the original HEVC elementary stream, changing only the names of its two
    # metadata boxes to ordinary MP4 padding in the private test copy.
    raw = args.camera.read_bytes()
    assert raw.count(b"sv3d") == raw.count(b"st3d") == 1
    camera = out / "outing.mp4"
    camera.write_bytes(raw.replace(b"sv3d", b"free").replace(b"st3d", b"free"))
    sky = cv2.imread(str(args.panorama), cv2.IMREAD_UNCHANGED)
    assert sky is not None and sky.shape[:2] == (2048, 4096)
    sky = np.maximum(sky, 0)
    jpg = out / "sky.jpg"
    assert cv2.imwrite(str(jpg), (255 * (sky / (1 + sky)) ** (1 / 2.2)).astype(np.uint8))
    movies = [camera]
    for stem, vf in [
        ("hills", "null"),
        ("window", "v360=e:flat:w=1024:h=1024:h_fov=85:v_fov=85"),
        ("windowwide", "v360=e:flat:w=2048:h=1024:h_fov=110:v_fov=70"),
    ]:
        if stem.startswith("window"):
            # Bright uniform sky and floor, strongly textured middle, square or 2:1.
            vf += ",drawbox=w=iw:h=ih*.21:y=0:color=skyblue:t=fill,drawbox=w=iw:h=ih*.21:y=ih*.79:color=tan:t=fill"
        movie = out / (stem + ".mp4")
        encode("-loop", "1", "-framerate", "4", "-i", jpg, "-vf", vf, "-t", "2", "-threads", "2",
               "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", movie)
        movies.append(movie)
    results = cases(args.exe, out, "holdouts", movies, seconds=9)
    for item in results:
        assert 1 <= len(item["requests"]) <= 3
    assert results[0]["geometry"] in (["VR180", "SBS"], ["Flat", "SBS"], ["Flat", "Mono"])
    assert results[1]["geometry"] in (["VR360", "Mono"], ["Flat", "Mono"])
    assert all(item["geometry"] == ["Flat", "Mono"] for item in results[2:])
    return results


def filename_checks(args, out):
    files = ["take_MKX_scene_101_MONO", "take_FISHEYE_0150_MONO", "roll_RF52_FOV205_MONO",
             "roll_FISHEYE_195_MONO", "roll_FISHEYE_210°_MONO", "episode_180"]
    movies = []
    for stem in files:
        path = out / (stem + ".mp4")
        shutil.copyfile(args.media / "garden.mp4", path)
        movies.append(path)
    results = cases(args.exe, out, "names", movies)
    assert [i["fov"] for i in results] == [180, 180, 205, 195, 210, 180]
    assert all(i["status"] == "Filename" and not i["requests"] for i in results[:-1])
    assert results[-1]["geometry"] == ["Flat", "Mono"] and len(results[-1]["requests"]) == 3
    return results


def recovery(args, out):
    _, rows = run(args.exe, out, "timeout", args.media / "morning.mp4",
                  ["2 state", "3 state", "3.1 quit"], timeout_ms=1)
    error = next(r for r in rows if r["kind"] == "format-unavailable")
    a, b = [r["data"] for r in rows if r["kind"] == "state"]
    assert "timed out" in error["data"]["Message"]
    assert a["formatStatus"] == b["formatStatus"] == "Unavailable"
    frames = b["Frames"] - a["Frames"]
    audio = b["media"]["AudioPts"] - a["media"]["AudioPts"]
    elapsed = b["media"]["Position"] - a["media"]["Position"]
    assert frames >= 20 and audio > .8 and elapsed > .8
    return dict(error=error["data"]["Message"], frames=frames, audioSeconds=audio, movieSeconds=elapsed)


def decoder_eof(args, out):
    # The main decoder keeps its open movie handle. Only subsequent opens through
    # this private test path see the invalid file, producing a real libmpv END_FILE.
    folder = out / "decoder-eof"
    folder.mkdir()
    good, damaged, alias = (folder / name for name in ("video", "damaged", "input"))
    good.mkdir()
    damaged.mkdir()
    shutil.copyfile(args.media / "morning.mp4", good / "clip.mp4")
    (damaged / "clip.mp4").write_bytes(b"No video stream\n")
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "New-Item -ItemType Junction -Path $env:FORMAT_TEST_LINK -Target $env:FORMAT_TEST_TARGET | Out-Null"],
                   env=dict(os.environ, FORMAT_TEST_LINK=str(alias), FORMAT_TEST_TARGET=str(good)), check=True)
    script, log = folder / "script.txt", folder / "log.jsonl"
    script.write_text("2 state\n3 state\n3.1 quit\n")
    with (folder / "console.txt").open("wb") as console:
        with subprocess.Popen([str(args.exe), "--simulator", "--file", str(alias / "clip.mp4"),
                               "--profile", str(folder / "profile"), "--log", str(log), "--script", str(script)],
                              stdout=console, stderr=console) as child:
            deadline = time.monotonic() + 12
            while not (log.exists() and b'"kind":"first-scene-frame"' in log.read_bytes()):
                if child.poll() is not None or time.monotonic() >= deadline:
                    raise AssertionError("Missing first decoded movie frame")
                time.sleep(.0005)
            alias.rename(folder / "original-link")
            damaged.rename(alias)
            assert child.wait(timeout=15) == 0
    rows = [json.loads(line) for line in log.read_text().splitlines()]
    error = next(r["data"]["Message"] for r in rows if r["kind"] == "format-unavailable")
    a, b = [r["data"] for r in rows if r["kind"] == "state"]
    frames = b["Frames"] - a["Frames"]
    audio = b["media"]["AudioPts"] - a["media"]["AudioPts"]
    elapsed = b["media"]["Position"] - a["media"]["Position"]
    assert "end of file" in error and rows[-1]["kind"] == "exit"
    assert a["formatStatus"] == b["formatStatus"] == "Unavailable"
    assert frames >= 20 and audio > .8 and elapsed > .8
    return dict(error=error, frames=frames, audioSeconds=audio, movieSeconds=elapsed)


def order_checks(args, out):
    neutral = out / "desk.mp4"
    named = out / "desk_FISHEYE_RL.mp4"
    tagged = out / "counter.mkv"
    subprocess.run([str(args.ffmpeg), "-loglevel", "error", "-i", str(args.media / "morning.mp4"),
                    "-an", "-vf", "crop=iw:ih,split[a][b];[a]crop=iw/2:ih:iw/2:0[r];"
                    "[b]crop=iw/2:ih:0:0[l];[r][l]hstack", "-threads", "2", "-c:v", "libx264",
                    "-crf", "15", str(neutral)], check=True)
    shutil.copyfile(neutral, named)
    subprocess.run([str(args.ffmpeg), "-loglevel", "error", "-i", str(neutral), "-c", "copy",
                    "-metadata:s:v:0", "stereo_mode=right_left", str(tagged)], check=True)
    assert b"\x53\xb8\x81\x0b" in tagged.read_bytes()
    cues = ["2 state", "2.1 dump named", f"2.5 open {tagged}", "4.5 state", "4.6 dump tagged",
            f"5 open {neutral}", "7 state", "7.1 dump neutral", "7.4 swap on", "7.6 state",
            "7.7 dump manual", "8 quit"]
    folder, rows = run(args.exe, out, "order", named, cues)
    states = [r["data"] for r in rows if r["kind"] == "state"]
    result = []
    red, yellow = np.array([15, 40, 225]), np.array([205, 190, 18])
    for i, (state, name, expected_swap, uncertain) in enumerate(zip(
            states, ["named", "tagged", "neutral", "manual"], [True, True, False, True],
            [False, False, True, False])):
        assert [state["projection"], state["layout"], state["swap"], state["EyeOrderUncertain"]] == [
            "Fisheye", "SBS", expected_swap, uncertain], (name, state)
        points = [r["data"] for r in rows if r["kind"] == "format-point" and
                  r["data"]["Generation"] == state["media"]["Generation"]]
        assert len(points) == [0, 1, 1, 1][i]
        colors = []
        for eye, target in zip("LR", (red, yellow) if expected_swap else (yellow, red)):
            im = cv2.imread(str(folder / f"{name}-{eye}.ppm"))
            center = np.median(im[254:258, 254:258], axis=(0, 1))
            assert max(abs(center - target)) < 42, (name, eye, center, target)
            colors.append(center.tolist())
        result.append(dict(case=name, swap=expected_swap, uncertain=uncertain, leftRightBgr=colors,
                           points=len(points)))
    assert len(result) == 4
    return result


def writer(args, out):
    _, rows = run(args.exe, out, "writer", args.disparity, ["0 pause", "1.3 comfort on",
                  "1.4 seek 0.8", "3.1 state", "3.4 seek 1.0", "5 state", "5.2 quit"])
    states = [r for r in rows if r["kind"] == "state"]
    result = []
    for r in states:
        state = r["data"]
        estimates = [e["data"] for e in rows if e["kind"] == "comfort-gpu-frame" and e["clock"] < r["clock"]]
        assert state["comfortApplied"] and estimates[-1]["SourceFrame"] == state["WriteSerial"]
        result.append(dict(position=state["media"]["Position"], writeSerial=state["WriteSerial"],
                           estimatorSerial=estimates[-1]["SourceFrame"]))
    assert len(result) == 2 and result[1]["writeSerial"] > result[0]["writeSerial"]
    return result


def lens_rings(args, out):
    y, x = np.mgrid[:512, :512]
    radius = np.hypot(x - 255.5, y - 255.5) / 256
    image = np.full((512, 512, 3), 140, np.uint8)
    image[radius > 1] = 0
    rings = [(30, [45, 195, 80]), (60, [180, 60, 45]), (85, [55, 90, 220])]
    for angle, color in rings:
        image[abs(radius - angle / 90) < .018] = color
    png, movie = out / "rings.png", out / "rings_FISHEYE180_MONO.mp4"
    assert cv2.imwrite(str(png), image)
    subprocess.run([str(args.ffmpeg), "-loglevel", "error", "-loop", "1", "-i", str(png), "-t", "4",
                    "-pix_fmt", "yuv420p", "-c:v", "libx264", "-crf", "12", str(movie)], check=True)
    cues = ["0 pause"]
    samples = []
    for fov, start in [(180, 1.2), (240, 2.2)]:
        cues.append(f"{start} fov {fov}")
        for i, (angle, color) in enumerate(rings):
            yaw = angle * fov / 180
            name = f"ring-{fov}-{angle}"
            cues.append(f"{start + .1 + i * .12} dump {name} {yaw} 0")
            samples.append((name, yaw, color))
    folder, _ = run(args.exe, out, "radial", movie, cues + ["3.5 quit"])
    result = []
    for name, yaw, color in samples:
        centers = []
        for side in "LR":
            image = cv2.imread(str(folder / f"{name}-{side}.ppm"))
            center = np.median(image[254:258, 254:258], axis=(0, 1))
            assert max(abs(center - color)) < 40, (name, side, center, color)
            centers.append(center.tolist())
        result.append(dict(name=name, yaw=yaw, leftRightBgr=centers))
    return result


def fresh_playback(args, out):
    reports = []
    for stem in ("paths", "paths_VR180_SBS"):
        movie = out / (stem + ".mp4")
        os.link(args.production, movie)
        folder, rows = run(args.exe, out, stem, movie, ["6.7 state", "7 quit"], seed=22, measure_cpu=True)
        start = next(r for r in rows if r["kind"] == "first-step-complete")
        done = next((r for r in rows if r["kind"] == "format-probe-finished"), None)
        if done:
            span = done["seconds"] - start["seconds"]
        else:
            span = reports[0]["windowSeconds"]
        samples = [r for r in rows if r["kind"] == "sample"]
        # Take the samples bracketing the entire probe, including its startup and teardown.
        a = max((r for r in samples if r["seconds"] <= start["seconds"]), key=lambda r: r["seconds"])
        b = next(r for r in samples if r["seconds"] >= start["seconds"] + span)
        state = next(r["data"] for r in rows if r["kind"] == "state")
        sequence = [r["data"]["metrics"] for r in samples if a["clock"] <= r["clock"] <= b["clock"]]
        readings = [m for m in sequence if m["media"]["AudioPts"] is not None]
        assert len(readings) >= 2
        advances = [y["Frames"] - x["Frames"] for x, y in zip(readings, readings[1:])]
        assert all(n > 0 for n in advances)
        assert all(y["media"]["AudioPts"] >= x["media"]["AudioPts"] for x, y in zip(readings, readings[1:]))
        hz = next(r["data"]["clockHz"] for r in rows if r["kind"] == "display")
        with (folder / "cpu.csv").open() as f:
            cpu = [(float(r["qpc_seconds"]), float(r["process_cpu_seconds"])) for r in csv.DictReader(f)]
        cpu = [(t, value) for t, value in cpu if start["clock"] / hz <= t <= start["clock"] / hz + span]
        reports.append(dict(file=movie.name, firstMs=start["data"]["ms"], windowSeconds=span,
                            probeWallMs=done["data"]["elapsedMs"] if done else None,
                            geometry=[state["projection"], state["layout"]], samples=len(readings),
                            minNewFramesPerJournalInterval=min(advances), totalNewFrames=sum(advances),
                            observedSeconds=b["seconds"] - a["seconds"],
                            audioAdvance=readings[-1]["media"]["AudioPts"] - readings[0]["media"]["AudioPts"],
                            rendererDrops=state["media"]["Drops"], decoderDrops=state["media"]["DecoderDrops"],
                            cpuCores=(cpu[-1][1] - cpu[0][1]) / (cpu[-1][0] - cpu[0][0])))
        assert bool(done) == (stem == "paths")
    return reports


def partial_interruptions(args, out):
    movie = out / "lane.mkv"
    subprocess.run([str(args.ffmpeg), "-loglevel", "error", "-i", str(args.production), "-map", "0:v:0",
                    "-map", "0:a:0", "-c", "copy", "-metadata:s:v:0", "stereo_mode=left_right",
                    str(movie)], check=True)
    result = interrupt(args.exe, out, movie, args.media, actions=("projection", "seek"))
    for key, state in result.items():
        assert state["layout"] == "SBS"
        folder = next(d for d in sorted(out.glob("interrupt-" + key + "-*"), reverse=True))
        rows = [json.loads(line) for line in (folder / "log.jsonl").read_text().splitlines()]
        header = next(r["data"] for r in rows if r["kind"] == "format-container")
        assert header["view"] is None and header["layout"] == "SBS"
    return result


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for k in ("exe", "out", "media", "ffmpeg", "camera", "panorama", "disparity", "production"):
        p.add_argument("--" + k, required=True, type=Path)
    args = p.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True)
    report = dict(assembly_sha256=hashlib.sha256(args.exe.with_suffix(".dll").read_bytes()).hexdigest(),
                  camera_sha256=hashlib.sha256(args.camera.read_bytes()).hexdigest(),
                  panorama_sha256=hashlib.sha256(args.panorama.read_bytes()).hexdigest())
    for test in (recovery, decoder_eof, writer, order_checks, filename_checks, holdouts, fresh_playback, lens_rings,
                 partial_interruptions):
        report[test.__name__] = test(args, out)
        print(test.__name__, "passed", flush=True)
        (out / "results.json").write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    main()
