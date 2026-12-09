"""Run the Windows ParallaxPlayer simulator and retain its native telemetry."""
import argparse
import csv
import ctypes as c
from ctypes import wintypes as w
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import time


CLIP_NAME = "Load_5.7K60_180_SBS.mp4"
CLIP_HASH = "c177ee6a3a6fedfbe594aa667af5cd53ac273e8fab34891b41e0df9fea9c13b5"


def utc():
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds")


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def write_json(path, data):
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    temporary.replace(path)


def bind(dll, name, result, *arguments):
    function = getattr(dll, name)
    function.restype = result
    function.argtypes = arguments
    return function


class Memory(c.Structure):
    _fields_ = [("cb", w.DWORD), ("faults", w.DWORD)] + [
        (name, c.c_size_t) for name in (
            "peak_working", "working", "peak_paged", "paged", "peak_nonpaged",
            "nonpaged", "pagefile", "peak_pagefile", "private",
        )
    ]


class CounterValue(c.Structure):
    _fields_ = [("status", w.DWORD), ("value", c.c_double)]


class CounterItem(c.Structure):
    _fields_ = [("name", w.LPWSTR), ("counter", CounterValue)]


class WindowsMetrics:
    def __init__(self, process):
        self.pid = process.pid
        kernel = c.WinDLL("kernel32", use_last_error=True)
        self.close = bind(kernel, "CloseHandle", w.BOOL, w.HANDLE)
        open_process = bind(kernel, "OpenProcess", w.HANDLE, w.DWORD, w.BOOL, w.DWORD)
        self.handle = open_process(0x1000, False, process.pid)
        if not self.handle:
            raise c.WinError(c.get_last_error())
        self.memory = bind(kernel, "K32GetProcessMemoryInfo", w.BOOL, w.HANDLE, c.POINTER(Memory), w.DWORD)
        self.handles = bind(kernel, "GetProcessHandleCount", w.BOOL, w.HANDLE, c.POINTER(w.DWORD))
        user = c.WinDLL("user32")
        self.foreground = bind(user, "GetForegroundWindow", w.HWND)
        self.owner = bind(user, "GetWindowThreadProcessId", w.DWORD, w.HWND, c.POINTER(w.DWORD))
        pdh = c.WinDLL("pdh")
        open_query = bind(pdh, "PdhOpenQueryW", w.LONG, w.LPCWSTR, c.c_size_t, c.POINTER(w.HANDLE))
        add = bind(pdh, "PdhAddEnglishCounterW", w.LONG, w.HANDLE, w.LPCWSTR, c.c_size_t, c.POINTER(w.HANDLE))
        self.collect = bind(pdh, "PdhCollectQueryData", w.LONG, w.HANDLE)
        self.array = bind(pdh, "PdhGetFormattedCounterArrayW", w.LONG, w.HANDLE, w.DWORD,
                          c.POINTER(w.DWORD), c.POINTER(w.DWORD), c.c_void_p)
        self.close_query = bind(pdh, "PdhCloseQuery", w.LONG, w.HANDLE)
        self.query = w.HANDLE()
        self.counters = {}
        self.errors = {}
        result = open_query(None, 0, c.byref(self.query))
        if result:
            self.errors["open_query"] = hex(result & 0xffffffff)
            return
        for name, path in {
            "dedicated": r"\GPU Process Memory(*)\Dedicated Usage",
            "shared": r"\GPU Process Memory(*)\Shared Usage",
            "engine": r"\GPU Engine(*)\Utilization Percentage",
        }.items():
            counter = w.HANDLE()
            result = add(self.query, path, 0, c.byref(counter))
            if result:
                self.errors[name] = hex(result & 0xffffffff)
            else:
                self.counters[name] = counter
        self.collect(self.query)

    def __enter__(self):
        return self

    def __exit__(self, *_error):
        if self.query:
            self.close_query(self.query)
        self.close(self.handle)

    def values(self, name):
        if name not in self.counters:
            return {}
        size, count = w.DWORD(), w.DWORD()
        counter = self.counters[name]
        status = self.array(counter, 0x200 | 0x8000, c.byref(size), c.byref(count), None)
        if (status & 0xffffffff) != 0x800007d2 or not size.value:
            return {}
        buffer = c.create_string_buffer(size.value)
        if self.array(counter, 0x200 | 0x8000, c.byref(size), c.byref(count), buffer):
            return {}
        items = c.cast(buffer, c.POINTER(CounterItem * count.value)).contents
        return {item.name: item.counter.value for item in items if item.counter.status in (0, 1)}

    def sample(self):
        memory = Memory()
        memory.cb = c.sizeof(memory)
        handles, foreground = w.DWORD(), w.DWORD()
        private_bytes = memory.private if self.memory(self.handle, c.byref(memory), memory.cb) else None
        handle_count = handles.value if self.handles(self.handle, c.byref(handles)) else None
        window = self.foreground()
        if window:
            self.owner(window, c.byref(foreground))
        if self.query:
            self.collect(self.query)
        prefix = f"pid_{self.pid}_"

        def gpu_bytes(name):
            matches = [value for instance, value in self.values(name).items() if instance.startswith(prefix)]
            return round(sum(matches)) if matches else None

        engine = self.values("engine")
        other_by_pid = {}
        own_decode = []
        for instance, percent in engine.items():
            match = re.match(r"pid_(\d+)_", instance)
            if not match:
                continue
            pid = int(match[1])
            if pid == self.pid:
                if instance.endswith("engtype_VideoDecode"):
                    own_decode.append(percent)
            else:
                other_by_pid[pid] = other_by_pid.get(pid, 0) + percent
        top_other = sorted(other_by_pid.items(), key=lambda item: -item[1])[:3]
        return (
            private_bytes, handle_count, gpu_bytes("dedicated"), gpu_bytes("shared"),
            round(sum(own_decode), 3) if own_decode else None,
            round(sum(other_by_pid.values()), 3) if engine else None,
            " ".join(f"{pid}={percent:.2f}" for pid, percent in top_other if percent >= 1),
            int(foreground.value == self.pid) if foreground.value else None,
        )


