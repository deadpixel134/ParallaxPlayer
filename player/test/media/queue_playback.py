"""Exercise queue EOF and transport commands through a published player."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player", type=Path, required=True)
    parser.add_argument("--fixture", type=Path, required=True)
    args = parser.parse_args()
    player = args.player.resolve(strict=True)
    with args.fixture.open("rb") as fixture:
        if hashlib.file_digest(fixture, "sha256").hexdigest() != (
            "c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0"
        ):
            parser.error("expected the eight-second v2 FiniteFar fixture")

    with tempfile.TemporaryDirectory(prefix="ParallaxQueuePlayback-") as directory:
        exercise(player, args.fixture, Path(directory))


def exercise(player, fixture, work):
    first = work / "QueueFirst_180_SBS.mp4"
    second = work / "QueueSecond_180_SBS.mp4"
    missing = work / "QueueMissing_180_SBS.mp4"
    for target in first, second:
        shutil.copyfile(fixture, target)
    commands = work / "commands.txt"
    commands.write_text(
        f"0 queue-add {first}\n0 queue-add {missing}\n0 queue-add {second}\n0 queue-play\n"
        "22 play\n34 queue-previous\n38 queue-next\n", encoding="utf-8"
    )
    journal = work / "events.jsonl"
    with (work / "console.txt").open("wb") as console:
        subprocess.run(
            [player, "--simulator", "--seconds", "50", "--profile", work / "profile",
             "--log", journal, "--script", commands],
            cwd=player.parent, stdout=console, stderr=subprocess.STDOUT, check=True, timeout=80,
        )
    events = [json.loads(line) for line in journal.read_text(encoding="utf-8-sig").splitlines()]
    opens = [
        event for event in events
        if event["kind"] == "command" and event["data"]["command"] == "open"
    ]
    paths = [event["data"]["argument"] for event in opens]
    if paths != list(map(str, [first, second, first, second])):
        raise AssertionError(f"Unexpected queue open order {paths} in {journal}")
    elapsed = opens[1]["seconds"] - opens[0]["seconds"]
    if not 7.5 <= elapsed <= 12.5:
        raise AssertionError(f"First advancement did not occur near EOF ({elapsed}s) in {journal}")
    steps = [event["data"]["Generation"] for event in events if event["kind"] == "first-step-complete"]
    if steps != [1, 2, 3, 4]:
        diagnostics = [(event["seconds"], event["kind"], event["data"]) for event in events
                       if event["kind"] in ("first-scene-frame", "first-step-complete", "queue-end", "error")]
        raise AssertionError(f"Queue openings did not render four media generations {steps}: {diagnostics}")
    ends = [event["data"]["generation"] for event in events if event["kind"] == "queue-end"]
    if ends != [2, 2, 4]:
        raise AssertionError(f"Expected the final item to stop at each EOF, including after replay, got {ends}")
    print(json.dumps({"displayedGenerations": steps, "automaticAdvanceSeconds": elapsed,
                      "openingOrder": [Path(path).name for path in paths], "stoppedAtEnd": ends}, indent=2))


if __name__ == "__main__":
    main()
