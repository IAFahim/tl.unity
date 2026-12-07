#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root/external/tl-kinds"
dotnet build "$root/tools/Tl.Unity.Fixtures" -c Release --nologo
dotnet run --no-build --project "$root/tools/Tl.Unity.Fixtures" -c Release -- "$root" "$@"
