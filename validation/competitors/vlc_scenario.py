"""Run the desktop VLC player engine against the acceptance media, using public LibVLC 3 APIs."""

import argparse
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile
import time
import uuid

from measure_sbs_snapshot import video_snapshot

REFERENCE_HASH = "c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0"
POLL_SECONDS = 0.015
PLAYING, PAUSED, ENDED, ERROR = 3, 4, 6, 7


class MediaStats(c.Structure):
    _fields_ = [
        ("read_bytes", c.c_int), ("input_bitrate", c.c_float),
        ("demux_read_bytes", c.c_int), ("demux_bitrate", c.c_float),
        ("demux_corrupted", c.c_int), ("demux_discontinuity", c.c_int),
        ("decoded_video", c.c_int), ("decoded_audio", c.c_int),
        ("displayed_pictures", c.c_int), ("lost_pictures", c.c_int),
        ("played_audio_buffers", c.c_int), ("lost_audio_buffers", c.c_int),
        ("sent_packets", c.c_int), ("sent_bytes", c.c_int), ("send_bitrate", c.c_float),
    ]


class Track(c.Structure):
    pass


Track._fields_ = [("id", c.c_int), ("name", c.c_char_p), ("next", c.POINTER(Track))]


class VLC:
    def __init__(self, folder):
        self.dll_path = os.add_dll_directory(str(folder))
        self.library = c.CDLL(str(folder / "libvlc.dll"))
        pointer = c.c_void_p
        integer = c.c_int
        string = c.c_char_p
        bindings = {
            "get_version": (string,),
            "new": (pointer, integer, c.POINTER(string)),
            "release": (None, pointer),
            "media_new_path": (pointer, pointer, string),
            "media_release": (None, pointer),
            "media_get_stats": (c.c_bool, pointer, c.POINTER(MediaStats)),
            "media_player_new": (pointer, pointer),
            "media_player_set_media": (None, pointer, pointer),
            "media_player_release": (None, pointer),
            "media_player_play": (integer, pointer),
            "media_player_stop": (None, pointer),
            "media_player_set_pause": (None, pointer, integer),
            "media_player_get_state": (integer, pointer),
            "media_player_get_time": (c.c_int64, pointer),
            "media_player_set_time": (None, pointer, c.c_int64),
            "audio_get_track_description": (c.POINTER(Track), pointer),
            "audio_get_track": (integer, pointer),
            "audio_set_track": (integer, pointer, integer),
            "video_get_spu_description": (c.POINTER(Track), pointer),
            "video_get_spu": (integer, pointer),
            "video_set_spu": (integer, pointer, integer),
            "track_description_list_release": (None, c.POINTER(Track)),
            "video_take_snapshot": (integer, pointer, c.c_uint, string, c.c_uint, c.c_uint),
        }
        for name, (result, *arguments) in bindings.items():
            function = getattr(self.library, "libvlc_" + name)
            function.restype = result
            function.argtypes = arguments
            setattr(self, name, function)


def until(observe, seconds=4):
    deadline = time.perf_counter() + seconds
    while time.perf_counter() < deadline:
        value = observe()
        if value:
            return value
        time.sleep(POLL_SECONDS)
    return None


class Player:
    def __init__(self, vlc):
        self.vlc = vlc
        options = [b"--ignore-config", b"--no-sub-autodetect-file", b"--no-video-title-show",
                   b"--no-osd", b"--avcodec-hw=any", b"--vout=direct3d11", b"--aout=dummy"]
        self.engine = vlc.new(len(options), (c.c_char_p * len(options))(*options))
        if not self.engine:
            raise RuntimeError("LibVLC could not initialize")
        self.player = vlc.media_player_new(self.engine)
        if not self.player:
            vlc.release(self.engine)
            raise RuntimeError("LibVLC could not create a player")
        self.media = None

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.vlc.media_player_stop(self.player)
        self.vlc.media_player_release(self.player)
        if self.media:
            self.vlc.media_release(self.media)
        self.vlc.release(self.engine)

    def stats(self):
        stats = MediaStats()
        self.vlc.media_get_stats(self.media, c.byref(stats))
        return stats

    def clock(self):
        return self.vlc.media_player_get_time(self.player)

    def state(self):
        return self.vlc.media_player_get_state(self.player)

    def open(self, path):
        if self.media:
            self.vlc.media_player_stop(self.player)
            self.vlc.media_release(self.media)
        self.media = self.vlc.media_new_path(self.engine, str(path).encode("utf-8"))
        if not self.media:
            raise RuntimeError(f"LibVLC could not create media for {path.name}")
        self.vlc.media_player_set_media(self.player, self.media)
        rc = self.vlc.media_player_play(self.player)
        if rc == 0:
            until(lambda: self.stats().displayed_pictures or self.state() in (ENDED, ERROR))
        return {"play_rc": rc, "state": self.state(), "displayed_counter": self.stats().displayed_pictures}

    def snapshot(self, scratch):
        path = scratch / f"{uuid.uuid4().hex}.png"
        if self.vlc.video_take_snapshot(self.player, 0, str(path).encode("utf-8"), 1440, 720) != 0:
            return None
        if not until(path.is_file, seconds=0.5):
            return None
        try:
            return path, video_snapshot(path)
        except ValueError:
            return None

    def seek(self, target, scratch, snapshot_directory):
        before = self.snapshot(scratch)
        self.vlc.media_player_set_time(self.player, target)
        echoed_clock = self.clock()
        expected = round(target * 60 / 1000)
        before_id = before[1]["left"] if before else None
        separated = before_id is not None and (before_id < expected - 90 or before_id > expected + 60)
        after = None
        deadline = time.perf_counter() + 1
        while separated and time.perf_counter() < deadline:
            current = self.snapshot(scratch)
            if current is not None:
                frame = current[1]["left"]
                if expected - 1 <= frame <= expected + 60:
                    after = current
                    break
        if after and snapshot_directory:
            shutil.copyfile(before[0], snapshot_directory / f"seek-{target}-before.png")
            shutil.copyfile(after[0], snapshot_directory / f"seek-{target}-after.png")
        return {"target_ms": target, "target_frame": expected, "immediate_clock_echo_ms": echoed_clock,
                "before_picture_frame_ids": before[1] if before else None,
                "after_picture_frame_ids": after[1] if after else None}

    def switch_tracks(self, describe, current, select, include_off):
        first = describe(self.player)
        node = first
        results = []
        try:
            while node:
                track = node.contents
                if track.id != -1 or include_off:
                    rc = select(self.player, track.id)
                    observed = until(lambda: current(self.player) == track.id, seconds=0.5)
                    results.append({"id": track.id, "name": track.name.decode("utf-8", errors="replace"),
                                    "select_rc": rc, "reported_selected": bool(observed)})
                node = track.next
        finally:
            if first:
                self.vlc.track_description_list_release(first)
        return results


