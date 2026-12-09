"""Decoded FiniteFar and InfinityVeto acceptance measurements at 720 native pixels per eye."""
import argparse
import csv
import hashlib
import json
import subprocess
from pathlib import Path

import cv2
import numpy as np

from benchmark import Core, describe, disparity, peak, render_region

HASHES = {
    "FiniteFar_180_SBS.mp4":"c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0",
    "InfinityVeto_180_SBS.mp4":"6b182292a115d9a3e45cd4d9e95adcda533710015093259f6ea49d0ed5af0ade",
    "FiniteFar.truth.csv":"33019ccc310d0da12ade935a4c248d344fbc8b2a9d0f92c267e23cdfec502177",
    "InfinityVeto.truth.csv":"9107f2e1aee49599e93089088061f7197382bcba116e873524a19833eea91804",
    "fixture.json":"3ebc2cea2a9471bad0f79514c174405046ae2733728416573a9d676e35afc38f",
}


def edge_error(image, box, shift):
    errors = []
    x0,y0,x1,y1 = box
    # Independently locate each warped boundary strip, then remove rigid translation.
    for boundary in (x0,x1):
        for y in (y0+8,(y0+y1)//2,y1-12):
            src = image[y:y+5,boundary-9:boundary+9]
            if src.std() < 4:
                continue
            radius = 25
            out = render_region(image,boundary-9-radius,y,18+2*radius,5,shift)
            scores = cv2.matchTemplate(out,src,cv2.TM_CCOEFF_NORMED)[0]
            index = int(scores.argmax())
            if index in (0,2*radius) or scores[index]<.72:
                raise ValueError("unmeasurable boundary")
            offset = index-radius-peak(scores[index-1],scores[index],scores[index+1])
            errors.append(abs(offset+shift))
    return max(errors,default=0)


def marker_motion(image, marker, shift):
    # The fixture burns the frame counter into both eyes at identical coordinates.
    # Register the interior of each eye's counter before and after the actual warp.
    x,y = marker["origin"]
    x += 3
    y += 3
    width,height,radius = 163,29,24
    src = image[y:y+height,x:x+width]
    out = render_region(image,x-radius,y,width+2*radius,height,shift)
    scores = cv2.matchTemplate(out,src,cv2.TM_CCOEFF_NORMED)[0]
    index = int(scores.argmax())
    assert 0 < index < 2*radius and scores[index] >= .72
    if shift == 0:
        assert index == radius and np.array_equal(out[:,radius:radius+width],src)
        return 0.
    return index-radius-peak(scores[index-1],scores[index],scores[index+1])


def sequence(core, root, stem, ffmpeg, marker, scene_layers=True):
    with (root/(stem+".truth.csv")).open() as f:
        truth = list(csv.DictReader(f))
    assert len(truth) == 480
    cmd = [ffmpeg,"-hide_banner","-loglevel","error","-threads","4","-i",str(root/(stem+"_180_SBS.mp4")),
           "-map","0:v:0","-vf","extractplanes=y","-f","rawvideo","pipe:1"]
    rows = []
    core.reset()
    with subprocess.Popen(cmd,stdout=subprocess.PIPE) as decoder:
        try:
            for i, info in enumerate(truth):
                src = np.frombuffer(decoder.stdout.read(1440*720),np.uint8).reshape(720,1440)
                left, right = np.split(src,2,axis=1)
                ox,oy = marker["origin"]
                for eye in (left,right):
                    assert sum(int(eye[oy+y,ox+x]>128)<<k for k,(x,y) in enumerate(
                        marker["bit_xy_lsb_first"])) == int(info["frame"]) == i
                a,b,times = core.process(left,right,i/60,calibrated=scene_layers,size=(480,240))
                label = stem if scene_layers else "FiniteFarUncalibrated"
                row = dict(sequence=label,frame=i,low=int(info["low_texture"]),cut=int(info["cut"]),
                           status=b.status,guard=b.guard,confidence=b.confidence,target=b.target*720,
                           shift=2*b.left*720,positive_limit=b.limit*720,crop_percent=abs(b.left)*100,
                           prepare_ms=times[0],update_ms=times[1],sample_ms=times[2])
                row["counter_induced_disparity"] = (marker_motion(left,marker,b.left*720) -
                                                   marker_motion(right,marker,b.right*720))
                for layer in ("target","far","occluder"):
                    if not info[layer+"_l_xyxy"] or (layer=="target" and row["low"]):
                        continue
                    lbox = tuple(map(int,info[layer+"_l_xyxy"].split()))
                    rbox = tuple(map(int,info[layer+"_r_xyxy"].split()))
                    source_x = lbox[0]+(4 if layer=="occluder" else 9)
                    source_y = lbox[1]+(105 if layer=="occluder" else 13)
                    for mode,o in (("off",a),("on",b)):
                        dx,dy = disparity(left,right,o,round(source_x-o.left*720),source_y,18)
                        row[layer+"_"+mode] = dx
                        row[layer+"_"+mode+"_y"] = dy
                    row[layer+"_truth"] = int(info[layer+"_l_minus_r_px"])
                    if layer != "far":
                        row[layer+"_edge_error"] = max(edge_error(left,lbox,b.left*720),
                                                      edge_error(right,rbox,b.right*720))
                rows.append(row)
            assert decoder.stdout.read(1) == b""
        finally:
            decoder.stdout.close()
        assert decoder.wait() == 0
    return rows


def summarize(rows):
    def col(k):
        return np.array([r[k] for r in rows if k in r])
    out = {}
    for layer in ("target","far","occluder"):
        for k in ("on","off"):
            out[layer+"_"+k] = describe(col(layer+"_"+k))
            out[layer+"_"+k+"_delta"] = describe(np.diff(col(layer+"_"+k)))
        out[layer+"_induced_y"] = describe(col(layer+"_on_y")-col(layer+"_off_y"))
        out[layer+"_truth_error"] = describe(col(layer+"_off")-col(layer+"_truth"))
    for key in ("target_edge_error","occluder_edge_error","crop_percent","update_ms","sample_ms","prepare_ms"):
        out[key] = describe(col(key))
    out["pipeline_ms"] = describe(col("prepare_ms")+col("update_ms")+col("sample_ms"))
    out["target_abs_p95_deg"] = out["target_on"]["p95_abs"]/4
    out["relief_percent"] = 100*(1-out["target_on"]["p95_abs"]/out["target_off"]["p95_abs"])
    out["shift_delta_px"] = describe(np.diff(col("shift")))
    out["cut_shift_px"] = rows[150]["shift"]
    out["cut_status"] = rows[150]["status"]
    out["cut_target_px"] = rows[150]["target"]
    out["low_max_shift_after_30_px"] = max(abs(r["shift"]) for r in rows[330:])
    out["low_tracking_after_30"] = sum(r["status"]==2 for r in rows[330:])
    out["tracking_before_low"] = sum(r["status"]==2 for r in rows[:300])
    out["max_abs_shift"] = max(abs(col("shift")))
    out["counter_induced_disparity"] = describe(col("counter_induced_disparity"))
    worst_error = max(abs(out["far_truth_error"]["min"]),abs(out["far_truth_error"]["max"]))
    out["known_far_pixel_min_minus_measurement_error"] = out["far_on"]["min"] - worst_error
    stable = [r for r in rows if any(lo<=r["frame"]<=hi for lo,hi in
                                     ((30,65),(120,143),(165,191),(210,287)))]
    out["stable_target_px"] = describe([r["target_on"] for r in stable])
    out["stable_shift_delta_px"] = describe([r["shift"]-rows[r["frame"]-1]["shift"] for r in stable])
    tracked = [r for r in rows if not r["low"] and r["status"]==2]
    out["target_estimator_error_px"] = describe([r["target"]-r["target_truth"] for r in tracked])
    # An exact zero global offset preserves every pixel independently of registration noise.
    diverges = out["max_abs_shift"] > 0 and (
        out["counter_induced_disparity"]["min"] < 0 or
        out["known_far_pixel_min_minus_measurement_error"] < 0
    )
    out["full_image_divergence_gate"] = "FAIL" if diverges else "PASS"
    return out


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library",type=Path)
    parser.add_argument("fixture",type=Path)
    parser.add_argument("results",type=Path)
    parser.add_argument("--ffmpeg",required=True)
    args = parser.parse_args()
    for file,expected in HASHES.items():
        with (args.fixture/file).open("rb") as f:
            assert hashlib.file_digest(f,"sha256").hexdigest() == expected, file
    meta = json.loads((args.fixture/"fixture.json").read_text())
    assert (meta["eye_width"],meta["horizontal_degrees_180"]) == (720,180)
    cv2.setNumThreads(1)
    core = Core(args.library)
    rows, stats = [], {}
    try:
        for stem,scene_layers in (("FiniteFar",True),("InfinityVeto",True),("FiniteFar",False)):
            data = sequence(core,args.fixture,stem,args.ffmpeg,meta["marker"],scene_layers)
            rows.extend(data)
            stats[data[0]["sequence"]] = summarize(data)
    finally:
        core.close()
    args.results.mkdir(parents=True,exist_ok=True)
    with (args.results/"v2-frames.csv").open("w",newline="") as f:
        writer = csv.DictWriter(f,fieldnames=dict.fromkeys(k for row in rows for k in row))
        writer.writeheader()
        for row in rows:
            writer.writerow({k:round(v,6) if isinstance(v,float) else v for k,v in row.items()})
    (args.results/"v2-summary.json").write_text(json.dumps({"sha256":HASHES,"runs":stats},indent=2)+"\n")
    for name,r in stats.items():
        print(name,{k:r[k] for k in ("relief_percent","target_abs_p95_deg","cut_shift_px",
              "cut_status","low_max_shift_after_30_px","tracking_before_low","low_tracking_after_30")})
        assert r["target_truth_error"]["p95_abs"] < .5 and r["far_truth_error"]["p95_abs"] < .5
        assert r["cut_shift_px"] == 0 and r["cut_status"] == 4
        assert r["low_max_shift_after_30_px"] <= .25 and r["low_tracking_after_30"] == 0
        assert r["crop_percent"]["max"] <= 2 and r["shift_delta_px"]["p95_abs"] <= 1
        for layer in ("far","target","occluder"):
            vert = r[layer+"_induced_y"]
            assert vert["p95_abs"] <= 1 and max(abs(vert["min"]),abs(vert["max"])) <= 2
        assert max(r["occluder_edge_error"]["max"],r["target_edge_error"]["max"]) <= 1
    assert stats["FiniteFar"]["relief_percent"] >= 20
    assert stats["FiniteFar"]["stable_target_px"]["p95_abs"] <= 12
    assert stats["FiniteFar"]["known_far_pixel_min_minus_measurement_error"] >= 0
    assert stats["InfinityVeto"]["max_abs_shift"] == 0
    assert stats["FiniteFarUncalibrated"]["max_abs_shift"] == 0
    assert stats["FiniteFar"]["full_image_divergence_gate"] == "FAIL"  # known global-shift limitation
    assert stats["InfinityVeto"]["full_image_divergence_gate"] == "PASS"


if __name__=="__main__":
    main()
