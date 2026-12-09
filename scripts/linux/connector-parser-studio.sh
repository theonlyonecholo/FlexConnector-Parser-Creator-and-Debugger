#!/usr/bin/env bash
# Starts Connector Parser Studio on Linux after checking the native libraries it needs.
# Without ICU, .NET stops before the application starts with only "Couldn't find a valid ICU package";
# this launcher names the missing packages instead. Run it from the extracted application folder or
# through a symbolic link: bash connector-parser-studio.sh
set -euo pipefail

app_dir="$(cd "$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")" && pwd)"
app="$app_dir/ConnectorParserStudio.CrossPlatform"

if [ ! -f "$app" ]; then
    echo "Connector Parser Studio: $app not found. Keep this script next to the application files." >&2
    exit 1
fi
if [ "$(id -u)" -eq 0 ]; then
    echo "Connector Parser Studio: do not run the application as root." >&2
    exit 1
fi

missing=()
have_library() {
    # ldconfig lists the shared libraries the dynamic loader can find.
    /sbin/ldconfig -p 2>/dev/null | grep -q "$1" || ldconfig -p 2>/dev/null | grep -q "$1"
}
have_library 'libicuuc\.so' || missing+=("ICU (Ubuntu 26.04: libicu78, Ubuntu 24.04: libicu74)")
have_library 'libX11\.so\.6' || missing+=("libx11-6")
have_library 'libICE\.so\.6' || missing+=("libice6")
have_library 'libSM\.so\.6' || missing+=("libsm6")
have_library 'libfontconfig\.so\.1' || missing+=("libfontconfig1")

if [ "${#missing[@]}" -gt 0 ]; then
    echo "Connector Parser Studio needs these system packages:" >&2
    for item in "${missing[@]}"; do
        echo "  - $item" >&2
    done
    echo "On Ubuntu: sudo apt install libx11-6 libice6 libsm6 libfontconfig1 libicu74   (26.04: libicu78)" >&2
    exit 1
fi

if [ -z "${DISPLAY:-}" ] && [ -z "${WAYLAND_DISPLAY:-}" ]; then
    echo "Connector Parser Studio needs a graphical desktop (X11, XWayland or WSLg); no display was found." >&2
    exit 1
fi

[ -x "$app" ] || chmod +x "$app" 2>/dev/null || true
cd "$app_dir"
exec "$app" "$@"
