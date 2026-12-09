"""Measure simulator startup, ordered HEVC seeks and v2 source frame coverage."""
import argparse
import ctypes
import gzip
import json
import math
import os
from pathlib import Path
import subprocess


def rows(path):
    opener = gzip.open if path.suffix == ".gz" else open
    with opener(path, "rt", encoding="utf8") as f:
        return [json.loads(line) for line in f if line.strip()]


def percentile(values, fraction):
    return sorted(values)[math.ceil(fraction*len(values))-1] if values else None


def absolute_id(marker):
    # The repeating four-second image cannot encode the epoch. Read the
    # backend time-pos captured with this GPU copy, independently of any cue.
    return marker["id"] + 240*round((marker["Position"]*60-marker["id"])/240)


def seek_sequence(marks, burst, clock_hz):
    """Unwrap only within this seek. Infer the epoch without consulting its target."""
    if not marks:return [],None
    local=[m["id"]%256 if burst else m["id"] for m in marks]
    if any(i>=240 for i in local):return [],None
    relative=[local[0]]
    for j in range(1,len(local)):
        delta=(local[j]-local[j-1]+120)%240-120
        if delta==-120 or marks[j]["Clock"]-marks[j-1]["Clock"]>=2*clock_hz:return [],None
        relative.append(relative[-1]+delta)
    if burst:
        digits={}
        bases=set()
        for m,n,i in zip(marks,relative,local):
            if m["Flags"]&7!=1:continue
            if m["black"]>=32 or (m["flash"]>160)!=(i%60<3):return [],None
            key=(n//240,i%4)
            digit=m["id"]//256
            if key in digits and digits[key]!=digit:return [],None
            digits[key]=digit
            group=n//240
            if all((group,k) in digits for k in range(4)):
                epoch=sum(digits[group,k]<<(2*k) for k in range(4))
                if epoch>=150:return [],None
                bases.add(epoch-group)
        basis="pixel-burst"
    else:
        # A time-pos/audio-pts pair on the first copy may both precede the
        # seek. Require later source progression AND advancing control snapshots.
        bases=set()
        positions={}
        for m,n,i in zip(marks[1:],relative[1:],local[1:]):
            if m["Flags"]&7!=1 or n<=relative[0] or m.get("Position") is None:continue
            observed=absolute_id(m)
            if abs(m["Position"]*60-observed)>4:continue
            base=(observed-n)//240
            prior=positions.get(base)
            if prior and n>prior[0] and m["Position"]>prior[1]:
                bases.add(base)
            if prior is None:positions[base]=(n,m["Position"])
        basis="later-playback-clock"
    if len(bases)!=1:return [],None
    offset=240*bases.pop()
    return [offset+n for n in relative],basis


def startup(records):
    opened=next(r for r in records if r["kind"]=="command" and r["data"]["command"]=="open")
    hz=next(r["data"]["clockHz"] for r in records if r["kind"]=="display")
    complete=next((r["data"]["ms"] for r in records if r["kind"]=="first-step-complete"),None)
    series=[]
    for row in records:
        if row["kind"]!="fixture-marker":continue
        m=row["data"]
        if m.get("Flags",1)&7!=1:continue
        fid=absolute_id(m)
        if series and series[-1]["id"]==fid:continue
        series.append({"id":fid,"openMs":(m["Clock"]-opened["clock"])*1000/hz,
                       "flash":m["flash"],"black":m["black"],"audioPts":m["AudioPts"]})
        if len(series)==16:break
    valid=bool(series and series[0]["id"]==0 and series[0]["flash"]>160 and series[0]["black"]<32)
    return {"firstStepMs":complete,"firstMarkerValid":valid,"firstGenuineUpdates":series}


def coverage(log):
    records = rows(log)
    marks = [r["data"] for r in records if r["kind"]=="fixture-marker"]
    # The load file repeats its ten-bit marker every 240 frames. Use the
    # playback clock only to identify the epoch, never to fill missing IDs.
    ids = [absolute_id(m) for m in marks]
    hz=next(r["data"]["clockHz"] for r in records if r["kind"]=="display")
    changed=[(fid,m["Clock"]) for i,(fid,m) in enumerate(zip(ids,marks)) if i==0 or fid!=ids[i-1]]
    gaps=[{"from":a,"to":b,"ms":(cb-ca)*1000/hz} for (a,ca),(b,cb) in zip(changed,changed[1:])]
    times=[g["ms"] for g in gaps]
    fresh=[m for m in marks if m.get("Flags",1)&7==1]
    fresh_times=[(b["Clock"]-a["Clock"])*1000/hz for a,b in zip(fresh,fresh[1:])]
    expected = set(range(36000))
    seen = set(ids)
    misses = expected-seen
    exit_event = next((r for r in reversed(records) if r["kind"]=="exit"), {})
    result = {
        "expected":len(expected), "observedUnique":len(seen & expected),
        "missing":len(misses),"missingPercent":100*len(misses)/len(expected),
        "duplicateUpdates":sum(a==b for a,b in zip(ids,ids[1:])),
        "outOfOrder":sum(a>b for a,b in zip(ids,ids[1:])),
        "unmapped":max((m["Unobserved"] for m in marks), default=0),
        "firstId":ids[0] if ids else None,"lastId":ids[-1] if ids else None,
        "unexpected":sorted(seen-expected),"missingIds":sorted(misses),
        "startup":startup(records),
        "changedSourceGapMs":{"p99":percentile(times,.99),"p99.9":percentile(times,.999),
                              "max":max(times,default=None)},
        "changedSourceGapsOver50Ms":[g for g in gaps if g["ms"]>50],
        "genuineSourceUpdateGapMs":{"p99":percentile(fresh_times,.99),"p99.9":percentile(fresh_times,.999),
                                   "max":max(fresh_times,default=None),"sampleCount":len(fresh_times)},
        "markerContrastErrors":sum(m["black"]>=32 or (m["flash"]>160)!=(m["id"]%60<3) for m in marks),
        "exit":exit_event.get("data"),"journalOverflow":any(r["kind"]=="journal-overflow" for r in records),
    }
    return result


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--player",type=Path)
    ap.add_argument("--load",type=Path,default=Path(os.environ["TEMP"])/"ParallaxPlayer-acceptance-v2-final/Load_5.7K60_180_SBS.mp4")
    ap.add_argument("--output",type=Path,required=True)
    ap.add_argument("--starts",type=int,default=40)
    ap.add_argument("--seek-marker",choices=["repeating","burst"],default="repeating",
                    help="Use burst with the distinct seek_burst_fixture.py oracle")
    ap.add_argument("--replay",type=Path,help="Recompute a completed start/seek recording from its raw logs")
    ap.add_argument("--coverage",type=Path,help="Analyze an existing continuous 600 s --fixture-markers JSONL")
    a=ap.parse_args()
    if a.coverage:
        result=coverage(a.coverage)
    else:
        out=a.replay or a.output.parent
        out.mkdir(parents=True,exist_ok=True)
        if not a.player and not a.replay:ap.error("--player required")
        clocks=out/"launch-qpc.json"
        launches=json.loads(clocks.read_text(encoding="utf8")) if a.replay else {}
        def run(name,extra):
            trace=out/(name+".jsonl")
            if a.replay:return rows(trace),launches.get(name)
            if trace.exists() or (out/(name+"-profile")).exists():
                raise FileExistsError(f"Choose a new benchmark directory: {out}")
            cmd=[str(a.player.resolve()),"--simulator","--file",str(a.load),"--log",str(trace),
                 "--profile",str(out/(name+"-profile")),*extra]
            with (out/(name+"-console.txt")).open("wb") as stream:
                launch=ctypes.c_int64()
                if not ctypes.windll.kernel32.QueryPerformanceCounter(ctypes.byref(launch)):
                    raise OSError("QueryPerformanceCounter")
                subprocess.run(cmd,stdout=stream,stderr=subprocess.STDOUT,check=True,timeout=100)
                launches[name]=launch.value
                clocks.write_text(json.dumps(launches,indent=2),encoding="utf8")
            return rows(trace),launch.value
        starts=[]
        for i in range(a.starts):
            trace,launch=run(f"start-{i:02}",["--fixture-markers","--seconds","2.2"])
            observed=startup(trace)
            hz=next(r["data"]["clockHz"] for r in trace if r["kind"]=="display")
            complete=next((r for r in trace if r["kind"]=="first-step-complete"),None)
            observed.update(launchClock=launch,launchToFirstStepMs=(complete["clock"]-launch)*1000/hz if complete else None)
            starts.append(observed)
        # Cross a GOP/epoch boundary in each direction on every jump. Choose
        # targets on source frame boundaries and vary the within-epoch marker.
        targets=[]
        for i in range(20):
            targets.extend([round((310+i*14)*60+i*7)/60,round((3+i*14)*60+i*3)/60])
        script=out/"seeks.txt"
        if not a.replay:
            script.write_text("\n".join([f"{2+i*1.55:.3f} seek {t:.8f}" for i,t in enumerate(targets)]
                                        +[f"{2+len(targets)*1.55:.3f} quit"]),encoding="utf8")
        timeline,_=run("seeks",["--fixture-markers","--script",str(script)])
        clock_hz=next(r["data"]["clockHz"] for r in timeline if r["kind"]=="display")
        commands=[r for r in timeline if r["kind"]=="command" and r["data"]["command"]=="seek"]
        attempts=[]
        for i,(cmd,target) in enumerate(zip(commands,targets)):
            end=commands[i+1]["clock"] if i+1<len(commands) else timeline[-1]["clock"]
            subset=[r for r in timeline if cmd["clock"]<r["clock"]<end]
            complete=next((r for r in subset if r["kind"]=="seek-step-complete"),None)
            stable=next((r for r in subset if r["kind"]=="seek-scene-observed"),None)
            target_id=round(target*60)
            marker_rows=[r for r in subset if r["kind"]=="fixture-marker" and stable and
                   r["data"]["Render"]>=stable["data"]["serial"] and r["data"]["Clock"]>cmd["clock"]]
            marks=[r["data"] for r in marker_rows]
            ids,basis=seek_sequence(marks,a.seek_marker=="burst",clock_hz)
            first=ids[0] if ids and marks[0]["Render"]==stable["data"]["serial"] else None
            backwards=sum(b<a for a,b in zip(ids,ids[1:]))
            progress=next((r for r,fid in zip(marker_rows,ids) if first is not None and fid>first and r["data"]["Flags"]&7==1),None)
            observation=stable["data"] if stable else {}
            fallback=observation.get("timeoutFallback")
            error=observation.get("errorSeconds")
            first_mark=marks[0] if first is not None else None
            fresh_before=[r["data"] for r in subset if r["kind"]=="fixture-marker" and first_mark
                          and cmd["clock"]<r["data"]["Clock"]<=first_mark["Clock"] and r["data"].get("Flags",1)&7==1]
            genuine=bool(fresh_before and fresh_before[-1]["id"]==first_mark["id"])
            contrast=bool(first_mark and first_mark["black"]<32 and (first_mark["flash"]>160)==(first%60<3))
            attempts.append({"target":target,"requestedId":target_id,"firstId":first,"clockMs":complete["data"]["ms"] if complete else None,
                "epochBasis":basis,"stableLocalCode":marks[0]["id"] if marks else None,
                "position":observation.get("Position"),"positionErrorSeconds":error,"timeoutFallback":fallback,
                "firstFlags":first_mark.get("Flags") if first_mark else None,"firstAudioPts":first_mark["AudioPts"] if first_mark else None,
                "genuineSourceSerial":fresh_before[-1]["Render"] if genuine else None,
                "markerContrastValid":contrast,"backwardStepsAfterStable":backwards if ids else None,
                "progressMs":(progress["data"]["Clock"]-cmd["clock"])*1000/clock_hz if progress else None,
                "progressSceneUpperMs":(progress["clock"]-cmd["clock"])*1000/clock_hz if progress else None,
                "withinOneFrame":None if first is None or not genuine or error is None or fallback is None
                    else contrast and abs(first-target_id)<=1 and not fallback and abs(error)<=1/60})
        latency=[r["progressMs"] for r in attempts if r["progressMs"] is not None]
        start_times=[s["firstStepMs"] for s in starts]
        result={"starts":starts,"startupMs":start_times,"startupP95Ms":percentile(start_times,.95) if start_times and None not in start_times else None,
                "firstMarkerValidated":sum(s["firstMarkerValid"] for s in starts),"issuedSeekCount":len(commands),
                "seeks":attempts,"seekWithinOneFrame":sum(r["withinOneFrame"] is True for r in attempts),
                "seekUnknown":len(targets)-sum(r["withinOneFrame"] is not None for r in attempts),
                "seekAndProgressValidated":sum(r["withinOneFrame"] is True and r["backwardStepsAfterStable"]==0
                    and r["progressMs"] is not None for r in attempts),
                "progressSceneUpperP95Ms":percentile([r["progressSceneUpperMs"] for r in attempts],.95) if len(latency)==len(targets) else None,
                "seekProgressP95Ms":percentile(latency,.95) if len(latency)==len(targets) else None}
    a.output.write_text(json.dumps(result,indent=2)+"\n",encoding="utf8")
    print(a.output)


if __name__=="__main__":
    main()
