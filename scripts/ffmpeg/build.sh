#!/usr/bin/env bash
# Builds the minimal LGPL FFmpeg (ffmpeg + ffprobe) that Curio bundles (Task 1, spec §9.3).
#
# Usage: scripts/ffmpeg/build.sh <win64|linux64> <out-dir>
#
#   win64    cross build with mingw-w64 (static exes that import only Windows' own DLLs)
#   linux64  native build (used by the Linux test job)
#
# CI runs it inside the pinned container ($BUILD_IMAGE in versions.sh):
#   docker run --rm -v "$PWD:/src" -w /src "$BUILD_IMAGE" bash scripts/ffmpeg/build.sh win64 /src/artifacts/ffmpeg/win64
# It also runs natively on an Ubuntu 24.04 host. Missing build tools are installed with apt
# when running as root (always the case in the container); present tools are used as they are.
#
# The output folder holds ffmpeg(.exe), ffprobe(.exe), ffmpeg-manifest.json (version, SHA-256
# of both exes, ConfigHash), ffmpeg-LICENSES.txt and ffmpeg-SOURCE.txt (how it was built).
# Environment: FFMPEG_WORK_DIR (scratch folder, default /tmp/curio-ffmpeg-<target>), JOBS.
set -euo pipefail

target=${1:?usage: build.sh <win64|linux64> <out-dir>}
out=${2:?usage: build.sh <win64|linux64> <out-dir>}
case "$target" in
  win64|linux64) ;;
  *) echo "build.sh: unknown target '$target' (win64 or linux64)" >&2; exit 2 ;;
esac

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=versions.sh
source "$script_dir/versions.sh"

jobs=${JOBS:-$(nproc)}
work=${FFMPEG_WORK_DIR:-/tmp/curio-ffmpeg-$target}
prefix="$work/prefix"
dl="$work/dl"
src="$work/src"
started=$(date +%s)

log() { printf '\n=== %s\n' "$*"; }
die() { echo "build.sh: $*" >&2; exit 1; }

# ---------------------------------------------------------------- tools
mingw=x86_64-w64-mingw32
needed=(curl tar xz make gcc g++ nasm meson ninja cmake pkg-config objdump strip sha256sum)
packages=(ca-certificates curl xz-utils build-essential nasm meson ninja-build cmake pkg-config)
if [[ $target == win64 ]]; then
  needed+=("$mingw-gcc-posix" "$mingw-g++-posix" "$mingw-objdump" "$mingw-strip" "$mingw-windres")
  # Only the posix thread-model compilers: libjxl's threads need std::thread.
  packages+=(gcc-mingw-w64-x86-64-posix g++-mingw-w64-x86-64-posix binutils-mingw-w64-x86-64)
