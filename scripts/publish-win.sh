#!/usr/bin/env bash
# Builds a self-contained single-file Windows exe into artifacts/publish/.
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh

dotnet publish src/HarvestThis.Tray -c Release -r win-x64 --self-contained \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o artifacts/publish/win-x64
cp LICENSE THIRD_PARTY_NOTICES.md artifacts/publish/win-x64/
cp -r licenses artifacts/publish/win-x64/
echo "Output: artifacts/publish/win-x64/HarvestThis.exe"
echo "Run from WSL:  explorer.exe \"\$(wslpath -w artifacts/publish/win-x64)\""
