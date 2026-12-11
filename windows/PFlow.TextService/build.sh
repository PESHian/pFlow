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
TMP_INC="$(mktemp -d)"
trap 'rm -rf "$TMP_INC"' EXIT

declare -A SHAS
for pair in "arm64:aarch64-w64-mingw32" "x64:x86_64-w64-mingw32" "x86:i686-w64-mingw32"; do
  arch="${pair%%:*}"
  triple="${pair##*:}"
  out_dir="$OUT_BASE/win-$arch"
  mkdir -p "$out_dir"
  out_dll="$TMP_INC/pFlowTextService-${arch}.dll"
  "$LLVM_MINGW/bin/${triple}-clang++" \
    -O2 -std=c++17 -fno-exceptions -fno-rtti -shared -static -s \
    -ffile-prefix-map="$SCRIPT_DIR=." \
    -ffile-prefix-map="$HOME=." \
    -Wl,--no-insert-timestamp \
    "$SCRIPT_DIR/text_service.cpp" "$SCRIPT_DIR/text_service.def" \
    -o "$out_dll" \
    -lole32 -loleaut32 -luuid -ladvapi32 -luser32
  SHAS[$arch]="$(sha256sum "$out_dll" | awk '{print $1}')"
  printf '%s\n' "${SHAS[$arch]}" > "$out_dir/sha256.txt"
  echo "Built DLL win-$arch ($(stat -c%s "$out_dll") bytes, sha256=${SHAS[$arch]})"
done

python3 - "$TMP_INC" "${SHAS[arm64]}" "${SHAS[x64]}" "${SHAS[x86]}" <<'PY'
import pathlib, sys
inc = pathlib.Path(sys.argv[1])
shas = {"Arm64": sys.argv[2], "X64": sys.argv[3], "X86": sys.argv[4]}
lines = ["#pragma once", "#include <stddef.h>", "#include <stdint.h>"]
for arch, name in [("arm64", "Arm64"), ("x64", "X64"), ("x86", "X86")]:
    data = (inc / f"pFlowTextService-{arch}.dll").read_bytes()
    lines.append(f'static const wchar_t* kPFlowSha{name} = L"{shas[name]}";')
    lines.append(f"static const size_t kPFlowDll{name}Len = {len(data)};")
    lines.append(f"static const uint8_t kPFlowDll{name}[{len(data)}] = {{")
    for i in range(0, len(data), 16):
        chunk = ",".join(str(b) for b in data[i:i+16])
        lines.append(f"  {chunk},")
    lines.append("};")
(inc / "embedded_dlls.h").write_text("\n".join(lines) + "\n")
PY

for pair in "arm64:aarch64-w64-mingw32" "x64:x86_64-w64-mingw32" "x86:i686-w64-mingw32"; do
  arch="${pair%%:*}"
  triple="${pair##*:}"
  out_dir="$OUT_BASE/win-$arch"
  rm -f "$out_dir/pFlowTextService.dll"
  out_exe="$out_dir/pFlowTextServiceHelper.exe"
  "$LLVM_MINGW/bin/${triple}-clang++" \
    -O2 -std=c++17 -fno-exceptions -fno-rtti -static -s -municode -mwindows \
    -I"$TMP_INC" \
    -ffile-prefix-map="$SCRIPT_DIR=." \
    -ffile-prefix-map="$TMP_INC=." \
    -ffile-prefix-map="$HOME=." \
    -Wl,--no-insert-timestamp \
    "$SCRIPT_DIR/helper.cpp" \
    -o "$out_exe" \
    -lole32 -ladvapi32 -lbcrypt
  echo "Built $out_exe ($(stat -c%s "$out_exe") bytes, sha256=$(sha256sum "$out_exe" | awk '{print $1}'))"
done
