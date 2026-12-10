#!/usr/bin/env bash
# Rebuild the independent eSpeak NG command-line component with MinGW and assemble its Mandarin data.
set -euo pipefail
source_path="$(realpath "$1")"
msi_data="$(realpath "$2")"
output="$(realpath -m "${3:-PackingConsole/lib/MandarinRuntime.zip}")"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
runtime="$work/runtime"
mkdir -p "$runtime/espeak-ng-data/lang/sit" "$runtime/espeak-ng-data/lang/gmw" "$runtime/espeak-ng-data/voices/!v"
for target in i686 x86_64; do
    toolchain="$target-w64-mingw32"
    build="$work/$target"
    cmake -S "$source_path" -B "$build" -DCMAKE_SYSTEM_NAME=Windows \
        -DCMAKE_C_COMPILER="$toolchain-gcc" -DCMAKE_CXX_COMPILER="$toolchain-g++" \
        -DCMAKE_RC_COMPILER="$toolchain-windres" -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF \
        -DBUILD_TESTING=OFF -DUSE_MBROLA=OFF -DUSE_LIBSONIC=OFF -DUSE_LIBPCAUDIO=OFF -DUSE_ASYNC=OFF -DUSE_SPEECHPLAYER=OFF
    cmake --build "$build" --target espeak-ng-bin
    "$toolchain-strip" "$build/src/espeak-ng.exe"
    name=espeak-ng.exe
    if [[ "$target" == x86_64 ]]; then name=espeak-ng-x64.exe; fi
    cp "$build/src/espeak-ng.exe" "$runtime/$name"
done
cp "$msi_data"/{cmn_dict,en_dict,phontab,phondata,phonindex,intonations} "$runtime/espeak-ng-data/"
cp "$source_path/espeak-ng-data/lang/sit/cmn" "$runtime/espeak-ng-data/lang/sit/"
cp "$source_path/espeak-ng-data/lang/gmw/en" "$runtime/espeak-ng-data/lang/gmw/"
cp "$source_path/espeak-ng-data/voices/!v/"{f2,f3,m3} "$runtime/espeak-ng-data/voices/!v/"
license="$(dirname "$output")/eSpeak-NG-LICENSE.txt"
for terms in COPYING COPYING.APACHE COPYING.BSD2 COPYING.UCD; do
    if [[ "$terms" != COPYING ]]; then printf '\n\n'; fi
    printf '%s\n\n' "eSpeak NG 1.52.0 / $terms"
    cat "$source_path/$terms"
done > "$license"
(cd "$runtime" && find . -type f -printf '%P\n' | LC_ALL=C sort | zip -q -9 -FS "$output" -@)
