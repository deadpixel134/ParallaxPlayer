# Stereo budget and fallback measurements

Original playback is the default. Five interleaved 5.7K60 ON/OFF pairs produced correction on 204–246 distinct moving source IDs per ON run, with GPU compute p95 of 0.196–0.756 ms. Four pairs observed all 480 source IDs in both modes. In the fourth pair, OFF observed all 480 and ON missed five consecutive IDs. A normal-speed spatial sweep reduced foreground disparity p95 by 28.21%, with a 3.777° residual against the 3° target. Physical headset timing, optical infinity and wearer benefit remain open.

## Paused A/B regression in the installed 0.2.1 player

At 2.250 seconds on fixture ID 135, the installed 0.2.1 player approved a 9.487 px central correction on texture write 3. Its cold 1.491 ms GPU observation started a moderate release. The decoder then repainted the paused image on write 4. That submission cost 0.123 ms and confirmed the same positive far bound, but the playback-release flag suppressed its goal. With no more texture writes, the field stayed zero and the status stayed Vetoed. Both submitted eyes matched the original exactly. [Installed trace and submitted markers](results/budget-paused135-before.json)

Commit `cf019bb` applies the paused image’s independent geometry after the budget admits its analysis. Cooling, outstanding work, invalid timings, cuts and local protection still gate the result. On hardware replay of the exact two flag combinations, the previous shader dropped from 9.487 to 0 px. The fixed shader held 9.487 px on ID 135 and cleared every tile when the replacement image lacked support. [Replay results](results/budget-transitions.json)

For the end-to-end check, a private copy of the installed 0.2.1 payload received the rebuilt native DLL. The managed player, eye shader, media, cues, runtime and capture layer matched the original installation check. Meta XR Simulator 1.66.0 accepted frame 160 in both modes. Both eye markers decoded as ID 135 at 2.250 seconds. Enabling correction changed 2,592,286 left and 2,592,487 right RGB pixels, and the player reported Applied. That run analyzed the final paused write once. The hardware replay separately forced the cold-sample/repaint sequence. [Pixel comparison, timings and binary hashes](results/budget-paused135-xr.json)

## Five paired 5760 × 2880 Main 10 trials

Each run started a new Release process on Windows 10 with a GeForce RTX 5070 Ti and driver 621.40. The eight-second clip, mpv decoder, marker observer and display callback were identical in ON and OFF. Run order alternated by pair. GPU utilization immediately before the ten launches ranged from 3% to 13%, with 2,141–2,222 MiB allocated. The once-per-second process samples recorded at most one ParallaxPlayer in these runs. Desktop composition, other validation activity and brief hardware replay checks shared the host. These simulator runs do not establish isolated headset performance. [Run summaries and sampled process IDs](results/budget-player.json)

| Pair | Observed IDs OFF / ON | Positive IDs before / after cut | Repeat ticks / skipped updates / hidden probes | CPU issue p95 ms | GPU issue p95 / max ms | GPU >1 ms / timed |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 480 / 480 | 70 / 149 | 663 / 226 / 2 | 0.064 | 0.197 / 1.285 | 1 / 256 |
| 2 | 480 / 480 | 70 / 149 | 662 / 226 / 2 | 0.064 | 0.203 / 0.992 | 0 / 254 |
| 3 | 480 / 480 | 88 / 149 | 672 / 210 / 0 | 0.067 | 0.202 / 0.905 | 0 / 272 |
| 4 | 480 / 475 | 55 / 149 | 664 / 236 / 2 | 0.073 | 0.756 / 1.064 | 3 / 240 |
| 5 | 480 / 480 | 97 / 149 | 673 / 200 / 0 | 0.064 | 0.196 / 0.912 | 0 / 281 |

| Pair | GPU per source / display p95 ms | Source interval p95 OFF / ON ms | Display interval p95 OFF / ON ms | Issue-to-poll p95 ms | Veto at ID 66 to first zero ms |
|---:|---:|---:|---:|---:|---:|
| 1 | 0.183 / 0.180 | 21.084 / 21.122 | 7.067 / 7.042 | 21.138 | 104.23 |
| 2 | 0.184 / 0.181 | 21.118 / 21.089 | 7.044 / 7.044 | 21.084 | Already zero at ID 65 |
| 3 | 0.193 / 0.182 | 21.173 / 21.179 | 7.032 / 7.032 | 21.132 | 83.24 |
| 4 | 0.205 / 0.190 | 21.151 / 21.171 | 7.030 / 7.037 | 21.195 | Already zero at ID 65 |
| 5 | 0.189 / 0.182 | 21.107 / 21.086 | 7.028 / 7.031 | 21.085 | 97.21 |

