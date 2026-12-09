"""Exercise restart and collision handling on a Windows host without an active headset."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--player",type=Path,required=True)
    ap.add_argument("--output",type=Path,required=True)
    ap.add_argument("--clip",type=Path,default=Path(os.environ["TEMP"])/"ParallaxPlayer-acceptance-v2-final/FiniteFar_180_SBS.mp4")
    a=ap.parse_args()
    out=a.output.resolve()
    out.mkdir(parents=True,exist_ok=False)
    def read(path):
        return [json.loads(s) for s in path.read_text(encoding="utf8").splitlines() if s.endswith("}")]
    exe=str(a.player.resolve())
    log=out/"run.jsonl"
    with (out/"console.txt").open("wb") as console:
        strict=subprocess.run([exe,"--xr-only","--log",str(log)],stdout=console,stderr=subprocess.STDOUT,timeout=20)
        assert strict.returncode==2 and any(r["kind"]=="xr-unavailable" for r in read(log))
        digest=hashlib.sha256(log.read_bytes()).hexdigest()
        script=out/"cues.txt"
        script.write_text("3 restart-vr\n",encoding="utf8")
        subprocess.run([exe,"--file",str(a.clip),"--profile",str(out/"profile"),"--log",str(log),
                        "--script",str(script),"--seconds","5"],stdout=console,stderr=subprocess.STDOUT,timeout=30,check=True)
        parent=read(out/"run.1.jsonl")
        assert any(r["kind"]=="vr-fallback" for r in parent) and any(r["kind"]=="vr-restart" for r in parent)
        deadline=time.monotonic()+25
        child=out/"run.2.jsonl"
        while time.monotonic()<deadline:
            if child.exists() and any(r["kind"]=="exit" for r in read(child)):break
            time.sleep(.15)
        events=read(child)
        assert any(r["kind"]=="exit" for r in events) and any(r["kind"]=="vr-fallback" for r in events)
        assert not any(r["kind"]=="vr-restart" for r in events)
    assert hashlib.sha256(log.read_bytes()).hexdigest()==digest
    previous=next(r["data"]["metrics"]["media"] for r in parent if r["kind"]=="exit")
    first=next(r["data"]["Position"] for r in events if r["kind"]=="first-step-complete")
    assert first>.25 and abs(first-previous["Position"])<.15,(first,previous["Position"])
    result={"strictExit":strict.returncode,"originalLogSha256":digest,"parentExitPosition":previous["Position"],
            "childFirstPosition":first,"childExit":True}
    (out/"results.json").write_text(json.dumps(result,indent=2),encoding="utf8")


if __name__=="__main__":
    main()
