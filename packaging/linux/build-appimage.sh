#!/usr/bin/env bash
set -euo pipefail

RID="${1:-linux-x64}"
VERSION="${2:-1.0.3.4}"
BASE_UPDATE_URL="${3:-https://github.com/ademirj93/FoxyNotes/releases/latest/download}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
DESKTOP_PROJ="${REPO_ROOT}/src/FoxyNotes.Desktop/FoxyNotes.Desktop.csproj"

case "$RID" in
  linux-x64) APPIMAGE_ARCH="x86_64" ;;
  linux-arm64) APPIMAGE_ARCH="aarch64" ;;
  *) echo "RID Linux não suportado: $RID" >&2; exit 1 ;;
esac

OUT_BASE="${REPO_ROOT}/artifacts/linux/${RID}"
PUBLISH_DIR="${OUT_BASE}/publish"
APPDIR="${OUT_BASE}/FoxyNotes.AppDir"
DIST_DIR="${OUT_BASE}/dist"

rm -rf "${APPDIR}"
mkdir -p "${PUBLISH_DIR}" "${APPDIR}/usr/bin" "${APPDIR}/usr/share/applications" "${APPDIR}/usr/share/icons/hicolor/scalable/apps" "${APPDIR}/usr/share/icons/hicolor/256x256/apps" "${APPDIR}/usr/share/metainfo" "${DIST_DIR}"

if [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  FOUR_PART_VERSION="$VERSION"
else
  FOUR_PART_VERSION="${VERSION}.0"
fi

echo "==> Publicando FoxyNotes.Desktop ($RID | $VERSION)..."
dotnet restore "${DESKTOP_PROJ}" -r "${RID}"
dotnet publish "${DESKTOP_PROJ}" \
  -c Release \
  -r "${RID}" \
  --no-restore \
  --self-contained true \
  -p:Version="${VERSION}" \
  -p:AssemblyVersion="${FOUR_PART_VERSION}" \
  -p:FileVersion="${FOUR_PART_VERSION}" \
  -p:InformationalVersion="${VERSION}" \
  -o "${PUBLISH_DIR}"

cp -a "${PUBLISH_DIR}/." "${APPDIR}/usr/bin/"
chmod +x "${APPDIR}/usr/bin/FoxyNotes.Desktop"

cp "${SCRIPT_DIR}/AppRun" "${APPDIR}/AppRun"
chmod +x "${APPDIR}/AppRun"

cp "${SCRIPT_DIR}/foxynotes.desktop" "${APPDIR}/foxynotes.desktop"
cp "${SCRIPT_DIR}/foxynotes.desktop" "${APPDIR}/usr/share/applications/foxynotes.desktop"
cp "${SCRIPT_DIR}/com.foxynotes.FoxyNotes.metainfo.xml" "${APPDIR}/usr/share/metainfo/com.foxynotes.FoxyNotes.metainfo.xml"
cp "${REPO_ROOT}/packaging/assets/foxynotes.svg" "${APPDIR}/foxynotes.svg"
cp "${REPO_ROOT}/packaging/assets/foxynotes.svg" "${APPDIR}/.DirIcon"
cp "${REPO_ROOT}/packaging/assets/foxynotes.svg" "${APPDIR}/usr/share/icons/hicolor/scalable/apps/foxynotes.svg"
cp "${REPO_ROOT}/packaging/assets/foxynotes.png" "${APPDIR}/usr/share/icons/hicolor/256x256/apps/foxynotes.png"

OUT_APPIMAGE="${DIST_DIR}/FoxyNotes-${VERSION}-${APPIMAGE_ARCH}.AppImage"

if command -v appimagetool >/dev/null 2>&1; then
  echo "==> Gerando AppImage em ${OUT_APPIMAGE}..."
  ARCH="${APPIMAGE_ARCH}" appimagetool "${APPDIR}" "${OUT_APPIMAGE}"
  chmod +x "${OUT_APPIMAGE}"
  sha256sum "${OUT_APPIMAGE}" > "${OUT_APPIMAGE}.sha256"
  dotnet run --project "${REPO_ROOT}/tools/FoxyNotes.UpdateServer/FoxyNotes.UpdateServer.csproj" -- \
    generate --dir "${DIST_DIR}" --version "${VERSION}" --base-url "${BASE_UPDATE_URL}" --direct-urls --notes "Versão ${VERSION} para Linux AppImage (${APPIMAGE_ARCH})."
else
  echo "appimagetool não encontrado no PATH; AppDir montado em ${APPDIR}." >&2
fi
