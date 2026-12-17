#!/usr/bin/env bash
# Regenerates the README visuals in docs/assets/ (needs the .NET 10 SDK and rsvg-convert):
#   screenshots/{main,main-amber,palette,search,dialog}.png   rendered headless from the demo content
#   screenshots/{palette,history,accent}.gif                  animations, frames rendered headless
#   banner.svg/.png (1280x640)                                 text set as IBM Plex Mono outlines, images embedded
# Nothing is read from the user's SexyIRC configuration.
#
# Usage: tools/readme-assets.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ASSETS="$ROOT/docs/assets"
SHOTS="$ASSETS/screenshots"
FONTS="$ROOT/src/SexyIRC.App/Assets/Fonts"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

for tool in ArtMaker GifMaker HeadlessTest; do
  dotnet build "$ROOT/tools/SexyIRC.$tool" -c Release --nologo -v quiet -o "$WORK/$tool" >/dev/null
done
ART="$WORK/ArtMaker/SexyIRC.ArtMaker"
GIF="$WORK/GifMaker/SexyIRC.GifMaker"

# ---- screenshots and animations -------------------------------------------
"$WORK/HeadlessTest/SexyIRC.HeadlessTest" --readme "$SHOTS" "$WORK/frames"
F="$WORK/frames"
"$GIF" "$SHOTS/palette.gif" --delay 700 \
  "$F/palette/01.png=1400" "$F/palette/02.png=1100" "$F/palette/03.png" "$F/palette/04.png" "$F/palette/05.png=1300" "$F/palette/06.png=2600"
"$GIF" "$SHOTS/history.gif" --delay 1100 \
  "$F/history/01.png=1500" "$F/history/02.png=2200" "$F/history/03.png" "$F/history/04.png" "$F/history/05.png=2200" "$F/history/06.png=2800"
"$GIF" "$SHOTS/accent.gif" --delay 1300 \
  "$F/accent/01.png=1500" "$F/accent/02.png=1600" "$F/accent/03.png" "$F/accent/04.png" "$F/accent/05.png"

# ---- SVG helpers -------------------------------------------------------------
# text <weight file> <size> <x> <baseline y> <text>: the text as one SVG path "d"
text() { "$ART" svgtext "$FONTS/IBMPlexMono-$1.ttf" "$2" "$3" "$4" "$5" 2>/dev/null; }
# centered <weight> <size> <center x> <baseline y> <text> (Plex Mono advances are 0.6 em)
centered() { text "$1" "$2" "$(awk -v c="$3" -v n="${#5}" -v s="$2" 'BEGIN { print c - n * 0.6 * s / 2 }')" "$4" "$5"; }
datauri() { printf 'data:image/png;base64,%s' "$(base64 < "$1" | tr -d '\n')"; }

# ---- banner -----------------------------------------------------------------
cat > "$ASSETS/banner.svg" <<SVG
<svg xmlns="http://www.w3.org/2000/svg" width="1280" height="640" viewBox="0 0 1280 640">
  <defs>
    <pattern id="grid" width="32" height="32" patternUnits="userSpaceOnUse">
      <path d="M 32 0 H 0 V 32" fill="none" stroke="#E8EDE7" stroke-opacity="0.035" stroke-width="1"/>
    </pattern>
    <clipPath id="tile"><rect x="92" y="198" width="96" height="96" rx="20"/></clipPath>
    <clipPath id="shot"><rect x="620" y="131" width="604" height="378" rx="6"/></clipPath>
    <filter id="glow" x="-20%" y="-20%" width="140%" height="140%"><feGaussianBlur stdDeviation="22"/></filter>
  </defs>
  <rect width="1280" height="640" fill="#0A0C0B"/>
  <rect width="1280" height="640" fill="url(#grid)"/>

  <image x="84" y="190" width="112" height="112" clip-path="url(#tile)" href="$(datauri "$ASSETS/logo-512.png")"/>
  <path fill="#E8EDE7" d="$(text SemiBold 76 84 400 SexyIRC)"/>
  <rect x="411" y="347" width="40" height="56" fill="#7EE08A"/>
  <path fill="#8B948C" d="$(text Regular 15 86 450 'IRC moderno · scripts y dcc · hecho para el teclado')"/>

  <rect x="612" y="123" width="620" height="394" rx="12" fill="#7EE08A" fill-opacity="0.07" filter="url(#glow)"/>
  <rect x="612.5" y="123.5" width="619" height="393" rx="12" fill="#0F1311" stroke="#1E2320"/>
  <image x="620" y="131" width="604" height="378" preserveAspectRatio="none" clip-path="url(#shot)" href="$(datauri "$SHOTS/main.png")"/>
  <rect x="620.5" y="131.5" width="603" height="377" rx="6" fill="none" stroke="#2E3530"/>
</svg>
SVG

rsvg-convert -w 1280 -h 640 "$ASSETS/banner.svg" -o "$ASSETS/banner.png"
echo "==> README visuals regenerated in docs/assets/"
