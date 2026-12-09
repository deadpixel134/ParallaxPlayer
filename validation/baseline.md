# PCVR 검증 기준선

## 검증 환경

| 항목 | 2026-12-08 로컬 호스트 |
|---|---|
| OS | Windows 10 Pro 10.0.19045, 빌드 19045.7846 |
| GPU | NVIDIA GeForce RTX 5070 Ti, 전용 VRAM 16,303MiB, NVIDIA 621.40 / Windows 32.0.16.2140 |
| 활성 OpenXR | `C:\Program Files\Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json` |
| 등록된 다른 OpenXR | `C:\Program Files\Oculus\Support\oculus-runtime\oculus_openxr_64.json` 및 `C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json` |
| HMD 및 착용 | 연결이 확인된 HMD나 착용자가 없었다. HMD 모델·펌웨어·실측 주사율·출력 및 스트리밍 해상도·초점 캘리브레이션과 착용 평가는 미검증이다. |
| 설치 검증 | 초기 기준선 이후 같은 PC에서 일반 Windows 설치 후보의 설치, 바로 가기 실행, 여섯 포맷 재생, 제거와 재설치를 시험했다. 새 Windows 가상 머신의 첫 실행은 미검증이다. [설치본 기록](evidence/installer-candidate.json) |

Virtual Desktop 행에서는 스트리머에서 VDXR을 선택한 뒤 연결하고 OpenXR 로더 로그와 아래 레지스트리 값을 기록한다. Air Link 행에서는 Virtual Desktop 세션을 종료하고 Meta Quest Link에서 Oculus OpenXR을 활성화한 뒤 Air Link로 연결한다. 새 플레이어 프로세스에서 런타임 이름을 함께 확인한다. SteamVR을 경유하는 경우 별도 행을 사용한다. 이번 실행에서 활성 런타임은 변경하지 않았다.

```powershell
Get-ItemProperty 'HKLM:\SOFTWARE\Khronos\OpenXR\1' | Select-Object ActiveRuntime
Get-ItemProperty 'HKLM:\SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes'
```

## v2 재현

공유 경로는 `%TEMP%\ParallaxPlayer-acceptance-v2-final`이다. 명령을 다시 실행할 때는 새 출력 디렉터리 이름을 사용한다. 기본 생성에는 5.2GB의 최종 파일과 작업 여유 공간이 필요하다. Python 3.12.9 x64와 [해시 잠금 파일](requirements-v2.txt)을 사용한다. 생성기는 패키지 안의 FFmpeg 7.1 실행 파일 SHA-256 `2ce797a0f88d7f067180338fb227f7b1928ea727bd9a4d7a1d022f7c52af71a3`을 확인한다. 기준 호스트 CPython 실행 파일 SHA-256은 `805fd29612c221ebea570d372ec5ed46093c25a1033f1765de9b2f8103868886`, NVENC DLL SHA-256은 `7a7dca9d2ca6eca03fe6893bc00cc19f53bb30f13f4e97c8571119559fcf44be`였다. HEVC 인코딩은 위 GPU/드라이버의 NVENC를 사용한다. 하드웨어, 드라이버 또는 Python 빌드가 달라지면 출력 해시가 달라질 수 있으므로 해당 환경과 자체 해시로 재검증한다.

```powershell
$venv = Join-Path $env:TEMP 'ParallaxPlayer-v2-python'
python -m venv $venv
$py = Join-Path $venv 'Scripts\python.exe'
& $py -m pip install --require-hashes --only-binary=:all: -r validation/requirements-v2.txt
$root = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-repro'
& $py validation/make_clip_v2.py $root
& $py validation/verify_clip_v2.py $root
Get-Content "$root\SHA256SUMS"
```

CPU 기반의 보정/투영 시험에는 `--semantic-only`를, 짧은 HEVC 연동 시험에는 `--epochs 2`를 사용할 수 있다. 출시 타이밍과 안정성 시험에는 기본값 150을 사용한다. 해시 잠금 파일을 적용해 재설치한 뒤 별도 폴더에서 기본 세트를 다시 생성했고 14개 해시 모두가 같은 호스트에서 재현됐다.

### 입력 매핑

