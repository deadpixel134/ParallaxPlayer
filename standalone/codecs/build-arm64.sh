#!/usr/bin/env bash
# Linux host: Android NDK r27c, git, clang/gcc, cmake, ninja, meson, pkg-config, make.
# Usage: ANDROID_NDK_HOME=/path/to/ndk ./build-arm64.sh /absolute/workspace/output
set -euo pipefail
: "${ANDROID_NDK_HOME:?Set ANDROID_NDK_HOME to NDK 27.2.12479018}"
work=${1:?Supply a separate output directory}
mkdir -p "$work"
cd "$work"
work=$PWD
prefix="$work/prefix"
native="$work/arm64-v8a"
mkdir -p "$native" "$prefix"
bin="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin"
export PATH="$bin:$PATH" PKG_CONFIG_LIBDIR="$prefix/lib/pkgconfig"
cc="$bin/aarch64-linux-android26-clang"
cxx="$bin/aarch64-linux-android26-clang++"
jobs=${JOBS:-8}
checkout() {
    local name=$1 url=$2 rev=$3
    if [[ ! -d $name/.git ]]; then git clone --no-checkout "$url" "$name"; fi
    git -C "$name" checkout --detach "$rev"
}
checkout ffmpeg https://github.com/FFmpeg/FFmpeg.git e2fd0aa0af777ea2ba64bcc2d574c890213d45fb
checkout mbedtls https://github.com/Mbed-TLS/mbedtls.git 068ff080b369adfac81509f9b57b2afabaf82dc5
git -C mbedtls submodule update --init framework
checkout libxml2 https://github.com/GNOME/libxml2.git 96498992efa48d52b0e8b83058bd88dbdaf153c1
checkout dav1d https://github.com/videolan/dav1d.git 54706fc6bc0cdecab7e9593974a4039cc038fca7
checkout davs2 https://github.com/pkuvcl/davs2.git b41cf117452e2d73d827f02d3e30aa20f1c721ac
checkout uavs3d https://github.com/uavs3/uavs3d.git 0e20d2c291853f196c68922a264bcd8471d75b68
checkout libjxl https://github.com/libjxl/libjxl.git 794a5dcf0d54f9f0b20d288a12e87afb91d20dfc
git -C libjxl submodule update --init third_party/brotli third_party/highway third_party/skcms

cat > cross.ini <<EOF
[binaries]
c = '$cc'
ar = '$bin/llvm-ar'
strip = '$bin/llvm-strip'
[host_machine]
system = 'android'
cpu_family = 'aarch64'
cpu = 'armv8-a'
endian = 'little'
[properties]
needs_exe_wrapper = true
EOF
meson setup dav-build dav1d --cross-file cross.ini --prefix="$prefix" --libdir=lib --default-library=static -Denable_tools=false -Denable_tests=false
meson compile -C dav-build -j "$jobs"
meson install -C dav-build
(
    cd davs2/build/linux
    CC="$cxx" AR=llvm-ar RANLIB=llvm-ranlib bash ./configure --host=aarch64-linux-android --enable-pic --disable-cli --disable-asm --prefix="$prefix"
    make -j"$jobs" && make install-lib-static
)
cmake_options=(-G Ninja -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake"
    -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-26 -DANDROID_STL=c++_shared
    -DCMAKE_SHARED_LINKER_FLAGS=-Wl,-z,max-page-size=16384 -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$prefix")
(cd mbedtls && python3 scripts/config.py set MBEDTLS_PLATFORM_DEV_RANDOM '"/dev/urandom"')
cmake -S mbedtls -B tls-build "${cmake_options[@]}" -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DENABLE_PROGRAMS=OFF -DENABLE_TESTING=OFF -DUSE_SHARED_MBEDTLS_LIBRARY=OFF
cmake --build tls-build --parallel "$jobs"
cmake --install tls-build
cmake -S libxml2 -B xml-build "${cmake_options[@]}" -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DBUILD_SHARED_LIBS=OFF -DLIBXML2_WITH_PROGRAMS=OFF -DLIBXML2_WITH_TESTS=OFF -DLIBXML2_WITH_PYTHON=OFF -DLIBXML2_WITH_MODULES=OFF -DLIBXML2_WITH_ICONV=OFF
cmake --build xml-build --parallel "$jobs"
cmake --install xml-build
cmake -S uavs3d -B avs3-build "${cmake_options[@]}" -DBUILD_SHARED_LIBS=OFF -DCOMPILE_10BIT=ON
cmake --build avs3-build --target uavs3d --parallel "$jobs"
cmake --install avs3-build
# Android supplies pthread functions in libc.
sed -i 's/ -lpthread//g' "$prefix/lib/pkgconfig/uavs3d.pc"
cmake -S libjxl -B jxl-build "${cmake_options[@]}" -DBUILD_SHARED_LIBS=ON -DBUILD_TESTING=OFF \
    -DJPEGXL_ENABLE_TOOLS=OFF -DJPEGXL_ENABLE_DOXYGEN=OFF -DJPEGXL_ENABLE_MANPAGES=OFF \
    -DJPEGXL_ENABLE_BENCHMARK=OFF -DJPEGXL_ENABLE_EXAMPLES=OFF -DJPEGXL_ENABLE_JPEGLI=OFF \
    -DJPEGXL_ENABLE_SJPEG=OFF -DJPEGXL_ENABLE_JPEGLI_LIBJPEG=OFF -DJPEGXL_ENABLE_OPENEXR=OFF \
    -DJPEGXL_ENABLE_PLUGINS=OFF -DJPEGXL_ENABLE_VIEWERS=OFF -DJPEGXL_ENABLE_FUZZERS=OFF \
    -DJPEGXL_ENABLE_TCMALLOC=OFF -DJPEGXL_ENABLE_SKCMS=ON
cmake --build jxl-build --parallel "$jobs"
cmake --install jxl-build

mkdir -p codec-build
cd codec-build
../ffmpeg/configure --target-os=android --enable-cross-compile --arch=aarch64 --cpu=armv8-a \
    --cc="$cc" --cxx="$cxx" --as="$cc" --nm=llvm-nm --ar=llvm-ar --ranlib=llvm-ranlib --strip=llvm-strip \
    --pkg-config=pkg-config --extra-cflags="-I$prefix/include" --extra-ldflags="-L$prefix/lib -Wl,-z,max-page-size=16384" \
    --extra-libs="-lc++_shared -lm" --enable-jni --enable-mediacodec --enable-libdav1d --enable-libdavs2 \
    --enable-libuavs3d --enable-libjxl --disable-vulkan --disable-static --enable-shared --enable-gpl \
    --enable-version3 --disable-doc --disable-programs --disable-muxers --disable-encoders --disable-devices \
    --disable-filters --disable-v4l2-m2m --enable-mbedtls --enable-libxml2 --disable-debug
make -j"$jobs"
cp libav*/*.so libsw*/*.so "$prefix"/lib/{libbrotli*,libjxl*}.so "$native/"
llvm-strip --strip-unneeded "$native"/*.so
(cd "$native" && sha256sum *.so > ../SHA256SUMS)
