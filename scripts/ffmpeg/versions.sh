# Pinned sources for the bundled FFmpeg build (Task 1, spec §9.3). Sourced by build.sh.
# Every SHA-256 below was computed from the downloaded tarball (2026-12-14); build.sh refuses
# a tarball whose hash differs. *_URL is tried first, *_MIRROR (when set) second.
# Changing anything here (or in build.sh) changes the CI cache key and the manifest ConfigHash.

# Build container for CI (ubuntu:24.04, OCI image index digest from registry-1.docker.io).
export BUILD_IMAGE="ubuntu:24.04@sha256:168a88cc61bdd95c8f871e3903d4e0a525e340c2b28a70dadd6d1503ecc7c391"

# FFmpeg (LGPL 2.1 or later as configured by build.sh). >= 7.1 for HEIF tile-grid stream groups.
export FFMPEG_VERSION="9.1"
export FFMPEG_URL="https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz"
export FFMPEG_MIRROR=""
export FFMPEG_SHA256="1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433"

# dav1d (AV1 decoder, BSD-2-Clause).
export DAV1D_VERSION="1.5.5"
export DAV1D_URL="https://downloads.videolan.org/pub/videolan/dav1d/1.5.5/dav1d-1.5.5.tar.xz"
export DAV1D_MIRROR=""
export DAV1D_SHA256="ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e"

# libjxl (JPEG XL decoder, BSD-3-Clause + patent grant). Upstream's tag tarball (GitHub
# tarball of v0.13.0, top folder libjxl-libjxl-5a7da83) as Debian ships it unmodified as its
# orig tarball; snapshot.debian.org keeps it permanently. The tarball has no submodules,
# so highway, brotli and lcms2 are pinned below and built first.
export LIBJXL_VERSION="0.13.0"
export LIBJXL_URL="https://deb.debian.org/debian/pool/main/j/jpeg-xl/jpeg-xl_0.13.0.orig.tar.gz"
export LIBJXL_MIRROR="https://snapshot.debian.org/archive/debian/20261112T143323Z/pool/main/j/jpeg-xl/jpeg-xl_0.13.0.orig.tar.gz"
export LIBJXL_SHA256="59d6e4c8e164a90d320d1926a534f803ad95be565ef7ea7cc3deb967eb97df8c"

# Highway (SIMD library used by libjxl, Apache-2.0 OR BSD-3-Clause).
export HIGHWAY_VERSION="1.3.0"
export HIGHWAY_URL="https://github.com/google/highway/releases/download/1.3.0/highway-1.3.0.tar.gz"
export HIGHWAY_MIRROR=""
export HIGHWAY_SHA256="e8d696900b45f4123be8a9d6866f4e7b6831bf599f4b9c178964d968e6a58a69"

# Brotli (used by libjxl for compressed metadata boxes, MIT). Upstream's v1.2.1 tag tarball
# (top folder google-brotli-db24a98) as Debian ships it unmodified.
export BROTLI_VERSION="1.2.1"
export BROTLI_URL="https://deb.debian.org/debian/pool/main/b/brotli/brotli_1.2.1.orig.tar.gz"
export BROTLI_MIRROR="https://snapshot.debian.org/archive/debian/20261124T024103Z/pool/main/b/brotli/brotli_1.2.1.orig.tar.gz"
export BROTLI_SHA256="faa6efa5345f2a63076190f5f6e63454a881fa03696271775a30d59de7cd6e91"

# Little CMS 2 (colour management used by libjxl's decoder, MIT). The libjxl tarball has no
# bundled skcms, so libjxl is built against this instead (JPEGXL_ENABLE_SKCMS=OFF).
export LCMS2_VERSION="2.19.1"
export LCMS2_URL="https://github.com/mm2/Little-CMS/releases/download/lcms2.19.1/lcms2-2.19.1.tar.gz"
export LCMS2_MIRROR=""
export LCMS2_SHA256="bfc54f7bab59fbc921012014a8032e4cba4abd46db47d46b76416a8c0b2815c8"

# zlib (PNG encode/decode inside FFmpeg, zlib licence).
export ZLIB_VERSION="1.4"
export ZLIB_URL="https://github.com/madler/zlib/releases/download/v1.4/zlib-1.4.tar.xz"
export ZLIB_MIRROR="https://zlib.net/zlib-1.4.tar.xz"
export ZLIB_SHA256="4f11c512053d7bab8d9e9b89bde3575add3e4c50a383b42ef6cb837035fc5a7c"