| 파일 | 시나리오 |
|---|---|
| `FiniteFar_180_SBS.mp4` | 유한 원경, 고텍스처/저텍스처 전경, 가림막, 장면 전환. 영문 440Hz·한국어 880Hz AAC 트랙 및 영문·한국어 내장 자막. 같은 어간의 외부 SRT 두 개. |
| `InfinityVeto_180_SBS.mp4` | 0px 무한 원경에서 전역 수렴 조정 거부 시험. |
| `Front_2D.mp4`, `Front_180_TB.mp4`, `Reversed_180_SBS.mp4`, `Compass_360_MONO.mp4` | 평면, 위/아래 스테레오, 반대로 패킹한 SBS, 360 모노. 360의 F는 정면, N/S는 양 극, 두 R은 후면 이음부 양쪽이다. |
| `Retry_180_SBS.mp4` | 정상 MP4 앞 40바이트. 작업 복사본에서 재시도 및 덮어쓰기 후 복구 시험을 한다. |
| `Load_5.7K60_180_SBS.mp4` | 네이티브 2880×2880 눈 래스터의 움직이는 테스트 패턴과 세부 잡음을 양쪽에 동일하게 넣은 합성 부하. 실제 HEVC Main 10/60fps이며 4초 GOP 시퀀스 150개와 연속 440Hz 클릭 트랙으로 600초를 구성한다. |
| `LoadSeed_5.7K60_180_SBS.mp4` | 부하 파일의 240프레임 인코딩 원본. |

합성 보정 영상은 한 눈 720×720의 180° 등각 영상이다. 프레임 ID, 플래시, 검은 기준, L/R은 눈별 경도 −25°~+25°, 위도 +18°~+27° 사이의 패널에 있다. 머리를 수평으로 놓고 정면을 향한 실제 HMD에서 읽을 수 있는지는 출시 단계에서 확인한다. 흰 플래시는 매초 프레임 0–2, 인접 비교 패치는 전 구간 검정이다. `fixture.json`은 패널 원점과 비트 위치를 제공한다. 비트는 왼쪽부터 LSB이며 128을 초과하면 1이다. 부하 파일의 패널은 4배 크기다. 4초마다 로컬 ID가 0으로 돌아간다. 연속 MP4 PTS에서 `global_id = round(PTS_seconds × 60)`을 얻고, 영상 패널 ID가 `global_id mod 240`인지 대조한다. 10분 시험에서는 파일 내부의 epoch 경계에서 탐색이 발생하지 않는다. 60분 반복은 반복 번호도 기록한다.

각 `*.truth.csv`의 정수 좌표는 인코딩된 눈별 픽셀이다. 박스는 왼쪽·위 포함, 오른쪽·아래 제외이며 시작점은 좌상단이다. 원경 ROI는 가림막과 계측 패널 밖의 독립 영역이다. 목표 박스는 가림 전 영역을 담는다. 눈별 가시 면적은 앞 레이어와 겹치는 부분을 빼고 계산한다. 전경과 가림막은 합성 정류 영상에서 평행 카메라에 대응하는 순서로 투영한다. 각 눈에서 물체가 서로 다른 위치를 가리며, 더 가까운 가림막의 횡시차는 +36px로 목표보다 크다. 계측 패널과 F 표식은 정렬된 화면 오버레이이므로 기하 측정에서 마스킹한다. 프레임 66–119에 가림막, 150에 텍스처와 목표 깊이 컷, 300–479에 윤곽과 시차가 유지된 균일색 전경이 있다. 절대 각도와 방향은 시차가 적용된 인코딩 래스터에서 계산한다.

## v2 실행 증거

