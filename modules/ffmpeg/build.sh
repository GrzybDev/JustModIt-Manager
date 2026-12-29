#!/usr/bin/env bash
# Builds FFmpeg's command line and the libraries it links as one WebAssembly module for WASI preview 1, in the image of
# the Dockerfile, and leaves in /out the module, its Brotli file and the archive of its sources, as they are released.
set -euo pipefail

# FFmpeg's version and the number of the build, which goes up when the recipe gives other bytes: a released module stays.
name=ffmpeg-5.1.11-1
recipe=$(cd "$(dirname "$0")" && pwd)
sdk=/opt/wasi-sdk
prefix=/build/prefix
jobs=$(nproc)

# WebAssembly has no signals, clocks of a process or memory maps of its own, and setjmp comes from its exceptions.
cflags="-O3 -msimd128 -D_GNU_SOURCE -D_WASI_EMULATED_SIGNAL -D_WASI_EMULATED_PROCESS_CLOCKS -D_WASI_EMULATED_GETPID \
-D_WASI_EMULATED_MMAN -mllvm -wasm-enable-sjlj -mllvm -wasm-use-legacy-eh=false"
ldflags="-lsetjmp -lwasi-emulated-mman -lwasi-emulated-signal -lwasi-emulated-process-clocks -lwasi-emulated-getpid"
export CC=$sdk/bin/wasm32-wasip1-clang CXX=$sdk/bin/wasm32-wasip1-clang++
export AR=$sdk/bin/llvm-ar RANLIB=$sdk/bin/llvm-ranlib NM=$sdk/bin/llvm-nm
export PKG_CONFIG_LIBDIR=$prefix/lib/pkgconfig

mkdir -p /sources /out $prefix
while read -r hash archive address; do
  [ -s "/sources/$archive" ] || curl -fsSL --retry 5 --retry-all-errors -o "/sources/$archive" "$address"
  echo "$hash  /sources/$archive" | sha256sum -c
  mkdir "/build/${archive%%-*}"
  tar xf "/sources/$archive" --strip-components 1 -C "/build/${archive%%-*}"
done < "$recipe/sources.txt"

# Meson passes flags of other linkers and asks which one it has.
for compiler in "$CC" "$CXX"; do
  cat > "/build/$(basename "$compiler")" <<WRAPPER
#!/usr/bin/env bash
arguments=()
for argument in "\$@"; do
  case \$argument in
    -Wl,--version) exec $sdk/bin/wasm-ld --version ;;
    -Wl,--start-group|-Wl,--end-group|-pthread) ;;
    *) arguments+=("\$argument") ;;
  esac
done
exec $compiler "\${arguments[@]}"
WRAPPER
done
chmod +x /build/wasm32-*
quoted() { printf "'%s'," "$@"; }
cat > /build/cross.ini <<CROSS
[binaries]
c = '/build/$(basename "$CC")'
cpp = '/build/$(basename "$CXX")'
ar = '$AR'
ranlib = '$RANLIB'
pkg-config = 'pkg-config'
[built-in options]
c_args = [$(quoted $cflags)]
cpp_args = [$(quoted $cflags -fno-exceptions -fno-rtti)]
c_link_args = [$(quoted $ldflags)]
cpp_link_args = [$(quoted $ldflags)]
[host_machine]
system = 'wasi'
cpu_family = 'wasm32'
cpu = 'wasm32'
endian = 'little'
CROSS

# with_configure <project> [option...]: builds and installs a library of Xiph.org, whose scripts are older than WASI.
with_configure() {
  cd "/build/$1"; shift
  cp $sdk/share/misc/config.sub .
  ./configure --host=wasm32-wasi --prefix=$prefix --disable-shared "$@" CFLAGS="$cflags"
  make -j"$jobs" install
}

# with_meson <project> [option...]: builds and installs a library that Meson builds.
with_meson() {
  cd "/build/$1"; shift
  meson setup out --cross-file /build/cross.ini --prefix $prefix --libdir lib --default-library static --buildtype release "$@"
  ninja -C out install
}

cd /build/zlib
CFLAGS="$cflags -DHAVE_UNISTD_H" ./configure --static --prefix=$prefix
make -j"$jobs" install

with_configure libogg
with_configure libvorbis --disable-examples --disable-oggtest --with-ogg=$prefix
with_configure libtheora --disable-asm --disable-examples --disable-oggtest --disable-vorbistest --disable-sdltest \
  --disable-spec --with-ogg=$prefix --with-vorbis=$prefix
with_meson opus -Dasm=disabled -Dintrinsics=disabled -Drtcd=disabled -Dtests=disabled -Dextra-programs=disabled -Ddocs=disabled
with_meson dav1d -Denable_asm=false -Denable_tools=false -Denable_tests=false -Denable_examples=false
with_meson freetype -Dbrotli=disabled -Dbzip2=disabled -Dharfbuzz=disabled -Dpng=disabled -Dzlib=internal -Dmmap=disabled
with_meson fribidi -Ddocs=false -Dtests=false -Dbin=false
with_meson harfbuzz -Dfreetype=enabled -Dtests=disabled -Ddocs=disabled -Dutilities=disabled -Dglib=disabled \
  -Dgobject=disabled -Dcairo=disabled -Dicu=disabled -Dintrospection=disabled -Dbenchmark=disabled
with_meson libass -Dfontconfig=disabled -Drequire-system-font-provider=false -Dasm=disabled -Dlibunibreak=disabled \
  -Dtest=disabled -Dcompare=disabled -Dprofile=disabled
