"""Read the FiniteFar flash on the decoded GPU surface and sample libmpv's audio PTS."""
import argparse
from contextlib import nullcontext
import hashlib
import json
import math
import subprocess
import tempfile
from pathlib import Path


FIXTURE = "c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0"


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def record(exe, media, work, track):
    actions = work / "cues.txt"
    actions.write_text(f"0 pause\n1.3 audio {track}\n1.6 state\n1.8 play\n10.1 state\n10.2 quit\n")
    journal = work / "run.jsonl"
    subprocess.run([str(exe), "--simulator", "--file", str(media), "--fixture-markers",
                    "--profile", str(work / "profile"), "--script", str(actions), "--log", str(journal)],
                   cwd=exe.parent, stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT,
                   timeout=45, check=True)
    rows = [json.loads(line) for line in journal.read_text(encoding="utf-8-sig").splitlines()]
    states = [r["data"]["media"] for r in rows if r["kind"] == "state"]
    if len(states) != 2 or any(m["Audio"] != str(track) or m["AudioOutput"] != "wasapi" for m in states):
        raise ValueError("Selected audio track or WASAPI device was not confirmed")
    if not states[-1]["Ended"]:
        raise ValueError("Movie did not reach the end")
    play_clock = next(r["clock"] for r in rows if r["kind"] == "command" and r["data"]["command"] == "play")
    observed = {}
    for row in rows:
        if row["kind"] != "fixture-marker":
            continue
        mark = row["data"]
        frame = mark["id"]
        event, phase = divmod(frame, 60)
        if (mark["Clock"] <= play_clock or mark["AudioPts"] is None or event >= 8 or phase >= 3
                or mark["flash"] - mark["black"] < 128 or event in observed):
            continue
        observed[event] = dict(event=event, source_id=frame, audio_pts=mark["AudioPts"],
                               audio_minus_frame_pts_ms=round((mark["AudioPts"] - frame / 60) * 1000, 3))
    return {"track": track, "observed": list(observed.values()), "missing": sorted(set(range(8)) - observed.keys())}


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("exe", type=Path)
    cli.add_argument("clip", type=Path)
    cli.add_argument("report", type=Path)
    cli.add_argument("--journal-dir", type=Path, help="Keep all ten raw player journals in a new directory")
    args = cli.parse_args()
    exe, clip = args.exe.resolve(strict=True), args.clip.resolve(strict=True)
    if sha256(clip) != FIXTURE:
        cli.error("Expected the v2 FiniteFar fixture")
    runs = []
    if args.journal_dir is not None:
        args.journal_dir.mkdir(parents=True)
    journals = (nullcontext(args.journal_dir.resolve()) if args.journal_dir is not None
                else tempfile.TemporaryDirectory(prefix="ParallaxAV-"))
    with journals as temp:
        for trial in range(5):
            for track in (1, 2):
                work = Path(temp) / f"{trial}-{track}"
                work.mkdir()
                runs.append(dict(trial=trial + 1, **record(exe, clip, work, track)))
    offsets = sorted(abs(m["audio_minus_frame_pts_ms"]) for r in runs for m in r["observed"])
    result = {"boundary": "Decoded source texture versus most recent libmpv audio clock snapshot",
              "clip_sha256": FIXTURE, "app_dll_sha256": sha256(exe.with_suffix(".dll")),
              "exe_sha256": sha256(exe), "expected_events": 80, "observed_events": len(offsets),
              "absolute_p95_ms": offsets[math.ceil(len(offsets) * .95)-1] if offsets else None,
              "absolute_max_ms": max(offsets, default=None), "runs": runs}
    args.report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf8")
    print({k: v for k, v in result.items() if k != "runs"})


if __name__ == "__main__":
    main()
