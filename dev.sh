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

    # build.status describes the latest build, which right after build.run can still be the previous one.
    local previous
    previous="$(build_status | jq -r '.buildId // ""' 2>/dev/null || true)"
    rm -f "$apk"
    unity_cmd command build.run --target Android --outputPath Builds/zr.apk --confirm true >/dev/null
    echo "building APK..."
    local status id deadline=$((SECONDS + 1200))
    while ((SECONDS < deadline)); do
        sleep 5
        status="$(build_status)"
        if ! id="$(jq -er '.buildId' <<<"$status" 2>/dev/null)"; then
            # Never wait silently on output we can't read: show it, so the parsing can be fixed.
            echo "can't read build.status; raw output:" >&2
            unity_cmd command build.status | cat -A | head -40 >&2
            return 1
        fi
        [[ "$id" != "$previous" ]] || continue
        [[ "$(jq -r '.status' <<<"$status")" == "completed" ]] || continue
        if [[ "$(jq -r '.result' <<<"$status")" == "Succeeded" && -f "$apk" ]]; then
            echo "built $apk ($(du -h "$apk" | cut -f1))"
            return 0
        fi
        echo "APK build $(jq -r '.result' <<<"$status") ($apk $([[ -f "$apk" ]] && echo exists || echo missing)):" >&2
        jq -r '.errors[]?.message' <<<"$status" >&2
        return 1
    done
    echo "APK build still not finished after 20 min; last build.status:" >&2
    printf '%s\n' "$status" >&2
    return 1
}

# The JSON part of `unity command build.status`: from the first `{` to the last `}`. Into a pipe the CLI prints
# a tab-separated table (`Command Success Result Parameters`) with the JSON in the Result column; on a terminal
# it may color it or spread it over lines instead.
build_status() {
    local out
    out="$(unity_cmd command build.status | sed 's/\x1b\[[0-9;]*[a-zA-Z]//g')" || return 1
    [[ "$out" == *"{"*"}"* ]] || return 1
    out="{${out#*\{}"
    printf '%s}\n' "${out%\}*}"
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
    # monkey echoes its arguments on stderr.
    adb shell monkey -p "$package" -c android.intent.category.LAUNCHER 1 >/dev/null 2>&1
    echo "started $package"
}

