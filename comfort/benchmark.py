"""Measure two renders of each input on its native luminance pixel grid."""
import argparse
import csv
import ctypes as C
import hashlib
import json
import math
import subprocess
import time
from pathlib import Path

import cv2
import numpy as np


class Output(C.Structure):
    _fields_ = [(k, C.c_float) for k in ("left", "right", "target", "confidence")] + [
        ("status", C.c_int32), ("guard", C.c_int32), ("limit", C.c_float), ("lower", C.c_float)]


class Core:
    def __init__(self, path):
        self.dll = lib = C.CDLL(str(path.resolve()))
        lib.pc_create.argtypes = []
        lib.pc_create.restype = C.c_void_p
        lib.pc_reset.argtypes = [C.c_void_p]
        lib.pc_reset.restype = C.c_uint64
        lib.pc_destroy.argtypes = [C.c_void_p]
        lib.pc_destroy.restype = None
        args = [C.c_void_p, C.c_uint64, C.c_void_p, C.c_int, C.c_void_p, C.c_int,
                C.c_int, C.c_int, C.c_double, C.c_double, C.c_double]
        lib.pc_update_rectified.argtypes = args + [C.c_float, C.c_float]
        lib.pc_update_rectified.restype = C.c_int32
        lib.pc_sample_frame.argtypes = [C.c_void_p, C.c_int32, C.c_double, C.c_double, C.POINTER(Output)]
        lib.pc_sample_frame.restype = None
        self.ctx = lib.pc_create()
        self.off = lib.pc_create()
        if not self.ctx or not self.off:
            raise MemoryError()
        self.gen = 1

    def close(self):
        for c in (self.ctx, self.off):
            self.dll.pc_destroy(c)

    def reset(self):
        self.gen = self.dll.pc_reset(self.ctx)
        self.dll.pc_reset(self.off)

    def process(self, left, right, t, calibrated=True, budget=6, size=(160,160)):
        begin = time.perf_counter_ns()
        l, r = (cv2.resize(im, size, interpolation=cv2.INTER_AREA) for im in (left, right))
        arguments = (self.ctx, self.gen, l.ctypes.data, l.strides[0], r.ctypes.data, r.strides[0],
                     *size, t, t, budget, 0 if calibrated else float("nan"), 0)
        start = time.perf_counter_ns()
        self.dll.pc_update_rectified(*arguments)
        end = time.perf_counter_ns()
        a, b = Output(), Output()
        sample_start = time.perf_counter_ns()
        self.dll.pc_sample_frame(self.ctx, 1, t, t, C.byref(b))
        sample_end = time.perf_counter_ns()
        self.dll.pc_sample_frame(self.off, 0, t, t, C.byref(a))
        assert a.left == a.right == a.status == 0
        return a, b, ((start-begin)/1e6, (end-start)/1e6, (sample_end-sample_start)/1e6)


def render_region(image, x, y, w, h, shift):
    # Render only measured ROIs. Coordinates stay on the native final-pixel grid.
    return cv2.warpAffine(image, np.float32([[1, 0, x+shift], [0, 1, y]]), (w, h),
                          flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP, borderMode=cv2.BORDER_REPLICATE)


def peak(a, b, c):
    return float(np.clip(.5*(float(a)-float(c))/max(1e-8, 2*float(b)-float(a)-float(c)), -.5, .5))


def disparity(left, right, output, x, y, size=None):
    width = left.shape[1]
    size, radius, vert = size or width//24, width//13, 4
    l = render_region(left, x, y, size, size, output.left*width)
    r = render_region(right, x-radius, y-vert, size+2*radius, size+2*vert, output.right*width)
    corr = cv2.matchTemplate(r, l, cv2.TM_CCOEFF_NORMED)
    _, score, _, (mx, my) = cv2.minMaxLoc(corr)
    if mx in (0, 2*radius) or my in (0, 2*vert) or score < .72:
        raise ValueError(f"unreliable output measurement at {(x,y)} with peak {(mx,my,score)}")
    # Parabolic interpolation of the correlation peak. xLeft - xRight is positive crossed.
    dx = radius-mx+peak(corr[my,mx-1], corr[my,mx], corr[my,mx+1])
    dy = vert-my+peak(corr[my-1,mx], corr[my,mx], corr[my+1,mx])
    return dx, dy


def edge_displacements(eye, shift, center_offset):
    # Register each source edge profile to its rendered ROI across eight row groups.
    w = eye.shape[1]
    edges = []
    radius = math.ceil(.03*w)+2
    width = round(.03*w)
    for boundary in (242,270):
        x = round(boundary*w/480)+center_offset-width//2
        y = round(.311*w)
        original = eye[y:y+16, x:x+width]
        rendered = render_region(eye, x-radius, y, width+2*radius, 16, shift*w)
        positions = []
        for line in range(0,16,2):
            corr = cv2.matchTemplate(rendered[line:line+2], original[line:line+2],
                                     cv2.TM_CCOEFF_NORMED)[0]
            i = int(corr.argmax())
            if i in (0,2*radius) or corr[i] < .72:
                raise ValueError("occluder edge registration failed")
            positions.append(i-radius-peak(corr[i-1],corr[i],corr[i+1]))
        edges.append(positions)
    return np.column_stack(edges)


