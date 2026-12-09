"""Run real-media GPU/simulator checks. Requires Python, numpy and opencv-python."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import time
import wave

import cv2
import numpy as np


def journal(path):
    if not path.exists():
        return []
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()
            if line.endswith("}")]


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--player", type=Path, required=True)
    ap.add_argument("--v1", type=Path, default=Path(os.environ["TEMP"]) / "ParallaxPlayer-acceptance-v1")
    ap.add_argument("--v2", type=Path, default=Path(os.environ["TEMP"]) / "ParallaxPlayer-acceptance-v2-final")
    ap.add_argument("--output", type=Path, required=True, help="New output directory")
    a = ap.parse_args()
    out = a.output.resolve()
    out.mkdir(parents=True, exist_ok=False)
    v1 = a.v1 / "Approach_180_SBS.mp4"
    finite = a.v2 / "FiniteFar_180_SBS.mp4"
    corrupt = a.v2 / "Retry_180_SBS.mp4"
    repair = out / "Repair_180_SBS.mp4"
    shutil.copyfile(corrupt, repair)
    replacement = out / "replacement.mp4"
    shutil.copyfile(finite, replacement)
    profile = out / "profile"

    def run(name, file, cues, flags=(), observe=None):
        script = out / (name + ".txt")
        log = out / (name + ".jsonl")
        script.write_text("\n".join(cues) + "\n", encoding="utf-8")
        with (out / (name + "-console.txt")).open("w", encoding="utf-8") as console:
            cmd = [str(a.player.resolve()), "--simulator", "--script", str(script),
                   "--file", str(file), "--profile", str(profile), "--dump-dir", str(out),
                   "--log", str(log), *flags]
            proc = subprocess.Popen(cmd, stdout=console, stderr=subprocess.STDOUT)
            try:
                deadline = time.monotonic() + 85
                while proc.poll() is None:
                    if time.monotonic() > deadline:
                        raise TimeoutError(name)
                    if observe:
                        observe(journal(log))
                    time.sleep(.06)
                assert proc.returncode == 0, (name, proc.returncode, log)
            finally:
                if proc.poll() is None:
                    proc.kill()
                    proc.wait()
        rows = journal(log)
        assert rows[-1]["kind"] == "exit"
        assert not any(r["kind"] in ("failure", "journal-overflow") for r in rows)
        return rows

    def capture(name, eye):
        image = cv2.imread(str(out / f"{name}-{eye}.ppm"))
        assert image is not None, name
        return image

    def frame(path, index):
        decoder = cv2.VideoCapture(str(path))
        try:
            decoder.set(cv2.CAP_PROP_POS_FRAMES, index)
            ok, image = decoder.read()
            assert ok
            return image
        finally:
            decoder.release()

    src = run("stereo", v1, [
        "2 pause", "2.3 seek 2", "3.4 subtitle no", "3.7 unwrap source", "3.9 dump clean",
        "4.1 swap on", "4.3 unwrap swapped", "4.5 swap off", "4.6 subtitle 1",
        "5.1 dump english", "5.3 subtitle 2", "5.9 dump korean", "6.1 subtitle 3",
        "6.6 dump external", "6.8 subtitle no", "7.1 dump rear 180 0", "7.3 recenter",
        "7.4 play", "7.8 pause", "8 state", "8.1 close", "8.3 quit"])
    saved = next(r["data"]["media"]["Position"] for r in src if r["kind"] == "state")
    resumed = run("resume", v1, ["1.5 pause", "1.8 state", "2 quit"])
    first = next(r["data"] for r in resumed if r["kind"] == "first-scene-frame")
    assert saved > 1 and first["Position"] < 0.25, (first, saved)
    movie = frame(v1, 120)
    ref = [cv2.resize(im, (512, 512))[:100, :100] for im in np.hsplit(movie, 2)]
    results = {"closedAt": saved, "reopenedAt": first["Position"], "eyeMarkerMeanError": {},
               "subtitlePixels": {}, "sceneFirstMs": [r["data"]["ms"] for r in src if r["kind"] == "first-scene-frame"]}
    for i, eye in enumerate("LR"):
        got = capture("source", eye)
        marker = got[:100, :100]
        correct = cv2.absdiff(marker, ref[i]).mean()
        other = cv2.absdiff(marker, ref[1-i]).mean()
        assert correct + 4 < other, (eye, correct, other)
        assert np.array_equal(got, capture("swapped", "RL"[i]))
        assert capture("rear", eye).max() == 0
        results["eyeMarkerMeanError"][eye] = [correct, other]
        rendered = {k: capture(k, eye) for k in ["clean", "english", "korean", "external"]}
        for lang in ["english", "korean", "external"]:
            changed = int((cv2.absdiff(rendered[lang], rendered["clean"]).max(axis=2) > 30).sum())
            assert changed > 200, (lang, eye, changed)
            results["subtitlePixels"][eye+lang] = changed
        assert np.array_equal(rendered["english"], rendered["external"])
        assert not np.array_equal(rendered["english"], rendered["korean"])

    def replace_after_second_error(rows):
        failures = [r for r in rows if r["kind"] == "state" and r["data"]["media"]["Status"] == "Error"]
        if len(failures) >= 2 and replacement.exists():
            os.replace(replacement, repair)

    recovered = run("retry", repair, [
        "1.4 state", "1.6 retry", "2.6 state", "3.3 retry", "4.9 state",
        f"5.1 open {corrupt}", "6.1 state", f"6.3 open {finite}", "7.8 state", "8 quit"],
        observe=replace_after_second_error)
    recovery = [r["data"]["media"] for r in recovered if r["kind"] == "state"]
    assert [r["Status"] for r in recovery] == ["Error", "Error", "Playing", "Error", "Playing"]
    assert [Path(r["Path"]) for r in recovery[:3]] == [repair] * 3
    results["recovery"] = [r["Status"] for r in recovery]

    pano = a.v2 / "Compass_360_MONO.mp4"
    geometry = run("geometry", pano, [
        "1.2 pause", "1.4 dump north 0 87", "1.5 dump south 0 -87", "1.6 dump seam 180 0",
        "1.7 dump compass", "1.8 state", f"2 open {a.v2 / 'Front_180_TB.mp4'}",
        "3 pause", "3.1 seek 0.5", "3.8 unwrap tb", "4 state",
        f"4.2 open {a.v2 / 'Reversed_180_SBS.mp4'}", "5.3 pause", "5.4 seek 0.5",
        "6.1 swap on", "6.3 unwrap reverse-file", "6.5 state", f"6.7 open {a.v2 / 'Front_2D.mp4'}",
        "7.9 pause", "8.1 dump flat", "8.3 state", "8.5 quit"])
    modes = [(r["data"]["projection"], r["data"]["layout"]) for r in geometry if r["kind"] == "state"]
    assert modes == [("VR360", "Mono"), ("VR180", "TB"), ("VR180", "SBS"), ("Flat", "Mono")]
    for name in ("compass", "north", "south", "seam", "flat"):
        assert np.array_equal(capture(name, "L"), capture(name, "R"))
    centers = {n: capture(n, "L")[245:267, 245:267].mean(axis=(0,1)).tolist()
               for n in ("north", "south", "seam")}
    panorama = frame(pano, 0)
    for label, (x, y) in {"north": (720, 12), "south": (720, 708), "seam": (0, 360)}.items():
        source_bgr = panorama[y, x].astype(float)
        assert np.abs(centers[label] - source_bgr).max() < 28, (label, centers[label], source_bgr)
    # The rear-facing camera sees the wrap around longitude ±180°. The R
    # strokes on the two source borders project to opposite halves of the view.
    strokes={}
    seam=capture("seam","L")
    for source_x,screen_x in [(32,292),(1388,197)]:
        reference=panorama[339,source_x].astype(int)
        pixel=seam[232,screen_x].astype(int)
        assert reference.min()>200 and np.abs(pixel-reference).max()<28
        assert seam[232,511-screen_x].min()<100
        strokes[str(source_x)]={"screenXY":[screen_x,232],"bgr":pixel.tolist()}
    results["rearSeamStrokes"]=strokes
    for eye in "LR":
        # The two differently packed files contain the same eye images.
        delta = cv2.absdiff(capture("tb",eye),capture("reverse-file",eye))
        assert delta.mean() < 6, (eye, delta.mean())
    results.update(modes=modes, compassCenterBGR=centers)

    audio = run("audio", finite, ["3.6 state", "3.7 audio 2", "6.9 state", "7.2 quit"])
    audio_rows = [r["data"]["metrics"]["media"] for r in audio if r["kind"] == "sample"]
    results["wasapiAudioPts"]={}
    for track in ("1","2"):
        pts=[r["AudioPts"] for r in audio_rows if r["Audio"]==track and r["AudioOutput"]=="wasapi" and r["AudioPts"] is not None]
        assert pts and max(pts)-min(pts)>.3
        results["wasapiAudioPts"][track]=[min(pts),max(pts)]
    results["decodedPcmPeaksHz"] = {}
    for track, expected in (("1",440),("2",880)):
        wav=out/f"selected-{track}.wav"
        run("pcm-"+track,finite,["0.8 pause",f"1 audio {track}","1.2 seek 0","1.9 play","5.5 quit"],
            ["--audio-dump",str(wav)])
        with wave.open(str(wav),"rb") as f:
            assert f.getsampwidth()==2
            rate=f.getframerate()
            pcm=np.frombuffer(f.readframes(f.getnframes()),dtype="<i2").reshape(-1,f.getnchannels())[:,0].astype(float)
        peaks=[]
        for i in range(0,len(pcm)-2048,512):
            part=pcm[i:i+2048]
            if np.sqrt(np.mean(part*part))<1500:continue
            spectrum=np.abs(np.fft.rfft(part*np.hanning(len(part)),8192))
            peaks.append(round(int(spectrum.argmax())*rate/8192,1))
        assert len(peaks)>3 and abs(np.median(peaks[-8:])-expected)<12,(track,peaks)
        results["decodedPcmPeaksHz"][track]=peaks[-8:]
    (out/"results.json").write_text(json.dumps(results, indent=2)+"\n", encoding="utf-8")
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    main()
