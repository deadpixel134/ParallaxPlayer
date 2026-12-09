"""Verify the first GPU picture when replacing small looping movies at equal dimensions."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess

import imageio_ffmpeg
import numpy as np
from PIL import Image


def make_clip(path, index):
    # Source coordinates match the GPU diagnostic scanline. Each file has its
    # own 64-ID range, and twelve contiguous frames cycle every half second.
    frames=[]
    for frame in range(12):
        image=np.full((540,960),32+20*index,dtype=np.uint8)
        image[256:282,260:430]=8
        image[256:282,266:288]=242
        for bit in range(10):
            x=318+11*bit
            if ((index*64+frame)>>bit)&1:
                image[256:282,x-4:x+5]=242
        frames.append(image.tobytes())
    ffmpeg=imageio_ffmpeg.get_ffmpeg_exe()
    subprocess.run([ffmpeg,"-v","error","-f","rawvideo","-pix_fmt","gray","-s","960x540",
                    "-r","24","-i","pipe:0","-an","-c:v","libx264","-pix_fmt","yuv420p",
                    "-threads","2","-g","12","-movflags","+faststart",str(path)],
                   input=b"".join(frames),check=True)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    args=parser.parse_args()
    player=args.player.resolve(strict=True)
    out=args.output.resolve()
    out.mkdir(parents=True,exist_ok=False)
    paths=[]
    cues=[]
    for generation in range(1,9):
        file=out/f"Loop-{generation:02}_2D.mp4"
        make_clip(file,generation)
        paths.append(file)
        start=(generation-1)*4
        if start:cues.append(f"{start} open {file}")
        if generation%2==0:cues.append(f"{start} pause")
        cues.extend([f"{start+2.4} state",f"{start+2.5} dump eye-{generation}"])
        if generation%2==0:cues.append(f"{start+2.65} play")
        cues.append(f"{start+3.8} state")
    cues.append("32 quit")
    script=out/"commands.txt"
    script.write_text("\n".join(cues),encoding="utf8")
    journal=out/"frames.jsonl"
    with (out/"console.txt").open("wb") as console:
        process=subprocess.run([str(player),"--simulator","--loop","--file",str(paths[0]),
                    "--fixture-markers","--script",str(script),"--dump-dir",str(out),
                    "--profile",str(out/"profile"),"--log",str(journal)],
                    stdout=console,stderr=subprocess.STDOUT,timeout=65)
    rows=[json.loads(l) for l in journal.read_text(encoding="utf8").splitlines()]
    steps=[r["data"]["Generation"] for r in rows if r["kind"]=="first-step-complete"]
    results=[]
    for gen,path in enumerate(paths,1):
        markers=[r["data"] for r in rows if r["kind"]=="fixture-marker" and r["data"]["Generation"]==gen]
        states=[r["data"] for r in rows if r["kind"]=="state" and r["data"]["media"]["Generation"]==gen]
        holds=gen%2==0
        first=markers[0] if markers else {}
        genuine=first.get("Flags",0)&7==1 and first.get("id")==64*gen and first.get("flash",0)>180 and first.get("black",255)<32
        correct_states=len(states)==2 and all(Path(s["media"]["Path"])==path and s["media"]["Loaded"] for s in states)
        correct_states=correct_states and states[0]["media"]["Paused"]==holds and states[0]["panel"]==holds
        correct_states=correct_states and not states[1]["media"]["Paused"] and not states[1]["panel"]
        if holds and states:correct_states=correct_states and states[0]["media"]["Position"]==0
        # Check the rendered scene as well as the packed GPU input.
        centers=[]
        for eye in "LR":
            image=out/f"eye-{gen}-{eye}.ppm"
            if image.exists():
                with Image.open(image) as im:centers.append(im.getpixel((256,256))[0])
        correct_pixels=len(centers)==2 and all(abs(c-(32+20*gen))<=9 for c in centers)
        ids=[m["id"] for m in markers]
        correct_sequence=all(64*gen<=i<64*gen+12 for i in ids) and len(set(ids))==12
        looped=any(a>b for a,b in zip(ids,ids[1:]))
        retries=sum(r["kind"]=="first-frame-retry" and r["data"]["generation"]==gen for r in rows)
        completion=next((r["data"]["ms"] for r in rows if r["kind"]=="first-step-complete" and r["data"]["Generation"]==gen),None)
        first_state=next((r for r in rows if r["kind"]=="state" and r["data"]["media"]["Generation"]==gen),None)
        paused_ids=[m["id"] for m in markers if first_state and m["Clock"]<=first_state["clock"]]
        held=not holds or set(paused_ids)=={64*gen}
        results.append({"generation":gen,"firstId":first.get("id"),"firstFlags":first.get("Flags"),
                        "expectedFirst":64*gen,"sceneCenter":centers,"expectedCenter":32+20*gen,
                        "pausedAtOpen":holds,"correctPlaybackAndPanel":correct_states,"looped":looped,
                        "firstStep":steps.count(gen),"firstStepMs":completion,"retryCount":retries,"pauseHeld":held,
                        "passed":genuine and correct_states and correct_pixels and correct_sequence and looped
                                 and held and retries<=1 and steps.count(gen)==1})
    report={"assemblySha256":hashlib.sha256(player.with_suffix(".dll").read_bytes()).hexdigest(),
            "exit":process.returncode,"firstSteps":steps,"generations":results}
    (out/"results.json").write_text(json.dumps(report,indent=2),encoding="utf8")
    if process.returncode or steps!=list(range(1,9)) or not all(r["passed"] for r in results):
        raise AssertionError(f"Replacement validation failed. See {out/'results.json'}")
    print(f"Verified all {len(results)} generations in {out}")


if __name__=="__main__":
    main()
