# Stereo correction measurements

The runtime budget, source-paced controller, current measurements and reproduction commands are in [the budget and fallback report](RESULTS-budget.md). The measurements below describe the earlier controller.

The self-contained Windows player produced measurable foreground relief on ordinary-name SBS and TB files. The stereo warp preserved both tested zero-disparity references. The production-resolution GPU cost missed its release limit in one of five runs. These are observations at the simulator's video shader and D3D11 command stream. The headset and streaming release gates remain open.

## Source and measurement

The tested code is `cb276959cae2a26e73b38a548cf9d5b2b41d715f`. The release executable loaded its native DLL from its publish directory. A second publish from a fresh native CMake build directory compiled all five shaders, copied the 221,696-byte DLL, and reproduced the 13.98 → 4.41 px frame-48 result with an ordinary filename. The machine ran Windows 10 19045, Ryzen 7 5800X and a GeForce RTX 5070 Ti with driver 32.0.16.2140. The simulator used StereoKit D3D11 and libmpv D3D11VA. Executable, managed assembly, native DLL and 5.7K source hashes are in [the simulator record](results/player-simulator.json). Fixture hashes are in [the v2 record](results/v2-summary.json).

The diagnostic `pair` rendered both modes and both eyes from one physical movie texture with the same draw shader. It captured 512 × 512 unwrapped eye images. The integer code burned into all four images established source identity even when libmpv's separate video PTS property was unavailable. Template matching estimated horizontal and vertical disparity from the output pixels. All pixel quantities below use the v2 720-pixel-eye basis unless stated otherwise. One v2 pixel corresponds to 0.25° longitude in the canonical projection. Subpixel measurements inherit resampling and matching error. The separate `dump` experiment exercised normal projected VR180 rendering.

## Stable foreground and far-field protection

On the source's normal 60 fps timeline, eight playback runs covered every one of the 165 distinct IDs in the four designated stable intervals (30–65, 120–143, 165–191 and 210–287). Every measured pair came from ongoing playback. Absolute foreground disparity p95 fell from 21.044 to 11.454 px, a 45.57% reduction and a 2.864° residual. The largest residual was 12.880 px. Added vertical disparity peaked at 0.052 px. The maximum measured subject width change was 0.318 px and the maximum boundary bend was 0.174 px. The minimum sampled far margin after subtracting the largest measured OFF error was +1.414 px. Both reference masks stayed exact in both eyes. Sparse capture phases provided no two immediately successive stable IDs within the same retained run, so temporal deltas come from the continuous slower sweep and normal-speed 5.7K telemetry below. [Stable-frame results](results/player-stable.json) · [All source IDs](results/player-stable.csv)

A second disk-capture pass replayed identical compressed samples on a 12 fps timeline. It captured all 165 stable IDs in sequence and measured p95 21.044 → 11.454 px (45.57% reduction, 2.864°), vertical change p95 0.052 px, boundary width error at most 0.318 px and bend at most 0.174 px. The sampled far disparity remained positive by 1.414 px after subtracting the largest OFF grid registration error. Both eyes' full counter rectangles and the sampled front-direction glyph remained byte-identical in every stable pair. The 28 far-region candidate windows per frame and measured overlays establish protection for these fixture features. They do not establish a full-field guarantee for arbitrary recordings. [Continuous spatial sweep](results/player-stable-slow.json)

| Paused source and condition | Foreground disparity OFF → ON | Eye evidence |
|---|---:|---|
| FiniteFar, arbitrary filename, SBS, ID 48 | 13.98 → 4.41 px | Both eyes changed, entire counter and glyph stayed exact |
| FiniteFar, partial occlusion, ID 90 | 13.99 → 13.99 px | Both full images stayed exact. The competing layers vetoed relief |
| FiniteFar, arbitrary filename, TB, ID 183 | 20.99 → 11.46 px | Both eyes changed, counter and glyph stayed exact |
| Active 5760 × 2880 Main 10, ID 183 | 83.89 → 45.90 native pixels | Original frame ID retained in all four captures. Per-eye native width is 2880 px |
| InfinityVeto, ID 183 | 35.04 → 35.04 px | Every output pixel in both eyes stayed exact |
| FiniteFar low texture, ID 318, and periodic blinds | Original | Every output pixel in both eyes stayed exact |

