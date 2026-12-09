# Stereo correction

The player enables automatic whole-eye convergence for stereoscopic VR180 by default. Press Y or use the video settings switch to compare against the original at the same playback position. The setting persists when opening other files.

## Player rendering

The D3D11 backend measures horizontal disparity in a region centered on the headset's forward ray. Textured features vote only when forward and reverse eye matches agree. The dominant group of signed disparities determines one convergence angle for the frame. The renderer applies half of that angle in opposite directions to the two complete eye panoramas, before SBS/TB packing or eye swapping. All longitudes in each eye receive the same offset. Source pixels outside the recorded hemisphere render black.

Measurements are asynchronous and independent of the display refresh. The binocular adjustment is capped at six degrees and approaches the newest target over time. A cut, a seek or a new source clears the previous estimate. Insufficient matches return the alignment to neutral. The settings panel displays the signed binocular angle actually submitted. Earlier local-warp benchmarks describe the previous rendering path.

## Portable CPU C ABI

The C++17 CPU reference exposes a global shift through [comfort.h](comfort.h). It can build as a static library without Windows or D3D. A Windows shared build includes both the portable exports and the player's GPU backend.

1. Create one context per stream. Supply synchronized rectified gray8 eye images, independent positive byte strides and the monotonic capture time of each source identity. Use one producer for analysis and one consumer for presentation.
2. Call `pc_update` for uncalibrated inputs. This measures a target and leaves the shift at zero. For a controlled reconstruction with a verified infinity disparity and known farthest background in the peripheral regions, use `pc_update_rectified`. The guard subtracts a thumbnail pixel and twice the supplied per-eye calibration uncertainty from its binocular margin. The global method can move unobserved zero-disparity content beyond infinity.
3. Call `pc_sample_frame` with the displayed capture identity on each display tick. Four recent estimates are published through a single-producer/single-consumer triple buffer. The consumer can recover an earlier displayed identity when analysis leads the display. Keeping the identity fixed during a pause preserves its measured geometry. A mismatched, missed or obsolete frame returns original immediately. Isolated misses preserve controller history for the next verified result. Repeated gaps can therefore alternate between shifted and original images.
4. Apply the returned offsets in one eye's source UV before packing. On seek or a source/geometry/toggle generation change, call `pc_reset` on the consumer and tag new submissions with its return value. An OFF sample returns exact zero. Stop both threads before `pc_destroy`.

The CPU matcher uses 35 central patches and up to 20 peripheral patches. Its controller requests up to 85% of target disparity, with a confidence-dependent gain, 55 ms time constant, 0.24 eye-width/s slew and a 6% binocular cap. The original portable implementation's counter failure remains recorded in [the CPU v2 evidence](results/v2-summary.json).

## Build and reproduce

Use a Windows x64 machine with the .NET 10 SDK, CMake, Visual Studio C++ tools and a Windows SDK containing x64 fxc. The normal player build compiles the compute and eye shaders and copies the native library to the build and publish directories. The self-contained player needs neither the toolchain nor an estimator argument at runtime.

```powershell
& ./player/build.ps1 -SelfContained
$exe = Resolve-Path ./player/artifacts/player/ParallaxPlayer.exe
$build = Join-Path $env:TEMP 'parallax-comfort-native'
cmake -S ParallaxPlayer/comfort -B $build -A x64 -DBUILD_SHARED_LIBS=ON
cmake --build $build --config Release --parallel 4
ctest --test-dir $build -C Release --output-on-failure
```

For simulator measurements use Python with NumPy, OpenCV and FFmpeg. The commands assume the shared v1/v2 and production-resolution fixtures have already been generated. Each simulator harness needs a fresh output directory. The stable sweep writes up to about 2.5 GB of raw diagnostic PPMs and can revisit a missing ID while paused. Pass `--time-scale 5` for the single continuous 12 fps replay.

```powershell
$ff = python -c 'import imageio_ffmpeg; print(imageio_ffmpeg.get_ffmpeg_exe())'
$v1 = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v1'
$v2 = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final'
$extra = Join-Path $env:TEMP 'ParallaxPlayer-stereo-extra'
$cpu = Join-Path $env:TEMP 'parallax-cpu-evidence'
python -B comfort/benchmark.py "$build/Release/parallax_comfort.dll" $v1 $cpu --ffmpeg $ff
python -B comfort/benchmark_v2.py "$build/Release/parallax_comfort.dll" $v2 $cpu --ffmpeg $ff
$zip = Join-Path $env:TEMP 'cones-ppm-9.zip'
Invoke-WebRequest 'https://vision.middlebury.edu/stereo/data/scenes2003/newdata/cones/cones-ppm-9.zip' -OutFile $zip
(Get-FileHash $zip -Algorithm SHA256).Hash
Expand-Archive $zip "$env:TEMP/parallax-captured-stereo"
python -B comfort/test_player.py --exe $exe --ffmpeg $ff --v2 $v2 --extra $extra --cones "$env:TEMP/parallax-captured-stereo/cones" --out "$env:TEMP/parallax-simulator-evidence"
python -B comfort/test_player_sweep.py --exe $exe --ffmpeg $ff --v2 $v2 --out "$env:TEMP/parallax-stable-evidence"
```

The Cones ZIP SHA-256 is `675c5a99d807201887b5738666e18d1cc1e681002eb997ed051cae4681a884d6`. The test encodes views im2 and im4 as a still SBS video and keeps the original photos out of the repository. [Middlebury 2003 stereo datasets](https://vision.middlebury.edu/stereo/data/scenes2003/)
