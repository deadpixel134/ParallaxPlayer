# Parallax Player for Windows x64

The executable opens the PC operator window and uses the active OpenXR runtime when a headset is ready. The window also works on its own. Both displays use the same movie, clock and queue. The player requests the audio endpoint reported by a connected runtime when its WASAPI device is available and otherwise uses the Windows default output.

## PC controls

Use **파일 열기** (Ctrl+O) to open files and **폴더 열기** to browse a directory. Ctrl+L focuses the path field. The heading names the current folder. Ctrl-click or Shift-click selects multiple entries. Drop selected files on **재생 대기열** or press **대기열에 추가**. Drag a queue entry to change its position. Enter a playlist name to save the current order, or choose a saved name to load it.

Drag the timeline and release to seek. **영상 · 소리** contains projection, eye layout, swap, fisheye field of view, playback speed, tracks and recentering. **미리보기** toggles the monitor image. **창 숨기기** hides the whole PC window. Click its notification-area icon or launch the same shortcut to bring it back. Closing the window ends the playback session.

## Build and launch

Run these PowerShell commands from the repository root with the .NET 10 SDK, CMake, Visual Studio x64 C++ build tools and the Windows SDK x64 fxc compiler installed. The build downloads the pinned libmpv archive and extractor, verifies both SHA-256 hashes, restores the NuGet lock file and compiles the eye shader. The self-contained output includes the .NET runtime.

```powershell
& ./player/build.ps1 -SelfContained
$exe = Resolve-Path ./player/artifacts/player/ParallaxPlayer.exe
$movie = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v1/Approach_180_SBS.mp4'
& $exe --file $movie
& $exe --simulator --file $movie
& $exe --xr-only --seconds 2 --log "$env:TEMP/parallax-xr.jsonl"
```

`--xr-only` exits with code 2 if an OpenXR session cannot be created. Use `--log PATH` to record the display selection and playback events. Explicit `--simulator` opens the headset-panel simulator. Add `--companion` to exercise the PC controls with that backend.

The right controller’s primary button toggles playback, the secondary button shows or hides the panel, and the right stick seeks five seconds left or right. The left primary button recenters yaw and the seated origin. The panel supports directory and drive navigation inside the headset, absolute seeking, track selection, retry and close. In the desktop simulator, Space toggles playback, Tab opens the panel, the arrow keys seek and R recenters.

## Engine and panel integration

The Windows path uses StereoKit 0.3.11, Vortice.Direct3D11 3.8.3 and libmpv v0.42.0-269-gafd386480. libmpv decodes on the GPU when the codec and driver allow it, then writes to a D3D11 render target on StereoKit’s device. The engine preserves the two renderers’ D3D11 pipeline state. The eye shader samples the appropriate half using the OpenXR view index. For spherical media, it maps longitude and latitude in the recording’s coordinate system. VR180 returns black behind the camera. Flat media stays at a finite world-space distance and uses its per-eye aspect ratio. Text captions use one world-space quad for both eyes. Embedded text and external SRT tracks are supported. Bitmap subtitles and authored ASS positioning are outside this text overlay.

`PlayerSession.Execute(string command, string? argument = null)` and `PlayerSession.State` are the panel API. Call them from the StereoKit app thread. Decode, seeks, file access and track queries run independently on the media control thread. State exposes the playback status and error, file path, duration and current clock in seconds, track IDs and labels, selection, caption, projection, eye arrangement, order, panel visibility and recenter pose.

| Command | Argument |
| --- | --- |
| `open` | Absolute or relative local filepath |
| `restart-vr` | Restart the XR-less fallback with the current file and saved position. F5 triggers the same action after connecting the headset in Virtual Desktop or Quest Link / Air Link. |
| `close`, `retry`, `play`, `pause`, `toggle`, `recenter` | None |
| `seek`, `skip` | Absolute seconds or signed relative seconds in invariant decimal format |
| `audio`, `subtitle` | Track ID from `State.Media.Tracks`. Subtitle ID `no` disables captions |
| `caption-distance` | Caption plane distance in metres, 0.5 to 3.0. Default 0.75 |
| `projection` | `Flat`, `VR180`, `VR360`, `Fisheye` or `Fisheye360` |
| `fov` | Full circular-lens field of view in degrees, 90–240. Default 180 |
| `layout` | `Mono`, `SBS`, `TB` |
| `swap`, `panel`, `comfort` | `on`, `off`, or omit to toggle |