The independently captured Middlebury Cones stereo pair, encoded as `room.mp4`, went from 26.77 to 12.93 px in a central patch on the common 720-wide basis. Both eyes changed and retained strong patch correlation (0.978 OFF, 0.976 ON). The player used the manually selected VR180/SBS geometry. This is stationary photographic evidence recorded with rectilinear cameras. A naturally photographed equirectangular VR180 motion sequence with calibrated optical infinity remains untested. [Middlebury acquisition and images](https://vision.middlebury.edu/stereo/data/scenes2003/)

Field amplitude limits per-eye border replication to about 0.95% at its maximum, below the 2% geometric crop limit. Local shape distortion near transitions depends on the scene. The paired occluded example exercised a full veto. A dense assessment of sub-thumbnail overlays, all occlusion boundaries and uncertain far surfaces in real recordings remains open.

## Active 5.7K60 and timing

Five independent player processes ran the normal-speed, 8-second Main 10 video with fixture marker observation and asynchronous GPU diagnostics. Each trial below exceeded 120 distinct positive source IDs and 30 per scene. CPU time includes polling and issuing compute up to the submission record. GPU timestamps bound thumbnail preparation, matching, local field construction, copy to the renderer's texture and field observation. The measurements omit the player's subsequent eye draw and scanout. The cost of the local field lookup in the final eye draw has not been isolated. [Per-stage timings](results/player-simulator.json) · [Per-source-ID observations](results/player-active-frames.csv)

| Trial | Observed IDs | Positive IDs before / after cut | CPU issue p95 | GPU passes p95 | Issue to telemetry poll p95 |
|---|---:|---:|---:|---:|---:|
| 1 | 449 | 65 / 150 | 0.091 ms | 0.193 ms | 21.91 ms |
| 2 | 452 | 68 / 150 | 0.092 ms | 0.198 ms | 21.93 ms |
| 3 | 445 | 60 / 150 | 0.098 ms | 0.200 ms | 22.24 ms |
| 4 | 422 | 62 / 132 | 0.242 ms | **18.618 ms** | 104.09 ms |
| 5 | 448 | 64 / 150 | 0.080 ms | 0.147 ms | 22.00 ms |

**GPU cost failed the 1 ms gate in trial 4.** Matching p95 rose to 3.59 ms and the field/observe stage to 12.99 ms in that trial. The cause is unresolved. The measured CPU issue p95 stayed under 1 ms in all five trials. There is no queued CPU image-analysis job in the product path. The GPU field is bound to the same source draw even while diagnostics trail it. Wall time from input readiness to actual GPU completion includes driver scheduling and command buffering. The asynchronous telemetry poll gives only an upper bound. The 8 ms end-to-end and one-frame queue limits have no passing measurement.

In all five runs, the first observed submission of cut ID 150 had zero warp coverage. A repeat display of the same new image could start a fresh estimate. All first and last observations of IDs 300–479 were neutral, covering 177–180 distinct low-texture IDs per trial. The maximum measured binocular warp anywhere on the 5.7K field over these five runs was 9.488 px on the v2 basis, below the fixture's 11 px finite-layer disparity. The paired low-texture ID 318 also stayed original. On the normal-speed Main 10 runs, consecutive stable source IDs had last-observed center correction changes of 0.17–0.68 px/frame at p95. The sampled distribution omits nonobserved IDs and should not be used to infer display cadence.

## Controls and playback state

Twenty alternating commands changed both eye images on ON and restored both original images exactly on OFF, while paused on burned-in ID 48. The script requested the observation 60 ms after each command. A separate projected VR180 A/B changed 224,746 left-eye and 224,760 right-eye pixels. Changing geometry, opening a new file and closing playback disarmed the mode. Removing the native DLL from a copy of the published application yielded Unavailable, disabled the requested mode and preserved both images exactly.

The 60 ms observation delay does not measure the first changed submission. Controller-to-lens latency, two-XR-period switching, reference-patch latency, audio continuity, calibrated IPD/focus-plane vergence, real headset playback, HereSphere parity and comfort for viewers were not measured. The test used a self-contained published executable. Clean-machine installer and shortcut validation are separate release tasks.

## Portable CPU reference

The calibrated global-translation reference **fails the v2 full-image divergence gate**. It moved an originally zero-disparity counter to −9.317 px while the annotated finite far layer still had +1.795 px after measured error. Across the first 300 FiniteFar pictures, target p95 was 12.435 px (3.109°) at 40.77% relief. On the designated stable intervals, p95 was 11.873 px (2.968°). The uncalibrated run was forced to zero by its unknown calibration input. The InfinityVeto run produced zero shift for all 480 frames. The automated benchmark records the counter failure explicitly. [CPU v2 summary](results/v2-summary.json) · [CPU per-frame measurements](results/v2-frames.csv)

Both positive- and negative-start missed-deadline and stale-identity tests returned zero on the first unverified frame. A hard geometric veto can introduce a one-frame step. The calibrated CPU controller keeps history on an isolated deadline miss and resumes on the next verified image. Tests cover weak confidence, doubled per-eye uncertainty, two-thread 30 fps publication with 72/90 Hz presentation and 40 ms lead, stationary identity across a 20-second pause, generations, cuts and mismatched frames. Static and shared builds passed their behavior and C linkage tests. [CPU disruption record](results/summary.json) · [Reproduction commands](README.md)
