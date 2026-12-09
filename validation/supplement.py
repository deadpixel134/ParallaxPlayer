"""Generate stress and regression inputs from the unchanged, hash-locked v2 suite."""

import argparse
import csv
import json
import subprocess
import tempfile
from pathlib import Path

import av
import numpy as np

from make_clip_v2 import command, sha256
from verify_clip_v2 import match_disparity, read_marker


def encode(path, *args):
    subprocess.run(command(*args, path), check=True)


def validate_load(movie, truth):
    with movie.open("rb") as encoded, av.open(encoded) as container:
        stream = container.streams.video[0]
        assert (stream.width, stream.height, stream.average_rate) == (5760, 2880, 60)
        assert stream.codec_context.name == "hevc" and stream.codec_context.format.name == "yuv420p10le"
        assert stream.profile == "Main 10"
        count = samples = 0
        for count, frame in enumerate(container.decode(stream), 1):
            if (count - 1) % 24:
                continue
            thumb = frame.reformat(width=1440, height=720, format="gray").to_ndarray()
            left, right = np.hsplit(thumb, 2)
            i = count - 1
            read_marker(left, i, "L")
            read_marker(right, i, "R")
            assert match_disparity(left, right, 357, 451) == int(truth[i]["far_l_minus_r_px"])
            if i < 300:
                assert match_disparity(left, right, 326, 325) == int(truth[i]["target_l_minus_r_px"])
            samples += 1
        assert count == 480
        return dict(profile=stream.profile, decoded=count, stereo_samples=samples,
                    width=stream.width, height=stream.height, fps=60,
                    video_bps=stream.bit_rate)


def generate(source, out):
    finite = source / "FiniteFar_180_SBS.mp4"
    expected = dict(line.split("  ", 1)[::-1] for line in
                    (Path(__file__).parent / "evidence/v2.sha256").read_text().splitlines())
    for name in (finite.name, "FiniteFar.truth.csv", "Compass_360_MONO.mp4"):
        if sha256(source / name) != expected[name]:
            raise ValueError(f"Unexpected v2 input: {name}")
    with (source / "FiniteFar.truth.csv").open() as f:
        truth = list(csv.DictReader(f))
    load = out / "Active_5.7K60_180_SBS.mp4"
    encode(load, "-i", finite, "-map", "0:v", "-map", "0:a:0", "-vf",
           "scale=5760:2880:flags=bilinear,format=p010le", "-c:v", "hevc_nvenc",
           "-preset", "p4", "-profile:v", "main10", "-pix_fmt", "p010le", "-g", "60",
           "-bf", "3", "-rc", "cbr", "-b:v", "65M", "-maxrate", "65M", "-bufsize",
           "130M", "-tag:v", "hvc1", "-c:a", "copy", "-movflags", "+faststart")
    results = {"active_stereo": validate_load(load, truth)}
    stereo = out / "Metadata_360.mkv"
    # Use the decoded R marker from the reference stereo movie on the bottom eye.
    encode(stereo, "-i", source / "Compass_360_MONO.mp4", "-i", finite, "-filter_complex",
           "[1:v]crop=200:36:980:252[m];[0:v]split[top][base];[base][m]overlay=620:252[bottom];[top][bottom]vstack[v]",
           "-map", "[v]", "-t", "2", "-c:v", "libx264", "-preset", "ultrafast",
           "-crf", "14", "-threads:v", "4", "-flags:v", "+bitexact", "-fflags", "+bitexact",
           "-metadata:s:v:0", "stereo_mode=top_bottom")
    with av.open(str(stereo)) as container:
        frame = next(container.decode(video=0))
        top, bottom = np.vsplit(frame.to_ndarray(format="gray"), 2)
        read_marker(top, 0, "L", x=620, y=252)
        read_marker(bottom, 0, "R", x=620, y=252)
        results["stereo_360"] = {"size": [frame.width, frame.height], "eye_markers": ["L", "R"],
                                 "side_data": [s.type.name for s in frame.side_data],
                                 "metadata": dict(container.streams.video[0].metadata)}
        assert ("STEREO3D" in results["stereo_360"]["side_data"] or
                container.streams.video[0].metadata.get("stereo_mode") == "top_bottom")
    flat = out / "Aspect_2D.mp4"
    encode(flat, "-f", "lavfi", "-i", "color=black:s=960x540:r=60",
           "-vf", "drawbox=x=380:y=170:w=200:h=200:color=white:t=fill,setsar=1",
           "-t", "1", "-c:v", "libx264", "-preset", "ultrafast", "-threads:v", "2")
    with av.open(str(flat)) as container:
        frame = next(container.decode(video=0))
        yy, xx = np.nonzero(frame.to_ndarray(format="gray") > 180)
        assert (int(np.ptp(xx))+1, int(np.ptp(yy))+1) == (200, 200)
    results["flat_square_px"] = [200, 200]
    broken = out / "Interrupted_180_SBS.mp4"
    with finite.open("rb") as f:
        broken.write_bytes(f.read(finite.stat().st_size // 2))
    count = 0
    error = None
    try:
        with av.open(str(broken)) as container:
            for _ in container.decode(video=0):
                count += 1
    except av.FFmpegError as exc:
        error = type(exc).__name__
    assert 0 < count < 480
    results["interrupted"] = {"decoded_before_end": count, "expected": 480, "decoder_error": error}
    results["sha256"] = {p.name: sha256(p) for p in sorted(out.iterdir())}
    (out / "results.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.output.exists():
        parser.error("choose a new output directory")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.output.parent) as temp:
        stage = Path(temp) / "files"
        stage.mkdir()
        generate(args.source, stage)
        stage.rename(args.output)
    print((args.output / "results.json").read_text())
