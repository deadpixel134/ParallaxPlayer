"""Analyze retained simulator journal and 1 Hz Windows process counters."""
import argparse
import csv
import gzip
import json
import math
from pathlib import Path
from statistics import median


SAMPLE_LIMIT = 0.60
STALL = 2.0
FPS = 60
MIB = 1024 ** 2
COUNTER_LIMITS = {
    "private_bytes": 128 * MIB,
    "dedicated_gpu_bytes": 128 * MIB,
    "shared_gpu_bytes": 128 * MIB,
    "handles": 16,
}


def open_evidence(path):
    if path.exists():
        return path.open(encoding="utf-8", newline="")
    return gzip.open(path.with_suffix(path.suffix + ".gz"), "rt", encoding="utf-8", newline="")


def evidence_exists(path):
    return path.exists() or path.with_suffix(path.suffix + ".gz").exists()


def percentile(values, fraction):
    return sorted(values)[math.ceil(fraction * len(values)) - 1] if values else None


def difference(last, first, field):
    return last[field] - first[field]


def rounds(value):
    return round(value, 4)


def load_progress(journal):
    samples, events = [], []
    start = None
    for event in journal:
        kind, data = event["kind"], event["data"]
        if kind not in ("sample", "exit"):
            events.append(event)
            continue
        metrics = data["metrics"]
        media = metrics["media"]
        if start is None:
            if not metrics["Frames"] or not media["Decoder"].startswith("d3d11va"):
                continue
            start = event["seconds"]
        samples.append({
            "t": event["seconds"] - start, "journal_s": event["seconds"],
            "clock": media["Position"], "duration": media["Duration"],
            "video_pts": media["VideoPts"], "audio_pts": media["AudioPts"],
            "texture": metrics["Frames"], "redraws": metrics["Redraws"],
            "scene_steps": data["sceneFrames"], "restart": media["Restart"],
            "drops": media["Drops"], "decoder_drops": media["DecoderDrops"],
            "decoder": media["Decoder"], "audio_output": media["AudioOutput"],
            "status": media["Status"], "width": media["Width"], "height": media["Height"],
            "projection": metrics["projection"], "packing": metrics["layout"],
            "comfort_on": metrics["comfortOn"],
        })
    return samples, events


def classify_progress(samples, deadline):
    loops, gaps, regressions, stalls, pauses = [], [], [], [], []
    iteration, same_texture_since = 1, None
    for index, sample in enumerate(samples):
        if index:
            prior = samples[index - 1]
            gap = difference(sample, prior, "t")
            if gap > SAMPLE_LIMIT:
                gaps.append([rounds(prior["t"]), rounds(sample["t"])])
            if sample["clock"] < prior["clock"] - 1 / FPS:
                if prior["clock"] >= prior["duration"] - 3 and sample["clock"] <= 3:
                    iteration += 1
                    loops.append((index, iteration))
                else:
                    regressions.append([rounds(sample["t"]), prior["clock"], sample["clock"]])
            if sample["texture"] == prior["texture"] and same_texture_since is None:
                same_texture_since = index - 1
            if sample["texture"] != prior["texture"] and same_texture_since is not None:
                frozen = samples[same_texture_since]
                lower = difference(prior, frozen, "t")
                upper = difference(sample, samples[max(0, same_texture_since - 1)], "t")
                if upper >= STALL:
                    stalls.append({"last_change_observed_s": rounds(frozen["t"]),
                                   "resumed_observed_s": rounds(sample["t"]),
                                   "lower_bound_s": rounds(lower), "upper_bound_s": rounds(upper),
                                   "observed_at_least_2s": lower >= STALL})
                same_texture_since = None
        if sample["status"] != "Playing":
            pauses.append([rounds(sample["t"]), sample["status"]])
        sample["iteration"] = iteration
        sample["media_clock_frame_bin"] = math.floor(sample["clock"] * FPS + 0.5)

    if same_texture_since is not None:
        first, last = samples[same_texture_since], samples[-1]
        lower = difference(last, first, "t")
        if lower >= STALL:
            stalls.append({"last_change_observed_s": rounds(first["t"]), "resumed_observed_s": None,
                           "lower_bound_s": rounds(lower), "upper_bound_s": None,
                           "observed_at_least_2s": True})

    boundaries = []
    for index, iteration in loops:
        after, before = samples[index], samples[index - 1]
        # The boundary bracket belongs to the sampled controls-thread media
        # clock. Find the surrounding observable scene texture changes as well.
        start_index = index - 1
        while start_index and samples[start_index - 1]["texture"] == before["texture"]:
            start_index -= 1
        resume_index = next((i for i in range(index, len(samples))
                             if samples[i]["texture"] > before["texture"]), None)
        resume = samples[resume_index] if resume_index is not None else None
        last_unchanged = samples[resume_index - 1] if resume_index is not None else samples[-1]
        begin = samples[start_index]
        boundaries.append({
            "entering_iteration": iteration,
            "observed_within_primary_window": after["t"] <= deadline,
            "last_pre_wrap_s": rounds(before["t"]), "first_post_wrap_s": rounds(after["t"]),
            "pre_wrap_media_clock_s": before["clock"], "post_wrap_media_clock_s": after["clock"],
            "pre_wrap_media_clock_frame_bin": before["media_clock_frame_bin"],
            "post_wrap_media_clock_frame_bin": after["media_clock_frame_bin"],
            "restart_before": before["restart"], "restart_after": after["restart"],
            "texture_updates_in_clock_bracket": difference(after, before, "texture"),
            "observed_texture_hold_s": rounds(difference(last_unchanged, begin, "t")),
            "observed_texture_change_span_s": rounds(difference(resume, begin, "t")) if resume else None,
        })
    return boundaries, gaps, regressions, stalls, pauses


