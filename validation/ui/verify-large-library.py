"""Exercise the Release simulator's 97-file library with Windows mouse input."""

import argparse
import ctypes as ct
from ctypes import wintypes as win
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from make_library_fixture import make_library


USER = ct.windll.user32
USER.SetWindowPos.argtypes = (win.HWND, win.HWND, ct.c_int, ct.c_int, ct.c_int, ct.c_int, win.UINT)
WINDOW_CALLBACK = ct.WINFUNCTYPE(win.BOOL, win.HWND, win.LPARAM)


def simulator_window(pid):
    matches = []

    @WINDOW_CALLBACK
    def inspect(hwnd, _):
        owner = win.DWORD()
        name = ct.create_unicode_buffer(64)
        USER.GetWindowThreadProcessId(hwnd, ct.byref(owner))
        USER.GetClassNameW(hwnd, name, len(name))
        if owner.value == pid and name.value == "Parallax Player":
            matches.append(hwnd)
        return True

    USER.EnumWindows(inspect, 0)
    if len(matches) != 1:
        raise RuntimeError(f"Expected one simulator window for PID {pid}, got {matches}")
    return matches[0]


def solve(rows):
    """Solve the eight coefficients of a screen-to-panel homography."""
    for column in range(8):
        pivot = max(range(column, 8), key=lambda row: abs(rows[row][column]))
        rows[column], rows[pivot] = rows[pivot], rows[column]
        divisor = rows[column][column]
        rows[column] = [value / divisor for value in rows[column]]
        for row in range(8):
            if row != column:
                weight = rows[row][column]
                rows[row] = [value - weight * term for value, term in zip(rows[row], rows[column])]
    return [row[-1] for row in rows]


class Simulator:
    def __init__(self, player, run, name):
        self.log = run / f"{name}.jsonl"
        self.output = (run / f"{name}-console.log").open("wb")
        self.process = subprocess.Popen(
            [str(player), "--simulator", "--seconds", "240", "--profile",
             str(run / "profile"), "--log", str(self.log), "--panel-log"],
            stdout=self.output, stderr=subprocess.STDOUT,
        )
        self.inputs = (run / f"{name}-input.jsonl").open("w", encoding="utf-8")
        self.hwnd = None

    def __enter__(self):
        return self

    def __exit__(self, *_):
        try:
            if self.process.poll() is None and self.hwnd:
                self.post(0x0010)  # WM_CLOSE
            if self.process.wait(timeout=10) != 0:
                raise RuntimeError(f"Simulator exited with {self.process.returncode}: {self.log}")
        finally:
            if self.process.poll() is None:
                self.process.kill()
                self.process.wait()
            self.inputs.close()
            self.output.close()

    def post(self, message, flags=0, packed_point=0):
        if not USER.PostMessageW(self.hwnd, message, flags, packed_point):
            raise ct.WinError()

    def events(self):
        if not self.log.exists():
            return []
        with self.log.open(encoding="utf-8") as file:
            return [json.loads(line) for line in file if line.endswith("\n")]

    def wait(self, description, predicate, timeout=15, after=0, retry=None):
        deadline = time.monotonic() + timeout
        next_retry = time.monotonic() + 0.7
        while time.monotonic() < deadline and self.process.poll() is None:
            samples = [event for event in self.events() if event["kind"] == "sample"]
            if samples and samples[-1]["seconds"] > after and predicate(samples[-1]["data"]):
                event = samples[-1]
                self.inputs.write(json.dumps({"observed": description, "at": event["seconds"]}) + "\n")
                self.inputs.flush()
                print(f"{event['seconds']:6.2f}s {description}", flush=True)
                return event
            if retry is not None and time.monotonic() > next_retry:
                retry()
                next_retry = time.monotonic() + 0.7
            time.sleep(0.07)
        raise AssertionError(f"Timed out waiting for {description}: {self.log}")

    def library(self, description, predicate, **kwargs):
        return self.wait(description, lambda data: data.get("library") and predicate(data["library"]), **kwargs)

    def move(self, x, y):
        point = win.POINT(x, y)
        if not USER.ClientToScreen(self.hwnd, ct.byref(point)) or not USER.SetCursorPos(point.x, point.y):
            raise ct.WinError()
        return x | (y << 16)

    def ensure_cursor(self, x, y):
        if not USER.SetWindowPos(self.hwnd, -1, 0, 0, 0, 0, 0x0013):
            raise ct.WinError()
        USER.SetForegroundWindow(self.hwnd)
        self.move(x, y)

    def calibrate(self):
        self.hwnd = simulator_window(self.process.pid)
        rect = win.RECT()
        if not USER.GetClientRect(self.hwnd, ct.byref(rect)):
            raise ct.WinError()
        self.width, self.height = rect.right, rect.bottom
        rows = []
        for fraction_x, fraction_y in ((.3, .25), (.7, .25), (.3, .6), (.7, .6)):
            x, y = round(self.width * fraction_x), round(self.height * fraction_y)
            self.ensure_cursor(x, y)
            event = self.library(f"cursor calibration ({x}, {y})", lambda item: self.cursor_at(item, x, y),
                                 retry=lambda: self.ensure_cursor(x, y))
            layout = event["data"]["library"]["targets"]
            px, py = layout["mouse"]
            actual_x, actual_y = layout["cursor"]
            u, v = actual_x / self.width, actual_y / self.height
            rows.extend(([u, v, 1, 0, 0, 0, -u * px, -v * px, px],
                         [0, 0, 0, u, v, 1, -u * py, -v * py, py]))
        self.transform = solve(rows)

    def aim(self, px, py):
        a, b, c, d, e, f, g, h = self.transform
        ax, bx, ay, by = a - px * g, b - px * h, d - py * g, e - py * h
        cx, cy = px - c, py - f
        det = ax * by - ay * bx
        x = round(self.width * (cx * by - cy * bx) / det)
        y = round(self.height * (ax * cy - ay * cx) / det)
        assert 0 <= x < self.width and 0 <= y < self.height, (px, py, x, y)
        packed = self.move(x, y)
        event = self.library(f"pointer reached panel ({px:.0f}, {py:.0f})", lambda item: self.cursor_at(item, x, y)
                             and abs(item["targets"]["mouse"][0] - px) < 5
                             and abs(item["targets"]["mouse"][1] - py) < 5,
                             retry=lambda: self.ensure_cursor(x, y))
        return packed, event

    @staticmethod
    def cursor_at(item, x, y):
        layout = item["targets"]
        cx, cy = layout["cursor"]
        return layout["mouse"] is not None and abs(cx - x) <= 2 and abs(cy - y) <= 2

    def button(self, target):
        event = self.library(f"{target} visible",
                             lambda item: any(box["Id"] == target for box in item["targets"]["targets"]))
        return next((box["x"], box["y"]) for box in event["data"]["library"]["targets"]["targets"]
                    if box["Id"] == target)

    def click(self, target):
        location, event = self.aim(*self.button(target))
        self.inputs.write(json.dumps({"click": target, "after": event["seconds"]}) + "\n")
        self.post(0x0201, 1, location)  # WM_LBUTTONDOWN
        time.sleep(0.09)
        self.post(0x0202, 0, location)  # WM_LBUTTONUP

    def drag(self, target, finish, label):
        location, _ = self.aim(*self.button(target))
        self.post(0x0201, 1, location)
        self.library("selected row picked up", lambda item: item["targets"]["dragging"] == target)
        destination, event = self.aim(*finish)
        assert event["data"]["library"]["targets"]["dragging"] == target
        self.inputs.write(json.dumps({"drop": label, "after": event["seconds"]}) + "\n")
        self.post(0x0202, 0, destination)
        return event["seconds"]


