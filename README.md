# PC에 저장한 영상을 Meta Quest에서 보세요

Parallax Player는 Windows PC에 설치하는 VR 영상 플레이어입니다. 일반 영상은 큰 화면으로 보고, VR180·VR360 영상은 고개를 돌려 주변을 둘러볼 수 있습니다.

**[Windows용 설치 파일 다운로드](https://github.com/deadpixel134/ParallaxPlayer/releases/download/v0.2.18/ParallaxPlayer-0.2.18-win-x64-setup.exe)** · [SHA-256과 릴리스 노트](https://github.com/deadpixel134/ParallaxPlayer/releases/tag/v0.2.18)

**[Android 스탠드얼론 APK 다운로드](https://github.com/deadpixel134/ParallaxPlayer/releases/download/v0.2.18-android.5/ParallaxPlayer-standalone.apk)** · [헤드셋에 설치하기](standalone/README.md)

![헤드셋에서 본 해안 열차 영상과 재생바](player/Assets/Tutorial/play.jpg)

## 실행하고 첫 영상 열기

Windows 64비트 PC, Meta Quest 헤드셋, PC에 저장한 영상 파일을 준비하세요.

1. Windows에서 설치 파일을 실행하세요. 설치 중 인터넷으로 미디어 엔진을 내려받습니다.
2. Quest에서 Air Link 또는 Virtual Desktop으로 PC에 연결한 뒤 PC에서 **Parallax Player**를 실행하세요. [Quest 연결과 문제 해결](docs/connect.md)
3. 헤드셋에 첫 사용 안내가 뜨면 화살표로 넘기세요. 탐색창에서 영상 파일을 가리키고 검지 트리거를 누르면 재생됩니다. [첫 사용 안내 12장](VR-Tutorial-Screens/README.md)

![첫 사용 안내를 넘기고 탐색기에서 영상을 골라 재생하는 순서](docs/start-play.gif)

재생과 창 조작 GIF는 Windows 시뮬레이터 화면입니다. 버튼이나 손잡이를 찾을 수 있도록 단계마다 잠시 멈춥니다.

입체 VR180 영상에서는 보고 있는 곳을 기준으로 양쪽 눈에 보이는 장면의 어긋남을 자동으로 조절합니다. 왼손 **Y**를 누르면 보정 전후를 비교할 수 있습니다.

| 기본 조작 | Quest Touch |
| --- | --- |
| 재생·일시정지 | 오른손 A |
| 패널 열기·닫기 | 오른손 B |
| 5초 앞뒤로 이동 | 오른쪽 스틱 좌우 |
| 현재 방향을 정면으로 설정 | 왼손 X |
| 항목 선택 | 가리킨 뒤 검지 트리거 |

## 재생목록 만들고 다시 열기

1. 탐색기에서 파일이나 폴더 **왼쪽 체크박스**를 고르세요. 파일 이름을 누르면 그 영상이 곧바로 열립니다.
2. 파일 목록 오른쪽의 **→**를 누르세요. 선택한 영상이 현재 재생목록 끝에 붙고, 보던 영상은 계속 재생됩니다. 폴더를 고르면 그 아래 폴더의 영상도 함께 들어갑니다.
3. 탐색기 위쪽의 **재생목록**을 눌러 오른쪽 목록을 펼치세요. 목록 아래 **저장 아이콘**을 누르고 이름을 입력한 뒤 **저장**을 선택하세요.
4. 나중에 다시 보려면 왼쪽 **저장한 재생목록**에서 이름을 고르고, 오른쪽 **현재 재생목록**에서 **▶**를 누르세요.

![파일과 폴더 체크, 화살표로 추가, 이름 붙여 저장, 저장한 목록 다시 열기](docs/use-playlist.gif)

재생목록 창을 다시 열려면 재생바의 **폴더 아이콘**을 누르세요. 탐색기만 크게 보이면 오른쪽 위의 **재생목록** 버튼을 누르세요. 버튼 옆 숫자는 목록에 담긴 항목 수입니다. 재생바가 숨겨졌다면 기본 조작에서 오른손 **B**로 다시 표시할 수 있습니다.

### Windows PC에서 한글 이름으로 저장하기

파일이나 폴더를 골라 **대기열에 추가**한 뒤, **저장한 목록**의 이름 칸 옆 **키보드 아이콘**을 누르세요. 마우스로 **ㅂ → ㅏ → ㄷ → ㅏ**를 차례로 누르면 ‘바다’가 됩니다. **입력 완료**를 누른 다음, PC 창에서 **저장 아이콘**을 누르세요. 이름 칸의 화살표를 펼치면 ‘바다’를 확인할 수 있습니다. PC 키보드로 이름을 직접 입력해도 됩니다.

![Windows PC에서 화면 키보드로 ‘바다’를 입력하고, 입력 완료와 저장을 누른 뒤 저장한 목록을 펼치는 모습](docs/windows-playlist-keyboard.gif)

### Android 헤드셋에서 한글 이름으로 저장하기

**현재 재생목록** 아래의 **저장 아이콘**을 누르면 두벌식 한글 자판이 열립니다. 컨트롤러로 **ㅂ → ㅏ → ㄷ → ㅏ**를 차례로 누른 뒤, 이름이 ‘바다’가 되면 자판 위의 **저장**을 누르세요. 왼쪽 **저장한 재생목록**에 ‘바다’가 나타납니다. 숫자는 자판 맨 윗줄에 있고, **영문**을 누르면 영어로 바뀝니다.

아래 GIF는 Android와 Windows 헤드셋이 함께 쓰는 화면을 Windows 시뮬레이터에서 촬영했습니다.

![헤드셋에서 재생목록의 저장 아이콘으로 한글 자판을 열고 ‘바다’를 입력해 저장한 뒤 왼쪽 목록에서 확인하는 모습](docs/android-playlist-keyboard.gif)

## 창 위치 옮기기

창 아래쪽의 짧은 **손잡이**를 가리키세요. 검지 트리거를 누른 채 손을 옮기고, 원하는 곳에서 놓으세요. Windows PC VR과 Android 스탠드얼론에서는 손잡이를 잡은 손의 스틱을 위로 밀면 창이 멀어지고, 아래로 당기면 가까워집니다. 좌우로 밀면 곡률을 바꿀 수 있습니다. 평면 영상, 탐색창, 재생목록, 재생바를 각각 조절할 수 있습니다. 아래 예시에서는 재생바만 오른쪽으로 옮깁니다.

![손잡이를 잡는 위치와 재생바를 오른쪽으로 옮기기 전후의 화면](docs/move-window.gif)

## 창 크기 바꾸기

창 **모서리**를 가리키고 검지 트리거를 누르세요. 바깥으로 끌면 창이 커지고 안쪽으로 끌면 작아집니다. 미리보기 테두리가 원하는 크기가 됐을 때 트리거를 놓으세요.

![왼쪽 위 모서리를 잡고 테두리를 넓힌 뒤 놓아 크기를 적용하는 모습](docs/window-resize.gif)

[연속 녹화 MP4](docs/window-resize.mp4) · [화면 속 꽃 영상 원본 · MDN / CC0](https://interactive-examples.mdn.mozilla.net/media/cc0-videos/flower.mp4)

## Android 스탠드얼론에서 NAS 영상 열기

Android 스탠드얼론 APK에서는 탐색기의 **네트워크** 메뉴로 NAS에 연결할 수 있습니다. 미디어 서버가 제공하는 라이브러리를 보려면 **DLNA 검색**을, 공유 폴더에 계정으로 로그인하려면 **SMB**를 사용하세요. [Android에서 DLNA 서버와 SMB 공유 폴더 열기](docs/android-network.md)

## 개발과 검증

[플레이어와 PC 조작](player/README.md) · [보정 모듈](comfort/README.md) · [합성 시험 영상 만들기](validation/baseline.md) · [검증 기준](validation/criteria.md)

프로젝트에서 작성한 코드는 GPL-3.0-or-later로 배포합니다. Pretendard 글꼴과 컨트롤러 모델 등 외부 구성 요소에는 각각의 라이선스가 적용됩니다. [프로젝트 라이선스](LICENSE) · [글꼴·모델 고지문](player/Notices/) · [배포 구성 요소](packaging/notices/THIRD-PARTY.md)
