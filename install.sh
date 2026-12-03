#!/usr/bin/env bash
# Local ad-hoc installation. Permission grants may need renewal after rebuilding.
set -euo pipefail

configuration=${CONFIGURATION:-Release}
product="build/Build/Products/$configuration/pFlow.app"
target=/Applications/pFlow.app

require_tool() {
    if ! command -v "$1" >/dev/null; then
        printf 'Missing build tool: %s\n' "$1" >&2
        exit 1
    fi
}
require_tool xcodebuild
if ! command -v xcodegen >/dev/null; then
    require_tool brew
    brew install xcodegen
fi
xcodegen generate
log=$(mktemp -t pflow-build.XXXXXX)
staged=''
cleanup() {
    rm -f "$log"
    if [[ -n "$staged" && -d "$staged" ]]; then rm -rf "$staged"; fi
}
trap cleanup EXIT
if ! xcodebuild -scheme PFlow -project PFlow.xcodeproj -destination 'platform=macOS' \
    -derivedDataPath build -configuration "$configuration" build >"$log" 2>&1; then
    tail -40 "$log" >&2
    exit 1
fi
if [[ ! -d "$product" || ! -s "$product/Contents/Resources/rules.json" ]]; then
    printf 'The built app or its US spelling resource is missing.\n' >&2
    exit 1
fi
# Stage before replacing, so a failed build never removes the installed app.
staged=$(mktemp -d /Applications/.pflow-local.XXXXXX)
ditto "$product" "$staged/pFlow.app"
if pgrep -x pFlow >/dev/null; then
    osascript -e 'tell application "pFlow" to quit'
    for attempt in {1..30}; do
        if ! pgrep -x pFlow >/dev/null; then break; fi
        sleep 0.1
    done
    if pgrep -x pFlow >/dev/null; then
        rm -rf "$staged"
        printf 'Quit pFlow before installing this build.\n' >&2
        exit 1
    fi
fi
rm -rf "$target"
mv "$staged/pFlow.app" "$target"
rmdir "$staged"
open -a "$target"
printf 'pFlow is ready. Grant permissions, then use Cmd+Shift+D to dictate.\n'
