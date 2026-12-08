#!/usr/bin/env bash
# Regenerates the app icon from the logo (needs the .NET 10 SDK):
#   docs/assets/logo-icon.png            512 px, the logo's rounded tile with transparent corners, inset like a
#                                        macOS icon (tools/publish.sh builds SexyIRC.icns from it)
#   src/SexyIRC.App/Assets/sexyirc.ico   Windows executable icon (16, 32, 48, 256)
#   src/SexyIRC.App/Assets/sexyirc.png   window icon (256)
# The tile's position and corner radius were measured on docs/assets/logo.png (600x600).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

dotnet build "$ROOT/tools/SexyIRC.ArtMaker" -c Release --nologo -v quiet -o "$WORK/ArtMaker" >/dev/null
ART="$WORK/ArtMaker/SexyIRC.ArtMaker"

#                                                                       size  x   y   side radius padding
"$ART" tile "$ROOT/docs/assets/logo.png" "$ROOT/docs/assets/logo-icon.png" 512 39 38 521 150 40
"$ART" ico "$ROOT/docs/assets/logo-icon.png" "$ROOT/src/SexyIRC.App/Assets/sexyirc.ico"
"$ART" png "$ROOT/docs/assets/logo-icon.png" "$ROOT/src/SexyIRC.App/Assets/sexyirc.png" 256