class Progress:
    def __init__(self):
        self.frames = 0
        self.first = None
        self.first_texture = None
        self.latest = None
        self.last_texture = None
        self.exit = False
        self.display = None

    def event(self, event, now):
        kind, data = event["kind"], event["data"]
        if kind == "display":
            self.display = data
            if data["xr"] != "Simulator":
                raise RuntimeError(f"Unexpected display backend: {data}")
        if kind in {"failure", "init-failed", "xr-unavailable"}:
            raise RuntimeError(f"Player {kind}: {data}")
        if kind == "exit":
            self.exit = True
        if kind not in {"sample", "exit"}:
            return
        media = data["metrics"]["media"]
        if media["Status"] == "Error":
            raise RuntimeError(f"Media error: {media['Error']}")
        if data["metrics"]["comfortOn"]:
            raise RuntimeError("Original playback changed to correction mode")
        count = data["metrics"]["Frames"]
        if count > self.frames:
            if media["Decoder"] and not media["Decoder"].startswith("d3d11va"):
                raise RuntimeError(f"Unexpected decoder: {media['Decoder']}")
            if media["Decoder"].startswith("d3d11va"):
                if self.first is None:
                    self.first_texture = event["seconds"]
                    self.first = now
                    print(f"{utc()} first hardware-backed texture advance", flush=True)
                self.latest = now
            self.last_texture = event["seconds"]
        self.frames = count