def row(core, kind, i, left, right, truth, occluded=False, calibrated=True):
    a, b, costs = core.process(left, right, i/60, calibrated)
    w = left.shape[1]
    record = dict(sequence=kind, frame=i, eye_width=w, truth=truth, status=b.status, guard=b.guard,
                  confidence=b.confidence, target=b.target*w, positive_limit=b.limit*w,
                  left_uv=b.left, crop_percent=100*abs(b.left), prepare_ms=costs[0],
                  update_ms=costs[1], sample_ms=costs[2])
    if truth is not None:
        for layer, x, y in (("subject", .423, .433), ("background", .175, .24)):
            for mode, o in (("off", a), ("on", b)):
                dx, dy = disparity(left, right, o, int(x*w), int(y*w))
                record[f"{layer}_{mode}"] = dx
                record[f"{layer}_{mode}_y"] = dy
    if occluded:
        widths, bows = [], []
        for eye, u, side in ((left,b.left,1), (right,b.right,-1)):
            offset = side*18 if kind == "margin" else 0
            diff = edge_displacements(eye,u,offset)-edge_displacements(eye,0,offset)
            widths.append(np.abs(diff[:,1]-diff[:,0]).max())
            bows.append(np.ptp(diff, axis=0).max())
        record.update(edge_width_change=max(widths), edge_bow_change=max(bows))
    # Count native pixel centers requiring edge replication, for either eye.
    coords = np.arange(w) + b.left*w
    record["clamped_columns"] = int(((coords < 0) | (coords > w-1)).sum())
    return record


def synthetic(core):
    rng = np.random.default_rng(7321)
    bg = rng.integers(0, 255, (480,480), dtype=np.uint8)
    subject = cv2.resize(rng.integers(0,255,(48,48),dtype=np.uint8), (144,144),
                         interpolation=cv2.INTER_NEAREST)
    rows = []
    for name, margin, verified in (("margin",15,True), ("infinity",0,True), ("unknown",15,False)):
        core.reset()
        for i in range(240):
            d = 21+round(6*math.sin(2*math.pi*i/180))
            left, right = bg.copy(), np.roll(bg,-margin,axis=1)
            x = 168+round(5*math.sin(i/32))+d//2
            left[168:312,x:x+144] = subject
            right[168:312,x-d:x-d+144] = subject
            occluded = name == "margin" and 100 <= i < 160
            if occluded:
                left[140:350,260:288] = 255
                right[140:350,224:252] = 255
            rows.append(row(core,name,i,left,right,d,occluded,verified))
    return rows


def decoded(core, directory, ffmpeg):
    clip = directory/"Approach_180_SBS.mp4"
    with clip.open("rb") as f:
        digest = hashlib.file_digest(f,"sha256").hexdigest()
    if digest != "7eaf6d82f6cb8780c96687a5d841496e7decc4450f2e6a3932298ee1a525aeac":
        raise ValueError(f"reference clip hash mismatch: {digest}")
    with (directory/"truth.csv").open() as f:
        truth = list(csv.DictReader(f))
    assert len(truth) == 960
    cmd = [ffmpeg, "-hide_banner","-loglevel","error","-threads","4","-i",str(clip),
           "-map","0:v:0","-vf","extractplanes=y","-pix_fmt","gray","-f","rawvideo","pipe:1"]
    rows = []
    core.reset()
    with subprocess.Popen(cmd, stdout=subprocess.PIPE) as proc:
        try:
            for i, info in enumerate(truth):
                assert int(info["frame"]) == i
                data = proc.stdout.read(3840*1920)
                src = np.frombuffer(data,np.uint8).reshape(1920,3840)
                d = info["subject_left_minus_right_px"]
                rows.append(row(core,"reference",i,src[:,:1920],src[:,1920:],
                                int(d) if d else None, info["occluder"] == "1"))
            assert proc.stdout.read(1) == b""
        finally:
            proc.stdout.close()
        if proc.wait():
            raise RuntimeError("reference decoder failed")
    return rows, digest


def describe(a):
    a = np.asarray(a)
    return {k: round(float(v),5) for k,v in {
        "min": a.min(), "max": a.max(), "p95_signed": np.percentile(a,95,method="inverted_cdf"),
        "p95_abs": np.percentile(abs(a),95,method="inverted_cdf")}.items()}