Each open first reads filename tokens for projection, packing and eye order independently. A name specifying the projection and packing skips image inspection. For an incomplete name, an independent audio-free decoder inspects one randomly requested video frame. Reliable metadata takes precedence over the image. If the geometry is still uncertain, the decoder can try two more distinct positions. Playback continues during inspection and after a probe error. When the eye order is unknown, the player preserves the stored order and marks it in the video format panel beside the eye-swap control. Selecting a projection, layout or eye order locks the displayed geometry until the next open. Seeking during detection keeps the independent decoder running. Videos open at the beginning, including files with legacy position bookmarks.

| Input | Handling |
| --- | --- |
| Flat, equirectangular VR180 or VR360 | Automatic filename tokens include VR180, VR360, 180x180 and 360x180. Canonical MP4/Matroska equirectangular projection metadata or consistent polar and seam image evidence can also select the projection. |
| Stereo packing | Recognizes 3DH/SBS/LR, 3DV/TB/OU and reversed RL/BT/UO. Tagged side-by-side and top/bottom streams use the decoder's stereo metadata. |
| Raw lens and mesh projections | FISHEYE, FISHEYE190, MKX and RF52 indicate a circular raw lens. Use Fisheye for one forward lens or two forward-facing stereo lenses. Use Fisheye360 for a pair of opposed lenses mapped to a single panoramic view. EAC, cubemaps, arbitrary meshes and off-center camera calibrations require conversion. [Lens geometry and measured detection behavior](test/FORMAT-RESULTS.md) |
| SubRip/SRT, mov_text, WebVTT and ASS/SSA | Selected captions render as readable text in both eyes. ASS tracks are labelled plain text. Authored placement, karaoke and bitmap glyphs are unsupported. |
| PGS, VobSub, DVB and other recognized bitmap subtitle codecs | Tracks are labelled unsupported. Selecting one leaves the playing file active and returns a track-specific error. |

`Track.External` comes from the decoder. `Track.Supported` and `Track.Codec` expose track support to the panel. The caption plane maintains its angular text size as the user changes its distance. Its default of 0.75 m places it nearer than the previous 1.45 m setting. Content can still place an object in front of the caption. Actual depth comfort needs headset evaluation.

## Comfort integration

The built-in D3D11 estimator starts enabled for stereo VR180 SBS and TB. The VR and desktop toggles share a profile preference that persists across files and restarts. Other projections and mono use the original image. The normal build publishes `parallax_comfort.dll` next to the executable. Missing or incompatible native support leaves playback in original mode. Stereo correction uses image correspondence in the current source frame and applies a local horizontal shift before eye packing. Panel integrations can read `State.ComfortCapable`, `State.ComfortEnabled` and `State.ComfortStatus`. [Implementation and measurements](../comfort/README.md)

The optional diagnostic argument `--comfort-plugin PATH` selects a managed assembly containing one public parameterless implementation of `IComfortEstimator`. The independent `test/observer` adapter checks both buffers and prints their pixel hashes.

For the explicit managed adapter, the engine renders separate left and right central tangent views, each 160 × 96 with a 60-degree vertical FOV. Nonblocking D3D11 staging reads produce top-down gray8 buffers, explicit byte row strides and a sample timestamp in media seconds. The eye order already includes the viewer's swap setting. The pipeline samples at up to 10 Hz, runs the estimator on one background thread and replaces queued work with the newest pair. An adapter returns horizontal sampling offsets in **full per-eye equirectangular UV**, confidence and the estimate's additional age in seconds. Positive U samples toward image right. Each eye is bounded to ±0.02. Estimates below 0.5 confidence or at least 0.5 seconds old give zero displacement. The remaining 200 ms of the age window attenuates the offset. Open, seek, layout changes, toggles and playback restarts invalidate previous estimates. Disabling comfort immediately samples the source UV.

