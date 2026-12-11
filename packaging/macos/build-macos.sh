#!/usr/bin/env bash
set -euo pipefail

# Builds, packages, and signs WardType.app (+ .zip & .dmg) for macOS Apple Silicon (osx-arm64) or Intel (osx-x64).
# Usage:
#   ./packaging/macos/build-macos.sh [--runtime osx-arm64|osx-x64] [--version 1.0.0] [--output dist/macos] [--portable] [--skip-tests] [--no-dmg] [--no-zip]

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

HOST_ARCH="$(uname -m)"
if [[ "${HOST_ARCH}" == "arm64" ]]; then
  RUNTIME="osx-arm64"
else
  RUNTIME="osx-x64"
fi

CONFIGURATION="Release"
OUTPUT_DIR="${REPO_ROOT}/dist/macos"
SELF_CONTAINED="true"
SKIP_TESTS="false"
CREATE_DMG="true"
CREATE_ZIP="true"
VERSION=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --runtime|-r)
      RUNTIME="$2"
      shift 2
      ;;
    --version|-v)
      VERSION="$2"
      shift 2
      ;;
    --output|-o)
      OUTPUT_DIR="$2"
      shift 2
      ;;
    --configuration|-c)
      CONFIGURATION="$2"
      shift 2
      ;;
    --portable)
      SELF_CONTAINED="false"
      shift
      ;;
    --self-contained)
      SELF_CONTAINED="true"
      shift
      ;;
    --skip-tests)
      SKIP_TESTS="true"
      shift
      ;;
    --no-dmg)
      CREATE_DMG="false"
      shift
      ;;
    --no-zip)
      CREATE_ZIP="false"
      shift
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 1
      ;;
  esac
done

if [[ "${RUNTIME}" != "osx-arm64" && "${RUNTIME}" != "osx-x64" ]]; then
  echo "Error: --runtime must be 'osx-arm64' or 'osx-x64' (got '${RUNTIME}')." >&2
  exit 1
fi

if [[ -z "${VERSION}" ]]; then
  VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "${REPO_ROOT}/Directory.Build.props" | head -n 1 | tr -d '[:space:]')"
  VERSION="${VERSION:-1.0.0}"
fi
CLEAN_VERSION="${VERSION#v}"
BUNDLE_VERSION="${CLEAN_VERSION%%[-+]*}"

echo "==> Building WardType v${CLEAN_VERSION} for ${RUNTIME} (SelfContained=${SELF_CONTAINED})"

if [[ "${SKIP_TESTS}" != "true" ]]; then
  dotnet test "${REPO_ROOT}/WardType.sln" -c "${CONFIGURATION}" --filter "FullyQualifiedName!~DualDevice_Sync_Merges" --nologo
fi

mkdir -p "${OUTPUT_DIR}"
OUTPUT_DIR="$(cd "${OUTPUT_DIR}" && pwd)"

WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/wardtype-macos-XXXXXX")"
trap 'rm -rf "${WORK_DIR}"' EXIT

PUBLISH_DIR="${WORK_DIR}/publish"
APP_BUNDLE="${WORK_DIR}/WardType.app"
CONTENTS_DIR="${APP_BUNDLE}/Contents"
MACOS_DIR="${CONTENTS_DIR}/MacOS"
RESOURCES_DIR="${CONTENTS_DIR}/Resources"

dotnet publish "${REPO_ROOT}/src/WardType.App/WardType.App.csproj" \
  -c "${CONFIGURATION}" \
  -r "${RUNTIME}" \
  --self-contained "${SELF_CONTAINED}" \
  -p:Version="${CLEAN_VERSION}" \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=embedded \
  -p:UseAppHost=true \
  -o "${PUBLISH_DIR}" \
  --nologo

mkdir -p "${MACOS_DIR}" "${RESOURCES_DIR}"
cp -R "${PUBLISH_DIR}/"* "${MACOS_DIR}/"
cp "${REPO_ROOT}/LICENSE" "${RESOURCES_DIR}/LICENSE"
if [[ "${EnableWardTypePro:-}" != "false" && -f "${REPO_ROOT}/src/WardType.Pro/LICENSE-COMMERCIAL" ]]; then
  cp "${REPO_ROOT}/src/WardType.Pro/LICENSE-COMMERCIAL" "${RESOURCES_DIR}/LICENSE-COMMERCIAL"
fi
chmod +x "${MACOS_DIR}/WardType"

# Build genuine multi-resolution Retina .icns icon from brand artwork
ICON_PNG="${SCRIPT_DIR}/WardType.png"
ICONSET_DIR="${WORK_DIR}/WardType.iconset"
mkdir -p "${ICONSET_DIR}"

if command -v sips >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1 && [[ -f "${ICON_PNG}" ]]; then
  sips -z 16 16     "${ICON_PNG}" --out "${ICONSET_DIR}/icon_16x16.png"      >/dev/null
  sips -z 32 32     "${ICON_PNG}" --out "${ICONSET_DIR}/icon_16x16@2x.png"   >/dev/null
  sips -z 32 32     "${ICON_PNG}" --out "${ICONSET_DIR}/icon_32x32.png"      >/dev/null
  sips -z 64 64     "${ICON_PNG}" --out "${ICONSET_DIR}/icon_32x32@2x.png"   >/dev/null
  sips -z 128 128   "${ICON_PNG}" --out "${ICONSET_DIR}/icon_128x128.png"    >/dev/null
  sips -z 256 256   "${ICON_PNG}" --out "${ICONSET_DIR}/icon_128x128@2x.png" >/dev/null
  sips -z 256 256   "${ICON_PNG}" --out "${ICONSET_DIR}/icon_256x256.png"    >/dev/null
  sips -z 512 512   "${ICON_PNG}" --out "${ICONSET_DIR}/icon_256x256@2x.png" >/dev/null
  sips -z 512 512   "${ICON_PNG}" --out "${ICONSET_DIR}/icon_512x512.png"    >/dev/null
  cp "${ICON_PNG}"                      "${ICONSET_DIR}/icon_512x512@2x.png"
  iconutil -c icns "${ICONSET_DIR}" -o "${RESOURCES_DIR}/WardType.icns"