def disruptions(core):
    # Begin each case at a settled, nonzero negative shift. Further positive
    # divergence is impossible from neutralizing this signed correction.
    side = 160
    l = np.random.default_rng(901).integers(0,255,(side,side),dtype=np.uint8)
    r = np.roll(l,7,axis=1)
    repeated = np.tile((np.arange(side)%5*48).astype(np.uint8),(side,1))
    result = {}
    for event in ("seek","cut","vertical","ambiguous","occlusion","missed","stale",
                  "positive_missed","positive_stale"):
        core.reset()
        positive = event.startswith("positive_")
        base_r = np.roll(l,-7,axis=1) if positive else r
        for i in range(45):
            _, b, _ = core.process(l,base_r,i/60)
        before = 2*b.left*side
        assert abs(before) > 5 and (before>0)==positive
        if event == "seek":
            core.reset()
        shifts, states, targets = [], [], []
        for j in range(31):
            t = (45+j)/60
            if event in ("stale","positive_stale","seek"):
                b = Output()
                core.dll.pc_sample_frame(core.ctx,1,t,t,C.byref(b))
            else:
                eyes = {"cut":(255-l,255-l), "vertical":(l,np.roll(r,2,axis=0)),
                        "ambiguous":(repeated,repeated), "occlusion":(l,np.full_like(r,128)),
                        "missed":(l,r), "positive_missed":(l,base_r)}
                _, b, _ = core.process(*eyes[event],t,budget=0 if event.endswith("missed") else 6)
            shifts.append(2*b.left*side)
            states.append(b.status)
            targets.append(b.target*side)
        neutral = next(j for j,x in enumerate(shifts) if x == 0)
        result[event] = dict(start_shift_px=round(before,5), first_status=states[0],
                             observed_statuses=sorted(set(states)), first_target_px=round(targets[0],5),
                             ms_from_first_event_sample_to_zero=round(1000*neutral/60,3),
                             step_px=describe(np.diff([before]+shifts)))
        assert neutral <= 30 and all(x == 0 for x in shifts[neutral:])
    return result


def summarize(rows):
    out = {}
    for name in dict.fromkeys(r["sequence"] for r in rows):
        seq = [r for r in rows if r["sequence"] == name]
        def col(k):
            return np.array([r[k] for r in seq if r.get(k) is not None])
        info = {"frames":len(seq), "measured_frames":len(col("subject_on"))}
        for k in ("prepare_ms", "update_ms", "sample_ms", "crop_percent", "clamped_columns",
                  "edge_width_change", "edge_bow_change"):
            if len(col(k)):
                info[k] = describe(col(k))
        for k in ("status","guard"):
            info[k] = {str(i):int(np.sum(col(k)==i)) for i in sorted(set(col(k)))}
        for layer in ("subject","background"):
            for mode in ("on","off"):
                k = f"{layer}_{mode}"
                info[k] = describe(col(k))
                info[k+"_delta"] = describe(np.diff(col(k)))
            info[layer+"_induced_vertical"] = describe(col(layer+"_on_y")-col(layer+"_off_y"))
        info["off_truth_error"] = describe(col("subject_off")-col("truth"))
        measured = [r for r in seq if r["truth"] is not None and r["status"] == 2]
        info["target_error"] = describe([r["target"]-r["truth"] for r in measured])
        info["core_plus_prepare_ms"] = describe(col("prepare_ms")+col("update_ms")+col("sample_ms"))
        info["relief_percent"] = round(100*(1-info["subject_on"]["p95_abs"]/info["subject_off"]["p95_abs"]),3)
        info["binocular_shift_delta"] = describe(np.diff(col("left_uv")*2*seq[0]["eye_width"]))
        out[name] = info
    return out


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("fixture", type=Path)
    parser.add_argument("results", type=Path)
    parser.add_argument("--ffmpeg", required=True)
    args = parser.parse_args()
    cv2.setNumThreads(1)
    core = Core(args.library)
    try:
        rows = synthetic(core)
        events = disruptions(core)
        decoded_rows, digest = decoded(core,args.fixture,args.ffmpeg)
        rows += decoded_rows
    finally:
        core.close()
    report = summarize(rows)
    args.results.mkdir(parents=True,exist_ok=True)
    with (args.results/"frames.csv").open("w",newline="") as f:
        writer = csv.DictWriter(f, fieldnames=dict.fromkeys(k for r in rows for k in r))
        writer.writeheader()
        for r in rows:
            writer.writerow({k:round(float(v),6) if isinstance(v,float) else v for k,v in r.items()})
    (args.results/"summary.json").write_text(json.dumps({"sha256":digest,"runs":report,"disruptions":events},indent=2)+"\n")
    for name, v in report.items():
        print(name, "relief %",v["relief_percent"],"worker ms p95",v["update_ms"]["p95_abs"])
        assert v["off_truth_error"]["p95_abs"] < 1
        assert v["subject_induced_vertical"]["p95_abs"] <= 1
        assert v["background_induced_vertical"]["p95_abs"] <= 1
    assert report["margin"]["relief_percent"] >= 20
    assert report["margin"]["background_on"]["min"] >= -1
    assert report["margin"]["edge_width_change"]["p95_abs"] < 1
    assert report["margin"]["edge_bow_change"]["p95_abs"] < 1
    for name in ("reference","infinity","unknown"):
        assert report[name]["crop_percent"]["max"] == 0
    assert decoded_rows[480]["status"] == 4
    assert all(r["status"] != 2 for r in decoded_rows[720:])


if __name__ == "__main__":
    main()
