"""Verify supplemental media, the observer, and the first and final HEVC eye renders."""
import argparse
import json
import math
import os
from pathlib import Path
import subprocess

import numpy as np
from PIL import Image


def projected_marker(view):
    # 90° square perspective viewport looking forward into a VR180 recording.
    def read(u,v):
        yaw=(u/720-.5)*math.pi
        pitch=(.5-v/720)*math.pi
        x=round(256*(1+math.tan(yaw)))
        y=round(256*(1-math.tan(pitch)/math.cos(yaw)))
        return int(view[y,x,0])
    bits=[read(318+11*i,268) for i in range(10)]
    assert all(n<50 or n>200 for n in bits),bits
    return {"id":sum((n>128)<<i for i,n in enumerate(bits)),
            "flash":read(277,270),"black":read(301,270),"bits":bits}


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--player",type=Path,required=True)
    ap.add_argument("--observer",type=Path,required=True)
    ap.add_argument("--extra",type=Path,default=Path(os.environ["TEMP"])/"ParallaxPlayer-stereo-extra")
    ap.add_argument("--v2",type=Path,default=Path(os.environ["TEMP"])/"ParallaxPlayer-acceptance-v2-final")
    ap.add_argument("--output",type=Path,required=True)
    a=ap.parse_args()
    out=a.output.resolve()
    out.mkdir(parents=True,exist_ok=False)
    def run(name,file,cues,options):
        script=out/(name+".txt")
        script.write_text("\n".join(cues),encoding="utf8")
        trace=out/(name+".jsonl")
        with (out/(name+"-console.txt")).open("wb") as console:
            subprocess.run([str(a.player.resolve()),"--simulator","--file",str(file),"--profile",str(out/(name+"-profile")),
                            "--dump-dir",str(out),"--script",str(script),"--log",str(trace),*options],
                           stdout=console,stderr=subprocess.STDOUT,timeout=40,check=True)
        return [json.loads(line) for line in trace.read_text(encoding="utf8").splitlines()]
    def eye(name,side):
        with Image.open(out/f"{name}-{side}.ppm") as image:
            return np.asarray(image.convert("RGB"))
    trace=run("extra",a.extra/"Metadata_360.mkv",[
        "1.3 pause","1.6 state","1.8 dump meta","2.0 swap on","2.2 dump swapped",
        f"2.5 open {a.extra/'Aspect_2D.mp4'}","3.8 state","4 dump square",
        f"4.2 open {a.extra/'Interrupted_180_SBS.mp4'}","8.8 state",
        f"9 open {a.extra/'Active_5.7K60_180_SBS.mp4'}","10.6 comfort on",
        "12.4 state","12.7 dump active","13 swap on","13.2 state","13.3 quit"],
        ["--comfort-plugin",str(a.observer.resolve())])
    meta,flat,broken,active,swapped=[r["data"] for r in trace if r["kind"]=="state"]
    assert (meta["projection"],meta["layout"],meta["media"]["StereoMetadata"])==("VR360","TB","ab2l")
    assert not np.array_equal(eye("meta","L"),eye("meta","R"))
    for i,side in enumerate("LR"):
        assert np.array_equal(eye("meta",side),eye("swapped","RL"[i]))
    assert flat["projection"]=="Flat" and flat["layout"]=="Mono"
    yy,xx=np.where(eye("square","L").min(axis=2)>180)
    box=[int(np.ptp(xx))+1,int(np.ptp(yy))+1]
    assert box==[68,68],box
    assert broken["media"]["Status"]=="Error" and 2<broken["media"]["Position"]<3 and broken["media"]["Duration"]==8
    assert active["media"]["Status"]=="Playing" and active["media"]["Decoder"]=="d3d11va"
    assert active["comfortOn"] and not swapped["comfortOn"]
    assert swapped["media"]["Position"]>active["media"]["Position"]+.2
    observer=[s.split() for s in (out/"extra-console.txt").read_text(encoding="utf8",errors="replace").splitlines() if s.startswith("eye-observer 160x96 ")]
    assert len(observer)>2 and all(row[-2]!=row[-1] for row in observer)
    trace=run("endpoints",a.v2/"Load_5.7K60_180_SBS.mp4",
              ["0 pause","2.2 dump first","2.4 seek 599.98333333","4.5 dump final","4.8 quit"],["--fixture-markers"])
    endpoints={}
    frames=[r["data"] for r in trace if r["kind"]=="eye-dump"]
    assert len(frames)==2
    for name,wanted,frame in zip(["first","final"],[0,35999],frames):
        assert abs(frame["Position"]*60-wanted)<1
        for side in "LR":
            m=projected_marker(eye(name,side))
            assert m["id"]==wanted%240 and m["black"]<32 and (m["flash"]>160)==(wanted==0),(name,side,m)
            endpoints[f"{name}-{side}"]={**m,"mediaPosition":frame["Position"]}
    result={"metadata":meta["media"]["StereoMetadata"],"swappedExactly":True,"squarePx":box,
            "interruptedSeconds":broken["media"]["Position"],"declaredSeconds":broken["media"]["Duration"],
            "activePositions":[active["media"]["Position"],swapped["media"]["Position"]],
            "observerPairsWithDistinctEyes":len(observer),"hevcEyeEndpoints":endpoints}
    (out/"results.json").write_text(json.dumps(result,indent=2),encoding="utf8")


if __name__=="__main__":
    main()
