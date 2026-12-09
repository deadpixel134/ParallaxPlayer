"""Exercise file generations, format aliases, caption rejection and capture confinement."""
import argparse
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess

import imageio_ffmpeg


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player",required=True,type=Path)
    parser.add_argument("--output",required=True,type=Path)
    args=parser.parse_args()
    out=args.output.resolve()
    out.mkdir(parents=True,exist_ok=False)
    fixtures=Path(os.environ["TEMP"])/"ParallaxPlayer-acceptance-v2-final"
    sbs=out/"Clip_180x180_3dh_LR.mp4"
    tb=out/"Clip_360x180_3dv.mp4"
    raw=out/"Clip_180_FISHEYE190_3dh.mp4"
    shutil.copyfile(fixtures/"FiniteFar_180_SBS.mp4",sbs)
    shutil.copyfile(fixtures/"Front_180_TB.mp4",tb)
    shutil.copyfile(sbs,raw)
    # Mux a real PGS stream containing an empty 1920x1080 display set.
    # The player must identify its codec even though libmpv exposes no text.
    sup=out/"blank.sup"
    def segment(pts,kind,payload):
        return b"PG"+struct.pack(">IIBH",pts,pts,kind,len(payload))+payload
    sup.write_bytes(b"".join(segment(t,0x16,bytes.fromhex("0780043810000080000000"))+
                             segment(t,0x80,b"") for t in (90000,180000)))
    ass=out/"styled.ass"
    ass.write_text("[Script Info]\nScriptType: v4.00+\n[V4+ Styles]\n"
        "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
        "Style: Default,Arial,32,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,0,2,10,10,10,1\n"
        "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
        "Dialogue: 0,0:00:00.00,0:00:06.00,Default,,0,0,0,,{\\b1}Caption\n",encoding="utf8")
    tracks=out/"Tracks_180_SBS.mkv"
    subprocess.run([imageio_ffmpeg.get_ffmpeg_exe(),"-hide_banner","-loglevel","error","-i",str(sbs),"-f","sup","-i",str(sup),
        "-i",str(ass),"-map","0:v:0","-map","0:a:0","-map","1:s","-map","2:s","-c","copy",str(tracks)],check=True)
    cues=["1.6 state",f"1.7 open {tb}","3.1 state",f"3.2 open {raw}","4.7 state",
        "4.8 projection VR180","5.0 state",
        f"5.2 open {sbs}",f"5.2 open {fixtures/'Retry_180_SBS.mp4'}",f"5.2 open {sbs}","5.2 retry","5.2 close",f"5.2 open {tracks}",
        "6.8 subtitle 1","7.1 state","7.2 audio 999","7.4 state","7.5 subtitle 2","7.8 state",
        "7.9 caption-distance 1.25","8.0 dump ../escape","8.2 dump valid","8.4 state","8.5 quit"]
    script=out/"script.txt"
    script.write_text("\n".join(cues)+"\n",encoding="utf8")
    log=out/"log.jsonl"
    with (out/"console.txt").open("wb") as con:
        rc=subprocess.run([str(args.player.resolve()),"--simulator","--file",str(sbs),"--script",str(script),
            "--dump-dir",str(out),"--log",str(log),"--profile",str(out/"profile")],stdout=con,stderr=subprocess.STDOUT,timeout=30).returncode
    assert rc==3,rc
    rows=[json.loads(l) for l in log.read_text(encoding="utf8").splitlines()]
    states=[r["data"] for r in rows if r["kind"]=="state"]
    assert [(s["projection"],s["layout"]) for s in states[:2]]==[("VR180","SBS"),("VR360","TB")]
    assert [s["projection"] for s in states[2:4]]==["Fisheye","VR180"]
    assert states[2]["fisheyeFov"]==190
    assert all(Path(s["media"]["Path"])==raw and s["media"]["Status"]=="Playing" for s in states[2:4])
    med=[s["media"] for s in states[4:]]
    assert all(Path(m["Path"])==tracks and m["Loaded"] and m["Status"]=="Playing" for m in med)
    assert "unsupported" in med[0]["Error"] and med[1]["Error"]=="Unknown track ID"
    assert med[2]["Subtitle"]=="2" and med[2]["Caption"]=="Caption" and med[2]["Error"]==""
    assert any("ASS plain text" in t["Label"] for t in med[2]["Tracks"])
    assert len([r for r in rows if r["kind"]=="first-step-complete"])==4
    assert any(r["kind"]=="capture-error" for r in rows) and (out/"valid-L.ppm").is_file()
    assert not (out.parent/"escape-L.ppm").exists()
    print("Format, generations, track rejection/recovery and path confinement passed")


if __name__=="__main__":
    main()
