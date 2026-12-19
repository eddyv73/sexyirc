#!/usr/bin/env bash
# Builds SexyIRC for the Mac App Store: a sandboxed, Apple-silicon (arm64) SexyIRC.app and, signed for distribution,
# the installer package App Store Connect takes. See docs/appstore-build.md.
#
#   tools/publish-appstore.sh             store build -> binario/appstore/SexyIRC.app + SexyIRC-<version>.pkg
#   tools/publish-appstore.sh --dev       local test build: same bundle and sandbox entitlements, signed ad-hoc (or
#                                         with APPSTORE_APP_IDENTITY), no profile, no .pkg -> binario/appstore-dev/
#   tools/publish-appstore.sh --validate  store build, then `altool --validate-app` (needs the API key variables)
#   tools/publish-appstore.sh --upload    store build, then `altool --upload-package` (needs the API key variables)
#   --out <dir>                           output folder instead of binario/appstore[-dev]
#
# Store build environment (never commit these values):
#   APPSTORE_APP_IDENTITY        "Apple Distribution: <name> (<team>)" or "3rd Party Mac Developer Application: …"
#   APPSTORE_INSTALLER_IDENTITY  "3rd Party Mac Developer Installer: <name> (<team>)" (Mac Installer Distribution)
#   APPSTORE_PROFILE             path to the Mac App Store .provisionprofile for dev.sexyirc.app
#   APPSTORE_VERSION             optional CFBundleShortVersionString for the store (default: the csproj Version)
#   APPSTORE_BUILD_NUMBER        optional CFBundleVersion (must grow with every upload; default: the csproj Version)
#   APPSTORE_MIN_MACOS           optional LSMinimumSystemVersion (default 13.0; arm64-only needs 13.0 or later)
#   APPSTORE_API_KEY, APPSTORE_API_ISSUER   App Store Connect API key id and issuer id (for --validate/--upload;
#                                altool reads the key from ~/.appstoreconnect/private_keys/AuthKey_<id>.p8)
#
# Why arm64 only: the app is a .NET single-file executable, whose bundled assemblies sit at file offsets that `lipo`
# would move, so it cannot be merged into a universal binary; the Mac App Store accepts arm64-only apps that require
# macOS 13 or later. The native libraries (Skia, HarfBuzz, Avalonia) ship universal from NuGet and are kept as they are.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
APP_PROJECT="$ROOT/src/SexyIRC.App/SexyIRC.App.csproj"
ENTITLEMENTS="$ROOT/packaging/macos/SexyIRC.entitlements"
BUNDLE_ID="dev.sexyirc.app"
RID="osx-arm64"

MODE="store"
ACTION=""
OUT=""
while (($#)); do
  case "$1" in
    --dev) MODE="dev" ;;
    --validate) ACTION="validate" ;;
    --upload) ACTION="upload" ;;
    --out) OUT="$2"; shift ;;
    -h|--help) sed -n '2,25p' "$0"; exit 0 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done
if [[ "$MODE" == "dev" && -n "$ACTION" ]]; then echo "--validate/--upload need the store build (no --dev)" >&2; exit 2; fi

die() { echo "error: $*" >&2; exit 1; }
for tool in codesign iconutil sips plutil xattr; do command -v "$tool" >/dev/null || die "$tool not found (macOS only)"; done

VERSION="${APPSTORE_VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$APP_PROJECT" | head -1)}"
[[ -n "$VERSION" ]] || die "no <Version> in $APP_PROJECT"
BUILD_NUMBER="${APPSTORE_BUILD_NUMBER:-$VERSION}"
MIN_MACOS="${APPSTORE_MIN_MACOS:-13.0}"

if [[ "$MODE" == "store" ]]; then
  [[ -n "${APPSTORE_APP_IDENTITY:-}" ]] || die "set APPSTORE_APP_IDENTITY (Apple Distribution certificate)"
  [[ -n "${APPSTORE_INSTALLER_IDENTITY:-}" ]] || die "set APPSTORE_INSTALLER_IDENTITY (Mac Installer Distribution certificate)"
  [[ -f "${APPSTORE_PROFILE:-}" ]] || die "set APPSTORE_PROFILE to the Mac App Store .provisionprofile"
  OUT="${OUT:-$ROOT/binario/appstore}"
  SIGN_IDENTITY="$APPSTORE_APP_IDENTITY"
else
  OUT="${OUT:-$ROOT/binario/appstore-dev}"
  SIGN_IDENTITY="${APPSTORE_APP_IDENTITY:--}"          # "-" = ad-hoc: enough to run the sandboxed app on this Mac
fi

STAGING="$(mktemp -d)"
trap 'rm -rf "$STAGING"' EXIT
mkdir -p "$OUT"
# Spotlight/Launchpad must not index the built bundles (each would show up as one more installed SexyIRC).
[[ "$OUT" == "$ROOT/binario/"* ]] && touch "$ROOT/binario/.metadata_never_index"

# ---- publish ------------------------------------------------------------------------------------------------------
# Single-file executable with the managed code inside; the native libraries stay separate files (no self-extraction
# at run time) so they can live, signed, in Contents/Frameworks (Program.cs loads them from there).
echo "==> dotnet publish $RID ($VERSION, build $BUILD_NUMBER)"
PUB="$STAGING/publish"
dotnet publish "$APP_PROJECT" -c Release -r "$RID" --self-contained true -p:DebugType=none -p:Version="$VERSION" \
  -p:IncludeNativeLibrariesForSelfExtract=false -o "$PUB" --nologo -v quiet