- [미디어, truth CSV, 외부 SRT 및 fixture JSON의 SHA-256](evidence/v2.sha256)
- [독립 PyAV 디코드 및 픽셀 검증](evidence/v2-decoded.json). 보정 영상 각각 480프레임과 모든 양쪽 ID/플래시/검은 패치를 확인했다. 영상마다 원경 47개, 고텍스처 전경 31개, 가림막 6개, 저텍스처 전경 16개를 표본 검사했다. 고정된 화면 위치에서 좌·우 두 방향 후보를 비교한 결과 횡시차 부호와 px 값이 truth와 일치했다. 컷에서 유한 원경 영상의 목표 시차는 16→21px, 무한 원경 영상은 25→35px로 바뀌었다. 같은 −9px 시차 이동으로 무한 원경은 −9px, 유한 원경은 +2px(0.5°)가 됐다. 유한 원경 영상의 고텍스처 목표 p95는 5.25°→3.00°였다. 이 실험은 보정 알고리즘 구현 결과가 아니라 기준 입력과 참조 이동 검증이다.
- 두 트랙에서 초마다 검출한 입력 클릭의 최대 오차는 플래시 PTS 대비 0.125ms였다. 컨테이너의 언어와 트랙 이름도 확인했다. [독립 PyAV 디코드 및 픽셀 검증](evidence/v2-decoded.json)
- 부하 스트림은 HEVC Main 10, `yuv420p10le`, 5760×2880, 60fps, 영상 평균 68,519,312 bit/s다. 36,000개 PTS는 연속이다. DTS와 PTS가 다른 패킷 36,000개, 패킷 순서에서 PTS가 역전된 경우 18,000개를 관측했다. GOP와 epoch 경계를 포함해 소프트웨어 탐색 10개 목표 프레임을 확인했으며 그 중 4개가 B 프레임이었다. [독립 PyAV 디코드 및 픽셀 검증](evidence/v2-decoded.json)
- FFmpeg D3D11VA에서 P010으로 60프레임을 읽어 왔다. 별도 전체 실행에서 36,000프레임을 디코드하고 오류 0건을 기록했다. 플레이어 출력, 스트리머 프레임 통계, 헤드셋 광학·착용, 설치 검증은 각각 미측정이다. P010 샘플 로그 · 전체 디코드 로그

```powershell
$ff = & $py -c "import imageio_ffmpeg; print(imageio_ffmpeg.get_ffmpeg_exe())"
$load = Join-Path $root 'Load_5.7K60_180_SBS.mp4'
& $ff -hide_banner -loglevel verbose -nostats -xerror -hwaccel d3d11va -hwaccel_output_format d3d11 -i $load -map 0:v -vf 'hwdownload,format=p010le' -frames:v 60 -f null NUL
& $ff -hide_banner -loglevel verbose -nostats -xerror -hwaccel d3d11va -hwaccel_output_format d3d11 -i $load -map 0:v -f null NUL
```

## 보정 부하와 출력 회귀용 추가 입력

고해상도 활성 보정에는 `supplement.py`가 생성하는 `Active_5.7K60_180_SBS.mp4`를 쓴다. 동일한 유한 원경/전경 영상을 5760×2880 HEVC Main 10/60fps로 변환한 8초 클립이다. 영상 평균은 30.35Mb/s다. 디코드한 480프레임 중 24프레임마다 눈 식별자·원경 시차를 확인했고, 고텍스처 구간에서는 목표 시차도 확인했다. 활성 보정의 성능은 플레이어에서 추가로 측정한다. 기존 600초 합성 부하는 두 눈의 영상이 같아 디코딩과 페이싱 시험에 쓴다.

같은 스크립트는 200×200 정사각형의 2D 소스, 파일명에 배치 힌트가 없고 컨테이너에 상하 배치 메타데이터가 있는 VR360 MKV, 처음에 정상 재생되다가 중간에 끊어지는 MP4를 생성한다. MKV의 상·하 눈 마커와 STEREO3D 메타데이터를 디코더에서 확인했다. 손상 MP4는 153프레임 뒤 디코드 오류를 냈다. [검증 결과와 SHA-256](evidence/active-stereo.json)

```powershell
& $py validation/supplement.py $root "$env:TEMP/ParallaxPlayer-stereo-extra"
```

## v1 호환성 기록

`make_clip.py`와 `%TEMP%\ParallaxPlayer-acceptance-v1`는 그대로 유지된다. v1은 3840×1920/60fps, H.264 Constrained Baseline, 두 AAC 트랙 및 두 자막 트랙을 담고 있다. 4.2.2에서 D3D11VA/NV12 60프레임, OpenCV 전체 디코드 960프레임, 36개 표본의 시차 부호와 값이 확인됐다. v1의 마지막 구간에는 전경이 없다. 독립 검토

| v1 파일 | SHA-256 |
|---|---|
| `Approach_180_SBS.mp4` | `7eaf6d82f6cb8780c96687a5d841496e7decc4450f2e6a3932298ee1a525aeac` |
| `truth.csv` | `fa8bcc836e7e55c703ace905d5d617b38372c606b66c63a4cf6e8bd3167ed24b` |
| `Approach_180_SBS.eng.srt` | `2021920306f5485dc50030a184853f48c6c8bc807a605b5caca59d9473681029` |
| `Approach_180_SBS.kor.srt` | `f127b81f779714f61577f9d156b4315360aff3aadd50d99e540b42e4d1937c5b` |
