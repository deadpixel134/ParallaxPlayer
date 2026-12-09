"""Check an independent 8-second indoor stereo recording. Read the first 192 MiB of MH_01_easy.bag."""

import argparse
import io
import json
import struct
from pathlib import Path

import cv2
import numpy as np
from test_budget_player import digest, encode, measure
from test_player import paired, run


def uint(stream):
    size = stream.read(4)
    if len(size) != 4:
        raise EOFError
    return struct.unpack("<I", size)[0]


def block(stream):
    size = uint(stream)
    value = stream.read(size)
    if len(value) != size:
        raise EOFError
    return value


def records(stream):
    while True:
        try:
            raw = io.BytesIO(block(stream))
            data = block(stream)
        except EOFError:
            return
        fields = {}
        while raw.tell() < len(raw.getbuffer()):
            key, value = block(raw).split(b"=", 1)
            fields[key] = value
        yield fields, data


def stereo(archive, calibration):
    params = cv2.FileStorage(str(calibration), cv2.FILE_STORAGE_READ)
    maps = {}
    for eye, side in ((b"/cam0/image_raw", "LEFT"), (b"/cam1/image_raw", "RIGHT")):
        matrices = [params.getNode(side + "." + key).mat() for key in ("K", "D", "R", "P")]
        maps[eye] = cv2.initUndistortRectifyMap(*matrices, (752, 480), cv2.CV_32FC1)
    params.release()
    topics = {}
    pending = {}
    index = 0
    with archive.open("rb") as stream:
        assert stream.readline() == b"#ROSBAG V2.0\n"
        for header, data in records(stream):
            if header[b"op"] != b"\x05":
                continue
            assert header[b"compression"] == b"none"
            for item, payload in records(io.BytesIO(data)):
                conn = item[b"conn"]
                if item[b"op"] == b"\x07":
                    topics[conn] = item[b"topic"]
                elif item[b"op"] == b"\x02" and topics.get(conn) in maps:
                    msg = io.BytesIO(payload)
                    msg.read(4)
                    stamp = msg.read(8)
                    block(msg)  # frame_id
                    h, w = uint(msg), uint(msg)
                    assert (h, w, block(msg)) == (480, 752, b"mono8")
                    msg.read(1)
                    stride = uint(msg)
                    gray = np.frombuffer(block(msg), np.uint8).reshape(h, stride)[:, :w]
                    eye = topics[conn]
                    synchronized = pending.setdefault(stamp, {})
                    synchronized[eye] = cv2.remap(gray, *maps[eye], cv2.INTER_LINEAR)
                    if len(synchronized) == 2:
                        del pending[stamp]
                        if index >= 80:
                            pair = np.hstack([synchronized[eye] for eye in maps])
                            yield cv2.cvtColor(pair, cv2.COLOR_GRAY2BGR)
                        index += 1
                        if index == 240:
                            return
    raise ValueError(f"Only {index} timestamp-matched camera pairs in supplied bag prefix")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("exe", "bag", "calibration", "ffmpeg", "out"):
        p.add_argument("--" + name, type=Path, required=True)
    args = p.parse_args()
    args.out.mkdir(parents=True)
    movie = args.out / "MachineHall_180_SBS.mp4"
    encode(movie, stereo(args.bag, args.calibration), 20, args.ffmpeg)
    root, rows = run(
        args.exe,
        movie,
        args.out,
        "machine-hall",
        [
            "0 pause",
            "1.7 comfort on",
            "2 play",
            "3.55 pair a",
            "5.55 pair b",
            "7.55 pair c",
            "10.5 quit",
        ],
    )
    report = measure(rows, None, "machine-hall")
    report.update(
        hashes={p.name: digest(p) for p in (args.bag, args.calibration, movie)},
        pairs={label: paired(root, label) for label in "abc"},
        synchronized_source_pairs=160,
    )
    (args.out / "euroc.json").write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    main()
