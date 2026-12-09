# 시야 중앙 시차 보정 · 0.2.13

스테레오 VR180에서는 머리의 정면 방향을 영상 기준 좌표로 변환한 뒤, 좌우 대응점의 중간 위치가 그 방향 가까이에 있는 영역에서 시차를 추정한다. 반대쪽 눈에서도 대응이 확인돼야 한다. 멀리 있는 배경보다 시차가 큰 대상에 보정을 적용하고, 중심에서 멀어질수록 영향이 줄어든다. 재정렬, 눈 순서와 SBS/TB 패킹은 기존 렌더러의 좌표 규약을 따른다. 원본/보정 비교는 Y 버튼 또는 설정 토글을 사용한다.

머리 방향은 화면 중앙을 가리킨다. 눈만 옆으로 움직였을 때의 응시점, 헤드셋의 광학 초점 거리, 카메라의 실제 촬영 거리는 이 방법으로 측정하지 않는다. 영상에서 조절하는 값은 양안 시차다. [고정 초점 디스플레이에서 폭주와 조절에 관한 연구](https://pmc.ncbi.nlm.nih.gov/articles/PMC2879326/)

## 합성 영상 결과

한쪽 눈 480×240의 영상에 배경 시차 8px, 피사체 시차 20px를 넣었다. 아래 값은 D3D11 보정 맵을 직접 읽어 한쪽 눈 가로 720px 기준으로 환산한 **양안 이동량**이다.

| 가까운 피사체 | 왼쪽 45°를 봄 | 정면을 봄 | 오른쪽 45°를 봄 |
|---|---:|---:|---:|
| 왼쪽 45° | 11.01px | 0px | 0px |
| 오른쪽 45° | 0px | 0px | 11.01px |

두 영상 모두 VR180 반구 밖을 향한 입력에서는 전체 보정 맵이 0이었다. 플레이어에서도 왼쪽 피사체 영상을 일시정지한 채 시뮬레이터 머리 방향을 정면 → 왼쪽 → 정면 → 오른쪽 → 왼쪽으로 바꿨다. 첫 왼쪽 구간은 최대 5.59px, 정면 복귀와 오른쪽은 안정 후 0px, 다시 왼쪽에서는 10.33px였다. 합성 영상의 GPU 출력 결과이며 실제 Quest 착용 시의 편안함은 미측정이다.

```powershell
cmake -S ParallaxPlayer/comfort -B player/obj/comfort-native -A x64 -DBUILD_SHARED_LIBS=ON
cmake --build player/obj/comfort-native --config Release --target comfort_gpu_replay
python comfort/test_head_focus.py player/obj/comfort-native/Release/comfort_gpu_replay.exe
```

시험 스크립트는 Python과 NumPy를 사용한다.