sed -i 's/ -pthread//g' $prefix/lib/pkgconfig/*.pc

cd /build/libvpx
LD=$CC AS=true CFLAGS="$cflags" CXXFLAGS="$cflags -fno-exceptions" LDFLAGS="$ldflags" ./configure --target=generic-gnu \
  --prefix=$prefix --disable-examples --disable-tools --disable-docs --disable-unit-tests --disable-install-bins \
  --disable-multithread --disable-runtime-cpu-detect --enable-vp9-highbitdepth
make -j"$jobs" install

cd /build/x264
cp $sdk/share/misc/config.sub .
./configure --host=wasm32-linux-gnu --prefix=$prefix --enable-static --disable-cli --disable-asm --disable-opencl \
  --disable-thread --extra-cflags="$cflags -Dmemalign=aligned_alloc" --extra-ldflags="$ldflags"
# Exact floating point gives a native build of the same sources the module's bytes, so one may replace it some day. The
# compiler's vectorisation, which x264 turns off for the sake of its assembly, makes the module almost twice as fast.
sed -i 's/ -ffast-math/ -fno-fast-math -ffp-contract=off/; s/ -fno-tree-vectorize//' config.mak
make -j"$jobs" install-lib-static

demuxers=(mov matroska avi ogg wav mp3 aac flac bink binka smacker h264 hevc ivf asf xwma mpegps mpegts mpegvideo flv ass srt
  webvtt concat image2 image_png_pipe rawvideo yuv4mpegpipe av1 obu)
muxers=(mp4 mov ipod matroska webm avi ogg ogv wav asf ivf flv mpeg2vob mpeg1system rawvideo yuv4mpegpipe null framemd5 md5
  hash ass srt image2 flac opus adts h264 hevc)
decoders=(h264 hevc vp8 vp9 libdav1d bink binkaudio_dct binkaudio_rdft smacker smackaud theora vp3 vp6 vp6f vp6a mpeg4
  msmpeg4v1 msmpeg4v2 msmpeg4v3 wmv1 wmv2 wmv3 vc1 mpeg1video mpeg2video mjpeg cinepak indeo3 indeo4 indeo5 flv aac mp2 mp3
  ac3 vorbis opus flac wmav1 wmav2 wmapro pcm_u8 pcm_s16le pcm_s16be pcm_s24le pcm_s32le pcm_f32le adpcm_ms adpcm_ima_wav
  adpcm_adx ass ssa srt subrip webvtt movtext text png rawvideo wrapped_avframe)
encoders=(libx264 libvpx_vp8 libvpx_vp9 libtheora mpeg4 mpeg1video mpeg2video wmv2 mjpeg png rawvideo wrapped_avframe aac
  libopus libvorbis flac mp2 wmav2 ac3 pcm_u8 pcm_s16le pcm_s24le pcm_f32le adpcm_ms adpcm_ima_wav ass ssa srt subrip)
filters=(scale overlay subtitles ass format noformat aformat aresample null anull trim atrim crop pad fps setpts asetpts
  setsar setdar amix amerge volume adelay apad concat split asplit copy acopy pan atempo fade afade transpose hflip vflip
  alphamerge alphaextract colorkey drawtext yadif eq hqdn3d unsharp select aselect loop aloop color testsrc2 sine nullsrc
  anullsrc movie amovie geq noise)
parsers=(h264 hevc vp8 vp9 av1 aac mpegaudio mpegvideo mpeg4video vorbis opus flac vc1 ac3 png mjpeg)
bitstream_filters=(aac_adtstoasc h264_mp4toannexb hevc_mp4toannexb extract_extradata vp9_superframe null h264_metadata
  filter_units)
joined() { local IFS=,; echo "$*"; }

cd /build/ffmpeg
./configure --enable-cross-compile --target-os=none --arch=wasm --cc="$CC" --cxx="$CXX" --ld="$CC" --ar="$AR" \
  --ranlib="$RANLIB" --nm="$NM" --pkg-config=pkg-config --pkg-config-flags=--static --prefix=$prefix \
  --disable-pthreads --disable-asm --enable-fast-unaligned --disable-runtime-cpudetect --disable-debug --disable-stripping \
  --disable-doc --disable-network --disable-autodetect --disable-everything --disable-programs --enable-ffmpeg \
  --enable-gpl --enable-zlib --enable-libx264 --enable-libvpx --enable-libdav1d --enable-libopus --enable-libvorbis \
  --enable-libtheora --enable-libass --enable-libfreetype --enable-libfribidi --enable-protocol=file,pipe \
  --enable-demuxer="$(joined "${demuxers[@]}")" --enable-muxer="$(joined "${muxers[@]}")" \
  --enable-decoder="$(joined "${decoders[@]}")" --enable-encoder="$(joined "${encoders[@]}")" \
  --enable-filter="$(joined "${filters[@]}")" --enable-parser="$(joined "${parsers[@]}")" \
  --enable-bsf="$(joined "${bitstream_filters[@]}")" --extra-cflags="$cflags -I$prefix/include" \
  --extra-ldflags="$ldflags -L$prefix/lib -Wl,-z,stack-size=4194304 -Wl,--stack-first" --extra-libs="-lc++ -lc++abi -lm"
make -j"$jobs" ffmpeg

$sdk/bin/llvm-strip -o "/out/$name.wasm" ffmpeg
brotli --best --force "/out/$name.wasm"
mapfile -t archives < <(awk '{ print $2 }' "$recipe/sources.txt")
tar cf "/out/$name-sources.tar" --sort name --mtime @0 --owner 0 --group 0 --numeric-owner --mode go-w \
  --transform "s,^\.,recipe,;s,^,$name/," -C /sources "${archives[@]}" -C "$recipe" .
cd /out && sha256sum "$name"*
