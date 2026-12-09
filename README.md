# PC에 저장한 영상을 Meta Quest에서 보세요

Parallax Player는 Windows PC에 설치하는 VR 영상 플레이어입니다. 일반 영상은 큰 화면으로 보고, VR180·VR360 영상은 고개를 돌려 주변을 둘러볼 수 있습니다.

**[Windows에서 소스로 빌드하기](packaging/README.md)** · 이번 공개 버전은 소스로 제공합니다. 설치 EXE는 번들 미디어 엔진의 대응 소스 확인을 마친 뒤 배포합니다.

![헤드셋에서 본 해안 열차 영상과 재생바](player/Assets/Tutorial/play.jpg)

## 첫 영상 재생하기

Windows 64비트 PC, Meta Quest 헤드셋, PC에 저장한 영상 파일을 준비하세요.

1. PC에서 위 안내에 따라 플레이어를 빌드하세요. 직접 만든 설치 파일을 사용한다면 Windows에서 실행해 설치하세요.
2. Quest에서 Air Link 또는 Virtual Desktop으로 PC에 연결한 뒤 PC에서 **Parallax Player**를 실행하세요. [Quest 연결과 문제 해결](docs/connect.md)
3. 헤드셋에 첫 사용 안내가 뜨면 화살표로 넘기세요. 탐색창에서 영상 파일을 가리키고 검지 트리거를 누르면 재생됩니다. [첫 사용 안내 11장](VR-Tutorial-Screens/README.md)

입체 VR180 영상에서는 보고 있는 곳을 기준으로 양쪽 눈에 보이는 장면의 어긋남을 자동으로 조절합니다. 왼손 **Y**를 누르면 보정 전후를 비교할 수 있습니다.

| 기본 조작 | Quest Touch |
| --- | --- |
| 재생·일시정지 | 오른손 A |
| 패널 열기·닫기 | 오른손 B |
| 5초 앞뒤로 이동 | 오른쪽 스틱 좌우 |
| 현재 방향을 정면으로 설정 | 왼손 X |
| 항목 선택 | 가리킨 뒤 검지 트리거 |

## 창 크기 바꾸기

창 모서리를 가리키고 잡은 채 끌다가 원하는 크기에서 놓으세요. 아래는 시뮬레이터에서 같은 창을 조절한 장면입니다.

![창 모서리 가리키기, 잡기, 끌기, 놓기의 네 단계](docs/window-resize.gif)

[GIF에 사용한 호수 풍경 영상 받기](docs/evening-sail.mp4)

## 개발과 검증

[플레이어와 PC 조작](player/README.md) · [보정 모듈](comfort/README.md) · [합성 시험 영상 만들기](validation/baseline.md) · [검증 기준](validation/criteria.md)

프로젝트에서 작성한 코드는 GPL-3.0-or-later로 배포합니다. Pretendard 글꼴과 컨트롤러 모델 등 외부 구성 요소에는 각각의 라이선스가 적용됩니다. [프로젝트 라이선스](LICENSE) · [글꼴·모델 고지문](player/Notices/) · [배포 구성 요소](packaging/notices/THIRD-PARTY.md)
