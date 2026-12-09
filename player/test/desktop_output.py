"""Read first, moving and final right-eye markers from the app's own Windows client."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import runpy
import subprocess
import time

from PIL import Image
import win32gui
import win32process


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--player",type=Path,required=True)
    ap.add_argument("--output",type=Path,required=True)
    ap.add_argument("--clip",type=Path,default=Path(os.environ["TEMP"])/"ParallaxPlayer-acceptance-v2-final/FiniteFar_180_SBS.mp4")
    a=ap.parse_args()
    out=a.output.resolve()
    out.mkdir(parents=True,exist_ok=False)
    scripts=Path(__file__).resolve().parents[2]/"validation"
    capture=runpy.run_path(str(scripts/"competitors/capture-test-window.py"))["capture"]
    observe=runpy.run_path(str(scripts/"xr-runtime/measure-desktop.py"))["observations"]
    script=out/"cues.txt"
    script.write_text("0 pause\n0 swap on\n0 subtitle no\n1.5 panel off\n4 play\n14 quit\n",encoding="utf8")
    ctypes.windll.user32.SetProcessDPIAware()
    with (out/"console.txt").open("wb") as console:
        with subprocess.Popen([str(a.player.resolve()),"--simulator","--file",str(a.clip),
                "--script",str(script),"--profile",str(out/"profile"),"--log",str(out/"log.jsonl")],
                stdout=console,stderr=subprocess.STDOUT) as p:
            deadline=time.monotonic()+35
            i=0
            while p.poll() is None and time.monotonic()<deadline:
                windows=[]
                def own_surface(hwnd,_):
                    if (win32process.GetWindowThreadProcessId(hwnd)[1]==p.pid and win32gui.IsWindowVisible(hwnd)
                            and win32gui.GetClassName(hwnd)=="Parallax Player"):
                        windows.append(hwnd)
                    return True
                win32gui.EnumWindows(own_surface,None)
                if windows:
                    i+=1
                    path=out/f"frame-{i:03d}.png"
                    try:
                        capture(p.pid,windows[0],path)
                    except (ValueError,OSError):
                        if p.poll() is not None:break
                        raise
                    with Image.open(path) as frame:
                        strip=frame.crop((0,0,frame.width,64))
                    strip.save(path)
                time.sleep(.45)
            if p.poll() is None:
                p.terminate()
                raise TimeoutError("simulator")
            assert p.returncode==0,p.returncode
    # PrintWindow can return physical pixels at desktop DPI; the backbuffer can
    # also occupy unscaled pixels in that client. Require the R glyph across a
    # monotonic sequence including both endpoints before accepting either map.
    scaled=out/"logical"
    scaled.mkdir()
    for path in out.glob("frame-*.png"):
        with Image.open(path) as frame:
            frame.resize((984,round(frame.height*984/frame.width)),Image.Resampling.NEAREST).save(scaled/path.name)
    marks=observe(out)
    if not marks or marks[0]["frame_id"]!=0 or marks[-1]["frame_id"]!=479:
        marks=observe(scaled)
    ids=[r["frame_id"] for r in marks]
    assert len(set(ids))>=3 and ids==sorted(ids) and (ids[0],ids[-1])==(0,479),ids
    (out/"results.json").write_text(json.dumps(marks,indent=2),encoding="utf8")


if __name__=="__main__":
    main()
