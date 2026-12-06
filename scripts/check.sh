#!/usr/bin/env bash
# The gate for "done": build (warnings are errors), test, verify formatting.
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh

dotnet build --nologo -v quiet
dotnet test --no-build --nologo -v quiet
dotnet format --verify-no-changes --no-restore
echo "check.sh: all green"