def window_stats(samples, start, end):
    inside = [sample for sample in samples if start <= sample["t"] <= end]
    report = {"window_s": [start, end], "samples": len(inside)}
    if len(inside) < 2:
        return report
    first, last = inside[0], inside[-1]
    wall = difference(last, first, "t")
    media_span = (difference(last, first, "iteration") * first["duration"]
                  + difference(last, first, "clock"))
    audio = [abs(sample["audio_pts"] - sample["clock"]) * 1000 for sample in inside
             if sample["audio_pts"] is not None]
    audio_video = [abs(sample["audio_pts"] - sample["video_pts"]) * 1000 for sample in inside
                   if sample["audio_pts"] is not None and sample["video_pts"] is not None]
    intervals = [difference(right, left, "t") for left, right in zip(inside, inside[1:])]
    reported_drops = {}
    for key in ("drops", "decoder_drops"):
        changes = [difference(right, left, key) for left, right in zip(inside, inside[1:])]
        reported_drops[key] = sum(max(0, delta) for delta in changes)
        reported_drops[f"{key}_counter_decreases"] = sum(delta < 0 for delta in changes)
    return report | {
        "sampled_wall_s": rounds(wall), "media_clock_progress_s": rounds(media_span),
        "media_clock_rate": rounds(media_span / wall), "texture_updates": difference(last, first, "texture"),
        "texture_updates_per_s": rounds(difference(last, first, "texture") / wall),
        "scene_steps": difference(last, first, "scene_steps"),
        "scene_steps_per_s": rounds(difference(last, first, "scene_steps") / wall),
        "redraws": difference(last, first, "redraws"),
        "mpv_reported_vo_drops": reported_drops["drops"],
        "mpv_reported_decoder_drops": reported_drops["decoder_drops"],
        "mpv_vo_drop_counter_decreases": reported_drops["drops_counter_decreases"],
        "mpv_decoder_drop_counter_decreases": reported_drops["decoder_drops_counter_decreases"],
        "video_pts_samples": sum(sample["video_pts"] is not None for sample in inside),
        "audio_clock_minus_media_clock_abs_ms_p95": percentile(audio, 0.95),
        "audio_pts_minus_video_pts_abs_ms_p95": percentile(audio_video, 0.95),
        "journal_sample_gap_s_p99": rounds(percentile(intervals, 0.99)),
        "journal_sample_gap_s_max": rounds(max(intervals)),
    }


def resource_stats(rows, deadline):
    windows = []
    for start in range(0, deadline - 299, 300):
        inside = [row for row in rows if row["since_first_texture_s"]
                  and start <= float(row["since_first_texture_s"]) < start + 300]
        stats = {"window_s": [start, start + 300], "rows": len(inside), "counters": {}}
        for name in COUNTER_LIMITS:
            values = [int(row[name]) for row in inside if row[name]]
            stats["counters"][name] = {"samples": len(values), "median": median(values) if values else None}
        windows.append(stats)
    results = {}
    for name, limit in COUNTER_LIMITS.items():
        baseline = windows[1]["counters"][name]["median"] if len(windows) > 1 else None
        previous = []
        for window in windows[1:]:
            counter = window["counters"][name]
            value = counter["median"]
            if baseline is not None and value is not None:
                counter["increase_from_baseline"] = value - baseline
                previous.append((window["window_s"][0] / 60, value))
        slope = None
        if len(previous) > 1:
            tx, ty = (sum(values) / len(previous) for values in zip(*previous))
            slope = sum((x - tx) * (y - ty) for x, y in previous) / sum((x - tx) ** 2 for x, _ in previous)
        coverage = bool(len(windows) == 12 and all(
            window["counters"][name]["samples"] == 300 for window in windows[1:]))
        increase = max((value - baseline for _, value in previous), default=None)
        results[name] = {
            "baseline_median": baseline, "largest_increase": increase, "limit": limit,
            "slope_per_minute": slope, "complete_hz_coverage": coverage,
            "gate": ("fail" if increase is not None and increase > limit else
                     "pass" if coverage else "unverified"),
        }
    return windows, results


