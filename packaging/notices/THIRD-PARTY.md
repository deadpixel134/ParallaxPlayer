# Third-party software in Parallax Player

The installed payload manifest records the exact file hashes. Windows provides Direct3D 11, DXGI, GDI+, the Universal CRT and its system fonts. The app uses Windows' Malgun Gothic when available for captions. StereoKit includes an Aileron font and its own default shaders and UI assets. The installer copies the player's compiled video shader and any other files from the publish asset tree.

| Component | License and source |
|---|---|
| Microsoft .NET 10 Windows x64 runtime | The exact runtime version is in ParallaxPlayer.runtimeconfig.json. See the matching runtime package's license and notices in this directory. [Runtime source](https://github.com/dotnet/runtime) |
| System.Drawing.Common and Microsoft.Win32.SystemEvents 10.0.0 | MIT. Matching NuGet notices are included. [Microsoft source revisions](https://github.com/dotnet/dotnet/tree/b0f34d51fccc69fd334253924abd8d6853fad7aa) |
| StereoKit 0.3.11, StereoKitC and built-in assets | MIT with bundled third-party components. [Pinned source, including embedded third-party code](https://github.com/StereoKit/StereoKit/tree/98caa98f1d62107aad059faff8630899a0c9ffef) |
| Aileron by Sora Sagano | CC0 1.0, embedded in StereoKitC. [Designer's release](https://dotcolon.net/fonts/aileron/) · [CC0](https://creativecommons.org/publicdomain/zero/1.0/legalcode) |
| Vortice.Direct3D11, Vortice.DirectX and Vortice.DXGI 3.8.3 | MIT. [Pinned source](https://github.com/amerkoleci/Vortice.Windows/tree/9e609cb9439c9872aa1b339f177e40ec96f77239) |
| Vortice.Mathematics 2.1.0 | MIT. [Pinned source](https://github.com/amerkoleci/Vortice.Mathematics/tree/fa05ec6dcba48f3f7331791da6dc7f3d866b2ad6) |
| SharpGen.Runtime and SharpGen.Runtime.COM 2.4.2-beta | MIT. [Pinned source](https://github.com/SharpGenTools/SharpGenTools/tree/6990bcafe124a4c22515ad19cee5a081da8db67b) |
| Vulkan loader 1.4.341.0 | App-local vulkan-1.dll and notices from LunarG's x64 runtime components package. [Khronos loader source](https://github.com/KhronosGroup/Vulkan-Loader/tree/v1.4.341) · [Runtime components archive](https://sdk.lunarg.com/sdk/download/1.4.341.0/windows/VulkanRT-X64-1.4.341.0-Components.zip) |
| NSIS 3.11 | Setup/uninstall stubs. The compiler archive supplies NSIS-COPYING.txt. [Release and source archive](https://sourceforge.net/projects/nsis/files/NSIS%203/3.11/) |

## libmpv and FFmpeg

The binary is libmpv-2.dll from the standard x86_64 shinchiro/mpv-winbuild-cmake 20261208 dev archive. It is the build that enables GPL dependencies and FFmpeg's version 3 license option. The bundled license texts include the mpv GPL and LGPL texts and the FFmpeg license information. The following references identify the binary, its source revisions and its build configuration.

- [Release and archive digest](https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261208) · [CI run](https://github.com/shinchiro/mpv-winbuild-cmake/actions/runs/47949651907)
- [mpv afd386480c](https://github.com/mpv-player/mpv/tree/afd386480c) · [FFmpeg e2fd0aa0a](https://github.com/FFmpeg/FFmpeg/tree/e2fd0aa0a)
- [Pinned Windows superbuild, including package recipes and patches](https://github.com/shinchiro/mpv-winbuild-cmake/tree/75033c1e5b207aee88d0c44a5839331ba64dfb5d)

See [Native-dependency-notices.txt](Native-dependency-notices.txt) for source URLs and reproduced upstream texts for the embedded StereoKit dependencies and the identified libmpv/FFmpeg components, including Apache, MPL, permissive and patent notices. The StereoKit entries track its pinned source. Several libmpv dependency recipes follow branches; cited license snapshots for those libraries are attribution leads pending exact x64 dependency revision reconciliation. The public build log mirror for this date is for i686 and cannot itself establish all x64 inputs.

The installer is an internal verification artifact. Public redistribution requires the maintainers to finish the per-component revision and notice audit, and provide complete corresponding source in the required manner. The release and recipe references establish binary provenance. No Parallax Player license is granted by these third-party notices.

The project's parallax_comfort.dll is built from ParallaxPlayer/comfort. The normal package statically links its MSVC C/C++ runtime. Packaging a custom dynamically linked DLL can add app-local Microsoft Visual C++ redistributable files supplied by the builder under the applicable Visual Studio redistribution terms. Those files, when present, are listed in the payload manifest.