## Diagnostics

`--script PATH` reads UTF-8 lines of the form `elapsed_seconds command argument`. Time starts after the engine is initialized. Commands use the same entry point as the panel. A script also accepts `state`, `quit`, `dump name [yaw pitch]` and `unwrap name`. The additional `pair name` command captures unwrapped original and current output from one physical source texture and records the source frame and mode. Captures write left and right PPMs under `--dump-dir DIR`. `dump` uses the projection shader and a 90-degree square camera. `unwrap` places the per-eye texture on the flat screen. For square-eye test assets this fills the capture. Captures are synchronous diagnostic operations and should run separately from performance measurements.

`--log PATH` records JSONL with monotonic timestamps. If the path exists, the app creates the next available numbered sibling (such as `run.1.jsonl`) and prints the chosen path. `first-step-complete` is measured from the open command to the next app callback after the frame was drawn. `seek-step-complete` records the same boundary for a seek. Both include the media clock as observed by the control thread. The initial frame stays paused until its first scene submission completes, then playback starts if requested. `sample` includes libmpv new frame and redraw counters, reported decoder and renderer drops, audio clock, selected tracks and decoder. `VideoPts` is nullable because this libmpv build does not publish a dedicated video PTS property. The fixture marker provides independent frame identity.

`--fixture-markers` reads the v2 fixture's burned-in local frame number from a narrow scanline of the decoded D3D11 output attached to the scene. The copy uses a staging ring and a nonblocking map. Each record contains the render observation time, local ID, flash and black levels, nearby player and audio clocks, plus the skipped-readback count. The audio clock and selected WASAPI backend show the playback route. A separate `--audio-dump` run measures the selected track’s decoded PCM spectrum. These observations cover the source and app boundaries. Lens output, headset audio and compositor reprojection need separate instruments.

```powershell
$p = Resolve-Path ./ParallaxPlayer/player
python "$p/test/smoke.py" --player $exe --output "$p/artifacts/smoke-01"
python "$p/test/benchmark.py" --player $exe --output "$p/artifacts/benchmark-01/results.json"
$load = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final/Load_5.7K60_180_SBS.mp4'
& $exe --simulator --fixture-markers --file $load --seconds 605 --profile "$p/artifacts/load-01/profile" --log "$p/artifacts/load-01/log.jsonl"
python "$p/test/benchmark.py" --coverage "$p/artifacts/load-01/log.jsonl" --output "$p/artifacts/load-01/coverage.json"
```

The smoke harness uses the shared v1 and v2 fixture directories, Python, OpenCV and NumPy. It creates a new output directory for each run and changes only disposable copies for recovery tests. `--loop` repeats the file for soak runs. First-frame repetitions use fresh processes, distinct profiles and ordinary OS caching.

`--audio-dump FILE.wav` routes the selected decoded audio into a fresh PCM WAV for spectral verification. The same fixture is separately played through WASAPI. Shared decoder texture sampling uses one mip level. High-resolution flat views may shimmer under large minification. The renderer currently presents the audio-clock-selected frame on the next scene update. Stream encoder, compositor and headset audio delay remain unmeasured.

The GPU integration follows the pinned libmpv D3D11 render contract. The OpenXR runtime supplies the per-eye view and pose through StereoKit. [libmpv D3D11 API](https://github.com/mpv-player/mpv/blob/afd386480c/include/mpv/render_d3d11.h) · [StereoKit](https://github.com/StereoKit/StereoKit/tree/v0.3.11) · [mpv Windows binary build](https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261208)

## Recent files and playback rate

A file enters the local recent list after its first decoded frame. The library retains up to 100 entries and favorite folders in the selected Windows profile. Removing a recent entry preserves its video and resume position. Playback rate applies to the current session across file changes and starts at 1× on a fresh launch. [Simulator rate and failed-open evidence](../validation/evidence/library-playback.json)
