# Windows x64 빌드

Windows x64에 PowerShell 7, .NET 10 SDK, CMake 3.26 이상, Visual Studio C++ x64 빌드 도구와 Windows SDK를 설치하세요. 저장소 루트에서 실행합니다.

```powershell
pwsh -NoProfile -File ./player/build.ps1 -SelfContained
& ./player/artifacts/player/ParallaxPlayer.exe
```

설치 파일을 만들 때는 MSVC 도구 집합 14.51.36231이 필요합니다. 아래 명령은 보정 모듈 테스트도 실행합니다. 결과는 packaging/artifacts에 EXE와 SHA-256 파일로 저장됩니다.

```powershell
pwsh -NoProfile -File ./packaging/build-installer.ps1 -Version 0.2.16
Get-FileHash ./packaging/artifacts/ParallaxPlayer-0.2.16-win-x64-setup.exe -Algorithm SHA256
```

설치 중 GitHub에서 x64 libmpv를, NuGet에서 압축 해제 도구를 받습니다. 설치 프로그램이 두 아카이브와 추출한 DLL의 SHA-256을 확인합니다. [다운로드 스크립트](install-media-engine.ps1)
