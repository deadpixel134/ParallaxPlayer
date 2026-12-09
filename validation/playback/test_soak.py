"""Small regression tests for the harness clock, counters and visible failures."""
import contextlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from analyze import classify_progress, resource_stats, window_stats
from soak import Progress


class PlaybackTest(unittest.TestCase):
    def test_native_time_retained_when_events_arrive_in_one_read(self):
        progress = Progress()
        metrics = {"media": {"Status": "Playing", "Decoder": "d3d11va"}, "comfortOn": False, "Frames": 1}
        event = {"seconds": 1.4, "kind": "sample", "data": {"metrics": metrics}}
        with contextlib.redirect_stdout(io.StringIO()):
            progress.event(event, 13.0)
        metrics["Frames"] = 601
        event["seconds"] = 11.4
        progress.event(event, 13.0)
        self.assertEqual(10.0, progress.last_texture - progress.first_texture)
        self.assertEqual(13.0, progress.latest)
        metrics["media"]["Decoder"] = "no"
        metrics["Frames"] += 1
        with self.assertRaisesRegex(RuntimeError, "Unexpected decoder"):
            progress.event(event, 14.0)

    def test_clock_wrap_stall_and_counter_reset(self):
        samples = []
        for index, (clock, frames, drops) in enumerate([
            (599.50, 100, 10), (599.75, 115, 12), (0, 115, 1), (0.25, 115, 2),
            (0.50, 115, 2), (0.75, 115, 2), (1, 115, 2), (1.25, 115, 2),
            (1.50, 115, 2), (1.75, 115, 2), (2, 115, 2), (2.25, 130, 2),
        ]):
            samples.append({"t": index / 4, "clock": clock, "duration": 600, "texture": frames,
                            "restart": (1 if clock > 590 else 2), "status": "Playing",
                            "audio_pts": clock, "video_pts": None, "drops": drops,
                            "decoder_drops": 0, "scene_steps": index * 35, "redraws": 0})
        boundaries, gaps, regressions, stalls, paused = classify_progress(samples, 3600)
        self.assertEqual(2, boundaries[0]["entering_iteration"])
        self.assertEqual(2.25, boundaries[0]["observed_texture_hold_s"])
        self.assertTrue(stalls[0]["observed_at_least_2s"])
        self.assertEqual(([], [], []), (gaps, regressions, paused))
        report = window_stats(samples, 0, 600)
        self.assertEqual(1.0, report["media_clock_rate"])
        self.assertEqual(3, report["mpv_reported_vo_drops"])
        self.assertEqual(1, report["mpv_vo_drop_counter_decreases"])
        self.assertEqual(0, report["video_pts_samples"])

    def test_resource_baseline_and_missing_counters(self):
        rows = [{"since_first_texture_s": str(tick + 0.1),
                 "private_bytes": str(2**30 + (tick // 300) * 16 * 2**20),
                 "handles": str(500 + tick // 300), "dedicated_gpu_bytes": "", "shared_gpu_bytes": "0"}
                for tick in range(3600)]
        windows, gates = resource_stats(rows, 3600)
        self.assertEqual(12, len(windows))
        self.assertEqual("fail", gates["private_bytes"]["gate"])
        self.assertEqual("unverified", gates["dedicated_gpu_bytes"]["gate"])
        self.assertEqual("pass", gates["shared_gpu_bytes"]["gate"])
        self.assertEqual(10, gates["handles"]["largest_increase"])

    def test_wrong_fixture_exits_nonzero_and_records_reason(self):
        script = Path(__file__).with_name("soak.py")
        analyze = Path(__file__).with_name("analyze.py")
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            clip = root / "wrong.mp4"
            clip.write_bytes(b"wrong fixture")
            output = root / "evidence"
            result = subprocess.run(
                [sys.executable, script, "--exe", sys.executable, "--profile", root / "profile",
                 "--output", output, "--clip", clip, "--source-commit", "self-test",
                 "--build", "development-release", "--seconds", "8"],
                capture_output=True, text=True, timeout=10,
            )
            self.assertEqual(1, result.returncode)
            self.assertIn("Clip SHA-256 differs", result.stdout)
            run = json.loads((output / "run.json").read_text(encoding="utf-8"))
            self.assertEqual("failed", run["status"])
            self.assertNotIn("pid", run)
            result = subprocess.run([sys.executable, analyze, output], capture_output=True, text=True, timeout=10)
            self.assertEqual(1, result.returncode)
            self.assertIn("Scene progress and clean exit: fail", result.stdout)


if __name__ == "__main__":
    unittest.main()