GPU issue time covers prepare, match, controller, field, renderer texture copy and field observation. Renderer eye draws, staging copies and scanout are outside the timestamps. The per-source and per-display distributions charge zero compute to bypassed updates and unchanged display ticks. They omit invalid timings. Among displayed positive-center submissions, GPU p95 by trial was 0.197, 0.208, 0.196, 0.774 and 0.196 ms.

Continuous playback issued zero analyses on unchanged display ticks in every run. At most two analyses were outstanding after an issue. Every issued observation returned, with zero disjoint/invalid samples and zero native-ring overflows in these runs. Issue-to-poll p95 exceeded one 60 Hz source period. The observation arrives asynchronously and does not timestamp the first possible presentation of the field. The 8 ms completion and physical queue gates remain unverified. Source intervals use the burned-in marker clock. A missing ID can reflect skipped delivery or a missed observation. Per-source decisions · Raw ON/OFF events

Two earlier five-pair series provide additional independent launches. The worker build at `8a1c406` yielded 188–245 positive IDs per run, with GPU issue p95 of 0.212–0.975 ms. The build integrating that policy and physical texture-write tracking yielded 211–247 positive IDs, with GPU issue p95 of 0.183–0.840 ms. One-second samples recorded as many as three simultaneous players during the latter series. Before the queue-age change, a spatial sweep produced only 13.98% p95 relief. Before the disappearance check, background tiles remained nonzero on some low-texture IDs. [Worker series](results/budget-worker-five.json) · [Integrated predecessor](results/budget-before-far-confirmation.json) · [Earlier queue policy](results/budget-before-queue-hysteresis.json) · [Earlier disappearance failure](results/budget-before-disappearance-guard.json)

## Automatic release and explicit bypass

Hardware replay fed consecutive decoded images at a deterministic 60 Hz. The center fell from 9.487 px on ID 65 to 7.793, 6.268, 4.574, 2.880, 1.186 and 0 px on IDs 66–71. This took 83.3 ms from the first veto and 100 ms from the last full frame. The maximum step on any of 4,800 tiles during this release was 1.694 px. A moderate budget release on an otherwise stable image followed the same sequence. Across three alternating pairs of unsafe and briefly safe far evidence, the field stayed zero. The next consecutive safe image resumed at 1.016 px. [All-tile replay](results/budget-transitions.json)

Hard image changes and refused work can require immediate original output. A cut in either eye, including either single-eye replacement in replay, cleared all tiles on the first changed submission. On the full-resolution sequence, ID 299 measured 9.487 px and IDs 300 and 301 measured exactly zero. Every observed low-texture ID from 300 onward and every observed cut ID 150 had zero peak in all five runs. Maximum adjacent center change was 9.487 px in each trial. Trial 2 also fell by that amount at refused source ID 50. These steps and the five missed markers in trial 4 remain playback limitations. [5.7K disappearance](results/budget-57k-disappearance.json)

Paused at ID 48, the first ON analysis began 1.230 ms after the command and yielded 9.487 px. It changed 250,873 pixels in each eye, reducing foreground disparity from 13.979 to 4.408 px. The tested counter and direction glyph stayed exact. Explicit OFF restored both entire eye images. During playback the first changed field was issued at 7.486 ms and reached 95% of the paused reference at 174.254 ms. The OFF pair was exact. These command times end at issue and exclude optics. [A/B measurements](results/budget-player.json)

The deterministic admission tests cover CPU/GPU high and low transitions, invalid samples, queue depth and age, intermittent probe failure and recovery. Native hardware replay rejects an incompatible output texture and refuses a thirteenth submission when twelve observations are deliberately left unpolled. A published-player test injected startup memory failure, unsupported-device failure and update-time device loss. Each returned to original with both eyes byte-exact. The three runs then advanced 69–70 source frames and completed a paused seek to 2.000 seconds. [Fault and transport observations](results/budget-faults.json)

