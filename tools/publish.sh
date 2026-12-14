#!/usr/bin/env bash
# Publishes self-contained single-file binaries into binario/ (gitignored; marked .metadata_never_index):
#   binario/bouncer/<rid>/sexyirc-bouncer        linux-arm64, linux-x64, osx-arm64, osx-x64
#   binario/windows-x64/sexyirc.exe
#   binario/linux-x64/sexyirc (+ sexyirc-bouncer)
#   binario/linux-arm64/sexyirc (+ sexyirc-bouncer)
#   binario/macos-arm64/SexyIRC.app, binario/macos-x64/SexyIRC.app (sexyirc-bouncer in Contents/MacOS/)
#   binario/release/   archives for a GitHub release, each with COPYING and THIRD-PARTY-NOTICES.md:
#     SexyIRC-macos-{arm64,x64}.zip, sexyirc-linux-{x64,arm64}.tar.gz, sexyirc-windows-x64.zip,
#     sexyirc-bouncer-{linux-arm64,linux-x64,osx-arm64,osx-x64}.tar.gz
# The app ships the bouncer next to its own executable for the "local bouncer" mode (not on Windows).
#
# Usage: tools/publish.sh            (run from anywhere; needs the .NET 10 SDK)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT="$ROOT/binario"
BOUNCER_PROJECT="$ROOT/src/SexyIRC.Bouncer/SexyIRC.Bouncer.csproj"
APP_PROJECT="$ROOT/src/SexyIRC.App/SexyIRC.App.csproj"
VERSION="0.2.0"
BOUNCER_RIDS=(linux-arm64 linux-x64 osx-arm64 osx-x64)

STAGING="$(mktemp -d)"
trap 'rm -rf "$STAGING"' EXIT

# Keep Spotlight (and so Launchpad / "Open With") from indexing the built SexyIRC.app bundles under binario/:
# otherwise every build shows up as one more installed SexyIRC.
mkdir -p "$OUT"
touch "$OUT/.metadata_never_index"

publish() { # <project> <rid> <output dir>
  dotnet publish "$1" -c Release -r "$2" --self-contained true -p:DebugType=none -p:Version="$VERSION" -o "$3" --nologo -v quiet
}

# Ad-hoc signature so the binaries run on Apple Silicon; a no-op where codesign is unavailable.
adhoc_sign() {
  if command -v codesign >/dev/null 2>&1; then codesign --force --sign - "$1" >/dev/null 2>&1; fi
}

# macOS icon from docs/assets/logo-icon.png (512 px, transparent corners; tools/app-icon.sh makes it): an iconset
# from 16 to 512 px packed by iconutil (no 512@2x: the source is not upscaled). Needs sips/iconutil, so macOS only.
ICNS=""
if command -v iconutil >/dev/null 2>&1 && command -v sips >/dev/null 2>&1; then
  iconset="$STAGING/SexyIRC.iconset"
  icon="$ROOT/docs/assets/logo-icon.png"
  mkdir -p "$iconset"
  for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$icon" --out "$iconset/icon_${size}x${size}.png" >/dev/null
    if ((size < 512)); then
      sips -z $((size * 2)) $((size * 2)) "$icon" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
    fi
  done
  ICNS="$STAGING/SexyIRC.icns"
  iconutil -c icns "$iconset" -o "$ICNS"
else
  echo "warning: iconutil/sips not found, the .app bundles get no icon" >&2
fi

# ---- bouncer --------------------------------------------------------------
for rid in "${BOUNCER_RIDS[@]}"; do
  echo "==> bouncer $rid"
  dest="$OUT/bouncer/$rid"
  rm -rf "$dest"
  publish "$BOUNCER_PROJECT" "$rid" "$dest"
done

# ---- app ------------------------------------------------------------------
publish_app() { # <rid> <executable name>; prints the staged executable path
  local stage="$STAGING/app-$1"
  publish "$APP_PROJECT" "$1" "$stage" >&2
  echo "$stage/$2"
}

echo "==> app win-x64"
exe="$(publish_app win-x64 sexyirc.exe)"
mkdir -p "$OUT/windows-x64"
cp "$exe" "$OUT/windows-x64/sexyirc.exe"

