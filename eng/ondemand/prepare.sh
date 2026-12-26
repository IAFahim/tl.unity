#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
[ "$#" -eq 2 ] || { echo "usage: prepare.sh <clone of tl> <Unity project>" >&2; exit 2; }
tl="$(cd "$1" && pwd)"
project="$2"
assets="$project/Assets"
rm -rf "$assets/OnDemand" "$assets/Editor" "$assets/Resources"
mkdir -p "$assets/OnDemand"/{Core,Kinds,Generated,Game,Runner} "$assets/Editor" "$assets/Resources" "$project/Packages"
project="$(cd "$project" && pwd)"
assets="$project/Assets"
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) native() { cygpath -m "$1"; } ;; *) native() { printf '%s' "$1"; } ;; esac

for folder in src/Tl.Core extensions/Tl.OnDemand; do
  for file in "$tl/$folder"/*.cs; do
    case "$(basename "$file")" in
      AssemblyInfo.cs | BurstDiscard.cs) ;;
      Polyfills.cs) cp "$file" "$assets/OnDemand/Core/$(basename "$folder").Polyfills.cs" ;;
      *) cp "$file" "$assets/OnDemand/Core/" ;;
    esac
  done
done
cp "$tl/benchmarks/KindShape/PureDomain.cs" "$assets/OnDemand/Kinds/"
{ sed '/^    \[OnDemand\]\r\{0,1\}$/,$d' "$tl/extensions/Tl.OnDemand.Tests/Domain.cs"; echo '}'; } > "$assets/OnDemand/Kinds/ArenaDomain.cs"

run() { dotnet run -c Release --project "$(native "$here/Net/OnDemand.csproj")" -p:Tl="$(native "$tl")" -p:Kinds="$(native "$assets/OnDemand/Kinds")" -- "$@"; }
rm -rf "$here/Net/generated"
run export "$(native "$assets/Resources")"
find "$here/Net/generated" -name 'TlOnDemand.*.cs' -exec cp {} "$assets/OnDemand/Generated/" \;
[ -n "$(ls "$assets/OnDemand/Generated")" ] || { echo "the on-demand generator wrote nothing" >&2; exit 1; }

cp "$here"/Game/*.cs "$assets/OnDemand/Game/"
cp "$here"/Runner/*.cs "$assets/OnDemand/Runner/"
cp "$here"/Editor/*.cs "$here/../fight/Editor/ShowOverLockScreen.cs" "$assets/Editor/"
printf '%s\n' System System.Collections.Generic System.IO System.Linq System.Threading System.Threading.Tasks | sed 's/.*/global using global::&;/' > "$assets/OnDemand/Usings.cs"
cp "$here/../../com.tl.unity/Core/csc.rsp" "$assets/OnDemand/csc.rsp"
printf '%s\n' '{ "name": "Tl.OnDemandPlayer", "references": ["Unity.Burst", "Unity.Collections"], "allowUnsafeCode": true, "autoReferenced": true }' > "$assets/OnDemand/Tl.OnDemandPlayer.asmdef"
echo '{ "dependencies": { "com.unity.burst": "1.8.25", "com.unity.collections": "6.7.0", "com.unity.modules.androidjni": "1.0.0" } }' > "$project/Packages/manifest.json"
line="tl $(git -C "$tl" rev-parse --short=8 HEAD)$(git -C "$tl" diff --quiet HEAD -- src extensions || echo +changes), player $(git -C "$here" rev-parse --short=8 HEAD)"
printf '%s\n' "$line" > "$assets/Resources/build.txt"
echo "prepared $project: $line"
