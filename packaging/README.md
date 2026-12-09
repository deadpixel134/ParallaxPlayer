# Windows x64 빌드

Windows x64에 PowerShell 7, .NET 10 SDK, CMake 3.26 이상, Visual Studio C++ x64 빌드 도구와 Windows SDK를 설치하세요. 저장소 루트에서 실행합니다.

```powershell
pwsh -NoProfile -File ./player/build.ps1 -SelfContained
& ./player/artifacts/player/ParallaxPlayer.exe
```

설치 파일을 만들 때는 MSVC 도구 집합 14.51.36231이 필요합니다. 아래 명령은 보정 모듈 테스트도 실행합니다. 결과는 packaging/artifacts에 EXE와 SHA-256 파일로 저장됩니다.

```powershell
pwsh -NoProfile -File ./packaging/build-installer.ps1 -Version 0.2.14
Get-FileHash ./packaging/artifacts/ParallaxPlayer-0.2.14-win-x64-setup.exe -Algorithm SHA256
```

공개 저장소에는 설치 파일을 만드는 소스와 스크립트가 포함됩니다. 이 버전의 설치 EXE는 내부 검증용입니다. x64 libmpv에 포함된 종속 라이브러리의 정확한 소스 리비전을 확인하는 작업이 남아 있습니다. [번들 구성과 상류 빌드 기록](notices/THIRD-PARTY.md)

[0.2.14 검증 및 배포 상태](../docs/release-status.md)