stream() {
    [[ $# -ge 1 ]] || { echo "usage: ./dev.sh stream <identifier|app_id>... (see ./dev.sh probe)" >&2; return 1; }
    # The host is useful without the headset (zr-0, window handling), and the tunnel can follow later.
    reverse || echo "no headset over USB yet; plug it in and run ./dev.sh reverse" >&2
    "$root/host/target/release/zr-host" stream "$@" --port "$port"
}

# P4 exit test: N windows streamed at once. Opens test windows with classes of their own (half full-motion
# video, the encoder's worst case; half busy terminals), streams them with any extra windows named, and records
# what the exit criterion needs: the headset's frame rate (VrApi), each window's fps and latency (zr-host), NVENC
# load and zr-host's CPU. Stops after the given seconds or on Ctrl+C, then prints a summary.
multi() {
    local n="${1:-6}" secs="${2:-120}"
    shift $(($# > 2 ? 2 : $#))
    local extra=("$@")
    local out
    out="$root/logs/multi-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$out"
    [[ -x "$root/host/target/release/zr-host" ]] || { echo "no zr-host yet: ./dev.sh host" >&2; return 1; }

    MULTI_PIDS=() MULTI_BG=() MULTI_HOST=""
    local classes=() class i
    for i in $(seq 1 "$n"); do
        class="zr-test-$i"
        if ((i % 2 == 1)) && command -v ffplay >/dev/null; then
            # SDL takes the Wayland app_id from these (SDL2, SDL3).
            SDL_VIDEODRIVER=wayland SDL_VIDEO_WAYLAND_WMCLASS="$class" SDL_APP_ID="$class" \
                ffplay -loglevel error -f lavfi -i "testsrc2=size=1280x720:rate=60" -window_title "$class" \
                >/dev/null 2>&1 &
        else
            kitty --class "$class" sh -c \
                'while :; do clear; date +%T.%N; ls -l /usr/bin | shuf -n 40; sleep 0.03; done' >/dev/null 2>&1 &
        fi
        MULTI_PIDS+=($!)
        classes+=("$class")
    done
    trap multi_stop INT TERM

    local deadline=$((SECONDS + 15)) found=0
    while ((SECONDS < deadline)); do
        found="$(hyprctl clients -j | jq '[.[] | select(.class | startswith("zr-test-"))] | length')"
        ((found >= n)) && break
        sleep 0.5
    done
    if ((found < n)); then
        echo "only $found of $n test windows appeared; missing:" >&2
        for class in "${classes[@]}"; do
            hyprctl clients -j | jq -e --arg c "$class" 'any(.[]; .class == $c)' >/dev/null || echo "  $class" >&2
        done
    fi

    # From now on only: -T 1 starts at the newest line instead of the whole buffer.
    adb logcat -T 1 -s VrApi:I >"$out/vrapi.log" 2>&1 &
    MULTI_BG+=($!)
    nvidia-smi --query-gpu=timestamp,utilization.gpu,utilization.encoder,encoder.stats.sessionCount,encoder.stats.averageFps,encoder.stats.averageLatency \
        --format=csv,noheader,nounits -l 1 >"$out/gpu.csv" 2>&1 &
    MULTI_BG+=($!)
    reverse || echo "no headset over USB; plug it in and run ./dev.sh reverse" >&2
    "$root/host/target/release/zr-host" stream "${classes[@]}" "${extra[@]}" --port "$port" >"$out/host.log" 2>&1 &
    MULTI_HOST=$!
    # zr-host's CPU use every 5 s, in % of one core, from its utime + stime ticks.
    (
        tick="$(getconf CLK_TCK)" prev=""
        while t="$(awk '{print $14 + $15}' "/proc/$MULTI_HOST/stat" 2>/dev/null)"; do
            [[ -n "$prev" ]] && echo $(((t - prev) * 100 / (5 * tick)))
            prev="$t"
            sleep 5
        done
    ) >"$out/cpu.log" &
    MULTI_BG+=($!)
    tail -f "$out/host.log" &
    MULTI_BG+=($!)

    echo "streaming ${classes[*]} ${extra[*]} for ${secs}s (Ctrl+C stops early); open the zr app on the Quest"
    sleep "$secs" & wait $! || true
    multi_stop
    multi_summary "$out" "$n test windows${extra[*]:+ + ${extra[*]}}, ${secs}s"
}

# Running, not just unreaped: an exited child answers kill -0 until it's waited for.
running() {
    [[ -r "/proc/$1/status" ]] && ! grep -q '^State:[[:space:]]*Z' "/proc/$1/status"
}

multi_stop() {
    trap - INT TERM
    # zr-host first, so it puts the windows back before they close. A host that doesn't exit keeps port 7600 and
    # fails every later start, so it's escalated rather than left behind.
    if [[ -n "$MULTI_HOST" ]] && running "$MULTI_HOST"; then
        local sig
        for sig in INT TERM KILL; do
            kill -"$sig" "$MULTI_HOST" 2>/dev/null || true
            for _ in $(seq 1 40); do running "$MULTI_HOST" || break; sleep 0.25; done
            running "$MULTI_HOST" || break
            echo "zr-host ($MULTI_HOST) still running 10 s after SIG$sig" >&2
        done
        if [[ "$sig" == KILL ]]; then
            echo "zr-host was killed: if windows are left on zr-0, run: hyprctl output remove zr-0" >&2
        fi
        wait "$MULTI_HOST" 2>/dev/null || true
    fi
    MULTI_HOST=""
    # Only what this test started: never kill by program name, the user's own windows share it.
    local pid
    for pid in "${MULTI_PIDS[@]}" "${MULTI_BG[@]}"; do kill "$pid" 2>/dev/null || true; done
    MULTI_PIDS=() MULTI_BG=()
}

# Every grep here may match nothing (no errors, no headset), which with pipefail would end the summary early.
multi_summary() {
    local out="$1" what="${2:-}"
    echo
    echo "== ${what:+$what; }logs in $out"
    echo "P4 exit: 6+ windows open at a stable headset frame rate"
    # VrApi prints a line a second: FPS=shown/target, and Stale counts frames the compositor had to reuse.
    { grep -o 'FPS=[0-9]*/[0-9]*' "$out/vrapi.log" || true; } | awk -F'[=/]' '
        { n++; s += $2; if (min == "" || $2 + 0 < min) min = $2 + 0; target = $3 }
        END { if (n) printf "headset: fps avg %.1f, min %d, target %d (%d s)\n", s / n, min, target, n
              else print "headset: no VrApi lines (app running? adb connected?)" }'
    { grep -o 'Stale=[0-9]*' "$out/vrapi.log" || true; } | awk -F= '{ s += $2 } END { printf "headset: %d stale frames\n", s }'
    { grep -o 'App=[0-9.]*ms' "$out/vrapi.log" || true; } | tr -d 'Appms=' | sort -n | awk '
        { v[NR] = $1 } END { if (NR) printf "headset: app GPU time p50 %.2f ms, p95 %.2f ms\n", v[int(NR * 0.5) + 1], v[int(NR * 0.95) + 1] }'
    echo "windows (zr-host, 5 s reports; p95s are per report, shown as their median and worst):"
    awk '
        function median(list,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k + 1) / 2)] : 0
        }
        function worst(list,   a, k, i, m) { k = split(list, a, " "); m = 0; for (i = 1; i <= k; i++) if (a[i] + 0 > m) m = a[i] + 0; return m }
        function p95(line) { return match(line, /p95 [0-9.]+ms/) ? substr(line, RSTART + 4, RLENGTH - 6) + 0 : "" }
        /^window [0-9]+: \[[^]]*\] / { name[$3] = $4; next }
        /^\[[^]]*\] [0-9.]+ fps/ { id = $1; fps[id] += $2; reports[id]++; if (!(id in low) || $2 + 0 < low[id]) low[id] = $2 + 0; next }
        /presented -> sent/ { sent[id] = sent[id] " " p95($0) }
        /presented -> decoded/ { dec[id] = dec[id] " " p95($0) }
        END { for (id in reports)
                printf "  %s %s fps avg %.1f, min %.1f; p95 sent %.1f/%.1f ms, decoded %.1f/%.1f ms (%d reports)\n",
                    id, name[id], fps[id] / reports[id], low[id], median(sent[id]), worst(sent[id]),
                    median(dec[id]), worst(dec[id]), reports[id] }' "$out/host.log" | sort -k2
    { grep -E "refused|ended|couldn't|dropped|error" "$out/host.log" || true; } | sort | uniq -c | sort -rn | head -8 |
        sed 's/^/  host: /'
    awk -F', *' 'NF >= 6 && $3 ~ /^[0-9]+$/ { n++; enc += $3; if ($3 > encmax) encmax = $3; if ($4 > sess) sess = $4; gpu += $2 }
        END { if (n) printf "GPU: util avg %.0f%%, NVENC avg %.0f%% max %d%%, sessions max %d\n", gpu / n, enc / n, encmax, sess
              else print "GPU: no nvidia-smi samples" }' "$out/gpu.csv"
    awk '{ n++; s += $1; if ($1 > m) m = $1 } END { if (n) printf "zr-host CPU: avg %.0f%%, max %d%% of one core\n", s / n, m }' "$out/cpu.log"
}

