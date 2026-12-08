#!/usr/bin/env bash
# Regenerates the README visuals in docs/assets/ (needs the .NET 10 SDK and rsvg-convert):
#   screenshots/{main,main-amber,palette,search,dialog}.png   rendered headless from the demo content
#   screenshots/{palette,history,accent}.gif                  animations, frames rendered headless
#   banner.svg/.png (1280x640), bouncer.svg/.png (1200x500)   text set as IBM Plex Mono outlines, images embedded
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
  <path fill="#8B948C" d="$(text Regular 15 86 450 'IRC moderno · bouncer integrado · hecho para el teclado')"/>

  <rect x="612" y="123" width="620" height="394" rx="12" fill="#7EE08A" fill-opacity="0.07" filter="url(#glow)"/>
  <rect x="612.5" y="123.5" width="619" height="393" rx="12" fill="#0F1311" stroke="#1E2320"/>
  <image x="620" y="131" width="604" height="378" preserveAspectRatio="none" clip-path="url(#shot)" href="$(datauri "$SHOTS/main.png")"/>
  <rect x="620.5" y="131.5" width="603" height="377" rx="6" fill="none" stroke="#2E3530"/>
</svg>
SVG

# ---- bouncer diagram ----------------------------------------------------------
cat > "$ASSETS/bouncer.svg" <<SVG
<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="500" viewBox="0 0 1200 500">
  <rect width="1200" height="500" fill="#0A0C0B"/>
  <g fill="none" stroke="#7EE08A" stroke-width="3" stroke-linecap="round" stroke-linejoin="round">
    <!-- laptop, asleep -->
    <rect x="145" y="140" width="170" height="120" rx="8"/>
    <rect x="158" y="153" width="144" height="94" rx="3"/>
    <path d="M 238 180 A 22 22 0 1 0 254 216 A 18 18 0 0 1 238 180 Z"/>
    <path d="M 128 270 H 332 L 356 290 Q 358 296 352 296 H 108 Q 102 296 104 290 Z"/>
    <path d="M 205 270 V 277 H 255 V 270"/>

    <path d="M 372 218 H 538" stroke-dasharray="12 10"/>

    <!-- bouncer: a small single-board computer -->
    <rect x="550" y="170" width="96" height="96" rx="6"/>
    <rect x="574" y="194" width="48" height="48" rx="3"/>
    <rect x="584" y="204" width="28" height="28" rx="2"/>
    <circle cx="562" cy="182" r="4"/><circle cx="634" cy="182" r="4"/>
    <circle cx="562" cy="254" r="4"/><circle cx="634" cy="254" r="4"/>
    <path d="M 572 170 V 154 M 586 170 V 154 M 600 170 V 154 M 614 170 V 154 M 628 170 V 154"/>
    <path d="M 572 266 V 282 M 586 266 V 282 M 600 266 V 282 M 614 266 V 282 M 628 266 V 282"/>
    <rect x="646" y="202" width="14" height="32" rx="2"/>

    <path d="M 660 218 H 842"/>

    <!-- IRC: a cluster of chat bubbles -->
    <g fill="#0A0C0B">
      <ellipse cx="968" cy="160" rx="48" ry="32"/>
      <path d="M 1027.0 244.6 A 58 40 0 1 1 1053.0 234.3 L 1050 262 Z"/>
      <path d="M 861.2 256.3 A 62 40 0 1 1 889.0 266.6 L 868 284 Z"/>
    </g>
  </g>
  <g fill="#8B948C">
    <path d="$(centered Regular 22 230 372 'laptop dormida')"/>
    <path d="$(centered Regular 22 598 372 bouncer)"/>
    <path d="$(centered Regular 22 958 372 IRC)"/>
  </g>
</svg>
SVG

rsvg-convert -w 1280 -h 640 "$ASSETS/banner.svg" -o "$ASSETS/banner.png"
rsvg-convert -w 1200 -h 500 "$ASSETS/bouncer.svg" -o "$ASSETS/bouncer.png"
echo "==> README visuals regenerated in docs/assets/"
