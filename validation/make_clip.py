"""Generate the shared, fixed-camera SBS test movie and exact disparity/flash timeline."""

import argparse
import csv
import hashlib
import math
import shutil
import subprocess
import tempfile
from pathlib import Path

import cv2
import numpy as np


def ffmpeg_path():
    if installed := shutil.which("ffmpeg"):
        return installed
    import imageio_ffmpeg
    return imageio_ffmpeg.get_ffmpeg_exe()


def render(frame, background, subject):
    # One 480 x 480 eye becomes 1920 x 1920 in the encoded movie.
    t = frame / 60
    disparity = round(12 + 10 * math.sin(2 * math.pi * t / 4))
    eyes = []
    for sign, label in ((1, "L"), (-1, "R")):
        eye = background.copy()
        if 8 <= t < 12:
            eye = 255 - eye
        left = 168 + sign * (disparity // 2)
        eye[168:312, left:left + 144] = subject
        if 6 <= t < 8:
            eye[140:350, 242:270] = (40, 90, 130)
        if t >= 12:
            eye[:] = (45, 45, 45)
        cv2.putText(eye, label, (24, 82), 0, 1.7, (230, 230, 230), 3)
        cv2.putText(eye, str(frame), (320, 455), 0, 0.7, (230, 230, 230), 2)
        if frame % 60 < 3:
            eye[14:46, 224:256] = 255
        eyes.append(eye)
    return np.hstack(eyes), 2 * (disparity // 2) * 4


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    out = args.directory.resolve()
    out.mkdir(parents=True, exist_ok=True)
    output = out / "Approach_180_SBS.mp4"
    rng = np.random.default_rng(180)
    background = cv2.GaussianBlur(rng.integers(0, 140, (480, 480, 3), dtype=np.uint8), (7, 7), 0)
    subject = cv2.resize(rng.integers(30, 245, (36, 36, 3), dtype=np.uint8),
                         (144, 144), interpolation=cv2.INTER_NEAREST)
    with tempfile.TemporaryDirectory(dir=out) as scratch:
        work = Path(scratch)
        subtitles = []
        for lang, caption in (("eng", "Approaching subject"), ("kor", "다가오는 피사체")):
            path = work / f"{lang}.srt"
            path.write_text(f"1\n00:00:01,000 --> 00:00:05,000\n{caption}\n", encoding="utf-8")
            subtitles.append(path)
        command = [ffmpeg_path(), "-hide_banner", "-loglevel", "error", "-y",
                   "-f", "rawvideo", "-pix_fmt", "bgr24", "-s", "960x480", "-r", "60", "-i", "pipe:0"]
        for hz in (440, 880):
            expression = f"aevalsrc=if(lt(mod(t\\,1)\\,0.05)\\,0.4*sin(2*PI*{hz}*t)\\,0):s=48000:d=16"
            command += ["-f", "lavfi", "-i", expression]
        for path in subtitles:
            command += ["-i", str(path)]
        command += ["-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-map", "4:s",
                    "-vf", "scale=3840:1920:flags=bilinear", "-c:v", "libx264", "-preset", "ultrafast",
                    "-crf", "24", "-threads:v", "4", "-g", "60", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-c:s", "mov_text", "-metadata:s:s:0", "language=eng",
                    "-metadata:s:s:1", "language=kor", "-movflags", "+faststart", str(work / output.name)]
        with subprocess.Popen(command, stdin=subprocess.PIPE) as encoder, (work / "truth.csv").open("w", newline="") as truth:
            writer = csv.writer(truth)
            writer.writerow(["frame", "seconds", "subject_left_minus_right_px", "flash", "occluder", "low_texture"])
            for frame in range(960):
                image, disparity = render(frame, background, subject)
                encoder.stdin.write(image.tobytes())
                writer.writerow([frame, frame / 60, disparity if frame < 720 else "", int(frame % 60 < 3),
                                 int(360 <= frame < 480), int(frame >= 720)])
            encoder.stdin.close()
            if encoder.wait():
                raise RuntimeError("FFmpeg could not encode the reference clip")
        (work / output.name).replace(output)
        (work / "truth.csv").replace(out / "truth.csv")
        for path in subtitles:
            path.replace(out / f"{output.stem}.{path.name}")
    with output.open("rb") as movie:
        print(hashlib.file_digest(movie, "sha256").hexdigest(), output)


if __name__ == "__main__":
    main()
