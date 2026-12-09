"""Exercise the specified Windows player through its simulator and read both rendered eye targets."""

import argparse
import json
import subprocess
import tempfile
from pathlib import Path

import numpy as np

from make_clip_v2 import command, sha256


CASES = [
    ("mp4", "H.264 High", "libx264", ["-profile:v", "high"], "aac"),
    ("mov", "H.264 High", "libx264", ["-profile:v", "high"], "pcm_s16le"),
    ("mkv", "HEVC Main 10", "hevc_nvenc", ["-profile:v", "main10", "-pix_fmt", "p010le"], "flac"),
    ("webm", "VP9", "libvpx-vp9", ["-deadline", "realtime", "-cpu-used", "8", "-b:v", "2M"], "libopus"),
    ("mkv", "AV1 10-bit", "av1_nvenc", ["-pix_fmt", "p010le"], "libopus"),
    ("ts", "MPEG-2", "mpeg2video", ["-q:v", "3"], "mp2"),
]


def center_color(ppm):
    with ppm.open("rb") as file:
        assert file.readline().strip() == b"P6"
        w, h = map(int, file.readline().split())
        assert file.readline().strip() == b"255"
        image = np.frombuffer(file.read(), np.uint8).reshape(h, w, 3)
    return np.median(image[h//2-5:h//2+6, w//2-5:w//2+6], axis=(0, 1)).astype(int).tolist()


def run_case(exe, work, spec):
    ext, codec, encoder, settings, audio = spec
    movie = work / f"Chart_180_SBS.{ext}"
    graph = ("testsrc2=size=640x320:rate=30,drawbox=x=112:y=112:w=96:h=96:color=red:t=fill,"
             "drawbox=x=432:y=112:w=96:h=96:color=blue:t=fill")
    subprocess.run(command("-f", "lavfi", "-i", graph, "-f", "lavfi", "-i",
                           "sine=frequency=440:sample_rate=48000", "-t", "6",
                           "-c:v", encoder, *settings, "-c:a", audio, movie), check=True)
    cue = work / "actions.txt"
    cue.write_text("1.4 state\n2.3 dump chart\n2.4 state\n2.6 quit\n", encoding="utf-8")
    log = work / "journal.jsonl"
    with (work / "console.txt").open("w", encoding="utf-8") as console:
        subprocess.run([str(exe), "--simulator", "--file", str(movie), "--script", str(cue),
                        "--profile", str(work / "resume"), "--log", str(log), "--dump-dir", str(work)],
                       timeout=45, check=True, stdout=console, stderr=subprocess.STDOUT,
                       cwd=exe.parent)
    events = [json.loads(line) for line in log.read_text(encoding="utf-8-sig").splitlines()]
    earlier, media = [e["data"]["media"] for e in events if e["kind"] == "state"]
    audio_start, audio_end = earlier["AudioPts"], media["AudioPts"]
    clocks_advanced = (audio_start is not None and audio_end is not None
                       and audio_end - audio_start >= 0.3 and media["Position"] - earlier["Position"] >= 0.3)
    left, right = [center_color(work / f"chart-{eye}.ppm") for eye in ("L", "R")]
    passed = (left[0] > max(left[1:]) + 80 and right[2] > max(right[:2]) + 80
              and clocks_advanced and bool(media["Audio"]) and media["Audio"] != "no"
              and (media["Width"], media["Height"]) == (640, 320))
    return dict(container=ext, video=codec, encoded_audio=audio, pass_test=passed,
                decoder=media["Decoder"], left_center=left, right_center=right, video_seconds=media["Position"],
                video_start_seconds=earlier["Position"], audio_start_pts=audio_start,
                audio_pts=audio_end, audio_output=media["AudioOutput"], source_sha256=sha256(movie))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("results", type=Path)
    args = parser.parse_args()
    exe = args.exe.resolve(strict=True)
    rows = []
    with tempfile.TemporaryDirectory(prefix="parallax-formats-") as temp:
        for index, case in enumerate(CASES):
            work = Path(temp) / str(index)
            work.mkdir()
            try:
                row = run_case(exe, work, case)
            except (OSError, subprocess.SubprocessError, StopIteration, ValueError, AssertionError) as exc:
                row = dict(container=case[0], video=case[1], pass_test=False, error=repr(exc))
            rows.append(row)
            print(row, flush=True)
    report = {"app_dll_sha256": sha256(exe.with_suffix(".dll")), "exe_sha256": sha256(exe),
              "observation": "Simulator D3D11 per-eye target readbacks, selected audio and mpv audio PTS",
              "cases": rows}
    args.results.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if not all(row["pass_test"] for row in rows):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