# Compares the headset decoder settings (debug.zr.decoder, see Stream.kt) on the case that fails by default: a big
# panel next to a normal one. Per mode: two test videos with classes new to the layout file (so no saved size
# applies), the app restarted to pick the mode up, then secs of streaming. Ends with one block per mode.
decoder_test() {
    local secs="${1:-45}" run out mode tag big small
    command -v ffplay >/dev/null || { echo "decoder-test needs ffplay" >&2; return 1; }
    [[ -x "$root/host/target/release/zr-host" ]] || { echo "no zr-host yet: ./dev.sh host" >&2; return 1; }
    run="$(date +%Y%m%d-%H%M%S)"
    out="$root/logs/decoder-$run"
    mkdir -p "$out"
    reverse
    echo "put the headset on and keep it on; this takes about $((4 * (secs + 15) / 60 + 1)) minutes"
    for mode in default rate60 prio1 rate60,prio1; do
        tag="${mode//,/-}"
        big="zr-dec-${run##*-}-$tag-big" small="zr-dec-${run##*-}-$tag-small"
        echo "== mode $mode"
        adb shell setprop debug.zr.decoder "$mode"
        adb shell am force-stop "$package"
        MULTI_PIDS=() MULTI_BG=() MULTI_HOST=""
        trap multi_stop INT TERM
        for class in "$big" "$small"; do
            SDL_VIDEODRIVER=wayland SDL_VIDEO_WAYLAND_WMCLASS="$class" SDL_APP_ID="$class" \
                ffplay -loglevel error -f lavfi -i "testsrc2=size=1280x720:rate=60" -window_title "$class" \
                >/dev/null 2>&1 &
            MULTI_PIDS+=($!)
        done
        local deadline=$((SECONDS + 15))
        while ((SECONDS < deadline)); do
            [[ "$(hyprctl clients -j | jq --arg a "$big" --arg b "$small" '[.[] | select(.class == $a or .class == $b)] | length')" == 2 ]] && break
            sleep 0.5
        done
        adb logcat -T 1 -s 'zr:*' 'Unity:*' >"$out/$tag-headset.log" 2>&1 &
        MULTI_BG+=($!)
        "$root/host/target/release/zr-host" stream "$big" "$small" --port "$port" >"$out/$tag-host.log" 2>&1 &
        MULTI_HOST=$!
        # zr-0 settles for 3 s, then the windows move there; then the big one gets the size that failed in testing.
        sleep 6
        if ! running "$MULTI_HOST"; then
            echo "zr-host didn't start:" >&2
            head -5 "$out/$tag-host.log" >&2
            multi_stop
            return 1
        fi
        hyprctl dispatch "hl.dsp.window.resize({ x = 2300, y = 1500, window = \"class:$big\" })" >/dev/null || true
        sleep 1
        launch
        sleep "$secs" & wait $! || true
        multi_stop
        decoder_result "$mode" "$out/$tag"
        sleep 2
    done
    adb shell setprop debug.zr.decoder default
    grep -h -m1 "max instances" "$out"/*-headset.log | sed 's/.*: decoder /decoder /' | head -1
    echo "logs in $out"
}

decoder_result() {
    local mode="$1" base="$2"
    local starts failed shrinks
    starts="$({ grep -E ' zr +: decoder .* started' "$base-headset.log" || true; } | wc -l)"
    failed="$({ grep -E ' zr +: window [0-9]+: session ended' "$base-headset.log" || true; } | wc -l)"
    shrinks="$({ grep 'shrinking to' "$base-headset.log" || true; } | wc -l)"
    echo "mode $mode: $starts decoder starts, $failed sessions ended, $shrinks shrinks"
    awk '
        function median(list,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k + 1) / 2)] : 0
        }
        function ms(line, key) { return match(line, key " [0-9.]+ms") ? substr(line, RSTART + length(key) + 1, RLENGTH - length(key) - 3) : "" }
        /^window [0-9]+: \[[^]]*\] / { name[$3] = $4; next }
        /^buffer [0-9]+x[0-9]+/ { last = $2 }
        /^capturing \[/ { cur = $2 }
        /^window [0-9]+x[0-9]+ px/ { size[cur] = $2 }
        /^\[[^]]*\] [0-9.]+ fps/ { id = $1; fps[id] += $2; n[id]++; next }
        /presented -> decoded/ { p50[id] = p50[id] " " ms($0, "p50"); p95[id] = p95[id] " " ms($0, "p95") }
        END { for (id in name)
                if (n[id]) printf "    %-28s %s: fps %.1f, decoded p50 %.1f ms, p95 %.1f ms (median of %d reports)\n",
                    name[id], size[id], fps[id] / n[id], median(p50[id]), median(p95[id]), n[id]
                else printf "    %-28s %s: no video\n", name[id], size[id] }' "$base-host.log" | sort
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
    multi) shift && multi "$@" ;;
    multi-report) multi_summary "${2:?usage: ./dev.sh multi-report logs/multi-<time>}" ;;
    decoder-test) shift && decoder_test "$@" ;;
    point) shift && "$root/host/target/release/zr-host" point "$@" ;;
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
  stream <win>... adb reverse, then zr-host stream <identifier|app_id>... (each becomes a panel)
  multi [n] [secs] [win...]
                  P4 exit test: open n test windows (default 6), stream them (and any win named) for secs
                  (default 120), then summarise headset fps, per-window fps/latency, NVENC and CPU (logs/)
  multi-report <dir>
                  the summary again, from a multi run's logs
  decoder-test [secs]
                  compare headset decoder settings (debug.zr.decoder) on a big + a normal panel, secs each
  point <win> <u> <v> [click]
                  move the cursor to (u, v) in a window (0..1) and print how far off it landed
  logs            headset logs (adb logcat -s zr Unity)
EOF
        ;;
esac
