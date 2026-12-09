"""Create a disposable local library for the same VR controller and PC mouse tasks."""
import argparse
import datetime as dt
import json
import os
from pathlib import Path
import shutil


def make_library(source, root):
    sphere = source / "Compass_360_MONO.mp4"
    finite = source / "FiniteFar_180_SBS.mp4"
    flat = source / "Front_2D.mp4"
    for clip in (sphere, finite, flat):
        if not clip.is_file():
            raise FileNotFoundError(clip)
    root.mkdir(parents=True, exist_ok=False)
    a, b = root / "01 촬영 원본", root / "02 개인 상영"
    deep = a / "촬영지" / "봄 산책"
    trash = root / "휴지통 시험용"
    for folder in (a, b, deep, trash / "하위 폴더"):
        folder.mkdir(parents=True, exist_ok=True)
    origin = dt.datetime(2025, 4, 1, tzinfo=dt.timezone.utc).timestamp()
    names = []
    for number in range(1, 98):
        name = f"같은 장소에서 고정 카메라로 촬영한 산책 영상 - 제{number:03}회.mp4"
        target = a / name
        shutil.copyfile(finite if number in (7, 83) else sphere, target)
        # The name and timestamp orders deliberately disagree. Do not use
        # hardlinks here: each directory entry needs an independent timestamp.
        stamp = origin + ((number * 47) % 97) * 60
        os.utime(target, (stamp, stamp))
        names.append(name)
    for number in (1, 2, 3):
        movie = b / f"평면 촬영 {number}.mp4"
        shutil.copyfile(flat, movie)
        os.utime(movie, (origin + 60 * number, origin + 60 * number))
    shutil.copyfile(sphere, deep / "동쪽 전망_360_MONO.mp4")
    shutil.copyfile(flat, trash / "하위 폴더" / "함께 이동할 영상.mp4")
    shutil.copyfile(flat, root / "별도 삭제할 파일.mp4")
    manifest = {
        "name_sorted_folder": b.name, "modified_desc_folder": a.name,
        "first_file_by_name": names[0],
        "first_file_by_modified_desc": max((a / name for name in names), key=lambda p: p.stat().st_mtime).name,
        "multi_select_for_queue": [str((a / names[n - 1]).relative_to(root)) for n in (7, 83)],
        "deep_folder": str(deep.relative_to(root)), "trash_folder": trash.name,
        "trash_file": "별도 삭제할 파일.mp4", "preserve": [a.name, b.name],
    }
    (root / "expected.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf8")
    return manifest


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("v2", type=Path)
    cli.add_argument("new_folder", type=Path)
    parsed = cli.parse_args()
    print(json.dumps(make_library(parsed.v2, parsed.new_folder), ensure_ascii=False, indent=2))
