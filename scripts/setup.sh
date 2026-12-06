#!/usr/bin/env bash
# One-time dev setup: installs the .NET SDK (channel from global.json) to ~/.dotnet if missing.
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh

if dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
  echo ".NET 10 SDK already installed: $(dotnet --version)"
else
  tmp="$(mktemp -d)"
  curl -sSL https://dot.net/v1/dotnet-install.sh -o "$tmp/dotnet-install.sh"
  bash "$tmp/dotnet-install.sh" --channel 10.0 --install-dir "$DOTNET_ROOT"
  rm -rf "$tmp"
fi

dotnet restore
echo "Done. Add to your shell profile:  export PATH=\"\$HOME/.dotnet:\$PATH\""
