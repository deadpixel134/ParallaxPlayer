"""Validate the installed application's library, speed and optional stereo correction."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile
from types import SimpleNamespace

from av_clock import FIXTURE, sha256

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "comfort"))
from test_player import controls, paired, run


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("clip", type=Path)
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    exe, clip = args.exe.resolve(strict=True), args.clip.resolve(strict=True)
    if sha256(clip) != FIXTURE:
        parser.error("Use the v2 FiniteFar clip for the installed stereo test")
    with tempfile.TemporaryDirectory(prefix="Parallax-installed-") as temp:
        work = Path(temp)
        playback = work / "library.json"
        subprocess.run([sys.executable, str(Path(__file__).with_name("library_playback.py")),
                        str(exe), str(clip), str(playback)], check=True, timeout=40)
        toggles = controls(SimpleNamespace(exe=exe, out=work, v2=clip.parent))
        states = ["0 pause", "1.5 subtitle no", "1.6 seek 0.8", "2.5 state",
                  "2.7 comfort on", "3.2 state", "3.3 pair stable", "3.7 quit"]
        captures, trace = run(exe, clip, work, "same-frame", states)
        modes = [r["data"]["ComfortStatus"] for r in trace if r["kind"] == "state"]
        observed = paired(captures, "stable", expected=48)
        assert modes == ["Off", "Applied"] and observed["counter_changed_pixels"] == [0, 0]
        before, after = [p[0] for p in observed["subject"]]
        assert 0 < after < 0.8 * before
        result = dict(build=json.loads((exe.parent / "build-info.json").read_text(encoding="utf-8-sig")),
                      library=json.loads(playback.read_text(encoding="utf8")),
                      correction_dll_sha256=sha256(exe.parent / "parallax_comfort.dll"),
                      modes=modes, stable_frame=observed, toggle_and_fallback=toggles)
    args.report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf8")
    print(f"Verified {toggles['toggles']} switches and frame 48 disparity {before:.2f} to {after:.2f} pixels")


if __name__ == "__main__":
    main()
