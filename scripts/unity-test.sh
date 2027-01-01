#!/usr/bin/env bash
# Compile this package and run its EditMode tests in a throwaway Unity project, the way a
# consumer installs it (Packages/, not Assets/). Catches per-version API breaks (CS0619 etc.).
#
# Usage: scripts/unity-test.sh [VERSION|all] [TEST_FILTER]
#   VERSION      Unity editor version, e.g. 6000.6.11f1. Default: the sibling Harness's version.
#   all          every editor installed in Unity Hub.
#   TEST_FILTER  passed to -testFilter, e.g. "UnityMCP.Editor.Tests.CaptureLookTests".
# Env: UNITY_HUB_EDITORS (default /Applications/Unity/Hub/Editor),
#      NEXUS_TEST_PROJECTS (default <workspace>/TestProjects; Library is kept between runs),
#      NEXUS_TEST_MEMORY_GB (default 8) and NEXUS_TEST_TIMEOUT_MIN (default 30), per version:
#      the Unity that this script started is stopped above that memory or after that time.
set -euo pipefail

PKG=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
HUB=${UNITY_HUB_EDITORS:-/Applications/Unity/Hub/Editor}
PROJECTS=${NEXUS_TEST_PROJECTS:-$PKG/../TestProjects}
PROJECTS=$(mkdir -p "$PROJECTS" && cd "$PROJECTS" && pwd)  # Unity rejects -projectPath with ".."
FILTER=${2:-}
MEMORY_GB=${NEXUS_TEST_MEMORY_GB:-8}
TIMEOUT_MIN=${NEXUS_TEST_TIMEOUT_MIN:-30}
for limit in "$MEMORY_GB" "$TIMEOUT_MIN"; do
  [[ "$limit" =~ ^[1-9][0-9]*$ ]] || { echo "NEXUS_TEST_MEMORY_GB and NEXUS_TEST_TIMEOUT_MIN must be whole numbers above 0" >&2; exit 2; }
done
UNITY_PID=

if [[ "${1:-}" == "all" ]]; then
  VERSIONS=$(ls "$HUB")
elif [[ -n "${1:-}" ]]; then
  VERSIONS=$1
elif [[ -f "$PKG/../Harness/ProjectSettings/ProjectVersion.txt" ]]; then
  VERSIONS=$(sed -n 's/^m_EditorVersion: //p' "$PKG/../Harness/ProjectSettings/ProjectVersion.txt")
else
  echo "Pass a Unity version (installed: $(ls "$HUB" | tr '\n' ' '))" >&2; exit 2
fi

# The process $1 and everything it started.
process_tree() {
  ps -axo pid=,ppid= | awk -v root="$1" '
    { parent[$1] = $2 }
    END { for (pid in parent) { p = pid; while (p != root && p in parent && p > 1) p = parent[p]; if (p == root) print pid } }'
}

# Memory of these processes in MB, or nothing if it cannot be read within 10 seconds. On macOS resident memory leaves
# out what is compressed or swapped: a Unity that held 39 GB showed 2.5 GB. footprint counts it.
memory_mb() {
  if command -v footprint >/dev/null; then
    perl -e 'alarm 10; exec @ARGV' footprint "$@" 2>/dev/null | awk '
      $1 == "phys_footprint:" {
        found = 1; mb += $3 == "TB" ? $2 * 1048576 : $3 == "GB" ? $2 * 1024 : $3 == "MB" ? $2 : $3 == "KB" ? $2 / 1024 : 0
      }
      END { if (found) printf "%d", mb }' || true
  else
    ps -o rss= -p "$(IFS=,; echo "$*")" | awk '{ kb += $1 } END { printf "%d", kb / 1024 }' || true
  fi
}

stop_unity() {
  [[ -n "$UNITY_PID" ]] || return 0
  local pids; pids=$(process_tree "$UNITY_PID")
  kill $pids 2>/dev/null || true
  for _ in 1 2 3 4 5; do kill -0 "$UNITY_PID" 2>/dev/null || break; sleep 1; done
  kill -9 $pids 2>/dev/null || true
}
trap 'stop_unity; exit 130' INT TERM HUP

# Waits for UNITY_PID and returns its exit code, or 124 after stopping it at a limit.
watch_unity() {
  local version=$1 start=$SECONDS peak=0 used code=0 reached= last=$SECONDS gap=0 unread=0
  while kill -0 "$UNITY_PID" 2>/dev/null; do
    used=$(memory_mb $(process_tree "$UNITY_PID"))
    if [[ -n "$used" ]]; then unread=0; else used=0; unread=$((unread + 1)); fi
    (( SECONDS - last > gap )) && gap=$((SECONDS - last))
    last=$SECONDS
    (( used > peak )) && peak=$used
    if (( used > MEMORY_GB * 1024 )); then reached="memory limit of $MEMORY_GB GB (NEXUS_TEST_MEMORY_GB), it used $used MB"
    elif (( SECONDS - start >= TIMEOUT_MIN * 60 )); then reached="time limit of $TIMEOUT_MIN minutes (NEXUS_TEST_TIMEOUT_MIN)"
    elif (( unread >= 5 )); then reached="watchdog: the memory could not be read 5 times in a row"; fi
    if [[ -n "$reached" ]]; then stop_unity; break; fi
    sleep 1
  done
  wait "$UNITY_PID" || code=$?
  UNITY_PID=
  echo "[$version] Unity ran $((SECONDS - start)) s, peak memory $peak MB, longest gap between two checks $gap s"
  [[ -z "$reached" ]] || { echo "[$version] STOPPED at the $reached"; return 124; }
  return $code
}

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
    ${FILTER:+-testFilter "$FILTER"} -testResults "$proj/results.xml" -logFile "$proj/editor.log" &
  UNITY_PID=$!
  watch_unity "$version" || code=$?
  [[ $code -ne 124 ]] || return 1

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