def folder(item, path):
    return item["page"] == "Files" and item["Folder"] == str(path) and not item["Loading"]


def row(item, filename, prefix="entry"):
    return f"{prefix}-{item['rows'].index(filename)}"


def run_test(player, clips, run):
    root = run / "fixture"
    manifest = make_library(clips, root)
    main = root / manifest["modified_desc_folder"]
    other = root / manifest["name_sorted_folder"]
    deep = root / manifest["deep_folder"]
    selected = [str(root / path) for path in manifest["multi_select_for_queue"]]
    seventh, eighty_third = (Path(path).name for path in selected)
    latest = manifest["first_file_by_modified_desc"]
    assert len(list(main.glob("*.mp4"))) == 97 and "033" in latest
    profile = run / "profile"
    profile.mkdir()
    (profile / "library.json").write_text(json.dumps(
        {"LastBrowsedFolder": str(root), "RecentFiles": [], "FavoriteFolders": []}), encoding="utf-8")

    with Simulator(player, run, "save") as app:
        event = app.library("fixture root opened", lambda item: folder(item, root) and main.name in item["rows"])
        app.calibrate()
        app.click(row(event["data"]["library"], main.name))
        event = app.library("name order starts at 001", lambda item: folder(item, main)
                            and item["rows"][1] == manifest["first_file_by_name"])
        seeds = event["data"]["library"]["rows"][1:3]
        baseline = [str(main / name) for name in seeds]
        for seed in seeds:
            app.click(row(event["data"]["library"], seed, "select"))
        app.click("add-selected")
        app.library("seeded an ordered two-item queue", lambda item: item["queue"] == baseline)
        for seed in seeds:
            app.click(row(event["data"]["library"], seed, "select"))
        for page, name, paths in ((2, seventh, selected[:1]), (14, eighty_third, selected)):
            app.click("page-jump")
            app.library("page chooser opened", lambda item: item["page"] == "PageJump")
            if page > 20:
                app.click("next")
            app.click(f"jump-{page}")
            event = app.library(f"jumped directly to page {page}", lambda item: folder(item, main)
                                and item["number"] == page and name in item["rows"])
            app.click(row(event["data"]["library"], name, "select"))
            app.library(f"selection on page {page}", lambda item: item["SelectedPaths"] == paths)

        source = row(event["data"]["library"], eighty_third)
        drop = event["data"]["library"]["targets"]["drop"]
        after = app.drag(source, (1200, 146), "outside")
        app.library("outside release preserved existing queue and selection",
                    lambda item: not item["targets"]["dragging"] and item["queue"] == baseline
                    and item["SelectedPaths"] == selected, after=after)
        after = app.drag(source, drop, "right queue")
        app.library("right release appended 007 then 083",
                    lambda item: item["queue"] == [*baseline, *selected], after=after)
        for _ in seeds:
            app.click("queue-entry-0")
            app.click("queue-remove")
        app.library("queue contains 007 then 083", lambda item: item["queue"] == selected)
        app.click("queue-name")
        app.library("save dialog opened", lambda item: item["page"] == "QueueName")
        app.click("queue-save")
        app.library("saved both items", lambda item: len(item["saved"]) == 1 and item["queue"] == selected)

        app.click("sort")
        event = app.library("modified descending starts with episode 033",
                            lambda item: folder(item, main) and item["Sort"] == {"Key": 1, "Descending": True}
                            and item["rows"][1] == latest)
        app.click(row(event["data"]["library"], deep.parent.name))
        event = app.library("entered first child", lambda item: folder(item, deep.parent) and deep.name in item["rows"])
        app.click(row(event["data"]["library"], deep.name))
        app.library("entered nested child", lambda item: folder(item, deep))
        app.click("parent")
        app.library("parent restored child focus",
                    lambda item: folder(item, deep.parent) and item["FocusedPath"] == str(deep))
        app.click("folder-back")
        app.library("back returned to nested child", lambda item: folder(item, deep))
        for path in (deep.parent, main, root):
            app.click("parent")
            app.library(f"parent reached {path.name}", lambda item: folder(item, path))
        event = app.library("other folder visible", lambda item: other.name in item["rows"])
        app.click(row(event["data"]["library"], other.name))
        app.library("other folder independently uses name order", lambda item: folder(item, other)
                    and item["Sort"] == {"Key": 0, "Descending": False} and len(item["rows"]) == 3
                    and item["rows"] == sorted(item["rows"]))
        app.click("folder-back")
        event = app.library("back returned to fixture root", lambda item: folder(item, root))
        app.click(row(event["data"]["library"], main.name))
        app.library("return restored descending sort, selection and focused episode",
                    lambda item: folder(item, main) and item["Sort"] == {"Key": 1, "Descending": True}
                    and item["SelectedPaths"] == selected and item["FocusedPath"] == selected[1]
                    and eighty_third in item["rows"])

    with Simulator(player, run, "restart") as app:
        app.library("restart restored folder, sort, selection and focused episode",
                    lambda item: folder(item, main) and item["Sort"] == {"Key": 1, "Descending": True}
                    and item["SelectedPaths"] == selected and item["FocusedPath"] == selected[1]
                    and eighty_third in item["rows"] and not item["queue"] and len(item["saved"]) == 1)
        app.calibrate()
        app.click("saved-0")
        app.library("loaded 007 then 083 from saved list", lambda item: item["queue"] == selected)
        app.click("queue-play")
        for path in selected:
            def playing(data):
                media = data["metrics"]["media"]
                return media["Path"] == path and media["Loaded"] and not media["Paused"]

            first = app.wait(f"{Path(path).name} started", playing, timeout=65)
            metrics = first["data"]["metrics"]
            app.wait(f"{Path(path).name} advanced playback and rendered frames",
                     lambda data: playing(data)
                     and data["metrics"]["media"]["Position"] > metrics["media"]["Position"] + .5
                     and data["metrics"]["Frames"] > metrics["Frames"],
                     after=first["seconds"])
        events = app.events()
        opens = [event["data"]["argument"] for event in events if event["kind"] == "command"
                 and event["data"]["command"] == "open"]
        first_frames = [event["data"] for event in events if event["kind"] == "first-scene-frame"]
        assert opens == selected and len(first_frames) == 2, (opens, first_frames)
        print("First scene frames:", json.dumps(first_frames), flush=True)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("clips", type=Path, help="Directory containing the v2 fixture clips")
    cli.add_argument("--player", type=Path, default=Path(__file__).resolve().parents[2] /
                     "player/bin/Release/net10.0-windows/win-x64/ParallaxPlayer.exe")
    args = cli.parse_args()
    if os.name != "nt":
        cli.error("Windows is required")
    run = Path(tempfile.mkdtemp(prefix="Parallax97-"))
    print(f"Evidence: {run}", flush=True)
    for name in ("ParallaxPlayer.dll", "libmpv-2.dll"):
        with args.player.with_name(name).open("rb") as stream:
            print(f"{name} SHA-256 {hashlib.file_digest(stream, 'sha256').hexdigest()}", flush=True)
    original = win.POINT()
    USER.GetCursorPos(ct.byref(original))
    try:
        run_test(args.player.resolve(strict=True), args.clips.resolve(strict=True), run)
    finally:
        USER.SetCursorPos(original.x, original.y)
