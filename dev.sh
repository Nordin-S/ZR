#!/usr/bin/env bash
# Dev loop shortcuts: build the host and the APK, put the APK on the Quest, stream, watch logs.
# Usage: ./dev.sh <command> [args]   (./dev.sh help lists them)
set -euo pipefail

root="$(cd "$(dirname "$0")" && pwd)"
apk="$root/quest/Builds/zr.apk"
package=dev.zr.quest
port=7600

host() {
    (cd "$root/host" && cargo build --release)
}

# Retries while the editor is importing or compiling (it answers 503 "Server Busy" then).
unity_cmd() {
    local out
    for _ in $(seq 1 120); do
        if out="$(cd "$root/quest" && unity "$@" 2>&1)" && ! grep -qi "busy" <<<"$out"; then
            printf '%s\n' "$out"
            return 0
        fi
        sleep 2
    done
    printf '%s\n' "$out" >&2
    echo "unity: no answer after 4 min (is the editor open on quest/?)" >&2
    return 1
}

wait_ready() {
    echo "waiting for the Unity editor..."
    for _ in $(seq 1 120); do
        if unity_cmd status | grep -qi "ready"; then return 0; fi
        sleep 2
    done
    echo "Unity editor never became ready" >&2
    return 1
}

# Run C# (a method body, read from stdin) inside the editor.
eval_cs() {
    local file out
    file="$(mktemp --suffix=.cs)"
    cat >"$file"
    out="$(unity_cmd command eval_file "$file")" || { rm -f "$file"; return 1; }
    rm -f "$file"
    printf '%s\n' "$out"
}

apk() {
    wait_ready
    # The editor only notices changed scripts when focused, so after a `git pull` it may still hold the old
    # ones, and the player build then fails with "script class layout is incompatible".
    echo "refreshing assets..."
    eval_cs >/dev/null <<'EOF'
UnityEditor.AssetDatabase.Refresh(UnityEditor.ImportAssetOptions.ForceSynchronousImport);
return "refreshed";
EOF
    # Commands answer "busy" while compiling, so this loop ends once any recompile is done.
    while eval_cs <<'EOF' | grep -q "True"; do sleep 2; done
return (UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating).ToString();
EOF
    wait_ready

    # Meta's build hooks read this, and build.target.switch doesn't set it; if it stays Standalone, the
    # duplicate libopenxr_loader.so isn't removed and Gradle fails.
    eval_cs >/dev/null <<'EOF'
UnityEditor.EditorUserBuildSettings.selectedBuildTargetGroup = UnityEditor.BuildTargetGroup.Android;
return UnityEditor.EditorUserBuildSettings.selectedBuildTargetGroup.ToString();
EOF

    local errors
    errors="$(unity_cmd command console.get | grep -E "error CS[0-9]+" || true)"
    if [[ -n "$errors" ]]; then
        printf 'compile errors in the editor console:\n%s\n' "$errors" >&2
        return 1
    fi

    rm -f "$apk"
    unity_cmd command build.run --target Android --outputPath Builds/zr.apk --confirm true
    echo "building APK..."
    local status
    while true; do
        sleep 5
        status="$(unity_cmd command build.status)"
        if grep -qiE "fail|error|cancel" <<<"$status"; then
            printf '%s\n' "$status" >&2
            echo "APK build failed (details: unity command console.get)" >&2
            return 1
        fi
        if grep -qiE "succe|complete|done|finished" <<<"$status" && [[ -f "$apk" ]]; then
            echo "built $apk ($(du -h "$apk" | cut -f1))"
            return 0
        fi
    done
}

install() {
    [[ -f "$apk" ]] || { echo "no APK yet: ./dev.sh apk" >&2; return 1; }
    adb install -r "$apk"
    reverse
}

reverse() {
    # Dropped whenever the USB connection resets, so it's cheap to just redo it.
    adb reverse "tcp:$port" "tcp:$port"
}

launch() {
    adb shell monkey -p "$package" -c android.intent.category.LAUNCHER 1 >/dev/null
    echo "started $package"
}

stream() {
    [[ $# -ge 1 ]] || { echo "usage: ./dev.sh stream <identifier|app_id> (see ./dev.sh probe)" >&2; return 1; }
    reverse
    "$root/host/target/release/zr-host" stream "$1" "$port"
}

case "${1:-help}" in
    host) host ;;
    apk) apk ;;
    install) install ;;
    launch) launch ;;
    reverse) reverse ;;
    build) host && apk ;;
    deploy) apk && install && launch ;;
    all) host && apk && install && launch ;;
    probe) "$root/host/target/release/zr-host" probe ;;
    stream) shift && stream "$@" ;;
    logs) adb logcat -s zr Unity ;;
    *)
        cat <<EOF
usage: ./dev.sh <command>

  host            cargo build --release in host/
  apk             build quest/Builds/zr.apk with the open Unity editor
  install         install the APK on the Quest and set up adb reverse
  launch          start the app on the Quest
  reverse         redo adb reverse tcp:$port (after a USB reconnect)
  build           host + apk
  deploy          apk + install + launch
  all             host + apk + install + launch
  probe           list windows (zr-host probe)
  stream <win>    adb reverse, then zr-host stream <identifier|app_id>
  logs            headset logs (adb logcat -s zr Unity)
EOF
        ;;
esac
