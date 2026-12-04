#!/usr/bin/env bash
# Cross-build the Windows 11 agent and its NSIS installer from Linux or CI.
# Requires the .NET 10 SDK (pinned by windows/global.json) and, for the
# installer, NSIS 3 (makensis).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

VERSION="${VERSION:-0.2.0}"
DOTNET="${DOTNET:-dotnet}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

# A user-local NSIS unpack (as used in this repo's Linux build) is picked up
# automatically; a normal system makensis works without it.
if [[ -z "${NSISDIR:-}" && -d "$HOME/.local/nsis/usr/share/nsis" ]]; then
  export NSISDIR="$HOME/.local/nsis/usr/share/nsis"
  export PATH="$HOME/.local/nsis/usr/bin:$PATH"
fi

echo "== Core smoke suite =="
"$DOTNET" run --project tests/AICreditPulse.Core.Smoke/AICreditPulse.Core.Smoke.csproj -c Release

echo "== Publish self-contained win-x64 (folder, ReadyToRun) =="
rm -rf dist/publish
"$DOTNET" publish src/AICreditPulse.App/AICreditPulse.App.csproj \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -p:EnableWindowsTargeting=true \
  -p:Version="$VERSION" \
  -o dist/publish
find dist/publish -name '*.pdb' -delete

echo "== Install manifest =="
# Files first, then directories deepest-first (trailing "\" = directory). The
# installer and uninstaller delete exactly these paths and nothing else.
(
  cd dist/publish
  find . -type f | sed 's#^\./##' | LC_ALL=C sort | tr '/' '\\'
  find . -mindepth 1 -type d | sed 's#^\./##' \
    | awk -F/ '{ print NF "\t" $0 }' | LC_ALL=C sort -k1,1nr -k2 | cut -f2- \
    | tr '/' '\\' | sed 's#$#\\#'
) | sed 's/$/\r/' > dist/install-manifest.txt
echo "$(wc -l < dist/install-manifest.txt) entries"

if ! command -v makensis >/dev/null 2>&1; then
  echo
  echo "makensis not found — the app is in dist/publish/."
  echo "Install NSIS 3 (makensis) to build the Setup + Uninstall package."
  exit 0
fi

echo "== Build installer + uninstaller =="
makensis \
  -DAPP_VERSION="$VERSION" \
  -DPUBLISH_DIR="$ROOT/dist/publish" \
  -DMANIFEST="$ROOT/dist/install-manifest.txt" \
  -DOUT_FILE="$ROOT/dist/AI-CreditPulse-Setup-$VERSION.exe" \
  -DAPP_ICON="$ROOT/src/AICreditPulse.App/Assets/app.ico" \
  installer/AI-CreditPulse.nsi

echo "== Checksums =="
( cd dist && sha256sum "AI-CreditPulse-Setup-$VERSION.exe" publish/AICreditPulse.exe | tee SHA256SUMS-"$VERSION".txt )