for rid in linux-x64 linux-arm64; do
  echo "==> app $rid"
  exe="$(publish_app "$rid" sexyirc)"
  dest="$OUT/$rid"
  rm -rf "$dest"
  mkdir -p "$dest"
  cp "$exe" "$dest/sexyirc"
  cp "$OUT/bouncer/$rid/sexyirc-bouncer" "$dest/sexyirc-bouncer"
  chmod +x "$dest/sexyirc" "$dest/sexyirc-bouncer"
done

for arch in arm64 x64; do
  rid="osx-$arch"
  echo "==> app $rid"
  exe="$(publish_app "$rid" sexyirc)"
  app="$OUT/macos-$arch/SexyIRC.app"
  rm -rf "$app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  cp "$exe" "$app/Contents/MacOS/sexyirc"
  cp "$OUT/bouncer/$rid/sexyirc-bouncer" "$app/Contents/MacOS/sexyirc-bouncer"
  chmod +x "$app/Contents/MacOS/sexyirc" "$app/Contents/MacOS/sexyirc-bouncer"
  if [[ -n "$ICNS" ]]; then cp "$ICNS" "$app/Contents/Resources/SexyIRC.icns"; fi
  cp "$ROOT/COPYING" "$app/Contents/Resources/COPYING"
  cp "$ROOT/THIRD-PARTY-NOTICES.md" "$app/Contents/Resources/THIRD-PARTY-NOTICES.md"
  cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>SexyIRC</string>
  <key>CFBundleDisplayName</key><string>SexyIRC</string>
  <key>CFBundleIdentifier</key><string>dev.sexyirc.app</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>sexyirc</string>
  <key>CFBundleIconFile</key><string>SexyIRC</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSLocalNetworkUsageDescription</key><string>SexyIRC se conecta a servidores IRC y bouncers de tu red local.</string>
</dict>
</plist>
PLIST
  # Nested executable first, then the bundle (which seals Info.plist and Contents/MacOS).
  adhoc_sign "$app/Contents/MacOS/sexyirc-bouncer"
  adhoc_sign "$app"
done

# ---- release archives -------------------------------------------------------
echo "==> release archives"
REL="$OUT/release"
rm -rf "$REL"
mkdir -p "$REL"

# tarball <name> <files...>: <name>.tar.gz holding a <name>/ folder with the files, COPYING and THIRD-PARTY-NOTICES.md
tarball() {
  local name="$1" dir="$STAGING/release/$1"
  shift
  mkdir -p "$dir"
  cp "$@" "$ROOT/COPYING" "$ROOT/THIRD-PARTY-NOTICES.md" "$dir/"
  # COPYFILE_DISABLE: no macOS ._ metadata files in the tarballs.
  COPYFILE_DISABLE=1 tar -czf "$REL/$name.tar.gz" -C "$STAGING/release" "$name"
}

for arch in arm64 x64; do
  # ditto keeps the bundle intact (symlinks, permissions); no ._ files for the system-managed extended attributes.
  if command -v ditto >/dev/null 2>&1; then
    ditto -c -k --keepParent --norsrc --noextattr "$OUT/macos-$arch/SexyIRC.app" "$REL/SexyIRC-macos-$arch.zip"
  else
    (cd "$OUT/macos-$arch" && zip -qry "$REL/SexyIRC-macos-$arch.zip" SexyIRC.app)
  fi
done
for rid in linux-x64 linux-arm64; do
  tarball "sexyirc-$rid" "$OUT/$rid/sexyirc" "$OUT/$rid/sexyirc-bouncer"
done
mkdir -p "$STAGING/release/sexyirc-windows-x64"
cp "$OUT/windows-x64/sexyirc.exe" "$ROOT/COPYING" "$ROOT/THIRD-PARTY-NOTICES.md" "$STAGING/release/sexyirc-windows-x64/"
(cd "$STAGING/release" && zip -qr "$REL/sexyirc-windows-x64.zip" sexyirc-windows-x64)
for rid in "${BOUNCER_RIDS[@]}"; do
  tarball "sexyirc-bouncer-$rid" "$OUT/bouncer/$rid/sexyirc-bouncer"
done

echo "==> done"
for rid in "${BOUNCER_RIDS[@]}"; do file "$OUT/bouncer/$rid/sexyirc-bouncer"; done
ls -l "$REL"
