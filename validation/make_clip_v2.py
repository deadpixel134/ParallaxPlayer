"""Create the v2 acceptance suite in a new directory on the same volume."""

import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

import imageio_ffmpeg
import numpy as np


FPS = 60
EYE = 720
FRAMES = 480
SEED_FRAMES = 240
FFMPEG_SHA256 = "2ce797a0f88d7f067180338fb227f7b1928ea727bd9a4d7a1d022f7c52af71a3"
MARKER_XY = (260, 252)
MARKER_SCALE = 4
MARKER_SIZE = (200, 36)
FLASH = (10, 12, 24, 24)
BLACK = (34, 12, 48, 24)
BIT_CENTERS = [(58 + bit * 11, 16) for bit in range(10)]
LABEL = (178, 10)
GLYPHS = {
    "L": ["100", "100", "100", "100", "111"],
    "R": ["110", "101", "110", "101", "101"],
    "F": ["111", "100", "110", "100", "100"],
    "N": ["101", "111", "111", "111", "101"],
    "S": ["111", "100", "111", "001", "111"],
}


def sha256(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def ffmpeg_path():
    # Use the wheel's only bundled binary, ignoring PATH and environment overrides.
    binary = Path(imageio_ffmpeg.__file__).parent / "binaries" / "ffmpeg-win-x86_64-v7.1.exe"
    if not binary.is_file() or sha256(binary) != FFMPEG_SHA256:
        raise RuntimeError("FFmpeg executable does not match requirements-v2.txt")
    return binary


def command(*args):
    return [str(ffmpeg_path()), "-hide_banner", "-loglevel", "error", "-nostdin", *map(str, args)]


def glyph(image, x, y, letter, scale):
    for row, pixels in enumerate(GLYPHS[letter]):
        for col, dot in enumerate(pixels):
            if dot == "1":
                image[y + row * scale:y + (row + 1) * scale,
                      x + col * scale:x + (col + 1) * scale] = 235


def marker(frame, eye):
    width, height = MARKER_SIZE
    image = np.full((height, width, 3), 20, np.uint8)
    for index, (x0, y0, x1, y1) in enumerate((FLASH, BLACK)):
        image[y0:y1, x0:x1] = 255 if index == 0 and frame % FPS < 3 else 0
    for bit, (x, y) in enumerate(BIT_CENTERS):
        image[y - 5:y + 5, x - 4:x + 4] = 235 if frame & (1 << bit) else 0
    glyph(image, *LABEL, eye, 3)
    return image


def textures():
    rng = np.random.default_rng(1802026)
    far = rng.integers(32, 190, (2, EYE // 3, EYE // 3 + 16, 3), dtype=np.uint8)
    target = rng.integers(60, 236, (2, 34, 40, 3), dtype=np.uint8)
    occluder = rng.integers(12, 210, (56, 10, 3), dtype=np.uint8)
    return tuple(texture.repeat(3, axis=-3).repeat(3, axis=-2)
                 for texture in (far, target, occluder))


def geometry(frame, finite):
    cut = int(frame >= 150)
    far = 11 if finite else 0
    target = (13 if finite else 22) + frame // 48 % 4
    if cut:
        target += 5 if finite else 10
    return cut, far, target, 36 if 66 <= frame < 120 else None, frame >= 300


def render(frame, finite, scene):
    cut, far, target, occluder, low_texture = geometry(frame, finite)
    far_texture, subject_texture, near_texture = scene
    row = {"frame": frame, "pts_60hz": frame, "scene": cut, "cut": int(frame == 150),
           "flash": int(frame % FPS < 3), "low_texture": int(low_texture),
           "target_l_minus_r_px": target, "far_l_minus_r_px": far,
           "occluder_l_minus_r_px": occluder}
    eyes = []
    for eye in ("L", "R"):
        def offset(disparity):
            return disparity - disparity // 2 if eye == "L" else -(disparity // 2)

        shift = offset(far)
        image = far_texture[cut, :, 24 - shift:24 - shift + EYE].copy()
        target_x = 300 + frame // 12 % 12 + offset(target)
        subject = subject_texture[cut]
        if low_texture:
            # The silhouette remains, with a uniform interior.
            image[309:411, target_x:target_x + 120] = (150, 154, 151)
        else:
            image[309:411, target_x:target_x + 120] = subject
        side = eye.lower()
        row[f"target_{side}_xyxy"] = f"{target_x} 309 {target_x + 120} 411"
        row[f"far_{side}_xyxy"] = f"{320 + shift} 440 {416 + shift} 494"
        row[f"occluder_{side}_xyxy"] = ""
        if occluder:
            near_x = 354 + offset(occluder)
            image[233:401, near_x:near_x + 30] = near_texture
            row[f"occluder_{side}_xyxy"] = f"{near_x} 233 {near_x + 30} 401"
        x, y = MARKER_XY
        width, height = MARKER_SIZE
        image[y:y + height, x:x + width] = marker(frame, eye)
        glyph(image, 350, 190, "F", 6)
        eyes.append(image)
    return eyes, row


def pipe_video(args, frames):
    with subprocess.Popen(command(*args), stdin=subprocess.PIPE) as encoder:
        try:
            for image in frames:
                encoder.stdin.write(image.tobytes())
        finally:
            encoder.stdin.close()
        if encoder.wait():
            raise RuntimeError("FFmpeg video encoding failed")


def raw_input(width, height):
    return ["-f", "rawvideo", "-pixel_format", "rgb24", "-video_size", f"{width}x{height}",
            "-framerate", str(FPS), "-i", "pipe:0"]


def h264_output():
    return ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "13", "-threads:v", "4",
            "-pix_fmt", "yuv420p", "-movflags", "+faststart"]


def clicks(hz, seconds):
    expression = f"aevalsrc=if(lt(mod(t\\,1)\\,0.05)\\,0.4*sin(2*PI*{hz}*t)\\,0):s=48000:d={seconds}"
    return ["-f", "lavfi", "-i", expression]


def approach(out, finite, scene):
    stem = "FiniteFar" if finite else "InfinityVeto"
    movie = out / f"{stem}_180_SBS.mp4"
    with (out / f"{stem}.truth.csv").open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=list(render(0, finite, scene)[1]))
        writer.writeheader()

        def frames():
            for frame in range(FRAMES):
                eyes, row = render(frame, finite, scene)
                writer.writerow(row)
                yield np.hstack(eyes)

        args = raw_input(2 * EYE, EYE)
        if finite:
            paths = []
            for language, caption in (("eng", "Approaching subject"), ("kor", "다가오는 피사체")):
                path = movie.with_suffix(f".{language}.srt")
                path.write_bytes(f"1\n00:00:01,000 --> 00:00:05,000\n{caption}\n".encode())
                paths.append(path)
            args += clicks(440, 8) + clicks(880, 8)
            args += ["-i", paths[0], "-i", paths[1],
                     "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-map", "4:s",
                     "-c:a", "aac", "-c:s", "mov_text",
                     "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "handler_name=English 440 Hz",
                     "-metadata:s:a:1", "language=kor", "-metadata:s:a:1", "handler_name=Korean 880 Hz",
                     "-metadata:s:s:0", "language=eng", "-metadata:s:s:1", "language=kor"]
        pipe_video([*args, *h264_output(), movie], frames())


def projection_variants(out, scene):
    for name, vf in (
        ("Front_180_TB.mp4", "crop=720:720:0:0[l];[0:v]crop=720:720:720:0[r];[l][r]vstack"),
        ("Reversed_180_SBS.mp4", "crop=720:720:0:0[l];[0:v]crop=720:720:720:0[r];[r][l]hstack"),
        ("Front_2D.mp4", "crop=720:720:0:0,scale=960:540,setsar=1"),
    ):
        subprocess.run(command("-i", out / "FiniteFar_180_SBS.mp4", "-filter_complex", vf,
                               "-an", "-sn", "-t", "2", *h264_output(), out / name), check=True)

    def panorama():
        # 360° × 180°, front is the image centre and rear straddles the seam.
        height, width = EYE, 2 * EYE
        image = np.full((height, width, 3), 42, np.uint8)
        image[0:80] = (22, 60, 155)
        image[-80:] = (142, 44, 24)
        image[260:460, :96] = (14, 138, 84)
        image[260:460, -96:] = (14, 138, 84)
        for x, y, letter in ((708, 210, "F"), (708, 20, "N"), (708, 660, "S"),
                             (30, 337, "R"), (1386, 337, "R")):
            glyph(image, x, y, letter, 8)
        for frame in range(120):
            image[252:288, 620:820] = marker(frame, "L")
            yield image

    pipe_video([*raw_input(1440, 720), *h264_output(), out / "Compass_360_MONO.mp4"], panorama())
    # Isolated, incomplete MP4 header leaves no readable moov or media payload.
    with (out / "FiniteFar_180_SBS.mp4").open("rb") as source:
        (out / "Retry_180_SBS.mp4").write_bytes(source.read(40))


def load_clip(out, epochs):
    seed = out / "LoadSeed_5.7K60_180_SBS.mp4"
    graph = ("[1:v]scale=800:144:flags=neighbor[marker];"
             "[0:v][marker]overlay=1040:1008:shortest=1,format=p010le,split[l][r];"
             "[l][r]hstack")
    pipe_video(["-f", "lavfi", "-i", "testsrc2=s=2880x2880:r=60,noise=alls=22:allf=t+u:all_seed=18026",
                *raw_input(*MARKER_SIZE), "-filter_complex_threads", "4", "-filter_complex", graph,
                "-an", "-frames:v", SEED_FRAMES, "-c:v", "hevc_nvenc", "-preset", "p4", "-profile:v", "main10",
                "-pix_fmt", "p010le", "-g", "60", "-bf", "3", "-b_ref_mode", "middle", "-forced-idr", "1",
                "-rc", "cbr", "-b:v", "65M", "-maxrate", "65M", "-bufsize", "130M",
                "-tag:v", "hvc1", "-movflags", "+faststart", seed],
               (marker(frame, "L") for frame in range(SEED_FRAMES)))
    # Stream-copy epochs inside one MP4 timeline. Playback does not seek at an epoch boundary.
    subprocess.run(command("-stream_loop", epochs - 1, "-i", seed, *clicks(440, epochs * 4),
                           "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac",
                           "-metadata:s:a:0", "language=eng", "-movflags", "+faststart",
                           out / "Load_5.7K60_180_SBS.mp4"), check=True)


def suite(out, epochs, semantic_only):
    scene = textures()
    approach(out, False, scene)
    approach(out, True, scene)
    projection_variants(out, scene)
    if not semantic_only:
        load_clip(out, epochs)
    calibration = {
        "fps": FPS, "eye_width": EYE, "horizontal_degrees_180": 180,
        "box_coordinates": "eye-local xyxy, half-open, origin at upper left",
        "disparity_sign": "x_left minus x_right; positive is crossed",
        "marker": {"origin": MARKER_XY, "size": MARKER_SIZE, "flash_xyxy": FLASH,
                   "black_xyxy": BLACK, "bit_xy_lsb_first": BIT_CENTERS, "glyph_xy": LABEL},
        "load": None if semantic_only else {
            "packed_size": [5760, 2880], "marker_scale": MARKER_SCALE,
            "frames_per_epoch": SEED_FRAMES, "epochs": epochs,
            "global_id": "round(video_pts_seconds * 60); local marker = global_id mod 240",
        },
        "mono_360": {"marker_origin": [620, 252], "width": 1440, "height": 720},
    }
    (out / "fixture.json").write_bytes((json.dumps(calibration, indent=2) + "\n").encode())
    hashes = [f"{sha256(path)}  {path.name}" for path in sorted(out.iterdir())]
    (out / "SHA256SUMS").write_bytes(("\n".join(hashes) + "\n").encode())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--epochs", type=int, default=150, help="4-second HEVC epochs in the load file")
    parser.add_argument("--semantic-only", action="store_true")
    args = parser.parse_args()
    if args.epochs < 1:
        parser.error("--epochs must be positive")
    if sys.version_info[:3] != (3, 12, 9):
        parser.error("use CPython 3.12.9 and requirements-v2.txt")
    out = args.directory.resolve()
    if out.name.casefold() == "parallaxplayer-acceptance-v1" or out.exists():
        parser.error("choose a new output directory outside the v1 suite")
    v1 = (Path(tempfile.gettempdir()) / "ParallaxPlayer-acceptance-v1").resolve()
    if out.is_relative_to(v1):
        parser.error("choose a directory outside the v1 suite")
    with tempfile.TemporaryDirectory(prefix=".parallax-v2-", dir=out.parent) as scratch:
        staging = Path(scratch) / out.name
        staging.mkdir()
        suite(staging, args.epochs, args.semantic_only)
        os.rename(staging, out)
    print(out / "SHA256SUMS")


if __name__ == "__main__":
    main()