def run(args):
    if args.seconds < 5:
        raise ValueError("Use at least five seconds")
    exe = args.exe.resolve(strict=True)
    clip = args.clip.resolve(strict=True)
    profile = args.profile.resolve()
    output = args.output.resolve()
    output.mkdir(parents=True)
    profile.parent.mkdir(parents=True, exist_ok=True)
    profile.mkdir()
    manifest = {"status": "preparing", "source_commit": args.source_commit, "build": args.build,
                "exe": str(exe), "clip": str(clip), "profile": str(profile), "host": platform.platform(),
                "required_seconds": args.seconds, "created_utc": utc()}
    manifest_path = output / "run.json"
    write_json(manifest_path, manifest)
    process = None
    progress = Progress()
    reason = "unknown exit"
    clock = time.monotonic
    try:
        manifest["clip_sha256"] = digest(clip)
        if manifest["clip_sha256"] != CLIP_HASH:
            raise ValueError("Clip SHA-256 differs from the acceptance fixture")
        binaries = sorted(path for path in exe.parent.rglob("*")
                          if path.is_file() and path.suffix.lower() in {".exe", ".dll", ".sks", ".json"})
        manifest["artifact_sha256"] = {str(path.relative_to(exe.parent)): digest(path) for path in binaries}
        journal = output / "player.jsonl"
        command = [str(exe), "--simulator", "--file", str(clip), "--profile", str(profile),
                   "--log", str(journal), "--loop", "--seconds", str(args.seconds + 8)]
        manifest["command"] = command
        start = clock()
        with (output / "stdout.txt").open("wb") as stdout, (output / "stderr.txt").open("wb") as stderr:
            process = subprocess.Popen(command, cwd=exe.parent, stdout=stdout, stderr=stderr,
                                       creationflags=subprocess.CREATE_NO_WINDOW)
        manifest.update(status="running", pid=process.pid, start_utc=utc())
        write_json(manifest_path, manifest)
        print(f"{manifest['start_utc']} launched PID {process.pid} for {args.seconds}s: {output}", flush=True)
        pending = b""
        offset = 0
        next_sample = 0.0
        with WindowsMetrics(process) as metrics, (output / "resources.csv").open("w", newline="", encoding="utf-8") as stream:
            manifest["gpu_counter_setup_errors"] = metrics.errors
            writer = csv.writer(stream)
            writer.writerow(["utc", "elapsed_s", "since_first_texture_s", "private_bytes", "handles",
                             "dedicated_gpu_bytes", "shared_gpu_bytes", "own_video_decode_pct",
                             "other_gpu_engine_pct_sum", "other_top_pid_pct", "foreground"])
            while True:
                now = clock()
                elapsed = now - start
                if journal.exists():
                    with journal.open("rb") as log:
                        log.seek(offset)
                        pending += log.read()
                        offset = log.tell()
                    *lines, pending = pending.split(b"\n")
                    for line in lines:
                        progress.event(json.loads(line), now)
                if process.poll() is not None:
                    observed = ((progress.last_texture or 0) - progress.first_texture
                                if progress.first_texture is not None else 0)
                    manifest["observed_progress_seconds"] = round(observed, 3)
                    if process.returncode != 0 or not progress.exit or min(observed, elapsed) < args.seconds:
                        raise RuntimeError(f"Early/unclean exit (rc={process.returncode}, active span={observed:.3f}s)")
                    reason = "player time limit reached and player shut down normally"
                    break
                if progress.first is None and elapsed >= 20:
                    raise TimeoutError("No hardware-backed texture advance within 20s")
                if progress.latest is not None and now - progress.latest >= 12:
                    raise TimeoutError("No hardware-backed texture advance for 12s")
                if elapsed >= args.seconds + 35:
                    raise TimeoutError("Player exceeded the bounded exit deadline")
                if elapsed >= next_sample:
                    active = "" if progress.first_texture is None else round(elapsed - progress.first_texture, 3)
                    writer.writerow([utc(), round(elapsed, 3), active, *metrics.sample()])
                    stream.flush()
                    next_sample = int(elapsed) + 1
                time.sleep(0.05)
        manifest["status"] = "completed"
        return 0
    except (Exception, KeyboardInterrupt) as error:
        reason = f"{type(error).__name__}: {error}"
        manifest["status"] = "failed"
        print(reason, flush=True)
        return 1
    finally:
        if process is not None:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=10)
            manifest["process_exit_code"] = process.returncode
            manifest["elapsed_seconds"] = round(clock() - start, 3)
        manifest.update(exit_reason=reason, end_utc=utc(), display=progress.display)
        write_json(manifest_path, manifest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, required=True)
    parser.add_argument("--profile", type=Path, required=True, help="new scratch directory")
    parser.add_argument("--output", type=Path, required=True, help="new evidence directory")
    parser.add_argument("--clip", type=Path, default=Path(os.environ.get("TEMP", ".")) /
                        "ParallaxPlayer-acceptance-v2-final" / CLIP_NAME)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--build", choices=["installed-release-candidate", "development-release"], required=True)
    parser.add_argument("--seconds", type=int, default=3600)
    raise SystemExit(run(parser.parse_args()))


if __name__ == "__main__":
    main()
