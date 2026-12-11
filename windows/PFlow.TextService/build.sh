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
declare -A SHAS
for pair in "arm64:aarch64-w64-mingw32" "x64:x86_64-w64-mingw32" "x86:i686-w64-mingw32"; do
  arch="${pair%%:*}"
  triple="${pair##*:}"
  out_dir="$OUT_BASE/win-$arch"
  mkdir -p "$out_dir"
  out_dll="$out_dir/pFlowTextService.dll"
  "$LLVM_MINGW/bin/${triple}-clang++" \
    -O2 -std=c++17 -fno-exceptions -fno-rtti -shared -static -s \
    -ffile-prefix-map="$SCRIPT_DIR=." \
    -ffile-prefix-map="$HOME=." \
    -Wl,--no-insert-timestamp \
    "$SCRIPT_DIR/text_service.cpp" "$SCRIPT_DIR/text_service.def" \
    -o "$out_dll" \
    -lole32 -loleaut32 -luuid -ladvapi32 -luser32
  SHAS[$arch]="$(sha256sum "$out_dll" | awk '{print $1}')"
  echo "Built $out_dll ($(stat -c%s "$out_dll") bytes, sha256=${SHAS[$arch]})"
done

if [[ -z "${1:-}" ]]; then
  HASH_FILE="$WIN_DIR/PFlow.Core/TextServiceHashes.cs"
  cat > "$HASH_FILE" <<EOF
using System.Runtime.InteropServices;

namespace PFlow.Core;

public static class TextServiceHashes
{
    public const string Arm64 = "${SHAS[arm64]}";
    public const string X64 = "${SHAS[x64]}";
    public const string X86 = "${SHAS[x86]}";

    public static string? ExpectedFor(Architecture arch) => arch switch {
        Architecture.Arm64 => Arm64,
        Architecture.X64 => X64,
        Architecture.X86 => X86,
        _ => null
    };

    public static string? ExpectedForCurrentProcess() => ExpectedFor(RuntimeInformation.ProcessArchitecture);
}
EOF
  echo "Wrote $HASH_FILE"
fi