def analyze(directory):
    with (directory / "run.json").open(encoding="utf-8") as stream:
        run = json.load(stream)
    provenance_path = directory / "host-and-build.json"
    provenance = json.loads(provenance_path.read_text(encoding="utf-8")) if provenance_path.exists() else {}
    deadline = run["required_seconds"]
    journal, counters = directory / "player.jsonl", directory / "resources.csv"
    samples, events, resources = [], [], []
    if evidence_exists(journal):
        with open_evidence(journal) as stream:
            samples, events = load_progress(json.loads(line) for line in stream if line.strip())
    if evidence_exists(counters):
        with open_evidence(counters) as stream:
            resources = list(csv.DictReader(stream))
    boundaries, gaps, regressions, stalls, pauses = classify_progress(samples, deadline)
    windows, resource_gates = resource_stats(resources, deadline)
    main_rows = [row for row in resources if row["since_first_texture_s"]
                 and 0 <= float(row["since_first_texture_s"]) < deadline]
    other_gpu = [float(row["other_gpu_engine_pct_sum"]) for row in main_rows if row["other_gpu_engine_pct_sum"]]
    decode_gpu = [float(row["own_video_decode_pct"]) for row in main_rows if row["own_video_decode_pct"]]
    applicable_stalls = [stall for stall in stalls if stall["last_change_observed_s"] < deadline]
    applicable_gaps = [gap for gap in gaps if gap[0] < deadline]
    complete_run = run["status"] == "completed" and deadline == 3600 and samples and samples[-1]["t"] >= deadline
    playback_gate = ("fail" if run["status"] == "failed" or regressions or any(
        stall["observed_at_least_2s"] for stall in applicable_stalls) else
        "unverified" if not complete_run or applicable_stalls or applicable_gaps else "pass")
    first_scene = next((event["data"] for event in events if event["kind"] == "first-scene-frame"), None)
    summary = {
        "source_commit": provenance.get("built_checkout_commit", run["source_commit"]),
        "runner_source_commit_argument": run["source_commit"],
        "build": run["build"], "display": run["display"], "provenance": provenance,
        "start_utc": run.get("start_utc"), "end_utc": run["end_utc"],
        "clip_sha256": run.get("clip_sha256"), "artifact_sha256": run.get("artifact_sha256"),
        "player_pid": run.get("pid"), "run_status": run["status"], "exit_reason": run["exit_reason"],
        "exit_code": run.get("process_exit_code"), "requested_active_wall_s": deadline,
        "harness_elapsed_wall_s": run.get("elapsed_seconds"),
        "last_texture_advance_wall_s": run.get("observed_progress_seconds"),
        "first_scene_frame": first_scene,
        "decoder": sorted({sample["decoder"] for sample in samples}),
        "audio_output": sorted({sample["audio_output"] for sample in samples}),
        "dimensions": sorted({(sample["width"], sample["height"]) for sample in samples}),
        "projection_and_packing": sorted({(sample["projection"], sample["packing"]) for sample in samples}),
        "comfort_on_samples": sum(sample["comfort_on"] for sample in samples),
        "scene_progress_and_exit_gate": playback_gate,
        "physical_output_and_xr_cadence_gate": "unverified",
        "source_frame_id_and_pts_gate": "unverified",
        "output_av_gate": "unverified",
        "full_window_stats": window_stats(samples, 0, deadline),
        "ten_minute_stats": [window_stats(samples, begin, begin + 600) for begin in range(0, deadline - 599, 600)],
        "loop_boundaries": boundaries,
        "possible_texture_stalls": applicable_stalls,
        "journal_gaps_above_600ms": applicable_gaps,
        "non_loop_clock_regressions": [row for row in regressions if row[0] <= deadline],
        "nonplaying_sample_states": [row for row in pauses if row[0] <= deadline],
        "resource_windows": windows, "resource_gates": resource_gates,
        "load": {
            "foreground_samples": sum(row["foreground"] == "1" for row in main_rows),
            "background_samples": sum(row["foreground"] == "0" for row in main_rows),
            "other_engine_pct_sum_p50": median(other_gpu) if other_gpu else None,
            "other_engine_pct_sum_p95": percentile(other_gpu, 0.95),
            "player_video_decode_pct_p50": median(decode_gpu) if decode_gpu else None,
        },
    }
    return summary, samples


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run_directory", type=Path)
    args = parser.parse_args()
    summary, samples = analyze(args.run_directory)
    (args.run_directory / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    if samples:
        with gzip.open(args.run_directory / "progress.csv.gz", "wt", encoding="utf-8", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=list(samples[0]))
            writer.writeheader()
            writer.writerows(samples)
    print(f"Scene progress and clean exit: {summary['scene_progress_and_exit_gate']}")
    gates = list(summary["resource_gates"].items())
    for name, result in gates:
        print(f"{name}: {result['gate']}")
    failed = (summary["scene_progress_and_exit_gate"] == "fail"
              or any(result["gate"] == "fail" for _, result in gates))
    raise SystemExit(1 if failed else 0)


if __name__ == "__main__":
    main()
