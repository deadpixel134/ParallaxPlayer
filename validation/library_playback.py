"""Check playback rate against elapsed time and recent files after a failed open."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile

from av_clock import sha256


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("clip", type=Path)
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    exe, clip = args.exe.resolve(strict=True), args.clip.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="Parallax-speed-") as folder:
        work = Path(folder)
        cues = work / "input.txt"
        cues.write_text("1 speed 0.5\n1.3 state\n2.3 state\n2.4 speed 2\n2.7 state\n3.7 state\n"
                        f"3.8 speed 1\n4 state\n4.1 open {work / '없는 영상.mp4'}\n4.8 state\n5 quit\n",
                        encoding="utf-8")
        trace = work / "journal.jsonl"
        subprocess.run([str(exe), "--simulator", "--file", str(clip), "--script", str(cues),
                        "--profile", str(work / "profile"), "--log", str(trace)], check=True, timeout=30,
                       stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT, cwd=exe.parent)
        rows = [json.loads(line) for line in trace.read_text(encoding="utf-8-sig").splitlines()]
        states = [r for r in rows if r["kind"] == "state"]
        clock_hz = next(r["data"]["clockHz"] for r in rows if r["kind"] == "display")
        samples = []
        for start, end, rate in ((states[0], states[1], .5), (states[2], states[3], 2)):
            elapsed = (end["clock"] - start["clock"]) / clock_hz
            source = end["data"]["media"]["Position"] - start["data"]["media"]["Position"]
            assert elapsed > .5 and abs(source / elapsed - rate) < .15
            assert end["data"]["media"]["Speed"] == rate
            samples.append(dict(requested_speed=rate, elapsed_seconds=elapsed, media_seconds=source))
        assert states[4]["data"]["media"]["Speed"] == 1
        assert states[5]["data"]["media"]["Status"] == "Error"
        recent = json.loads((work / "profile/library.json").read_text(encoding="utf8"))["RecentFiles"]
        assert [Path(p) for p in recent] == [clip]
    report = dict(exe_sha256=sha256(exe), assembly_sha256=sha256(exe.with_suffix(".dll")),
                  input_sha256=sha256(clip), rates=samples, restored_speed=1,
                  missing_file_status="Error", recent_files=[clip.name])
    args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf8")
    print(report)


if __name__ == "__main__":
    main()
