"""Summarize OpenXR swapchain requests and submitted projection views."""

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re


def records(trace, command):
    return re.findall(rf"^XrResult {command}\n(.*?)(?=^XrResult |\Z)", trace, re.S | re.M)


def field(record, name):
    match = re.search(rf"^\s*\w+ {re.escape(name)} = (\S+)$", record, re.M)
    if not match:
        raise ValueError(f"Missing field {name}")
    return match[1]


def summarize(trace):
    session = records(trace, "xrCreateSession")
    if not any("XR_TYPE_GRAPHICS_BINDING_D3D11_KHR" in request for request in session):
        raise ValueError("No D3D11 session request")
    swapchains = [
        {key: int(field(chain, f"createInfo->{key}"), 0)
         for key in ("format", "usageFlags", "width", "height", "arraySize")}
        for chain in records(trace, "xrCreateSwapchain")
    ]
    locate_calls = [
        call for call in records(trace, "xrLocateViews")
        if field(call, "viewLocateInfo->viewConfigurationType") == "2"
        and int(field(call, "viewCapacityInput"), 0) == 2
    ]
    views = []
    extents = Counter()
    for frame in records(trace, "xrEndFrame"):
        if "XR_TYPE_COMPOSITION_LAYER_PROJECTION\n" not in frame:
            continue
        layer = "frameEndInfo->layers[0]"
        count = int(field(frame, layer + "->viewCount"), 0)
        if count != 2:
            raise ValueError(f"Expected two views, found {count}")
        pair = []
        for index in range(count):
            prefix = f"{layer}->views[{index}]"
            pair.append({
                "slice": int(field(frame, prefix + ".subImage.imageArrayIndex"), 0),
                "extent": [int(field(frame, prefix + ".subImage.imageRect.extent." + axis), 0)
                           for axis in ("width", "height")],
                "positionMetres": [round(float(field(frame, prefix + ".pose.position." + axis)), 4)
                                   for axis in "xyz"],
                "orientationXyzw": [float(field(frame, prefix + ".pose.orientation." + axis))
                                    for axis in "xyzw"],
                "fovRadians": {axis: round(float(field(frame, prefix + ".fov.angle" + axis)), 6)
                               for axis in ("Left", "Right", "Up", "Down")},
            })
        views.append(pair)
        extents[tuple(tuple(view["extent"]) for view in pair)] += 1
    valid = [pair for pair in views if all(min(view["extent"]) > 0 for view in pair)]
    if (not locate_calls or len(valid) < 2
            or any([view["slice"] for view in pair] != [0, 1] for pair in valid)):
        raise ValueError("Missing stereo view location or nonempty projection submissions")
    return {
        "sessionBinding": "XR_TYPE_GRAPHICS_BINDING_D3D11_KHR",
        "swapchainRequests": swapchains,
        "primaryStereoLocateCallsWithCapacityTwo": len(locate_calls),
        "twoViewProjectionEndFrameCalls": len(views),
        "nonemptyProjectionEndFrameCalls": len(valid),
        "viewExtentCounts": [{"extents": size, "count": count} for size, count in extents.items()],
        "lastSubmittedProjectionViews": valid[-1],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("api_dump", type=Path)
    parser.add_argument("--include-playback", action="store_true",
                        help="Combine the session trace with player markers from the same probe directory")
    args = parser.parse_args()
    result = summarize(args.api_dump.read_text(encoding="utf-8", errors="replace"))
    if args.include_playback:
        root = args.api_dump.parent
        request = json.loads((root / "request.json").read_text(encoding="utf-8-sig"))
        completed = json.loads((root / "result.json").read_text(encoding="utf-8-sig"))
        events = [json.loads(s) for s in (root / "events.jsonl").read_text(encoding="utf-8-sig").splitlines()]
        media = next(r["data"]["metrics"]["media"] for r in events if r["kind"] == "exit")
        ids = [r["data"]["id"] for r in events if r["kind"] == "fixture-marker"]
        def digest(path):
            with Path(path).open("rb") as f:
                return hashlib.file_digest(f, "sha256").hexdigest()
        if (completed["exit"] != 0 or completed["timeout"] or not media["Ended"]
                or not ids or ids[0] != 0 or ids[-1] != 479
                or digest(request["media"]) != "c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0"):
            raise ValueError("FiniteFar did not complete in the traced session")
        result["same_run"] = dict(runtime=completed["runtime"], seconds=request["seconds"],
                                  first_id=ids[0], last_id=ids[-1], distinct_ids=len(set(ids)),
                                  status=media["Status"], position=media["Position"], decoder=media["Decoder"],
                                  vo_drops=media["Drops"], decoder_drops=media["DecoderDrops"],
                                  exe_sha256=digest(request["player"]),
                                  assembly_sha256=digest(Path(request["player"]).with_suffix(".dll")),
                                  trace_sha256=digest(args.api_dump), journal_sha256=digest(root / "events.jsonl"))
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
