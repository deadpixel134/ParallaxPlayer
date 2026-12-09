"""Render the same folder from the same 60-degree camera in two Debug players."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import numpy as np
from PIL import Image


def capture(exe, folder, output, label, temp):
    def cue(kind, value="", frames=1):
        return dict(Kind=kind, Value=value, Frames=frames)

    cues = [cue("wait", "visible=false"), cue("direct", "A"), cue("wait", "paused=true"),
            cue("direct", "B"), cue("wait", "page=Player"), cue("click", "files"),
            cue("wait", "browser=listing"), cue("idle", frames=8),
            cue("capture-fixed", label + ".png")]
    if label == "after":
        cues += [cue("click", "location-detail"), cue("wait", "page=FileName"),
                 cue("capture-fixed", "path.png"), cue("click", "back"),
                 cue("wait", "browser=listing"), cue("click", "entry-0"),
                 cue("wait", "browser=empty"), cue("click", "folder-back"),
                 cue("wait", "browser=listing")]
        # The current build makes each visible ancestor a navigation target.
        cues += [cue("click", "ancestor-1"), cue("wait", "folder=여행 영상"),
                 cue("click", "entry-0"), cue("wait", "folder=부산 해안 산책")]
    cues += [cue("idle", frames=12), cue("pass")]
    plan = temp / (label + ".json")
    plan.write_text(json.dumps(dict(Browser=str(folder), Output=str(output), Cues=cues)),
                    encoding="utf-8")
    run = subprocess.run([exe, "--simulator", "--loop", "--file", folder / "01 송정 해변의 아침_180_LR.mp4",
                          "--seconds", "30", "--profile", temp / label],
                         capture_output=True, timeout=45,
                         env=dict(os.environ, PARALLAX_PANEL_PROBE=str(plan)))
    if run.returncode or b"PANEL PROBE PASS" not in run.stdout or not (output / (label + ".png")).exists():
        raise RuntimeError((run.stdout + run.stderr).decode(errors="replace")[-7000:])


def main():
    parser = argparse.ArgumentParser()
    for name in ("before", "after", "output", "clip"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="VR-", dir=os.environ["PUBLIC"]) as workspace:
        temp = Path(workspace)
        folder = temp / "여행 영상" / "부산 해안 산책"
        (folder / "촬영 원본").mkdir(parents=True)
        (folder / "편집본").mkdir()
        for number, name in enumerate(("송정 해변의 아침", "청사포 등대 앞에서", "바다열차가 지나가는 길",
                                       "미포 정거장의 노을", "광안대교 야경", "새벽 파도 소리"), 1):
            shutil.copyfile(args.clip, folder / f"{number:02} {name}_180_LR.mp4")
        capture(args.before.resolve(), folder, output, "before", temp)
        capture(args.after.resolve(), folder, output, "after", temp)
    sizes = {}
    for label in ("before", "after"):
        with Image.open(output / (label + ".png")) as image:
            assert image.size == (1200, 900)
            pixels = np.array(image.convert("RGB"))
        # Exact color of the explorer backing, excluding the separate bottom transport.
        mask = (pixels == (17, 27, 36)).all(axis=2)
        mask[720:] = False
        columns = np.flatnonzero(mask.sum(axis=0) > 50)
        rows = np.flatnonzero(mask.sum(axis=1) > 75)
        sizes[label] = [int(columns[-1] - columns[0] + 1), int(rows[-1] - rows[0] + 1)]
    assert sizes["after"][0] >= 940 and sizes["after"][1] >= 570, sizes
    assert sizes["after"][0] >= 1.6 * sizes["before"][0], sizes
    print(json.dumps(sizes))


if __name__ == "__main__":
    main()