def counters(player):
    stats = player.stats()
    return {name: getattr(stats, name) for name in
            ("decoded_video", "displayed_pictures", "lost_pictures", "played_audio_buffers")}


def run(vlc, media, scratch, snapshot_directory):
    broken = scratch / "Broken_180_SBS.mp4"
    with media.open("rb") as source:
        broken.write_bytes(source.read(40))
    with Player(vlc) as player:
        uninterrupted_open = player.open(media)
        uninterrupted_ended = bool(until(lambda: player.state() == ENDED, seconds=10))
        uninterrupted = counters(player)
    with Player(vlc) as player:
        opened = player.open(media)
        playback_reached_1s = bool(until(lambda: player.clock() >= 1000, seconds=4))
        player.vlc.media_player_set_pause(player.player, 1)
        paused = bool(until(lambda: player.state() == PAUSED))
        paused_clock = player.clock()
        time.sleep(0.25)
        paused_clock_change = player.clock() - paused_clock
        player.vlc.media_player_set_pause(player.player, 0)
        resumed = bool(until(lambda: player.state() == PLAYING and player.clock() > paused_clock))
        seeks = [player.seek(target, scratch, snapshot_directory) for target in (5200, 2800)]
        audio = player.switch_tracks(vlc.audio_get_track_description, vlc.audio_get_track,
                                     vlc.audio_set_track, include_off=False)
        subtitles = player.switch_tracks(vlc.video_get_spu_description, vlc.video_get_spu,
                                         vlc.video_set_spu, include_off=True)
        subtitles_off_rc = vlc.video_set_spu(player.player, -1)
        subtitles_off = subtitles_off_rc == 0 and bool(until(
            lambda: vlc.video_get_spu(player.player) == -1, seconds=0.5))
        after_seeks = counters(player)
        corrupt = player.open(broken)
        retry_corrupt = player.open(broken)
        replacement = scratch / "replacement.mp4"
        shutil.copyfile(media, replacement)
        replacement.replace(broken)
        recovered = player.open(broken)
    return {
        "libvlc": vlc.get_version().decode(), "reference_sha256": REFERENCE_HASH,
        "observation": "LibVLC video snapshots and internal counters; Direct3D11 requested; dummy audio",
        "seeks": seeks, "uninterrupted_open": uninterrupted_open, "uninterrupted_ended": uninterrupted_ended,
        "uninterrupted_counters": uninterrupted, "counters_after_seek_and_track_changes": after_seeks,
        "scenario": {
            "opened": opened, "playback_reached_1s": playback_reached_1s, "paused": paused,
            "paused_clock_change_ms": paused_clock_change, "resumed": resumed,
            "audio": audio, "subtitles": subtitles, "subtitles_off_after_switch": subtitles_off,
            "corrupt": corrupt, "retry_corrupt": retry_corrupt, "same_path_after_replacement": recovered,
        },
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--vlc-dir", type=Path, required=True)
    parser.add_argument("--media", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--snapshots", type=Path, help="directory for before/after seek pictures")
    args = parser.parse_args()
    media = args.media.resolve(strict=True)
    with media.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != REFERENCE_HASH:
            parser.error("reference SHA-256 does not match FiniteFar v2")
    if args.snapshots:
        args.snapshots.mkdir(parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory(prefix="Parallax-VLC-") as scratch:
        result = run(VLC(args.vlc_dir.resolve(strict=True)), media, Path(scratch), args.snapshots)
    args.output.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
