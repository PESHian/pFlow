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
TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

cat > "$TMP_DIR/admin.manifest" <<'EOF'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
    <security><requestedPrivileges>
      <requestedExecutionLevel level="requireAdministrator" uiAccess="false"/>
    </requestedPrivileges></security>
  </trustInfo>
</assembly>
EOF

# Compile the same removal path and switch that Setup checks.
sed -nE 's/.*public const string (RemovalKey|HelperUnregisterArg) = @?"([^"]+)";/static constexpr wchar_t \1[] = LR"(\2)";/p' \
  "$WIN_DIR/PFlow.Core/TextServiceProtocol.cs" > "$TMP_DIR/removal.h"

COMMON_FLAGS=(
  -I"$TMP_DIR"
  -O2 -std=c++17 -fno-exceptions -fno-rtti -static -s -municode -mwindows
  -ffile-prefix-map="$SCRIPT_DIR=." -ffile-prefix-map="$HOME=." -ffile-prefix-map="$TMP_DIR=."
  -Wl,--no-insert-timestamp -Wl,-Xlink=-dependentloadflag:0x800
)

for pair in "arm64:aarch64-w64-mingw32" "x64:x86_64-w64-mingw32" "x86:i686-w64-mingw32"; do
  arch="${pair%%:*}"
  triple="${pair##*:}"
  out_dir="$OUT_BASE/win-$arch"
  mkdir -p "$out_dir"
  rm -f "$out_dir/pFlowTextService.dll" "$out_dir/pFlowTextServiceHelper.exe"

  dll="$TMP_DIR/pFlowTextService-${arch}.dll"
  "$LLVM_MINGW/bin/${triple}-clang++" \
    -O2 -std=c++17 -fno-exceptions -fno-rtti -shared -static -s \
    -ffile-prefix-map="$SCRIPT_DIR=." -ffile-prefix-map="$HOME=." \
    -Wl,--no-insert-timestamp \
    "$SCRIPT_DIR/text_service.cpp" "$SCRIPT_DIR/text_service.def" \
    -lole32 -loleaut32 -luuid -ladvapi32 -luser32 \
    -o "$dll"
  sha="$(sha256sum "$dll" | awk '{print $1}')"
  printf '%s\n' "$sha" > "$out_dir/sha256.txt"

  uninst_rc="$TMP_DIR/uninst-${arch}.rc"
  uninst_res="$TMP_DIR/uninst-${arch}.res"
  uninst_exe="$TMP_DIR/pFlowTextServiceHelper-${arch}.exe"
  printf '1 24 "%s/admin.manifest"\n' "$TMP_DIR" > "$uninst_rc"
  "$LLVM_MINGW/bin/${triple}-windres" -O coff "$uninst_rc" "$uninst_res"
  "$LLVM_MINGW/bin/${triple}-clang++" "${COMMON_FLAGS[@]}" \
    "$SCRIPT_DIR/helper.cpp" "$uninst_res" \
    -lole32 -ladvapi32 \
    -o "$uninst_exe"

  stub_rc="$TMP_DIR/stub-${arch}.rc"
  stub_res="$TMP_DIR/stub-${arch}.res"
  stub_exe="$out_dir/pFlowTextServiceSetup.exe"
  cat > "$stub_rc" <<EOF
1 24 "$TMP_DIR/admin.manifest"
101 RCDATA "$dll"
102 RCDATA "$uninst_exe"
EOF
  "$LLVM_MINGW/bin/${triple}-windres" -O coff "$stub_rc" "$stub_res"
  "$LLVM_MINGW/bin/${triple}-clang++" "${COMMON_FLAGS[@]}" -DPFLOW_INSTALL_STUB \
    "$SCRIPT_DIR/helper.cpp" "$stub_res" \
    -lole32 -ladvapi32 -lbcrypt \
    -o "$stub_exe"

  echo "Built $stub_exe ($(stat -c%s "$stub_exe") bytes, dll_sha256=$sha, uninst=$(stat -c%s "$uninst_exe") bytes)"
done