## Moving holdouts and spatial checks

| Footage | Playing source updates | Positive writes / skipped updates | Largest center step px | GPU per source / display p95 ms |
|---|---:|---:|---:|---:|
| Photographed Middlebury Cones camera-array sweep, changing overlaid counter | 96 | 33 / 34 | 9.318 | 1.082 / 0.122 |
| KITTI outdoor drives 0048 and 0001 | 22 / 107 | 0 / 10 and 0 / 53 | 0 | 0.639 / 0 and 0.140 / 0 |
| EuRoC Machine Hall, 160 synchronized pairs | 160 | 0 / 118 | 0 | 0.128 / 0 |
| ETH3D Cables 2, handheld tabletop motion | 97 | 0 / 76 | 0 | 0.129 / 0 |
| ETH3D Einstein 1, camera motion and video playing on a laptop | 486 | 0 / 380 | 0 | 0.130 / 0 |
| oneVR 8192 × 4096 camera recording inside a moving car | 146 | 0 / 115 | 0 | 0.195 / 0 |
| Verdi 4096 × 2048 rendered VR180 game clip | 179 | 0 / 158 | 0 | 0.154 / 0 |

The camera-array sweep moves through nine photographed viewpoints of a stationary scene. The three post-shader pairs changed central disparity from 29.59 to 23.34, 29.37 to 29.37, and 26.89 to 21.41 px. The complete counter plate and its glyphs stayed byte-exact in both eyes even in the two active pairs. Correction switched between zero and nonzero 13 times in 7.88 seconds (99.0/minute). The predecessor showed 32 transitions; host load also differed. The deterministic far-bound replay isolates the single-frame restart that the fix removes. Frequent changes and a 1.082 ms source-cost p95 remain on the sweep. [Measured pairs](results/budget-player.json) · [Middlebury photographs](https://vision.middlebury.edu/stereo/data/scenes2003/)

The two drives, Machine Hall and ETH3D scenes use synchronized natural camera motion. ETH3D uses the published intrinsics and left-to-right extrinsics for rectification. The oneVR clip preserves its original HEVC bitstream and substantial black padding. On each of the two ETH3D recordings, EuRoC, oneVR and Verdi, all three captured pairs reproduced both original eye images. The actual moving camera recordings established conservative bypass only. Positive relief on ordinary moving VR180 camera footage remains unproven. [Source hashes and observations](results/budget-motion-holdouts.json) · [EuRoC bag and calibration hashes](results/budget-euroc.json) · [KITTI](https://www.cvlibs.net/datasets/kitti/raw_data.php) · [EuRoC](https://projects.asl.ethz.ch/datasets/euroc-mav/) · [ETH3D sequences](https://www.eth3d.net/slam_datasets) · [oneVR](https://github.com/felixtsao/oneVR/tree/main/vr180) · [Verdi-derived sample](https://github.com/alexvnesta/vr180-local-player)

On 165 distinct designated foreground IDs, all captured in continuous normal-speed playback, disparity p95 fell from 21.044 to 15.108 px. The residual was 3.777° and the 3° gate failed. The maximum induced vertical difference was 0.057 px, maximum subject edge-width change 0.317 px and maximum edge bend 0.198 px. Minimum sampled far margin after measurement error was +1.414 px. Maximum changed counter and direction-reference pixels were zero. No immediately consecutive stable pair from one retained run was available for a pixel-derived temporal percentile. Four synchronous diagnostic image reads per cue add load. [Spatial gates](results/budget-stable.json) · [All paired IDs](results/budget-stable.csv)

## Reproduce

The primary five-pair and spatial runs used the integrated managed renderer with `373bb00` physical-write tracking and native shader `b6baee9`. The final paused regression and OpenXR submission comparison used `cf019bb`. It changes the goal only on a budget-admitted paused repaint with the playback-release flag. The five-pair benchmark was completed before that revision. Use a fresh output directory for each harness. Python requires NumPy, OpenCV, psutil and FFmpeg. Build the Release player and fixtures using the [comfort README](README.md).

```powershell
$native = "player/obj/comfort-native"
$cc = "ParallaxPlayer/comfort"
$cones = "$env:TEMP/parallax-captured-stereo/cones"
$finite = "$v2/FiniteFar_180_SBS.mp4"
$active = "$extra/Active_5.7K60_180_SBS.mp4"
cmake --build $native --config Release --target comfort_gpu_replay comfort_fault_plugin
dotnet run --project "$cc/budget-tests" -c Release
python -B "$cc/test_gpu_transitions.py" --exe "$native/Release/comfort_gpu_replay.exe" --finite $finite --out "$env:TEMP/transition.json"
python -B "$cc/test_gpu_transitions.py" --low-only --exe "$native/Release/comfort_gpu_replay.exe" --finite $active --out "$env:TEMP/full-res-transition.json"
python -B "$cc/test_gpu_fallback.py" --exe $exe --fault "$native/Release/comfort_fault_plugin.dll" --finite $finite --out "$env:TEMP/budget-fault-run"
$archives = foreach ($id in "0048","0001") {
    $drive = "2011_09_26_drive_$id"
    $archive = "$env:TEMP/parallax-kitti-$id.zip"
    curl.exe -fsSL "https://s3.eu-central-1.amazonaws.com/avg-kitti/raw_data/$drive/${drive}_sync.zip" -o $archive
    $archive
}
python -B "$cc/test_budget_player.py" --exe $exe --ffmpeg $ff --cones $cones --finite $finite --active $active --kitti @archives --runs 5 --out "$env:TEMP/budget-player-run"
$bag = "$env:TEMP/parallax-MH01-prefix.bag"
$calibration = "$env:TEMP/parallax-EuRoC.yaml"
curl.exe -fsSL -r 0-201326591 "https://huggingface.co/datasets/kavehsgh/EuRoC_MAV_Dataset_Machine_Hall_Easy_01/resolve/19434bff2188ded1943d3a01d5b5e6672afb117e/MH_01_easy.bag" -o $bag
curl.exe -fsSL "https://raw.githubusercontent.com/UZ-SLAMLab/ORB_SLAM3/4452a3c4ab75b1cde34e5505a36ec3f9edcdc4c4/Examples_old/Stereo/EuRoC.yaml" -o $calibration
python -B "$cc/test_euroc_holdout.py" --exe $exe --ffmpeg $ff --bag $bag --calibration $calibration --out "$env:TEMP/budget-indoor-run"
python -B "$cc/test_player_sweep.py" --exe $exe --ffmpeg $ff --v2 $v2 --out "$env:TEMP/budget-spatial-run"
```

For the moving holdouts, supply the original camera clip or both ETH3D archives. The ETH3D harness rectifies each synchronized pair, packs left and right, and encodes the image series at the median source cadence. The commands use the published camera file, two ETH3D sequences and the pinned independent game clip.

```powershell
curl.exe -fsSL https://felixtsao.com/github/oneVR/sample_composite_3D_SBS_LR.mp4 -o "$env:TEMP/oneVR_180_SBS.mp4"
curl.exe -fsSL https://raw.githubusercontent.com/alexvnesta/vr180-local-player/9085cd024ec9763e21b6b6db7d666932ca579062/sample-vr180.mp4 -o "$env:TEMP/Verdi_180_SBS.mp4"
foreach ($clip in 'oneVR','Verdi') {
    python -B "$cc/test_vr180_holdout.py" --exe $exe --movie "$env:TEMP/${clip}_180_SBS.mp4" --out "$env:TEMP/holdout-$clip"
}
foreach ($scene in 'cables_2','einstein_1') {
    foreach ($part in 'mono','stereo') {
        curl.exe -fsSL "https://www.eth3d.net/data/slam/datasets/${scene}_${part}.zip" -o "$env:TEMP/${scene}_${part}.zip"
    }
    python -B "$cc/test_vr180_holdout.py" --exe $exe --eth3d "$env:TEMP/${scene}_mono.zip" "$env:TEMP/${scene}_stereo.zip" --ffmpeg $ff --out "$env:TEMP/holdout-$scene"
}
```

To compare submitted eyes on ID 135, run the integrated validation’s Meta XR eye-layer capture with original and comfort cues. Save each marker decoder’s JSON output to `decoded.json` in its respective capture directory. Run `python -B comfort/test_paused_submission.py --original ORIGINAL_DIR --enabled ENABLED_DIR --out comparison.json`. Both captures must decode L/R markers on ID 135 and the enabled capture must report Applied and change both submitted images.