fi
missing=()
for tool in "${needed[@]}"; do command -v "$tool" >/dev/null 2>&1 || missing+=("$tool"); done
if ((${#missing[@]})); then
  if [[ $(id -u) == 0 ]] && command -v apt-get >/dev/null 2>&1; then
    log "installing build tools (missing: ${missing[*]})"
    export DEBIAN_FRONTEND=noninteractive
    apt-get update -qq
    apt-get install -y -qq --no-install-recommends "${packages[@]}"
  else
    die "missing tools: ${missing[*]} (install: ${packages[*]})"
  fi
fi

# ---------------------------------------------------------------- toolchain
if [[ $target == win64 ]]; then
  host=$mingw
  cc="$mingw-gcc-posix"; cxx="$mingw-g++-posix"
  ar="$mingw-ar"; ranlib="$mingw-ranlib"; strip_tool="$mingw-strip"; objdump_tool="$mingw-objdump"
  exe=.exe
else
  host=x86_64-linux-gnu
  cc=gcc; cxx=g++; ar=ar; ranlib=ranlib; strip_tool=strip; objdump_tool=objdump
  exe=
fi
base_cflags="-O2 -fPIC"

rm -rf "$prefix" "$src"
mkdir -p "$prefix" "$dl" "$src"
export PKG_CONFIG_LIBDIR="$prefix/lib/pkgconfig"   # never pick up the host's libraries
unset PKG_CONFIG_PATH

cmake_args=(-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$prefix"
  -DCMAKE_INSTALL_LIBDIR=lib -DCMAKE_PREFIX_PATH="$prefix" -DBUILD_SHARED_LIBS=OFF
  -DBUILD_TESTING=OFF -DCMAKE_POSITION_INDEPENDENT_CODE=ON
  -DCMAKE_C_COMPILER="$cc" -DCMAKE_CXX_COMPILER="$cxx")
meson_args=(--prefix="$prefix" --libdir=lib --buildtype=release --default-library=static)
if [[ $target == win64 ]]; then
  cat >"$work/mingw.cmake" <<EOF
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER $cc)
set(CMAKE_CXX_COMPILER $cxx)
set(CMAKE_RC_COMPILER $mingw-windres)
set(CMAKE_FIND_ROOT_PATH $prefix /usr/$mingw)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_PACKAGE ONLY)
EOF
  cmake_args+=(-DCMAKE_TOOLCHAIN_FILE="$work/mingw.cmake")
  cat >"$work/mingw.meson" <<EOF
[binaries]
c = '$cc'
cpp = '$cxx'
ar = '$ar'
strip = '$strip_tool'
windres = '$mingw-windres'
pkg-config = 'pkg-config'

[host_machine]
system = 'windows'
cpu_family = 'x86_64'
cpu = 'x86_64'
endian = 'little'
EOF
  meson_args+=(--cross-file="$work/mingw.meson")
fi

# ---------------------------------------------------------------- sources
# fetch NAME: downloads ${NAME}_URL (or ${NAME}_MIRROR), checks ${NAME}_SHA256, unpacks into $src/<name>.
fetch() {
  local name=$1 lower url_var="${1}_URL" mirror_var="${1}_MIRROR" sha_var="${1}_SHA256"
  lower=$(tr '[:upper:]' '[:lower:]' <<<"$name")
  local url=${!url_var} mirror=${!mirror_var} sha=${!sha_var}
  local file="$dl/$lower-$(basename "$url")"
  if [[ -f $file ]] && echo "$sha  $file" | sha256sum -c --status -; then
    echo "$name: cached $(basename "$file")"
  else
    rm -f "$file"
    local u ok=
    for u in "$url" $mirror; do
      echo "$name: downloading $u"
      if curl -fsSL --retry 3 --connect-timeout 30 -o "$file.part" "$u"; then
        if echo "$sha  $file.part" | sha256sum -c --status -; then ok=1; mv "$file.part" "$file"; break; fi
        echo "$name: SHA-256 mismatch for $u (expected $sha, got $(sha256sum "$file.part" | cut -d' ' -f1))" >&2
      fi
      rm -f "$file.part"
    done
    [[ -n $ok ]] || die "$name: no download matched SHA-256 $sha"
  fi
  mkdir -p "$src/$lower"
  tar -xf "$file" -C "$src/$lower" --strip-components=1
}

log "fetching sources"
for name in ZLIB DAV1D BROTLI HIGHWAY LCMS2 LIBJXL FFMPEG; do fetch "$name"; done

# ---------------------------------------------------------------- dependencies
log "zlib $ZLIB_VERSION"
(cd "$src/zlib"
  if [[ $target == win64 ]]; then export CHOST=$mingw; fi
  CC="$cc" AR="$ar" RANLIB="$ranlib" CFLAGS="$base_cflags" ./configure --static --prefix="$prefix"
  make -j"$jobs"
  make install)

log "dav1d $DAV1D_VERSION"
meson setup "$src/dav1d/build" "$src/dav1d" "${meson_args[@]}" \
  -Denable_tools=false -Denable_tests=false -Denable_examples=false -Denable_docs=false
ninja -C "$src/dav1d/build" -j"$jobs" install

log "brotli $BROTLI_VERSION"
cmake -S "$src/brotli" -B "$src/brotli/build" "${cmake_args[@]}" \
  -DBROTLI_BUILD_TOOLS=OFF -DBROTLI_DISABLE_TESTS=ON
cmake --build "$src/brotli/build" -j"$jobs" --target install

log "highway $HIGHWAY_VERSION"
cmake -S "$src/highway" -B "$src/highway/build" "${cmake_args[@]}" \
  -DHWY_ENABLE_TESTS=OFF -DHWY_ENABLE_EXAMPLES=OFF -DHWY_ENABLE_CONTRIB=OFF -DHWY_ENABLE_INSTALL=ON
cmake --build "$src/highway/build" -j"$jobs" --target install

log "lcms2 $LCMS2_VERSION"
(cd "$src/lcms2"
  CC="$cc" CFLAGS="$base_cflags" ./configure --host="$host" --prefix="$prefix" --libdir="$prefix/lib" \
    --enable-static --disable-shared --without-jpeg --without-tiff --without-zlib --without-fastfloat
  make -j"$jobs"
  make install)

log "libjxl $LIBJXL_VERSION"
cmake -S "$src/libjxl" -B "$src/libjxl/build" "${cmake_args[@]}" \
  -DJPEGXL_FORCE_SYSTEM_HWY=ON -DJPEGXL_FORCE_SYSTEM_BROTLI=ON -DJPEGXL_FORCE_SYSTEM_LCMS2=ON \
  -DJPEGXL_ENABLE_SKCMS=OFF -DJPEGXL_ENABLE_TOOLS=OFF -DJPEGXL_ENABLE_DEVTOOLS=OFF \
  -DJPEGXL_ENABLE_BENCHMARK=OFF -DJPEGXL_ENABLE_EXAMPLES=OFF -DJPEGXL_ENABLE_MANPAGES=OFF \
  -DJPEGXL_ENABLE_DOXYGEN=OFF -DJPEGXL_ENABLE_JNI=OFF -DJPEGXL_ENABLE_SJPEG=OFF \
  -DJPEGXL_ENABLE_OPENEXR=OFF -DJPEGXL_ENABLE_FUZZERS=OFF -DJPEGXL_ENABLE_PLUGINS=OFF \
  -DJPEGXL_ENABLE_VIEWERS=OFF -DJPEGXL_ENABLE_TCMALLOC=OFF -DJPEGXL_BUNDLE_LIBPNG=OFF \
  -DJPEGXL_STATIC=OFF
cmake --build "$src/libjxl/build" -j"$jobs" --target install
# libjxl_threads is C++ (std::thread) but its .pc names no C++ runtime, so a static link of
# FFmpeg (a C program) fails configure's check. Add the runtime and the thread library.
sed -i 's/^Libs.private:.*/& -lstdc++ -lpthread/' "$prefix/lib/pkgconfig/libjxl_threads.pc"

# ---------------------------------------------------------------- FFmpeg
log "FFmpeg $FFMPEG_VERSION"
# Filters: what Curio asks for (scale, format, fps, select, trim, setpts, pad, crop, xstack,
# null, copy) plus every filter the ffmpeg CLI inserts by itself. Checked in FFmpeg 9.1's
# fftools: ffmpeg_filter.c inserts crop (container cropping), transpose/hflip/vflip/rotate
# (autorotate from the display matrix), scale and format (output conversion), trim (-ss/-t)
# and the always-built buffer/buffersink; ffmpeg_demux.c (istg_parse_tile_grid) builds an
# xstack graph for HEIF tile-grid stream groups (then crop to the visible size). configure's
# ffmpeg_select adds aformat/alphamerge/anull/atrim as well.
filters=scale,format,fps,select,trim,setpts,transpose,hflip,vflip,rotate,crop,pad,xstack,null,copy
# Demuxers that open further files named inside the input (through the allowed file protocol),
# checked in FFmpeg 9.1's libavformat (every demuxer that calls io_open/avformat_open_input on a
# name taken from the input): concat (concatdec.c: the listed files), hls (hls.c: playlist
# segments), mlv (mlvdec.c: sibling .M00/.M01... chunks), vobsub (mpeg.c: the .sub next to an
# .idx), dash (dashdec.c), imf (imfdec.c), dvdvideo (dvdvideodec.c), sap/sdp/rtsp (network).
# The last six are off already (libxml2, libdvdread and the network are disabled); they are named
# so a later configure change cannot bring them back.
no_demuxers=concat,hls,mlv,vobsub,dash,imf,dvdvideo,sap,sdp,rtsp
common=(--disable-everything --disable-autodetect --disable-network --disable-doc --disable-debug
  --disable-ffplay --disable-avdevice
  --enable-ffmpeg --enable-ffprobe --enable-static --disable-shared --enable-pic
  --enable-decoders --enable-demuxers --enable-parsers --enable-bsfs
  --disable-demuxer="$no_demuxers"
  --enable-protocol=file,pipe --enable-encoder=png,rawvideo --enable-muxer=image2pipe,rawvideo
  --enable-filter="$filters"
  --enable-zlib --enable-libdav1d --enable-libjxl
  --pkg-config=pkg-config --pkg-config-flags=--static
  --extra-cflags="-I$prefix/include" --extra-ldflags="-L$prefix/lib")
if [[ $target == win64 ]]; then
  common+=(--target-os=mingw32 --arch=x86_64 --cross-prefix="$mingw-" --cc="$cc" --cxx="$cxx"
    --extra-ldflags=-static)
else
  common+=(--cc="$cc" --cxx="$cxx")
fi
configure_log="$work/ffmpeg-configure.txt"
(cd "$src/ffmpeg" && ./configure --prefix="$prefix" "${common[@]}") | tee "$configure_log"
grep -q '^License: LGPL version 2.1 or later' "$configure_log" \
  || die "FFmpeg is not configured as LGPL 2.1 or later (see $configure_log)"
grep -qE '#define CONFIG_(GPL|NONFREE|VERSION3) 1' "$src/ffmpeg/config.h" \
  && die "FFmpeg config.h enables GPL, nonfree or version3 code"
for want in hevc_decoder libdav1d_decoder libjxl_decoder bmp_decoder png_encoder rawvideo_encoder \
            image2pipe_muxer rawvideo_muxer file_protocol pipe_protocol xstack_filter \
            mov_demuxer matroska_demuxer avi_demuxer gif_demuxer apng_demuxer image2_demuxer \
            image_bmp_pipe_demuxer image_jpegxl_pipe_demuxer image_webp_pipe_demuxer image_png_pipe_demuxer; do
  grep -q "^#define CONFIG_${want^^} 1" "$src/ffmpeg/config_components.h" || die "FFmpeg config lacks $want"
done
for unwanted in ${no_demuxers//,/ }; do
  grep -q "^#define CONFIG_${unwanted^^}_DEMUXER 0" "$src/ffmpeg/config_components.h" \
    || die "FFmpeg config still enables the $unwanted demuxer"
done
make -C "$src/ffmpeg" -j"$jobs" ffmpeg$exe ffprobe$exe

# ---------------------------------------------------------------- output
log "writing $out"
mkdir -p "$out"
for program in ffmpeg ffprobe; do
  "$strip_tool" -o "$out/$program$exe" "$src/ffmpeg/$program$exe"
done

if [[ $target == win64 ]]; then
  # Every imported DLL must be part of Windows itself (no libstdc++/libwinpthread/zlib1.dll...).
  allowed='^(kernel32|user32|advapi32|msvcrt|ucrtbase|api-ms-win-[a-z0-9-]+|ntdll|ole32|oleaut32|shell32|shlwapi|psapi|bcrypt|crypt32|secur32|gdi32|ws2_32|userenv)\.dll$'
  for program in ffmpeg ffprobe; do
    dlls=$("$objdump_tool" -p "$out/$program$exe" | awk '/DLL Name:/ { print $3 }')
    echo "$program.exe imports: $(tr '\n' ' ' <<<"$dlls")"
    while read -r dll; do
      [[ -z $dll ]] && continue
      grep -qiE "$allowed" <<<"$dll" || die "$program.exe imports a non-system DLL: $dll"
    done <<<"$dlls"
  done
else
  version_line=$("$out/ffmpeg" -hide_banner -version | head -n 1)
  [[ $version_line == "ffmpeg version $FFMPEG_VERSION "* ]] || die "unexpected version: $version_line"
fi

sha_of() { sha256sum "$1" | cut -d' ' -f1; }
config_hash=$(cd "$script_dir" && sha256sum versions.sh build.sh | sha256sum | cut -d' ' -f1)
cat >"$out/ffmpeg-manifest.json" <<EOF
{
  "Version": "$FFMPEG_VERSION",
  "FfmpegSha256": "$(sha_of "$out/ffmpeg$exe")",
  "FfprobeSha256": "$(sha_of "$out/ffprobe$exe")",
  "ConfigHash": "$config_hash"
}
EOF

licence() { # title, files...
  local title=$1; shift
  printf '\n==============================================================================\n%s\n' "$title"
  printf '==============================================================================\n'
  local f; for f in "$@"; do printf '\n--- %s\n\n' "$(basename "$f")"; cat "$f"; done
}
{
  echo "Third-party licences for ffmpeg$exe and ffprobe$exe bundled with Curio."
  echo "FFmpeg is licensed under the GNU Lesser General Public License version 2.1 or later;"
  echo "the source code and build instructions are listed in ffmpeg-SOURCE.txt."
  licence "FFmpeg $FFMPEG_VERSION (LGPL 2.1 or later)" "$src/ffmpeg/LICENSE.md" "$src/ffmpeg/COPYING.LGPLv2.1"
  licence "dav1d $DAV1D_VERSION (BSD-2-Clause)" "$src/dav1d/COPYING"
  licence "libjxl $LIBJXL_VERSION (BSD-3-Clause)" "$src/libjxl/LICENSE" "$src/libjxl/PATENTS"
  licence "Highway $HIGHWAY_VERSION (Apache-2.0 or BSD-3-Clause)" "$src/highway/LICENSE" "$src/highway/LICENSE-BSD3"
  licence "Brotli $BROTLI_VERSION (MIT)" "$src/brotli/LICENSE"
  licence "Little CMS $LCMS2_VERSION (MIT)" "$src/lcms2/LICENSE"
  licence "zlib $ZLIB_VERSION (zlib licence)" "$src/zlib/LICENSE"
  # The Windows exes link the mingw-w64 runtime and winpthreads statically; Debian's copyright file holds the notices of both.
  if [[ $target == win64 ]]; then
    licence "mingw-w64 runtime and winpthreads (ZPL-2.1, MIT, BSD and others)" /usr/share/doc/mingw-w64-common/copyright
  fi
} >"$out/ffmpeg-LICENSES.txt"

if [[ -f /.dockerenv ]]; then where="container $BUILD_IMAGE"; else where="native host ($(. /etc/os-release && echo "$PRETTY_NAME"))"; fi
{
  echo "Source of ffmpeg$exe and ffprobe$exe bundled with Curio"
  echo
  echo "Target:       $target"
  echo "Built:        $(date -u +%Y-%m-%dT%H:%M:%SZ) on $where"
  echo "Container:    $BUILD_IMAGE (CI)"
  echo "ConfigHash:   $config_hash"
  echo
  echo "Source tarballs (each checked against its SHA-256 before use):"
  for name in FFMPEG DAV1D LIBJXL HIGHWAY BROTLI LCMS2 ZLIB; do
    v="${name}_VERSION" u="${name}_URL" m="${name}_MIRROR" s="${name}_SHA256"
    printf '  %-8s %-7s %s\n           sha256 %s\n' "$name" "${!v}" "${!u}" "${!s}"
    [[ -n ${!m} ]] && printf '           mirror %s\n' "${!m}"
  done
  echo
  echo "FFmpeg configure line:"
  echo "  ./configure --prefix=<prefix> ${common[*]//"$prefix"/<prefix>}"
  echo
  echo "Filter check: FFmpeg $FFMPEG_VERSION fftools/ffmpeg_filter.c inserts crop, transpose, hflip,"
  echo "vflip, rotate, scale, format and trim; fftools/ffmpeg_demux.c (istg_parse_tile_grid) builds"
  echo "an xstack graph for HEIF tile grids. All are enabled above."
  echo
  echo "Demuxer check: every demuxer in FFmpeg $FFMPEG_VERSION libavformat that opens further files"
  echo "named inside its input is disabled ($no_demuxers):"
  echo "  concat (concatdec.c, the listed files), hls (hls.c, playlist segments), mlv (mlvdec.c,"
  echo "  sibling .M00/.M01 chunks), vobsub (mpeg.c, the .sub next to an .idx), dash (dashdec.c),"
  echo "  imf (imfdec.c), dvdvideo (dvdvideodec.c), sap/sdp/rtsp (network)."
  echo "Kept, with care at the call site: mov opens external data references only when the"
  echo "enable_drefs option is set (off by default; never set it); image2 reads numbered or glob"
  echo "sequences when the file name holds a pattern such as %d (callers pass -pattern_type none"
  echo "or force a pipe demuxer with -f)."
  echo
  echo "Toolchain:"
  {
    echo "C compiler:   $("$cc" --version | head -n 1) ($("$cc" -dumpfullversion))"
    echo "C++ compiler: $("$cxx" --version | head -n 1) ($("$cxx" -dumpfullversion))"
    echo "binutils:     $("$strip_tool" --version | head -n 1)"
    echo "make:         $(make --version | head -n 1)"
    echo "nasm:         $(nasm -v)"
    echo "meson:        $(meson --version)"
    echo "ninja:        $(ninja --version)"
    echo "cmake:        $(cmake --version | head -n 1)"
    echo "pkg-config:   $(pkg-config --version)"
    if command -v dpkg-query >/dev/null 2>&1; then
      echo "Packages:"
      # The compilers, binutils and the mingw-w64 runtime and headers that the exes link.
      dpkg-query -W -f='  ${Package} ${Version}\n' "${packages[@]}" libc6-dev libstdc++-13-dev \
        $([[ $target == win64 ]] && echo mingw-w64-common mingw-w64-x86-64-dev) 2>/dev/null || true
    fi
  } | sed 's/^/  /'
  echo
  echo "How to rebuild: check out the Curio commit that produced this build and run"
  echo "  docker run --rm -v \"\$PWD:/src\" -w /src $BUILD_IMAGE \\"
  echo "    bash scripts/ffmpeg/build.sh $target /src/artifacts/ffmpeg/$target"
  echo "scripts/ffmpeg/versions.sh pins every tarball above; build.sh is the complete recipe."
} >"$out/ffmpeg-SOURCE.txt"

elapsed=$(($(date +%s) - started))
log "done in ${elapsed}s"
ls -l "$out"
