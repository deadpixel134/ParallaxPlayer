"""Check decoded v2 measurements without importing the generator."""

import argparse
from collections import Counter
import csv
import hashlib
import json
from pathlib import Path

import av
import numpy as np


def check_hashes(root):
    for line in (root / "SHA256SUMS").read_text().splitlines():
        expected, name = line.split("  ", 1)
        with (root / name).open("rb") as file:
            assert hashlib.file_digest(file, "sha256").hexdigest() == expected, name


def read_marker(eye, frame_id, label, scale=1, x=260, y=252):
    def read(dx, dy):
        return int(eye[y + dy * scale, x + dx * scale])

    assert sum((read(58 + bit * 11, 16) > 128) << bit for bit in range(10)) == frame_id
    assert (read(17, 18) > 160) == (frame_id % 60 < 3)
    assert read(41, 18) < 32
    assert read(179, 11) > 155
    assert (read(182, 11) > 155) == (label == "R")


def match_disparity(left, right, x, y):
    patch = left[y:y + 20, x:x + 21].astype(np.int16)
    errors = {}
    for disparity in range(-48, 49):
        candidate = right[y:y + 20, x - disparity:x - disparity + 21]
        errors[disparity] = np.abs(patch - candidate).mean()
    first, second, *_ = sorted(errors, key=errors.get)
    assert errors[second] - errors[first] > 4, (x, y, first, errors[first], errors[second])
    return first


def box(row, key):
    return tuple(map(int, row[key].split()))


def scene_check(root, stem, finite):
    with (root / f"{stem}.truth.csv").open(newline="", encoding="utf-8") as file:
        truth = list(csv.DictReader(file))
    assert len(truth) == 480
    with av.open(root / f"{stem}_180_SBS.mp4") as media:
        count = 0
        measured = Counter()
        residual = []
        post_far = set()
        cuts = {}
        for i, frame in enumerate(media.decode(video=0)):
            count += 1
            row = truth[i]
            assert frame.pts * frame.time_base * 60 == i == int(row["pts_60hz"])
            assert int(row["cut"]) == (i == 150) and int(row["flash"]) == (i % 60 < 3)
            left, right = np.split(frame.to_ndarray(format="gray"), 2, axis=1)
            read_marker(left, i, "L")
            read_marker(right, i, "R")
            if i % 12 and i not in (65, 66, 119, 120, 149, 150, 299, 300, 479):
                continue
            far = match_disparity(left, right, 362, 451)
            assert far == int(row["far_l_minus_r_px"]) == (11 if finite else 0)
            # Apply the candidate correction in image space and measure its sign again.
            corrected_l, corrected_r = np.roll(left, -5, axis=1), np.roll(right, 4, axis=1)
            corrected_far = match_disparity(corrected_l, corrected_r, 357, 451)
            assert corrected_far == far - 9
            post_far.add(corrected_far)
            measured["far"] += 1
            target = int(row["target_l_minus_r_px"])
            if i >= 300:
                for pixels, eye in ((left, "l"), (right, "r")):
                    x, y, x1, y1 = box(row, f"target_{eye}_xyxy")
                    interior = pixels[y + 6:y1 - 6, x + 6:x1 - 6]
                    assert np.std(interior) < 1 and interior.mean() > 140
                    assert np.std(pixels[y + 6:y1 - 6, x - 34:x - 10]) > 10
                measured["low_texture"] += 1
            else:
                assert match_disparity(left, right, 326, 325) == target
                measured["target"] += 1
                corrected_target = match_disparity(corrected_l, corrected_r, 321, 325)
                assert corrected_target == target - 9
                residual.append((target, corrected_target))
                if i in (149, 150):
                    cuts[i] = target
            if 66 <= i < 120:
                near = match_disparity(left, right, 376, 365)
                assert near == int(row["occluder_l_minus_r_px"]) == 36 > target > far
                for eye in ("l", "r"):
                    near_x0, near_y0, near_x1, near_y1 = box(row, f"occluder_{eye}_xyxy")
                    target_x0, target_y0, target_x1, target_y1 = box(row, f"target_{eye}_xyxy")
                    assert max(near_x0, target_x0) < min(near_x1, target_x1)
                    assert max(near_y0, target_y0) < min(near_y1, target_y1)
                measured["occluder"] += 1
            else:
                assert not row["occluder_l_minus_r_px"]
        assert count == 480
        assert cuts[150] - cuts[149] >= 5
        source_p95, output_p95 = np.percentile(residual, 95, axis=0, method="inverted_cdf") / 4
        if finite:
            assert min(post_far) == 2 and output_p95 <= 3 and output_p95 <= 0.8 * source_p95
        else:
            assert max(post_far) == -9
    return {"decoded": count, "independent_samples": dict(measured), "cut_px": cuts,
            "test_shift_px": 9, "post_shift_far_px": sorted(post_far),
            "target_source_and_shifted_p95_degrees": [source_p95, output_p95]}


