# Format detection and circular projection

The x64 Release player inspected one frame for each unnamed, canonically tagged MP4 and Matroska clip and selected VR180/SBS. It recognized the synthetic forward-lens and equirectangular examples. With all projection and packing tags removed from a real 8192 × 4096 stereo camera clip, it exhausted three requests and retained Flat/Mono. The same two lenses can encode either two forward-facing eyes or opposite halves of a panorama. A complete user-supplied filename convention or manual projection selects that interpretation. Two uncorrelated disks without an orientation hint stayed in flat source view. Measurements · Raw logs, scripts, CPU samples and central eye pixels

## Selection and geometry

1. Opening a file applies its name synchronously. Projection, packing and eye order are independent fields. For example, `concert_FISHEYE190_SBS.mp4` uses a 190° circular field in each half. `street_FISHEYE180_BT.mp4` uses the bottom image for the left eye. `park_FISHEYE360_SBS.mp4` treats the halves as opposed lenses, presenting the same assembled panorama to both eyes.
2. Reliable stereo metadata from the active decoder fills unnamed fields. For incomplete names, a bounded header reader checks MP4 video sample entries for `st3d` and `sv3d/proj/equi`, or Matroska video tracks for StereoMode, ProjectionType and ProjectionPrivate. The parser accepts full equirectangular coverage or symmetric half-longitude coverage with an upright pose. It skips container associations in ambiguous multi-video files. Unsupported projection meshes or crops use a flat preview when the file does not specify a supported projection. [Spherical Video V2](https://github.com/google/spatial-media/blob/master/docs/spherical-video-v2-rfc.md) · [Matroska video elements](https://www.matroska.org/technical/elements.html)
3. The first video frame is submitted before image inspection starts. A separate, paused, audio-free instance of the bundled libmpv opens the file, requests a random frame position, downsamples to 192 × 128 and reads a screenshot in memory. A definitive container/decoder hint still requires one successful thumbnail inspection and takes precedence over the image classification. Strong image evidence also ends inspection immediately. An uncertain result permits at most two further, different requested positions. Random selection samples frame indices without replacement using duration and frame rate, with a 30 fps fallback. The test-only `--format-seed N` makes requests repeatable. Repeated reported positions are skipped and identical thumbnails are classified once. The diagnostic clock on this libmpv build was the private, paused decoder's `time-pos`. A separate exact frame PTS is unavailable on this build. [Pinned libmpv screenshot and timing interface](https://github.com/mpv-player/mpv/blob/afd386480c/DOCS/man/input.rst)
4. Image evidence includes distributed, unique horizontal matches between the candidate eyes, a bright textured interior surrounded by a dark circular aperture, and convergence of longitude detail near both poles. A 360° estimate also requires a compatible seam. Repetitive imagery, dark frames and concentrated title graphics can leave the projection unresolved. The player preserves trusted fields and can show a verified stereo pair on a flat screen. A uniform bright band at the top or bottom provides insufficient evidence of convergence. A positive estimate requires a gradual increase in horizontal detail away from both poles. A user geometry selection, a seek, a close or a new open invalidates outstanding probe work. An end-of-file error or timeout in the private decoder is caught at the probe boundary. The current playback session keeps its known geometry and remains usable. The private seek never moves the main playback clock.
5. The fisheye shader uses an equidistant lens. Angular distance `θ` from the optical axis maps linearly to image radius, reaching the edge at half the configured FOV. The circle is centered and inscribed in each eye's display-aspect rectangle. Rays beyond the circular field are black. Forward stereo uses logical eye order followed by SBS/TB packing. The opposed-pair panorama selects the forward or rear hemisphere and rotates the rear lens by 180° in yaw. Swap exchanges lens order. FOV defaults to 180° and accepts 90–240°. Comfort correction remains available only for the VR180 equirectangular stereo projection.

Real lenses can have shifted centers, asymmetric radii, non-equidistant distortion, torsion or a rig-specific rear rotation. Opposed-lens rendering has a hard hemisphere seam. These camera models need calibration or stitching. Pixel evidence alone cannot distinguish every flat image from a spherical texture or establish camera geometry from repeated images.

## Published simulator checks

Windows 10 19045 x64, Ryzen 7 5800X, GeForce RTX 5070 Ti, driver 32.0.16.2140. The test exercised a self-contained Release publish using only the shipped libmpv for detection. The executable, managed assembly, compiled eye shader, libmpv and fixture hashes are recorded in the JSON. The format runtime under test is recorded in `9fa8031`. A follow-up in `003aa05` shortened the Korean eye-order label. The JSON identifies the separate Release assemblies for the main matrix and the final routing, failure-recovery and radial checks. A Debug simulator capture records the visible settings panel. Panel captures, logs and exact seek requests

| Input | Result | Inspected positions |
|---|---|---:|
| Named forward SBS, reversed TB, forward mono and opposed SBS | Requested lens and packing | 0 |
| Unnamed forward-lens SBS, TB and mono | Fisheye with the correct packing | 1 each |
| Unnamed equirectangular SBS / TB, and mono 360 panorama | VR180/SBS, VR180/TB, VR360/Mono | 1 each |
| Opening title, then a usable lens pair | Fisheye/SBS | 2 |
| Opening title, credits, then a usable lens pair | Fisheye/SBS | 3 |
| Blank, repetitive grid and ordinary flat image | Flat/Mono with uncertain geometry | 3 each |
| Photographic Middlebury Cones pair held as an ordinary-name movie | Distinct SBS views retained on a flat screen | 3 |
| Two circular disks with unrelated horizontal content | Generic name and FISHEYE alone retained flat source view. FISHEYE360 selected SBS opposed storage | 3 / 3 / 1 |
| Canonical half-longitude projection plus SBS metadata, MP4 and Matroska | VR180/SBS | 1 each |
| Blank video with exactly two frames | Flat/Mono | 2 distinct positions, 0 and 0.033333 s |
| Five-frame variable-rate video with a four-second gap | Flat/Mono | 3 different requests resolved to 4.000 s, 1 thumbnail inspected |
| Partial FISHEYE name with canonical SBS metadata | Fisheye/SBS | 1 |
| Complete FLAT_MONO name with conflicting canonical metadata | Flat/Mono | 0 |
| Unsupported projection box with SBS metadata | Flat/SBS, marked unsupported | 1 |
| VR180 filename with stereo metadata supplying packing | VR180/SBS | 1 |

The three-sample example sampled 1.233333, 6.666667 and 5.966667 seconds in a seven-second clip. Across the main 16 cases, thumbnail decode wall time was 9.2–57.4 ms per requested point (median 17.4 ms). Classification wall time was 0.015–5.39 ms (median 0.27 ms). The photographic case uses a real rectilinear stereo capture. Its static pair does not establish fisheye calibration or accuracy across natural VR videos. [Middlebury Cones](https://vision.middlebury.edu/stereo/data/scenes2003/)

Thirteen render captures checked central pixel colors in both eyes for front, left/right/up/down at 60°, an outside-field ray at 120°, a wider 240° FOV, swapped forward eyes, front/rear/side of the opposed panorama, bottom-first TB and mono. The archive includes lossless central regions and the exact capture commands. In four additional runs, a manual selection of the already-displayed Flat mode, a seek, a new open and a close each occurred after the private decoder started and before it finished. All four cancelled results stayed out of the displayed state. The existing generation, subtitle rejection/recovery and capture confinement regression also passed.

## Withheld footage, eye order and probe failures

| Source under an ordinary filename | Observed geometry | Requests |
|---|---|---:|
| oneVR, a published dual-camera VR180 capture at 8192 × 4096, original HEVC stream with its two MP4 metadata boxes disabled | Flat/Mono, uncertain | 3 |
| Poly Haven Kloppenheim 06 sunset panorama, 4096 × 2048 photograph encoded as a two-second held movie | VR360/Mono | 1 |
| Rectilinear square and 2:1 crops from the same photograph, with flat bright sky and floor bands | Both remained Flat/Mono | 3 each |

The camera result is a missed VR180/SBS detection. The 4K panorama result covers a held photograph. Neither establishes general accuracy on natural moving VR footage. The retained logs include dimensions, sample times, thumbnail evidence and file hashes. The original material is available from the creators. [oneVR sample description](https://github.com/felixtsao/oneVR/tree/main/vr180) · [Kloppenheim 06](https://polyhaven.com/a/kloppenheim_06)

A reversed SBS source has a yellow marker stored first and a red marker stored second. An explicit RL filename selected the second image for the left eye without probing. Matroska StereoMode 11 selected the same routing after one image inspection. In the neutral copy, one image established fisheye/SBS. The player preserved the stored order, marked the eye order unknown beside the settings panel’s swap control, and showed yellow to the left eye. Manually swapping routed red to the left eye and cleared the uncertainty. Both eye-center pixels were checked after every transition. Disparity sign alone does not determine eye order for an arbitrary stereo pair.

A one-millisecond diagnostic deadline triggered a private seek timeout. A second test redirected the private decoder’s file open to damaged data after the main decoder had submitted the first scene frame, producing a genuine libmpv END_FILE. In both tests the player marked detection unavailable and presented 30 further frames over one second. Audio advanced 0.999 s after timeout and 1.003 s after END_FILE. The production per-point deadline is eight seconds. Two paused seeks produced texture write serials 3 and 5. The estimator reported the same source identities. During two additional in-flight probes, a manual projection selection and a seek each cancelled optional analysis and retained verified SBS metadata from a partial Matroska header. The raw records and exact counter values are included in the measurements.

Lens filename checks covered an adjacent angle, explicit FOV and degree notation, a zero-padded take number and an unrelated scene number. Six additional binocular captures sampled the known 30°, 60° and 85° colored rings of an equidistant target at both 180° and 240° FOV.

## Cost during Main 10 playback

Six opens alternated between fully named and neutral-name copies of the identical 5760 × 2880, 60 fps HEVC test movie. Each path was fresh. The neutral paths used normal unseeded randomness. CPU is whole-process user plus kernel time divided by elapsed time in the first three seconds after the initial scene submission, in equivalent fully busy CPU cores. It includes normal video playback. Probe wall time includes opening, exact seeking, thumbnail decoding, classification and decoder teardown.

| Trial | Image points | First submission | Probe wall time | CPU cores | New movie frames in 1 s |
|---|---:|---:|---:|---:|---:|
| Named 1 | 0 | 623 ms | — | 0.43 | 60 |
| Unnamed 1 | 3 | 729 ms | 3,392 ms | 1.74 | 60 |
| Named 2 | 0 | 556 ms | — | 0.30 | 60 |
| Unnamed 2 | 3 | 1,104 ms | 2,093 ms | 1.37 | 60 |
| Named 3 | 0 | 556 ms | — | 0.26 | 60 |
| Unnamed 3 | 3 | 570 ms | 2,793 ms | 2.02 | 60 |

The neutral 5.7K60 synthetic stress clip retained Flat/SBS in all three opens. It supplied packing evidence and insufficient spherical projection evidence. The nine software thumbnail requests took 283–1,272 ms each. All six one-second windows advanced the audio clock by 0.995–1.004 s and the movie clock by 1.000–1.017 s. Each run recorded at most one cumulative renderer drop and zero decoder drops by the end of its window. One unnamed open used the same-position startup retry before image inspection began.

A separate pair used fresh processes and a VR180/SBS named baseline. The unnamed run spent 3.409 s on its three requests and averaged 2.14 whole-process CPU cores during that interval. The named baseline averaged 0.43 over an interval of the same length starting at first submission. The approximately 250 ms journal samples spanning the probe all advanced in displayed frames and audio. The unnamed run advanced by at least 13 new movie frames between successive audio-bearing samples, the named run by at least 15. This check measures continuity at journal resolution. It does not measure headset compositor timing or physical audio output.

## Reproduction

Use the [player build instructions](../README.md) to publish Release. The test harness uses Python, NumPy, OpenCV, psutil and FFmpeg for fixture generation and process observation. The published player requires none of those test tools. The source photograph can be generated using the [stereo evidence instructions](../../comfort/README.md).

```powershell
$exe = Resolve-Path ./player/artifacts/player/ParallaxPlayer.exe
$ff = python -c 'import imageio_ffmpeg; print(imageio_ffmpeg.get_ffmpeg_exe())'
$photos = Join-Path $env:TEMP 'parallax-simulator-evidence/room.mp4'
$cases = Join-Path $env:TEMP 'parallax-format-cases'
$geometry = Join-Path $env:TEMP 'parallax-format-geometry'
$active = Join-Path $env:TEMP 'ParallaxPlayer-stereo-extra/Active_5.7K60_180_SBS.mp4'
python -B player/test/formats.py --exe $exe --ffmpeg $ff --out $cases --photographic $photos
python -B player/test/formats_geometry.py --exe $exe --ffmpeg $ff --media "$cases/media" --out $geometry --production $active
```


To repeat the camera, panorama, eye-order, timeout and radial checks, download the two original files and run the following command with their paths. The harness only modifies copies under its output directory. [8K camera MP4](https://felixtsao.com/github/oneVR/sample_composite_3D_SBS_LR.mp4) · [4K photographic HDR](https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/4k/kloppenheim_06_4k.hdr)

```powershell
$disparity = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final/FiniteFar_180_SBS.mp4'
python -B player/test/formats_holdout.py --exe $exe --ffmpeg $ff --out "$env:TEMP/parallax-format-holdouts" --media "$cases/media" --camera $camera --panorama $panorama --disparity $disparity --production $active
```
