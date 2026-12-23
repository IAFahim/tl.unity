#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
tl="$1"
project="$2"
assets="$project/Assets"
rm -rf "$assets/Kernels" "$assets/Editor" "$assets/Resources"
mkdir -p "$assets/Kernels" "$assets/Editor" "$assets/Resources" "$project/Packages"
for file in "$tl"/src/Tl.Core/*.cs; do
  [ "$(basename "$file")" = AssemblyInfo.cs ] || cp "$file" "$assets/Kernels/"
done
cp "$here"/Game/*.cs "$assets/Kernels/"
cp "$here"/Editor/*.cs "$assets/Editor/"
cp "$here/expected.txt" "$assets/Resources/expected.txt"
printf '%s\n' System System.Collections.Generic System.IO System.Linq System.Threading System.Threading.Tasks | sed 's/.*/global using global::&;/' > "$assets/Kernels/ParityUsings.cs"
printf '%s\n' -langversion:latest -nullable:enable -define:TL_SIMD > "$assets/Kernels/csc.rsp"
printf '%s\n' '{ "name": "Tl.KernelParity", "references": ["Unity.Burst"], "allowUnsafeCode": true, "autoReferenced": true }' > "$assets/Kernels/Tl.KernelParity.asmdef"
echo '{ "dependencies": { "com.unity.burst": "1.8.25", "com.unity.modules.androidjni": "1.0.0" } }' > "$project/Packages/manifest.json"
echo "prepared $project from $tl"
