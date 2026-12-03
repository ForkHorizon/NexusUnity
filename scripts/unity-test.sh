#!/usr/bin/env bash
# Compile this package and run its EditMode tests in a throwaway Unity project, the way a
# consumer installs it (Packages/, not Assets/). Catches per-version API breaks (CS0619 etc.).
#
# Usage: scripts/unity-test.sh [VERSION|all] [TEST_FILTER]
#   VERSION      Unity editor version, e.g. 6000.6.11f1. Default: the sibling Harness's version.
#   all          every editor installed in Unity Hub.
#   TEST_FILTER  passed to -testFilter, e.g. "UnityMCP.Editor.Tests.CaptureLookTests".
# Env: UNITY_HUB_EDITORS (default /Applications/Unity/Hub/Editor),
#      NEXUS_TEST_PROJECTS (default <workspace>/TestProjects; Library is kept between runs).
set -euo pipefail

PKG=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
HUB=${UNITY_HUB_EDITORS:-/Applications/Unity/Hub/Editor}
PROJECTS=${NEXUS_TEST_PROJECTS:-$PKG/../TestProjects}
PROJECTS=$(mkdir -p "$PROJECTS" && cd "$PROJECTS" && pwd)  # Unity rejects -projectPath with ".."
FILTER=${2:-}

if [[ "${1:-}" == "all" ]]; then
  VERSIONS=$(ls "$HUB")
elif [[ -n "${1:-}" ]]; then
  VERSIONS=$1
elif [[ -f "$PKG/../Harness/ProjectSettings/ProjectVersion.txt" ]]; then
  VERSIONS=$(sed -n 's/^m_EditorVersion: //p' "$PKG/../Harness/ProjectSettings/ProjectVersion.txt")
else
  echo "Pass a Unity version (installed: $(ls "$HUB" | tr '\n' ' '))" >&2; exit 2
fi

run_one() {
  local version=$1 unity="$HUB/$1/Unity.app/Contents/MacOS/Unity" proj="$PROJECTS/$1"
  [[ -x "$unity" ]] || { echo "[$version] editor not installed at $unity"; return 1; }
  mkdir -p "$proj/Packages" "$proj/Assets"  # Unity refuses a project path without Assets/
  cat > "$proj/Packages/manifest.json" <<EOF
{
  "dependencies": {
    "com.forkhorizon.nexus.unity": "file:$PKG",
    "com.unity.test-framework": "1.5.1"
  },
  "testables": ["com.forkhorizon.nexus.unity"]
}
EOF
  rm -f "$proj/results.xml"
  echo "[$version] compiling + running EditMode tests (log: $proj/editor.log)"
  local code=0
  "$unity" -batchmode -projectPath "$proj" -runTests -testPlatform EditMode \
    ${FILTER:+-testFilter "$FILTER"} -testResults "$proj/results.xml" -logFile "$proj/editor.log" || code=$?

  if grep -q "error CS" "$proj/editor.log"; then
    echo "[$version] COMPILE ERRORS:"; grep -oE "[^ /]+\.cs\([0-9,]+\): error CS[0-9]+:.*" "$proj/editor.log" | sort -u | head -40
    return 1
  fi
  if [[ ! -f "$proj/results.xml" ]]; then
    echo "[$version] no test results (exit $code); see $proj/editor.log"; return 1
  fi
  python3 -I - "$proj/results.xml" "$version" <<'PY'
import sys, xml.etree.ElementTree as ET
run = ET.parse(sys.argv[1]).getroot()
print(f"[{sys.argv[2]}] total={run.get('total')} passed={run.get('passed')} failed={run.get('failed')} skipped={run.get('skipped')}")
for case in run.iter("test-case"):
    if case.get("result") == "Failed":
        message = (case.findtext("failure/message") or "").strip().splitlines()
        print(f"  FAIL {case.get('fullname')}: {message[0][:200] if message else ''}")
sys.exit(1 if int(run.get("failed", "0")) else 0)
PY
}

status=0
for version in $VERSIONS; do run_one "$version" || status=1; done
exit $status
