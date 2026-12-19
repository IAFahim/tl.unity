#!/usr/bin/env bash
set -uo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) windows=1 ;; *) windows=0 ;; esac
native() { if [ "$windows" = 1 ]; then cygpath -m "$1"; else printf '%s' "$1"; fi; }
python="${TL_UNITY_PYTHON:-python3}"
unity="${UNITY:-$("$python" "$root/eng/unity_editor.py" editor)}"
[ -x "$unity" ] || { echo "no Unity editor at $unity; set UNITY" >&2; exit 1; }
version="$(basename "$(dirname "$(dirname "$unity")")")"
probe="${TL_UNITY_PROBE:-${XDG_CACHE_HOME:-$HOME/.cache}/tl-unity-probe-$version}"
out="${TL_UNITY_REPORTS:-$root/artifacts/com-tl-unity}"
bash "$root/eng/sync-tl-core.sh" --check || exit 1
bash "$root/eng/build-generators.sh" --check || exit 1
bash "$root/eng/sync-tl-bake.sh" --check || exit 1
bash "$root/eng/check-two-assembly.sh" >/dev/null || exit 1
bash "$root/eng/sync-parity.sh" --check >/dev/null || exit 1
"$python" "$root/eng/check-force-demo-sample.py" >/dev/null || { "$python" "$root/eng/check-force-demo-sample.py"; exit 1; }
if [ "$windows" = 1 ]; then
  open="$(powershell.exe -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name='Unity.exe'\" | ForEach-Object { \$_.CommandLine }" | tr -d '\r' | grep -F -i -- "$(native "$probe")" || true)"
else
  open="$(pgrep -af 'Unity' | grep -F -- "-projectPath $probe" || true)"
fi
if [ -n "$open" ]; then echo "an Editor already has $probe open" >&2; exit 1; fi
mkdir -p "$out"
if [ ! -f "$probe/ProjectSettings/ProjectVersion.txt" ]; then
  rm -rf "$probe"
  "$unity" -batchmode -nographics -quit -createProject "$(native "$probe")" -logFile "$(native "$out")/create.log" || { echo "project creation failed: $out/create.log" >&2; exit 1; }
fi
platform=""
packs=""
testables='"com.tl.unity"'
if [ "${TL_UNITY_PACKS:-0}" = 1 ]; then
  for pack in "$root"/external/tl-kinds/packs/*/package.json; do
    name="$(sed -n 's/.*"name": *"\([^"]*\)".*/\1/p' "$pack" | head -1)"
    packs="$packs    \"$name\": \"file:$(native "$(dirname "$pack")")\","$'\n'
    testables="$testables, \"$name\""
  done
fi
if [ "$(uname -s)" = Linux ]; then
  platform=$',\n    "com.unity.sdk.linux-x86_64": "1.1.1",\n    "com.unity.toolchain.linux-x86_64-linux": "1.1.1"'
fi
cat > "$probe/Packages/manifest.json" <<JSON
{
  "dependencies": {
    "com.tl.unity": "file:$(native "$root")/com.tl.unity",
${packs}    "com.unity.burst": "1.8.25",
    "com.unity.collections": "6.7.0",
    "com.unity.entities": "6.7.0",
    "com.unity.test-framework": "1.6.0",
    "com.unity.test-framework.performance": "6.7.0"$platform
  },
  "testables": [$testables]
}
JSON
[ "$#" -gt 0 ] || set -- EditMode PlayMode
rm -rf "$probe/Library/BurstCache"
status=0
for mode in "$@"; do
  xml="$out/$mode.xml"; log="$out/$mode.log"; rm -f "$xml"
  "$unity" -batchmode -nographics -projectPath "$(native "$probe")" -runTests -testPlatform "$mode" -testResults "$(native "$xml")" -logFile "$(native "$log")"
  code=$?
  errors="$(grep -c 'error CS' "$log" 2>/dev/null || true)"
  run="$(grep -m1 -o '<test-run [^>]*>' "$xml" 2>/dev/null || true)"
  attr() { local value; value="$(printf '%s' "$run" | sed -n "s/.* $1=\"\([0-9]*\)\".*/\1/p")"; echo "${value:-0}"; }
  total="$(attr total)"; passed="$(attr passed)"; failed="$(attr failed)"; skipped="$(attr skipped)"
  echo "$mode exit=$code errorCS=${errors:-0} total=$total passed=$passed failed=$failed skipped=$skipped"
  if [ "$code" -ne 0 ] || [ "${errors:-0}" -ne 0 ] || [ "$total" -eq 0 ] || [ "$failed" -ne 0 ]; then
    status=1
    grep -o '<test-case [^>]*result="Failed"[^>]*>' "$xml" 2>/dev/null | sed -n 's/.* fullname="\([^"]*\)".*/failed: \1/p' | head -10 >&2
    grep -E 'error CS|Failed|Exception' "$log" | sort -u | head -20 >&2
    if [ "$total" -eq 0 ]; then echo "last lines of $log:" >&2; sed '/^[[:space:]]*$/d' "$log" 2>/dev/null | tail -n 25 >&2; fi
  fi
done
metas="$(cd "$root" && git ls-files --others --exclude-standard -- 'com.tl.unity/*.meta' 'com.tl.unity/**/*.meta')"
if [ -n "$metas" ]; then
  echo "Unity wrote .meta files that the repository lacks; commit them (copies under $out/metas):"
  (cd "$root" && printf '%s\n' "$metas" | while read -r meta; do mkdir -p "$out/metas/$(dirname "$meta")"; cp "$meta" "$out/metas/$meta"; echo "  $meta"; done)
  for generated in com.tl.unity/Packs/Force.meta com.tl.unity/Packs/Force/ForcePushSystem.cs.meta com.tl.unity/Packs/Force/Tl.Unity.Pack.Force.asmdef.meta; do
    if [ -f "$out/metas/$generated" ]; then
      printf 'Force package import %s ' "$generated"
      base64 < "$out/metas/$generated" | tr -d '\n'
      printf '\n'
    fi
  done
fi
exit $status
