#!/usr/bin/env bash
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WIN_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
LLVM_MINGW="${LLVM_MINGW:-$(ls -d "$HOME"/.cache/pflow-windows-tools/native/llvm-mingw-* 2>/dev/null | head -n 1)}"
if [[ -z "$LLVM_MINGW" || ! -d "$LLVM_MINGW/bin" ]]; then
  echo "llvm-mingw toolchain not found; set LLVM_MINGW" >&2
  exit 1
fi

OUT_BASE="${1:-$WIN_DIR/text-service}"
for pair in "arm64:aarch64-w64-mingw32" "x64:x86_64-w64-mingw32" "x86:i686-w64-mingw32"; do
  arch="${pair%%:*}"
  triple="${pair##*:}"
  out_dir="$OUT_BASE/win-$arch"
  mkdir -p "$out_dir"
  out_dll="$out_dir/pFlowTextService.dll"
  "$LLVM_MINGW/bin/${triple}-clang++" \
    -O2 -std=c++17 -shared -static -s \
    -ffile-prefix-map="$SCRIPT_DIR=." \
    -ffile-prefix-map="$HOME=." \
    -Wl,--no-insert-timestamp \
    "$SCRIPT_DIR/text_service.cpp" "$SCRIPT_DIR/text_service.def" \
    -o "$out_dll" \
    -lole32 -loleaut32 -luuid -ladvapi32 -luser32
  echo "Built $out_dll ($(stat -c%s "$out_dll") bytes)"
done