fi

# Populate Info.plist
sed "s/__VERSION__/${BUNDLE_VERSION}/g" "${SCRIPT_DIR}/Info.plist.template" > "${CONTENTS_DIR}/Info.plist"

# Code sign bundle (uses Developer ID if MACOS_SIGN_IDENTITY is provided, otherwise ad-hoc signs for Apple Silicon)
if command -v codesign >/dev/null 2>&1; then
  if [[ -n "${MACOS_SIGN_IDENTITY:-}" ]]; then
    echo "==> Signing WardType.app with Developer ID: ${MACOS_SIGN_IDENTITY}"
    codesign --force --deep --options runtime --timestamp --sign "${MACOS_SIGN_IDENTITY}" "${APP_BUNDLE}"
  else
    echo "==> Ad-hoc signing WardType.app for local / Apple Silicon execution"
    codesign --force --deep --sign - "${APP_BUNDLE}"
  fi
  codesign --verify --deep --strict "${APP_BUNDLE}"
fi

# Copy finalized .app bundle into output directory
rm -rf "${OUTPUT_DIR}/WardType.app"
cp -R "${APP_BUNDLE}" "${OUTPUT_DIR}/WardType.app"

ARTIFACT_BASE="WardType-${VERSION}-macos-${RUNTIME#osx-}"
if [[ "${CREATE_ZIP}" == "true" ]]; then
  ZIP_PATH="${OUTPUT_DIR}/${ARTIFACT_BASE}.zip"
  rm -f "${ZIP_PATH}"

  if command -v ditto >/dev/null 2>&1; then
    ditto -c -k --sequesterRsrc --keepParent "${APP_BUNDLE}" "${ZIP_PATH}"
  else
    (cd "${WORK_DIR}" && zip -qry "${ZIP_PATH}" "WardType.app")
  fi

  echo "==> Created ZIP: ${ZIP_PATH}"
fi

if [[ "${CREATE_DMG}" == "true" ]] && command -v hdiutil >/dev/null 2>&1; then
  # hdiutil create -srcfolder sizes the temporary image itself and then fails with "No space left on
  # device" on GitHub's runners even with 129Gi free, because the copy does not fit the image it made.
  # Build it explicitly instead: a fixed-size read/write image, ditto into it, then convert to UDZO.
  # The staging folder and hdiutil's own scratch files stay inside the output directory (same volume
  # as the artifact) instead of the system temp volume.
  DMG_STAGE="${OUTPUT_DIR}/dmg-stage"
  DMG_TMP="${OUTPUT_DIR}/.dmg-tmp"
  DMG_RAW="${DMG_TMP}/${ARTIFACT_BASE}-rw.dmg"
  DMG_MOUNT="${DMG_TMP}/mount"
  DMG_PATH="${OUTPUT_DIR}/${ARTIFACT_BASE}.dmg"

  rm -rf "${DMG_STAGE}" "${DMG_TMP}"
  mkdir -p "${DMG_STAGE}" "${DMG_TMP}"
  cp -R "${APP_BUNDLE}" "${DMG_STAGE}/WardType.app"

  staging_mb="$(du -sm "${DMG_STAGE}" | cut -f1)"
  image_mb=$(( staging_mb + 40 ))
  echo "==> DMG staging ${staging_mb}MB, read/write image ${image_mb}MB in ${DMG_TMP} (free: $(df -h "${OUTPUT_DIR}" | awk 'NR==2 {print $4}'))"

  export TMPDIR="${DMG_TMP}"
  if ! hdiutil create -size "${image_mb}m" -fs HFS+ -volname "WardType" -type UDIF "${DMG_RAW}" >/dev/null; then
    echo "==> hdiutil create failed; space report:" >&2
    df -h "${OUTPUT_DIR}" >&2 || true
    exit 1
  fi
  if ! hdiutil attach "${DMG_RAW}" -nobrowse -quiet -mountpoint "${DMG_MOUNT}"; then
    echo "==> hdiutil attach failed; space report:" >&2
    df -h "${OUTPUT_DIR}" >&2 || true
    exit 1
  fi
  if ! ditto "${DMG_STAGE}/WardType.app" "${DMG_MOUNT}/WardType.app"; then
    echo "==> ditto into the image failed (image too small?); space report:" >&2
    df -h "${DMG_MOUNT}" >&2 || true
    hdiutil detach "${DMG_MOUNT}" -quiet || true
    exit 1
  fi
  ln -s /Applications "${DMG_MOUNT}/Applications"
  sync
  hdiutil detach "${DMG_MOUNT}" -quiet >/dev/null

  rm -f "${DMG_PATH}"
  if ! hdiutil convert "${DMG_RAW}" -format UDZO -o "${DMG_PATH}" >/dev/null; then
    echo "==> hdiutil convert failed; space report:" >&2
    df -h "${OUTPUT_DIR}" >&2 || true
    exit 1
  fi

  rm -rf "${DMG_STAGE}" "${DMG_TMP}"
  echo "==> Created DMG: ${DMG_PATH}"
fi