# ---- bundle -------------------------------------------------------------------------------------------------------
APP="$OUT/SexyIRC.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Frameworks" "$APP/Contents/Resources"
for f in "$PUB"/*; do
  name="$(basename "$f")"
  case "$name" in
    sexyirc) cp "$f" "$APP/Contents/MacOS/sexyirc"; chmod 755 "$APP/Contents/MacOS/sexyirc" ;;
    *.dylib) cp "$f" "$APP/Contents/Frameworks/$name"; chmod 755 "$APP/Contents/Frameworks/$name" ;;
    *) die "unexpected publish output: $name (Contents/MacOS may only hold Mach-O executables)" ;;
  esac
done
cp "$ROOT/COPYING" "$ROOT/THIRD-PARTY-NOTICES.md" "$APP/Contents/Resources/"

# Icon: the store wants 512x512@2x (1024 px) in the .icns, so the tile is rendered at 1024 from the 600 px logo
# (same crop as tools/app-icon.sh, scaled).
echo "==> icon"
dotnet build "$ROOT/tools/SexyIRC.ArtMaker" -c Release --nologo -v quiet -o "$STAGING/ArtMaker" >/dev/null
TILE="$STAGING/icon-1024.png"
"$STAGING/ArtMaker/SexyIRC.ArtMaker" tile "$ROOT/docs/assets/logo.png" "$TILE" 1024 39 38 521 150 80
ICONSET="$STAGING/SexyIRC.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$TILE" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
  sips -z $((size * 2)) $((size * 2)) "$TILE" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/SexyIRC.icns"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>SexyIRC</string>
  <key>CFBundleDisplayName</key><string>SexyIRC</string>
  <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
  <key>CFBundleVersion</key><string>$BUILD_NUMBER</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>sexyirc</string>
  <key>CFBundleIconFile</key><string>SexyIRC</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleDevelopmentRegion</key><string>es</string>
  <key>CFBundleSupportedPlatforms</key><array><string>MacOSX</string></array>
  <key>LSApplicationCategoryType</key><string>public.app-category.social-networking</string>
  <key>LSMinimumSystemVersion</key><string>$MIN_MACOS</string>
  <key>LSArchitecturePriority</key><array><string>arm64</string></array>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
  <key>NSHumanReadableCopyright</key><string>© 2026 eddyv73</string>
  <key>NSLocalNetworkUsageDescription</key><string>SexyIRC se conecta a servidores IRC y transfiere archivos DCC en tu red local.</string>
  <key>ITSAppUsesNonExemptEncryption</key><false/>
</dict>
</plist>
PLIST
plutil -lint "$APP/Contents/Info.plist" >/dev/null

# ---- entitlements and profile -------------------------------------------------------------------------------------
ENT="$STAGING/SexyIRC.entitlements"
cp "$ENTITLEMENTS" "$ENT"
if [[ "$MODE" == "store" ]]; then
  cp "$APPSTORE_PROFILE" "$APP/Contents/embedded.provisionprofile"
  # The signature must carry the profile's application and team identifiers (Xcode adds them the same way).
  security cms -D -i "$APPSTORE_PROFILE" > "$STAGING/profile.plist"
  APP_ID="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.application-identifier' "$STAGING/profile.plist")"
  TEAM_ID="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.developer.team-identifier' "$STAGING/profile.plist")"
  [[ "$APP_ID" == "$TEAM_ID.$BUNDLE_ID" ]] || die "the profile is for $APP_ID, not $TEAM_ID.$BUNDLE_ID"
  /usr/libexec/PlistBuddy -c "Add :com.apple.application-identifier string $APP_ID" "$ENT"
  /usr/libexec/PlistBuddy -c "Add :com.apple.developer.team-identifier string $TEAM_ID" "$ENT"
fi

# ---- sign: inner code first, then the bundle ----------------------------------------------------------------------
echo "==> codesign ($([[ "$SIGN_IDENTITY" == "-" ]] && echo ad-hoc || echo identity))"
xattr -cr "$APP"
for lib in "$APP"/Contents/Frameworks/*.dylib; do
  codesign --force --timestamp=none --sign "$SIGN_IDENTITY" "$lib"
done
codesign --force --timestamp=none --entitlements "$ENT" --sign "$SIGN_IDENTITY" "$APP/Contents/MacOS/sexyirc"
codesign --force --timestamp=none --entitlements "$ENT" --sign "$SIGN_IDENTITY" "$APP"
codesign --verify --strict --deep --verbose=1 "$APP"
codesign -d --entitlements - --xml "$APP" 2>/dev/null | plutil -p - | sed 's/^/    /'

if [[ "$MODE" == "dev" ]]; then
  echo "==> done: $APP"
  echo "    run it with: open -n \"$APP\"   (container: ~/Library/Containers/$BUNDLE_ID)"
  exit 0
fi

# ---- installer package --------------------------------------------------------------------------------------------
PKG="$OUT/SexyIRC-$VERSION.pkg"
echo "==> productbuild $PKG"
rm -f "$PKG"
productbuild --component "$APP" /Applications --sign "$APPSTORE_INSTALLER_IDENTITY" "$PKG"
pkgutil --check-signature "$PKG" | head -3

if [[ -n "$ACTION" ]]; then
  [[ -n "${APPSTORE_API_KEY:-}" && -n "${APPSTORE_API_ISSUER:-}" ]] || die "set APPSTORE_API_KEY and APPSTORE_API_ISSUER"
  if [[ "$ACTION" == "validate" ]]; then
    xcrun altool --validate-app "$PKG" -t macos --api-key "$APPSTORE_API_KEY" --api-issuer "$APPSTORE_API_ISSUER"
  else
    xcrun altool --upload-package "$PKG" -t macos --api-key "$APPSTORE_API_KEY" --api-issuer "$APPSTORE_API_ISSUER"
  fi
fi
echo "==> done: $PKG"
