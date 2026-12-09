# PC에 저장한 영상을 Meta Quest에서 보세요

Parallax Player는 Windows PC에 설치하는 VR 영상 플레이어입니다. 일반 영상은 큰 화면으로 보고, VR180·VR360 영상은 고개를 돌려 주변을 둘러볼 수 있습니다.

**[Windows용 설치 파일 다운로드](https://github.com/deadpixel134/ParallaxPlayer/releases/download/v0.2.16/ParallaxPlayer-0.2.16-win-x64-setup.exe)** · [SHA-256과 릴리스 노트](https://github.com/deadpixel134/ParallaxPlayer/releases/tag/v0.2.16)

![헤드셋에서 본 해안 열차 영상과 재생바](player/Assets/Tutorial/play.jpg)

## 첫 영상 재생하기

Windows 64비트 PC, Meta Quest 헤드셋, PC에 저장한 영상 파일을 준비하세요.

1. Windows에서 설치 파일을 실행하세요. 설치 중 인터넷으로 미디어 엔진을 내려받습니다.
2. Quest에서 Air Link 또는 Virtual Desktop으로 PC에 연결한 뒤 PC에서 **Parallax Player**를 실행하세요. [Quest 연결과 문제 해결](docs/connect.md)
3. 헤드셋에 첫 사용 안내가 뜨면 화살표로 넘기세요. 탐색창에서 영상 파일을 가리키고 검지 트리거를 누르면 재생됩니다. [첫 사용 안내 12장](VR-Tutorial-Screens/README.md)

입체 VR180 영상에서는 보고 있는 곳을 기준으로 양쪽 눈에 보이는 장면의 어긋남을 자동으로 조절합니다. 왼손 **Y**를 누르면 보정 전후를 비교할 수 있습니다.

| 기본 조작 | Quest Touch |
| --- | --- |
| 재생·일시정지 | 오른손 A |
| 패널 열기·닫기 | 오른손 B |
| 5초 앞뒤로 이동 | 오른쪽 스틱 좌우 |
| 현재 방향을 정면으로 설정 | 왼손 X |
| 항목 선택 | 가리킨 뒤 검지 트리거 |

## 재생 중에 다음 영상 추가하기

Quest 탐색기에서 파일이나 폴더 왼쪽 체크박스를 선택한 뒤 목록 오른쪽의 **→**를 누르세요. 현재 재생목록 끝에 추가되고, 보던 영상은 계속 재생됩니다. 파일 이름을 누르면 해당 영상을 바로 엽니다. 폴더를 고르면 모든 하위 폴더의 지원 영상도 함께 추가됩니다. PC 창에서는 파일과 폴더를 선택하고 **대기열에 추가**를 누르세요.

## 창 크기 바꾸기

창 모서리를 가리키고 트리거를 누른 채 천천히 끌어 보세요. 테두리가 원하는 크기가 되면 트리거를 놓으세요. 아래 영상은 PC 시뮬레이터에서 연속 녹화했습니다.

![창 모서리를 천천히 끌어 넓히는 시뮬레이터 녹화](docs/window-resize.gif)

[MP4로 보기](docs/window-resize.mp4) · [화면 속 꽃 영상 원본 · MDN / CC0](https://interactive-examples.mdn.mozilla.net/media/cc0-videos/flower.mp4)

## 개발과 검증

[플레이어와 PC 조작](player/README.md) · [보정 모듈](comfort/README.md) · [합성 시험 영상 만들기](validation/baseline.md) · [검증 기준](validation/criteria.md)

프로젝트에서 작성한 코드는 GPL-3.0-or-later로 배포합니다. Pretendard 글꼴과 컨트롤러 모델 등 외부 구성 요소에는 각각의 라이선스가 적용됩니다. [프로젝트 라이선스](LICENSE) · [글꼴·모델 고지문](player/Notices/) · [배포 구성 요소](packaging/notices/THIRD-PARTY.md)