def tracks(root):
    path = root / "FiniteFar_180_SBS.mp4"
    results = []
    with av.open(path) as media:
        assert [s.metadata["language"] for s in media.streams.subtitles] == ["eng", "kor"]
        assert [s.metadata["language"] for s in media.streams.audio] == ["eng", "kor"]
        assert [s.metadata["handler_name"] for s in media.streams.audio] == [
            "English 440 Hz", "Korean 880 Hz"]
    for index, hz in enumerate((440, 880)):
        with av.open(path) as media:
            audio = list(media.decode(audio=index))
        assert audio[0].pts * audio[0].time_base == 0
        samples = np.concatenate([frame.to_ndarray().ravel() for frame in audio])
        onsets = []
        for second in range(8):
            # AAC can smear the physical onset over a few samples.
            sample = second * 48000
            start = max(0, sample - 480)
            crossings = np.flatnonzero(np.abs(samples[start:sample + 480]) > 0.12)
            assert crossings.size
            onsets.append(round((start + crossings[0] - sample) / 48, 3))
            window = samples[sample:sample + 2400]
            assert abs(np.argmax(abs(np.fft.rfft(window))) * 20 - hz) <= 20
        assert max(map(abs, onsets)) < 10
        results.append({"hz": hz, "onset_error_ms_from_source_flash": onsets})
    return results


def variants(root):
    for name, size in (("Front_2D.mp4", (960, 540)), ("Front_180_TB.mp4", (720, 1440)),
                       ("Reversed_180_SBS.mp4", (1440, 720)), ("Compass_360_MONO.mp4", (1440, 720))):
        with av.open(root / name) as media:
            frames = 0
            for i, frame in enumerate(media.decode(video=0)):
                frames += 1
                assert (frame.width, frame.height) == size
                if i not in (0, 1, 59, 60, 119):
                    continue
                image = frame.to_ndarray(format="gray")
                if "TB" in name:
                    read_marker(image[:720], i, "L")
                    read_marker(image[720:], i, "R")
                elif "Reversed" in name:
                    read_marker(image[:, :720], i, "R")
                    read_marker(image[:, 720:], i, "L")
                elif "360" in name:
                    read_marker(image, i, "L", x=620)
                    assert all(image[y, x] > 200 for x, y in
                               ((710, 212), (710, 22), (710, 662), (32, 339), (1388, 339)))
            assert frames == 120
    decoded_corrupt_frame = False
    try:
        with av.open(root / "Retry_180_SBS.mp4") as media:
            if media.streams.video:
                decoded_corrupt_frame = next(media.decode(video=0), None) is not None
    except av.error.InvalidDataError:
        pass
    assert not decoded_corrupt_frame, "corrupt fixture unexpectedly decodes"
    return "four variants decoded 120 frames each; corrupt file rejected"


def load_stream(root, load):
    epochs = load["epochs"]
    path = root / "Load_5.7K60_180_SBS.mp4"
    with av.open(path) as media:
        stream = media.streams.video[0]
        assert stream.codec_context.name == "hevc" and stream.codec_context.profile == "Main 10"
        assert stream.codec_context.format.name == "yuv420p10le"
        assert (stream.width, stream.height) == (5760, 2880)
        assert stream.average_rate == 60 and 50_000_000 <= stream.bit_rate <= 150_000_000
        rate = stream.bit_rate
        indexes = set()
        reordered = 0
        prev_pts = -1
        inversions = 0
        for packet in media.demux(stream):
            if packet.pts is None:
                continue
            index = packet.pts * stream.time_base * 60
            assert index.denominator == 1 and index not in indexes
            indexes.add(index)
            reordered += packet.pts != packet.dts
            inversions += packet.pts < prev_pts
            prev_pts = packet.pts
        assert indexes == set(range(240 * epochs)) and inversions > 0 and reordered > 0
    samples = sorted({0, 1, 59, 60, 236, 239, epochs * 240 - 2}
                     | ({240, 241, 240 * (epochs // 2) + 29} if epochs > 1 else set()))
    b_frames = 0
    with av.open(path) as media:
        stream = media.streams.video[0]
        for target in samples:
            media.seek(round(target / 60 / stream.time_base), stream=stream)
            for frame in media.decode(stream):
                index = frame.pts * frame.time_base * 60
                if index >= target:
                    assert index == target
                    read_marker(frame.to_ndarray(format="gray"), target % 240, "L",
                                scale=4, x=1040, y=1008)
                    b_frames += frame.pict_type == 3
                    break
            else:
                raise AssertionError(f"could not decode frame {target}")
    assert b_frames
    return {"frames_in_pts_grid": len(indexes), "pts_dts_differ": reordered,
            "packet_pts_inversions": inversions, "video_bps": rate,
            "software_seek_frames": samples, "decoded_b_frame_samples": b_frames}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    root = args.directory
    check_hashes(root)
    fixture = json.loads((root / "fixture.json").read_text())
    result = {
        "fixture": str(root),
        "ffmpeg_libraries": av.library_versions,
        "infinity": scene_check(root, "InfinityVeto", False),
        "finite": scene_check(root, "FiniteFar", True),
        "audio": tracks(root),
        "variants": variants(root),
    }
    if fixture["load"]:
        result["load"] = load_stream(root, fixture["load"])
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
