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

# Picks up changed scripts and assets, waits out the recompile and fails if the scripts don't compile.
refresh() {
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

    # The editor's own verdict on its last compile: console.get keeps the whole session's log, so errors already
    # fixed would still match there. It only says which errors they are.
    local failed
    failed="$(eval_cs <<'EOF'
return UnityEditor.EditorUtility.scriptCompilationFailed.ToString();
EOF
)"
    if [[ "$failed" == *True* ]]; then
        printf 'scripts fail to compile; errors in the editor console:\n%s\n' \
            "$(unity_cmd command console.get | grep -o -E '[^"]*error CS[0-9]+[^"]*' | sort -u || true)" >&2
        return 1
    fi
}

apk() {
    refresh || return 1
    # Meta's build hooks read this, and build.target.switch doesn't set it; if it stays Standalone, the
    # duplicate libopenxr_loader.so isn't removed and Gradle fails.
    eval_cs >/dev/null <<'EOF'
UnityEditor.EditorUserBuildSettings.selectedBuildTargetGroup = UnityEditor.BuildTargetGroup.Android;
return UnityEditor.EditorUserBuildSettings.selectedBuildTargetGroup.ToString();
EOF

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
    pair
}

# The app's files folder on the Quest (Application.persistentDataPath), where it reads the pairing key and the host.
files=/sdcard/Android/data/$package/files

# Give the headset the pairing key (made on first use); every connection must prove it (proto/wire.md, Security).
pair() {
    host
    adb push "$("$root/host/target/release/zr-host" pair)" "$files/pair.key" >/dev/null
    echo "pairing key on the Quest"
}

# Point the headset at this laptop's address on the Quest's Wi-Fi network; `usb` goes back to adb reverse.
wifi() {
    local quest laptop
    quest="$(adb shell ip -4 -o addr show wlan0 | awk '{ split($4, a, "/"); print a[1] }')"
    [[ -n "$quest" ]] || { echo "the Quest has no Wi-Fi address" >&2; return 1; }
    laptop="$(ip route get "$quest" | awk '{ for (i = 1; i < NF; i++) if ($i == "src") print $(i + 1) }')"
    [[ "$(ip route get "$quest")" != *CloudflareWARP* ]] || { echo "WARP routes the Quest's network: ./dev.sh warp off" >&2; return 1; }
    echo "$laptop" | adb shell "cat > $files/host"
    echo "headset will connect to $laptop:$port (Quest at $quest); restart the app: ./dev.sh launch"
}

# The headset's Wi-Fi lock (Stream.kt: Windows.holdWifi) on or off, to measure Wi-Fi with and without it; then launch.
wifilock() {
    case "${1:-}" in
        off) echo off | adb shell "cat > $files/wifilock" ;;
        on) adb shell rm -f "$files/wifilock" ;;
        *) echo "usage: ./dev.sh wifilock on|off" >&2; return 1 ;;
    esac
    echo "wifi lock $1 from the next app start: ./dev.sh launch"
}

usb() {
    adb shell rm -f "$files/host"
    reverse
    echo "headset will connect over USB (adb reverse); restart the app: ./dev.sh launch"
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
    # Also kept in logs/, so the per-window reports (fps, latency p50/p95) can be read back after a run. tee ignores
    # Ctrl+C (-i) and outlives zr-host: its exit messages, while it puts windows back, must not hit a closed pipe.
    mkdir -p "$root/logs"
    local log="$root/logs/stream-$(date +%Y%m%d-%H%M%S).log"
    echo "logging to $log"
    "$root/host/target/release/zr-host" stream "$@" --port "$port" 2>&1 | tee -i "$log"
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
    adb logcat -T 1 -s VrApi:I Unity:I >"$out/vrapi.log" 2>&1 &
    MULTI_BG+=($!)
    nvidia-smi --query-gpu=timestamp,utilization.gpu,utilization.encoder,encoder.stats.sessionCount,encoder.stats.averageFps,encoder.stats.averageLatency,memory.used,memory.total \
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
    # ffplay on a hidden workspace can miss SIGTERM (found 2026-11-04: three left running after a 6-window test),
    # so test windows still there after 2 s get SIGKILL.
    for _ in $(seq 1 8); do
        local left=0
        for pid in "${MULTI_PIDS[@]}"; do running "$pid" && left=1; done
        ((left)) || break
        sleep 0.25
    done
    for pid in "${MULTI_PIDS[@]}"; do running "$pid" && kill -KILL "$pid" 2>/dev/null; done
    MULTI_PIDS=() MULTI_BG=()
}

# Every grep here may match nothing (no errors, no headset), which with pipefail would end the summary early.
multi_summary() {
    local out="$1" what="${2:-}"
    echo
    echo "== ${what:+$what; }logs in $out"
    echo "P4 exit: 6+ windows open at a stable headset frame rate"
    # P7, 2026-11-05: an open Unity editor takes ~37% of the GPU even idle, which slows capture and encode (the
    # 6-window regression), so a run with one open isn't comparable to one without.
    local busy
    busy="$({ pgrep -l '^unityhub-unity' || true; pgrep -l -x blender || true; } | awk '{print $2}' | sort -u | tr '\n' ' ')"
    if [[ -n "$busy" ]]; then echo "warning: sharing the GPU with: $busy(close them for comparable numbers)"; fi
    # VrApi prints a line a second: FPS=shown/target, and Stale counts frames the compositor had to reuse.
    { grep -o 'FPS=[0-9]*/[0-9]*' "$out/vrapi.log" || true; } | awk -F'[=/]' '
        { n++; s += $2; if (min == "" || $2 + 0 < min) min = $2 + 0; target = $3 }
        END { if (n) printf "headset: fps avg %.1f, min %d, target %d (%d s)\n", s / n, min, target, n
              else print "headset: no VrApi lines (app running? adb connected?)" }'
    { grep -o 'Stale=[0-9]*' "$out/vrapi.log" || true; } | awk -F= '{ s += $2 } END { printf "headset: %d stale frames\n", s }'
    { grep -o 'App=[0-9.]*ms' "$out/vrapi.log" || true; } | tr -d 'Appms=' | sort -n | awk '
        { v[NR] = $1 } END { if (NR) printf "headset: app GPU time p50 %.2f ms, p95 %.2f ms\n", v[int(NR * 0.5) + 1], v[int(NR * 0.95) + 1] }'
    # Unity's main thread, a line a second from ZrInput, per input source (hands spec H5).
    { grep -o 'zr: cpu main p50=[0-9.]* p95=[0-9.]* source=[A-Za-z]*' "$out/vrapi.log" || true; } | awk '
        { split($4, a, "="); split($5, b, "="); split($6, c, "="); n[c[2]]++; p50[c[2]] = p50[c[2]] " " a[2]; p95[c[2]] = p95[c[2]] " " b[2] }
        function median(list,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k + 1) / 2)] : 0
        }
        END { for (s in n) printf "headset: Unity main thread with %s: p50 %.2f ms, p95 %.2f ms (median of %d one-second reports)\n", s, median(p50[s]), median(p95[s]), n[s] }'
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
        /presented -> captured/ { cap[id] = cap[id] " " p95($0) }
        /^  encode / { enc[id] = enc[id] " " p95($0) }
        /^  lock / { lck[id] = lck[id] " " p95($0) }
        /encrypt \+ write/ { wr[id] = wr[id] " " p95($0) }
        /presented -> sent/ { sent[id] = sent[id] " " p95($0) }
        /presented -> decoded/ { dec[id] = dec[id] " " p95($0) }
        END { for (id in reports)
                printf "  %s %s fps avg %.1f, min %.1f; p95 sent %.1f/%.1f ms, decoded %.1f/%.1f ms (%d reports)\n",
                    id, name[id], fps[id] / reports[id], low[id], median(sent[id]), worst(sent[id]),
                    median(dec[id]), worst(dec[id]), reports[id]
              for (id in reports) if (cap[id] != "")
                printf "  %s stages p95 (median): captured %.1f, encode %.1f, lock %.1f, encrypt + write %.1f ms\n",
                    id, median(cap[id]), median(enc[id]), median(lck[id]), median(wr[id]) }' "$out/host.log" | sort -k2
    { grep -E "refused|ended|couldn't|dropped|error" "$out/host.log" || true; } | sort | uniq -c | sort -rn | head -8 |
        sed 's/^/  host: /'
    # Memory since 2026-11-10: NVENC sessions failed to open with the 2b LLM loaded, likely out of VRAM.
    awk -F', *' 'NF >= 6 && $3 ~ /^[0-9]+$/ { n++; enc += $3; if ($3 > encmax) encmax = $3; if ($4 > sess) sess = $4; gpu += $2
                                           if ($7 > mem) mem = $7; total = $8 }
        END { if (n) printf "GPU: util avg %.0f%%, NVENC avg %.0f%% max %d%%, sessions max %d%s\n", gpu / n, enc / n, encmax, sess,
                          total ? sprintf(", memory max %d of %d MiB", mem, total) : ""
              else print "GPU: no nvidia-smi samples" }' "$out/gpu.csv"
    awk '{ n++; s += $1; if ($1 > m) m = $1 } END { if (n) printf "zr-host CPU: avg %.0f%%, max %d%% of one core\n", s / n, m }' "$out/cpu.log"
}

# P8 performance budget (docs/QUEST-BUDGET.md): the app's budget probe steps through draw call, triangle and
# shading loads at 90 Hz; this lines its step markers up with VrApi's per-second stats. Run `./dev.sh multi 6`
# alongside for the panels the P8 exit test has open.
budget() {
    local secs="${1:-15}" out
    out="$root/logs/budget-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$out"
    # Refresh rate, then <seconds> <draws> <triangles per draw> <unlit|simple|lit|shadows> <wall|size in m>.
    # Draw calls: 2 cm quads, next to no pixels. Shading: a wall covering the view once. Triangles: that wall, unlit.
    # The first step also covers the panels connecting, so it runs longer.
    {
        echo 90
        echo "$((secs + 10)) 0 0 lit 0.02"
        for d in 200 500 1000 2000; do echo "$secs $d 2 lit 0.02"; done
        for m in unlit simple lit shadows; do echo "$secs 50 200 $m wall"; done
        for t in 2000 5000 10000 20000 30000; do echo "$secs 50 $t unlit wall"; done
        echo "$secs 0 0 lit 0.02"
    } >"$out/steps"
    adb push "$out/steps" "$files/budget" >/dev/null
    adb shell am force-stop "$package"
    adb logcat -c
    adb logcat -v time -s VrApi:I Unity:I >"$out/logcat.log" 2>&1 &
    local logcat=$!
    launch
    local total=$((($(wc -l <"$out/steps") - 1) * secs + 25))
    echo "probing for ${total}s; keep the headset on and still, looking ahead"
    sleep "$total"
    kill "$logcat" 2>/dev/null || true
    # Without the file the app is back to normal on its next start.
    adb shell rm -f "$files/budget"
    budget_summary "$out"
}

# Per step, skipping its first 5 s while clocks and the compositor settle: headset fps (min), stale frames, app GPU
# time and GPU% (VrApi), GPU clock level, and Unity's CPU main thread and frame times (p50/p95).
# P6 W5: what the open wrist hub costs. While the app finds a `hub-ab` file it draws and hides the open hub by turns,
# 5 s each, so shown and hidden seconds share a view and pose; `multi 6` streams meanwhile. The summary pairs
# them per GPU clock (MHz, not the level number, which moved while the clock held), since App= time follows it.
hub_ab() {
    local secs="${1:-90}"
    adb shell touch "$files/hub-ab"
    echo "hub A/B: hold the hub open, palm up and still, looking at it, for most of the ${secs}s"
    multi 6 "$secs"
    adb shell rm -f "$files/hub-ab"
    hub_ab_summary "$(find "$root/logs" -maxdepth 1 -name 'multi-*' | sort | tail -1)"
}

hub_ab_summary() {
    local out="$1"
    echo "== hub A/B in $out"
    { grep -h "zr: render with the hub" "$out/vrapi.log" || true; } | sed "s/.*zr: //" | sort | uniq -c
    { grep -h "zr: a frame took" "$out/vrapi.log" || true; } | sed "s/.*zr: /  /"
    awk '
        function secs(t,   a) { split(t, a, ":"); return a[1] * 3600 + a[2] * 60 + a[3] }
        function pct(list, q,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k - 1) * q) + 1] : 0
        }
        function val(key,   r) { if (match($0, key "=[0-9.]+")) { r = substr($0, RSTART + length(key) + 1, RLENGTH - length(key) - 1); return r + 0 } return "" }
        /zr: hub A\/B shown/ { state = "shown"; since = secs($2); next }
        /zr: hub A\/B hidden/ { state = "hidden"; since = secs($2); next }
        /zr: palm pose broken|zr: palm pose, menu shown/ { state = ""; next }
        # A VrApi line reports the second before it: only seconds wholly in one state.
        /VrApi/ && state != "" && secs($2) - 1.1 >= since {
            if (!match($0, /,[0-9]+\/[0-9]+MHz/)) next
            split(substr($0, RSTART + 1, RLENGTH - 4), mhz, "/")
            key = mhz[2] SUBSEP state
            app[key] = app[key] " " val("App"); n[key]++; stale[state] += val("Stale"); secs_in[state]++; levels[mhz[2]] = 1
        }
        END {
            printf "%-9s %-7s %4s %16s\n", "GPU MHz", "hub", "s", "app GPU p50/p95"
            for (l in levels) for (st = 0; st < 2; st++) {
                s = st ? "hidden" : "shown"; key = l SUBSEP s
                if (n[key]) printf "%-9s %-7s %4d %7.2f/%5.2f ms\n", l, s, n[key], pct(app[key], 0.5), pct(app[key], 0.95)
            }
            printf "stale frames: shown %d in %d s, hidden %d in %d s\n", stale["shown"], secs_in["shown"], stale["hidden"], secs_in["hidden"]
        }' "$out/vrapi.log"
}

# P8: what costs the 77 fps looking straight down into the Hub's core (2026-11-06). While the app finds a
# `core-ab` file, ZrCoreAb switches one part of the view off at a time for 5 s, everything on for 5 s between, and
# logs which. Nothing is streamed, as when it was seen. The summary pairs each part's seconds with the all-on ones at
# the same GPU clock (MHz; App= time follows it).
core_ab() {
    local secs="${1:-300}" set="${2:-parts}" out
    out="$root/logs/core-ab-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$out"
    adb logcat -T 1 -s VrApi:I Unity:I >"$out/vrapi.log" 2>&1 &
    local logcat=$!
    adb shell "echo $set > $files/core-ab"
    if [[ "$set" == sky ]]; then
        echo "core A/B (sky): look straight ahead at the horizon over the rail, still, for ${secs}s"
    else
        echo "core A/B ($set): stand at the ledge looking straight down into the core, still, for ${secs}s"
    fi
    sleep "$secs"
    adb shell rm -f "$files/core-ab"
    sleep 2
    kill "$logcat" 2>/dev/null || true
    core_ab_summary "$out"
}

core_ab_summary() {
    local out="$1"
    echo "== core A/B in $out"
    { grep -h "zr: core A/B on\|zr: core A/B: no \|zr: core A/B rings\|zr: core A/B foveation\|zr: core A/B sky" "$out/vrapi.log" || true; } | sed "s/.*zr: /  /"
    awk '
        function secs(t,   a) { split(t, a, ":"); return a[1] * 3600 + a[2] * 60 + a[3] }
        function pct(list, q,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k - 1) * q) + 1] : 0
        }
        function val(key,   r) { if (match($0, key "=[0-9.]+")) { r = substr($0, RSTART + length(key) + 1, RLENGTH - length(key) - 1); return r + 0 } return "" }
        # The Fov= levels seen, each once: "0", "03".
        function levelsof(s,   out, i, c) { out = ""; for (i = 1; i <= length(s); i++) { c = substr(s, i, 1); if (index(out, c) == 0) out = out c }; return out }
        /zr: core A\/B all/ { state = "all"; since = secs($2); next }
        # "step <label>" from the third run (2026-11-08) on, "no <part>" before it.
        /zr: core A\/B (no|step) / { state = $0; sub(/.*zr: core A\/B (step )?/, "", state); since = secs($2); if (!(state in seen)) { seen[state] = 1; order[++ns] = state }; next }
        /zr: core A\/B off/ { state = ""; next }
        # A VrApi line reports the second before it: only seconds wholly in one state.
        /VrApi/ && state != "" && secs($2) - 1.1 >= since {
            if (!match($0, /,[0-9]+\/[0-9]+MHz/)) next
            split(substr($0, RSTART + 1, RLENGTH - 4), mhz, "/")
            key = mhz[2] SUBSEP state
            app[key] = app[key] " " val("App"); n[key]++; levels[mhz[2]] = 1
            if (match($0, /FPS=[0-9]+/)) fps[key] += substr($0, RSTART + 4, RLENGTH - 4)
            if (match($0, /Fov=[0-9]+/)) fov[key] = fov[key] substr($0, RSTART + 4, RLENGTH - 4)
        }
        END {
            printf "%-9s %-24s %4s %16s %6s %13s  %s\n", "GPU MHz", "core", "s", "app GPU p50/p95", "fps", "saved p50", "Fov="
            for (l in levels) {
                base = l SUBSEP "all"
                if (n[base]) printf "%-9s %-24s %4d %7.2f/%5.2f ms %6.1f %13s  %s\n", l, "all", n[base], pct(app[base], 0.5), pct(app[base], 0.95), fps[base] / n[base], "", levelsof(fov[base])
                for (i = 1; i <= ns; i++) {
                    key = l SUBSEP order[i]
                    if (!n[key]) continue
                    printf "%-9s %-24s %4d %7.2f/%5.2f ms %6.1f", l, order[i], n[key], pct(app[key], 0.5), pct(app[key], 0.95), fps[key] / n[key]
                    if (n[base]) printf " %10.2f ms", pct(app[base], 0.5) - pct(app[key], 0.5); else printf " %13s", ""
                    printf "  %s\n", levelsof(fov[key])
                }
            }
        }' "$out/vrapi.log"
}

budget_summary() {
    local out="$1"
    echo "== logs in $out"
    awk '
        function secs(t,   a) { split(t, a, ":"); return a[1] * 3600 + a[2] * 60 + a[3] }
        function pct(list, q,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k - 1) * q) + 1] : 0
        }
        function val(key,   r) { if (match($0, key "=[0-9.]+")) { r = substr($0, RSTART + length(key) + 1, RLENGTH - length(key) - 1); return r + 0 } return "" }
        /zr budget: step / { step = $0; sub(/.*zr budget: step /, "", step); n++; label[n] = step; start[n] = secs($2); next }
        /zr budget: done/ { stop = 1; next }
        stop || !n || secs($2) < start[n] + 5 { next }
        /zr budget: cpu / { main[n] = main[n] " " val("main"); frame[n] = frame[n] " " val("frame"); next }
        /VrApi/ {
            if (match($0, /FPS=[0-9]+/)) { f = substr($0, RSTART + 4, RLENGTH - 4) + 0; fps[n] += f; secs_n[n]++; if (!(n in low) || f < low[n]) low[n] = f }
            stale[n] += val("Stale"); app[n] = app[n] " " val("App"); gpu[n] += val("GPU%")
            if (match($0, /CPU4\/GPU=[0-9]+\/[0-9]+/)) { split(substr($0, RSTART + 9, RLENGTH - 9), lv, "/"); if (lv[2] > lvl[n]) lvl[n] = lv[2] }
        }
        END {
            printf "%-58s %9s %5s %15s %5s %4s %15s %15s\n", "step", "fps(min)", "stale", "app GPU p50/95", "GPU%", "lvl", "main p50/95", "frame p50/95"
            for (i = 1; i <= n; i++) {
                if (!secs_n[i]) { printf "%-58s no VrApi lines\n", label[i]; continue }
                printf "%-58s %4.1f(%2d) %5d %7.2f/%5.2f ms %4.0f%% %4d %7.2f/%5.2f %7.2f/%5.2f\n", label[i], fps[i] / secs_n[i], low[i],
                    stale[i], pct(app[i], 0.5), pct(app[i], 0.95), 100 * gpu[i] / secs_n[i], lvl[i],
                    pct(main[i], 0.5), pct(main[i], 0.95), pct(frame[i], 0.5), pct(frame[i], 0.95)
            }
        }' "$out/logcat.log"
}

# Look capture: an environment's viewpoints (quest/Assets/Environments/<env>/Look.txt) rendered in the editor at the
# Quest's quality (and 3x supersampled, for shimmer), on the headset (ZrLook), and path-traced in Blender
# (art/<env>/look.py), then laid side by side with the reference and measured (art/look_sheet.py). `eye` captures
# the headset's current view instead of the fixed ones.
look() {
    local what="${1:-all}" env="${2:-Hub}" out views lower reference
    out="$root/logs/look-$(date +%Y%m%d-%H%M%S)"
    views="$root/quest/Assets/Environments/$env/Look.txt"
    lower="${env,,}"
    [[ -f "$views" ]] || { echo "no viewpoints: $views" >&2; return 1; }
    reference="$(sed -n 's/^# reference: *//p' "$views" | head -1)"
    mkdir -p "$out"
    case "$what" in
        all | editor) look_editor "$env" "$views" "$out/editor" || [[ "$what" == all ]] || return 1 ;;&
        all | quest) look_quest "$env" "$views" "$out/quest" || [[ "$what" == all ]] || return 1 ;;&
        all | blender) look_blender "$lower" "$views" "$out/blender" || [[ "$what" == all ]] || return 1 ;;&
        eye) printf 'eye\n' >"$out/eye.txt" && look_quest "$env" "$out/eye.txt" "$out/quest" || return 1 ;;&
        all | editor | quest | blender | eye) ;;
        *) echo "usage: ./dev.sh look [all|editor|quest|blender|eye] [environment]" >&2; return 1 ;;
    esac
    python3 -I "$root/art/look_sheet.py" "$out" ${reference:+"$root/$reference"} | tee "$out/stats.txt"
}

# The Hub's platform rebuilt, baked and exported by Blender (art/hub/platform.py), then imported into the open editor
# (zr -> Import Hub Platform, which re-bakes the reflection probe). `draft`: quarter-size textures at 64 samples, for
# tuning; `PlatformDeck=4096` and the like override a texture's size.
hub_bake() {
    local log
    log="$root/logs/hub-bake-$(date +%Y%m%d-%H%M%S).log"
    mkdir -p "$root/logs"
    echo "blender: baking the Hub platform ($*), log in $log..."
    blender -b "$root/art/hub/hub.blend" --python "$root/art/hub/platform.py" -- "$@" >"$log" 2>&1 || true
    grep -E "^zr:|Error" "$log" || true
    grep -q "^zr: baked" "$log" || return 1
    refresh || return 1
    local file
    file="$(mktemp --suffix=.cs)"
    echo 'ZrHubPlatformImport.Import(); return "imported";' >"$file"
    (cd "$root/quest" && unity command --timeout 600 eval_file "$file") | grep -o '"result":"[^"]*"'
    rm -f "$file"
}

look_editor() {
    local env="$1" views="$2" out="$3"
    refresh || return 1
    echo "editor: rendering $env's views..."
    local file
    file="$(mktemp --suffix=.cs)"
    cat >"$file" <<EOF
return ZrLookCapture.Capture("Assets/Environments/$env/$env.unity", "$views", "$out");
EOF
    (cd "$root/quest" && unity command --timeout 300 eval_file "$file") | grep -o '"result":"[^"]*"' || {
        rm -f "$file"
        echo "editor capture failed; editor console:" >&2
        unity_cmd command console.get | grep -o -E '[^"]*(Exception|error)[^"]*' | tail -5 >&2
        return 1
    }
    rm -f "$file"
}

# The app checks for the request once a second; a headset off the head may not run frames, so it waits a minute.
look_quest() {
    local env="$1" views="$2" out="$3"
    adb get-state >/dev/null 2>&1 || { echo "quest: no headset over adb" >&2; return 1; }
    adb shell pidof "$package" >/dev/null || { launch && sleep 12; }
    adb shell rm -rf "$files/looks"
    { echo "environment $env"; cat "$views"; } | adb shell "cat > $files/look"
    echo "quest: capturing (the headset must be awake: on the head, or its sensor covered)..."
    local i
    for i in $(seq 1 60); do
        adb shell test -f "$files/looks/done" && break
        sleep 1
    done
    adb shell test -f "$files/looks/done" || {
        adb shell rm -f "$files/look"
        echo "quest: no capture after 60 s (app running and in front? headset awake?)" >&2
        return 1
    }
    mkdir -p "$out"
    adb pull "$files/looks/." "$out" >/dev/null
    rm -f "$out/done"
    echo "quest: $(ls "$out" | wc -l) views"
}

look_blender() {
    local env="$1" views="$2" out="$3"
    [[ -f "$root/art/$env/look.py" ]] || { echo "blender: no art/$env/look.py" >&2; return 1; }
    mkdir -p "$out"
    echo "blender: path-tracing $env's views (minutes)..."
    blender -b "$root/art/$env/$env.blend" --python "$root/art/$env/look.py" -- "$views" "$out" "${LOOK_SAMPLES:-128}" \
        >"$out/blender.log" 2>&1 || { tail -20 "$out/blender.log" >&2; return 1; }
    grep "zr look:" "$out/blender.log"
}

# Companions N3: the pet's reaction to desktop events. With `./dev.sh stream` running and the headset awake, opens a
# test window and sends a test notification by turns (n in all, 8 s apart), then reads companions.db: per event the
# reaction (investigate, or an ear while busy or asleep) and its latency from when zr-host sent it, host clock.
pet_react() {
    local n="${1:-20}" since i pid
    command -v kitty >/dev/null || { echo "pet-react: needs kitty for the test windows" >&2; return 1; }
    since=$(date +%s%3N)
    for i in $(seq 1 "$n"); do
        if (( i % 2 )); then
            kitty --class zr-pet-test -e sleep 5 >/dev/null 2>&1 &
            pid=$!
            echo "event $i/$n: window (pid $pid)"
        else
            notify-send -a zr-pet-test -t 3000 "zr pet test" "N3 event $i of $n"
            echo "event $i/$n: notification"
        fi
        sleep 8
        [[ -n "${pid:-}" ]] && { kill "$pid" 2>/dev/null; pid=; }
    done
    sleep 2
    pet_report "$since"
}

pet_report() {
    python3 -I - "${XDG_STATE_HOME:-$HOME/.local/state}/zr/companions.db" "${1:-0}" <<'PY'
import json, sqlite3, sys
db = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
rows = db.execute("SELECT id, kind, body, outcome FROM events WHERE source = 'desktop' AND at >= ? AND "
                  "kind IN ('window_opened', 'notification') ORDER BY id", (int(sys.argv[2]),)).fetchall()
rows = [(i, k, json.loads(b), json.loads(o) if o else None) for i, k, b, o in rows]
rows = [r for r in rows if r[2].get("app_id") == "zr-pet-test"]
if not rows:
    sys.exit("no test events logged (zr-host stream running?)")
done = [r for r in rows if r[3]]
for i, k, _, o in rows:
    print(f"  {i:5d} {k:14s} " + (f"{o['behaviour']:12s} {o['latency_ms']:7.1f} ms ({o['clock']} clock)" if o else "no reaction"))
ms = sorted(o["latency_ms"] for *_, o in done)
pct = lambda p: ms[min(len(ms) - 1, int(p / 100 * len(ms)))] if ms else float("nan")
print(f"N3: {len(done)} of {len(rows)} events answered; latency p50 {pct(50):.0f} ms, p95 {pct(95):.0f} ms "
      f"(criterion p95 <= 500 ms)")
PY
}

# Companions N1: what the pet costs. While the app finds a `pet-ab` file, the pet is drawn and hidden by turns, 5 s
# each, its animation and update stopped while hidden; nothing is streamed unless you stream alongside. The summary
# pairs app GPU time per GPU clock (MHz; App= time follows it) and Unity's main thread p95 with each state, and lists
# Unity's draw and triangle counts for each.
pet_ab() {
    local secs="${1:-120}" out
    out="$root/logs/pet-ab-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$out"
    adb logcat -T 1 -s VrApi:I Unity:I >"$out/vrapi.log" 2>&1 &
    local logcat=$!
    adb shell touch "$files/pet-ab"
    echo "pet A/B: stand still looking at the pet, resting by you, for ${secs}s"
    sleep "$secs"
    adb shell rm -f "$files/pet-ab"
    sleep 2
    kill "$logcat" 2>/dev/null || true
    pet_ab_summary "$out"
}

pet_ab_summary() {
    local out="$1"
    echo "== pet A/B in $out"
    { grep -h "zr: render with the pet" "$out/vrapi.log" || true; } | sed "s/.*zr: //" | sort | uniq -c
    awk '
        function secs(t,   a) { split(t, a, ":"); return a[1] * 3600 + a[2] * 60 + a[3] }
        function pct(list, q,   a, k, i, j, t) {
            k = split(list, a, " ")
            for (i = 2; i <= k; i++) for (j = i; j > 1 && a[j - 1] + 0 > a[j] + 0; j--) { t = a[j]; a[j] = a[j - 1]; a[j - 1] = t }
            return k ? a[int((k - 1) * q) + 1] : 0
        }
        function val(key,   r) { if (match($0, key "=[0-9.]+")) { r = substr($0, RSTART + length(key) + 1, RLENGTH - length(key) - 1); return r + 0 } return "" }
        /zr: pet A\/B shown/ { state = "shown"; since = secs($2); next }
        /zr: pet A\/B hidden/ { state = "hidden"; since = secs($2); next }
        # A VrApi or main thread line reports the second before it: only seconds wholly in one state.
        /zr: cpu main p50=/ && state != "" && secs($2) - 1.1 >= since { main[state] = main[state] " " val("p95"); next }
        /VrApi/ && state != "" && secs($2) - 1.1 >= since {
            if (!match($0, /,[0-9]+\/[0-9]+MHz/)) next
            split(substr($0, RSTART + 1, RLENGTH - 4), mhz, "/")
            key = mhz[2] SUBSEP state
            app[key] = app[key] " " val("App"); n[key]++; levels[mhz[2]] = 1
        }
        END {
            printf "%-9s %-7s %4s %16s\n", "GPU MHz", "pet", "s", "app GPU p50/p95"
            for (l in levels) for (st = 0; st < 2; st++) {
                s = st ? "hidden" : "shown"; key = l SUBSEP s
                if (n[key]) printf "%-9s %-7s %4d %7.2f/%5.2f ms\n", l, s, n[key], pct(app[key], 0.5), pct(app[key], 0.95)
            }
            for (st = 0; st < 2; st++) { s = st ? "hidden" : "shown"
                if (main[s] != "") printf "Unity main thread, pet %s: p95 %.2f ms (median of the one-second p95s)\n", s, pct(main[s], 0.5) }
            print "N1: shown minus hidden at the same MHz: at most 0.5 ms app GPU p95, 20 draws, 10k triangles, 0.5 ms main thread p95"
        }' "$out/vrapi.log"
}

# Companions N2: the pet out of the way while the user works. Records the app's log for that many minutes while you
# work panels (stream with ./dev.sh stream in another terminal), then sums the pet's episodes (ZrPet logs each one as
# it ends): the longest in the line to the working panel, any by the feet or inside the core's ledge, and how long
# panels were worked.
pet_way() {
    local minutes="${1:-10}" out
    out="$root/logs/pet-way-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$out"
    adb logcat -T 1 -s Unity:I >"$out/unity.log" 2>&1 &
    local logcat=$!
    echo "pet way: work panels as usual for ${minutes} min, the pet about"
    sleep $((minutes * 60))
    kill "$logcat" 2>/dev/null || true
    pet_way_summary "$out"
}

pet_way_summary() {
    local out="$1"
    echo "== pet way in $out"
    awk '
        function secs(line) { return match(line, /for [0-9.]+ s/) ? substr(line, RSTART + 4, RLENGTH - 6) + 0 : 0 }
        /zr: pet was in the line to the working panel/ { n_way++; t = secs($0); if (t > way) way = t; next }
        /zr: pet was by the user.s feet/ { n_feet++; feet += secs($0); next }
        /zr: pet was inside the core.s ledge/ { n_ledge++; ledge += secs($0); next }
        /zr: pet was with the user working a panel/ { worked += secs($0); next }
        END {
            printf "worked panels %.1f min\n", worked / 60
            printf "in the line to the working panel: %d times, longest %.1f s (criterion at most 2 s)\n", n_way, way
            printf "by the feet: %d times, %.1f s in all (criterion never)\n", n_feet, feet
            printf "inside the core ledge: %d times, %.1f s in all (criterion never)\n", n_ledge, ledge
        }' "$out/unity.log"
}

# Cloudflare WARP (the user's own) routes and firewalls the home network into its tunnel, so the laptop can't reach
# the Quest over Wi-Fi while it's connected. Off for Wi-Fi sessions, on again after.
# Companions R1, R3 and R4 (slice 2): multi 6 for secs while `zr-host route-bench` routes an event every 250 ms
# and asks the small LLM every 2 s (far more than events come), by turns of 20 s on and off. Each turn is printed
# with its host time and written into the headset's log, so the summary splits the streams' fps (zr-host's 5 s
# reports, timestamped here) and the headset's frames by turn. The bench's own latencies are R1 and R3 under load.
router_ab() {
    local secs="${1:-240}" turn=20 out
    out="$root/logs/router-ab-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$out"
    # Starts once the streams are up; stops a little before multi does.
    (
        sleep 20
        "$root/host/target/release/zr-host" route-bench "$((secs - 30))" --ab "$turn" 2>&1 | while IFS= read -r line; do
            printf '%s\n' "$line"
            [[ "$line" == "route-bench: load "* ]] && adb shell log -t Unity "'zr: $line'" >/dev/null 2>&1
        done
    ) >"$out/bench.log" &
    local bench=$!
    # zr-host's log with each line's host time, from the multi run's own log once it exists.
    (
        local dir="" t0=$SECONDS
        while [[ -z "$dir" ]] && ((SECONDS - t0 < 30)); do
            sleep 1
            dir="$(find "$root/logs" -maxdepth 1 -name 'multi-*' -newer "$out" | sort | tail -1)"
        done
        [[ -n "$dir" ]] || exit 0
        echo "$dir" >"$out/multi-dir"
        tail -F "$dir/host.log" 2>/dev/null | while IFS= read -r line; do printf '%s %s\n' "$EPOCHREALTIME" "$line"; done
    ) >"$out/host-ts.log" &
    local stamp=$!
    multi 6 "$secs"
    # Its children first: once it's gone they belong to init, and its log loop would keep the caller's pipe open.
    pkill -P "$stamp" 2>/dev/null || true
    kill "$bench" "$stamp" 2>/dev/null || true
    wait "$bench" 2>/dev/null || true
    router_ab_summary "$out"
}

router_ab_summary() {
    local out="$1" dir
    dir="$(cat "$out/multi-dir" 2>/dev/null || true)"
    echo "== router A/B in $out${dir:+ (streams: $dir)}"
    { grep -E "^R[13] |failed" "$out/bench.log" || true; } | sed 's/^/  /'
    python3 -I - "$out/bench.log" "$out/host-ts.log" "${dir:+$dir/vrapi.log}" <<'PY'
import re, sys
bench, host, vrapi = sys.argv[1:4]
turns = [(int(m.group(2)) / 1000, m.group(1) == "on")
         for m in re.finditer(r"route-bench: load (on|off) (\d+)", open(bench).read())]
if not turns:
    sys.exit("no load turns in the bench log (did route-bench start?)")
def state(t, span=0.0):
    # The turn t lies in, if [t - span, t] is wholly inside one; turns end 20 s after the last.
    for (a, on), nxt in zip(turns, turns[1:] + [(turns[-1][0] + 20, None)]):
        if a <= t - span and t <= nxt[0]:
            return on
    return None
fps = {True: {}, False: {}}
for line in open(host):
    m = re.match(r"([\d.]+) (\[[^]]+\]) ([\d.]+) fps", line)
    if m:
        on = state(float(m.group(1)), 5.0)  # a report covers the 5 s before it
        if on is not None:
            fps[on].setdefault(m.group(2), []).append(float(m.group(3)))
mean = lambda v: sum(v) / len(v) if v else float("nan")
print("streams, fps per window with the load off / on (5 s reports wholly in a turn):")
cost = []
for w in sorted(set(fps[True]) | set(fps[False])):
    off, on = mean(fps[False].get(w, [])), mean(fps[True].get(w, []))
    cost.append((off - on) / off * 100 if off == off and on == on and off else float("nan"))
    print(f"  {w} {off:5.1f} / {on:5.1f}  ({len(fps[False].get(w, []))} / {len(fps[True].get(w, []))} reports)")
ok = [c for c in cost if c == c]
print(f"R4 streams: {mean(ok):.1f}% fps lost with the load on, worst window {max(ok, default=float('nan')):.1f}% (criterion <= 5%)")
if vrapi:
    on = None
    sec = {True: [], False: []}
    stale = {True: 0, False: 0}
    for line in open(vrapi, errors="replace"):
        m = re.search(r"zr: route-bench: load (on|off)", line)
        if m:
            on = m.group(1) == "on"
            skip = 2  # VrApi's line reports the second before it
            continue
        f = re.search(r"FPS=(\d+)/(\d+)", line)
        if f and on is not None:
            if skip:
                skip -= 1
                continue
            sec[on].append(int(f.group(1)))
            s = re.search(r"Stale=(\d+)", line)
            stale[on] += int(s.group(1)) if s else 0
    for k, name in ((False, "off"), (True, "on")):
        v = sec[k]
        print(f"headset, load {name}: fps avg {mean(v):.1f}, min {min(v, default=0)}, stale {stale[k]} in {len(v)} s")
    print("R4 headset: criterion no frames lost to the load (fps and stale alike on and off)")
PY
}

warp() {
    case "${1:-status}" in
        off) warp-cli --accept-tos disconnect ;;
        on) warp-cli --accept-tos connect ;;
        status) ;;
        *) echo "usage: ./dev.sh warp [off|on|status]" >&2; return 1 ;;
    esac
    # The client applies a change asynchronously; report where it ended up.
    sleep 2
    warp-cli --accept-tos status | head -1
}

# iris's voice (host/src/voice.rs): its own venv, so zr needs no one else's. uv links what it has cached. Her ears
# (host/src/listen.rs): KBLab's Swedish kb-whisper-base in whisper.cpp's format, base.en for English and tiny to
# tell the two apart (all on the CPU); the Silero VAD, voxtype's copy if it has one.
voice() {
    local venv="$HOME/.local/share/zr/kokoro"
    uv venv -q --allow-existing --python 3.11 "$venv" &&
        uv pip install -q --python "$venv/bin/python" -r "$root/host/voice/requirements.txt" &&
        "$venv/bin/python" -c "import kokoro, torch; print('voice ready, cuda:', torch.cuda.is_available())" || return
    local model="$HOME/.local/share/zr/whisper/ggml-kb-base.bin"
    command -v whisper-server >/dev/null || { echo "no whisper-server: install whisper.cpp to let iris hear" >&2; return 1; }
    if [[ ! -s $model ]]; then
        mkdir -p "${model%/*}"
        curl -fL -o "$model" https://huggingface.co/KBLab/kb-whisper-base/resolve/main/ggml-model.bin || return
    fi
    local m
    for m in base.en tiny; do
        [[ -s ${model%/*}/ggml-$m.bin ]] ||
            curl -fL -o "${model%/*}/ggml-$m.bin" "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-$m.bin" || return
    done
    local vad="${model%/*}/ggml-silero-vad.bin" theirs_vad="$HOME/.local/share/voxtype/models/ggml-silero-vad.bin"
    if [[ ! -s $vad ]]; then
        if [[ -s $theirs_vad ]]; then cp "$theirs_vad" "$vad"
        else curl -fL -o "$vad" https://huggingface.co/ggml-org/whisper-vad/resolve/main/ggml-silero-v5.1.2.bin || return
        fi
    fi
    echo "ears ready: $model"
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
    budget) budget "${2:-15}" ;;
    budget-report) budget_summary "${2:?usage: ./dev.sh budget-report logs/budget-<time>}" ;;
    hub-ab) hub_ab "${2:-90}" ;;
    hub-ab-report) hub_ab_summary "${2:?usage: ./dev.sh hub-ab-report logs/multi-<time>}" ;;
    core-ab) core_ab "${2:-300}" "${3:-parts}" ;;
    core-ab-report) core_ab_summary "${2:?usage: ./dev.sh core-ab-report logs/core-ab-<time>}" ;;
    look) shift && look "$@" ;;
    hub-bake) shift && hub_bake "$@" ;;
    point) shift && "$root/host/target/release/zr-host" point "$@" ;;
    targets) exec "$root/quest/HandsTests/targets.py" "${2:-hand}" ${3:+"$3"} ;;
    textfield) exec "$root/quest/HandsTests/textfield.py" "${2:-hand}" ;;
    logs) adb logcat -s zr Unity ;;
    warp) warp "${2:-status}" ;;
    pet-react) pet_react "${2:-20}" ;;
    pet-report) pet_report "${2:-0}" ;;
    pet-ab) pet_ab "${2:-120}" ;;
    pet-ab-report) pet_ab_summary "${2:?usage: ./dev.sh pet-ab-report logs/pet-ab-<time>}" ;;
    pet-way) pet_way "${2:-10}" ;;
    router-ab) router_ab "${2:-240}" ;;
    router-ab-report) router_ab_summary "${2:?usage: ./dev.sh router-ab-report logs/router-ab-<time>}" ;;
    route-label) "$root/host/target/release/zr-host" route-label "${2:-100}" ;;
    route-eval) "$root/host/target/release/zr-host" route-eval ;;
    pet-way-report) pet_way_summary "${2:?usage: ./dev.sh pet-way-report logs/pet-way-<time>}" ;;
    pair) pair ;;
    voice) voice ;;
    wifi) wifi ;;
    wifilock) wifilock "${2:-}" ;;
    usb) usb ;;
    *)
        cat <<EOF
usage: ./dev.sh <command>

  host            cargo build --release in host/
  apk             build quest/Builds/zr.apk with the open Unity editor
  install         install the APK on the Quest, set up adb reverse and push the pairing key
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
  budget [secs]   P8 performance budget: the app steps through draw call, triangle and shading loads at 90 Hz
                  (secs per step, default 15); per-step headset fps, GPU and CPU times (logs/). Run multi 6 alongside
  pet-react [n]   companions N3: n desktop events (test windows and notifications by turns, default 20) with
                  ./dev.sh stream running and the headset awake; the pet's reactions and their latency p50/p95
  pet-report [since-ms]
                  the same report from companions.db, for test events logged since that unix time in ms
  pet-ab [secs]   companions N1: for secs (default 120) the pet is drawn and hidden by turns, 5 s each; its cost in
                  app GPU time per GPU clock, Unity main thread p95, draws and triangles. Look at it, still
  pet-ab-report <dir>
                  the summary again, from that run's logs
  pet-way [min]   companions N2: the app's log while you work panels for min (default 10); the pet's longest time in
                  the line to the working panel, and any by your feet or inside the core's ledge
  pet-way-report <dir>
                  the summary again, from that run's logs
  route-label [n]  companions R2: label up to n (default 100) events the router routed, newest first, one per event
                  whatever its state line, each label a router example (zr-host route-label; --by claude for Claude's)
  voice           make iris's voice and ears: a Kokoro venv at ~/.local/share/zr/kokoro (host/voice/requirements.txt)
                  and whisper's models at ~/.local/share/zr/whisper (Swedish, English, which is which); zr-host speaks and listens with them when
                  they're there, and does without when not
  route-eval      companions R2: each labelled text routed with its own left out; accuracy, misses up and down
  router-ab [secs]
                  companions R1, R3, R4: multi 6 for secs (default 240) while the router and the small LLM are
                  called hard by turns of 20 s; stream fps and headset frames per turn, router and LLM latency
  router-ab-report <dir>
                  the summary again, from that run's logs
  budget-report <dir>
                  the summary again, from a budget run's logs
  hub-ab [secs]   P6 W5: multi 6 for secs (default 90) while the open wrist hub is drawn and hidden by turns, 5 s
                  each; its cost in app GPU time per GPU clock level, draws, triangles, stale frames and stalls
  hub-ab-report <dir>
                  the summary again, from that run's logs
  core-ab [secs] [parts|foveation|sky]
                  P8: nothing streamed, for secs (default 300) while the view into the Hub's core loses one part at
                  a time, or (foveation) foveated rendering steps up by Meta's and Unity's APIs, or (sky) the sky's
                  cube is sampled one mip down and then not drawn; 5 s each with all on between; each step's app GPU
                  time per GPU clock. Look straight down into the core, still (sky: ahead at the horizon)
  core-ab-report <dir>
                  the summary again, from that run's logs
  hub-bake [draft] [Object=size]...
                  rebuild, bake and export the Hub platform in Blender, then import it into the editor (draft:
                  quarter-size textures at 64 samples, a minute or two, for tuning; never commit one)
  look [all|editor|quest|blender|eye] [env]
                  render the environment's viewpoints (Assets/Environments/<env>/Look.txt, default Hub) in the
                  editor at Quest quality, on the headset and path-traced in Blender; side by side with the
                  reference and measured, in logs/look-<time>/ (eye: the headset's current view)
  point <win> <u> <v> [click]
                  move the cursor to (u, v) in a window (0..1) and print how far off it landed
  targets [label] [px]
                  hands H1/H2: a window (app_id dev.zr.targets) of 40 targets of 24 px (or px) to click in turn, then
                  hit rate, miss distance and drags to logs/hands-<label>-<time>.txt (label: hand, controller)
  textfield [label]
                  hands H2-H4: a text field (app_id dev.zr.textfield) logging every press and release, and whether it
                  left a selection, to logs/textfield-<label>-<time>.tsv
  logs            headset logs (adb logcat -s zr Unity)
  pair            push the pairing key to the Quest (install does this too)
  wifi            make the headset connect to this laptop over Wi-Fi (needs WARP off); then ./dev.sh launch
  wifilock on|off the headset's low-latency Wi-Fi lock (default on), to measure with and without it
  usb             back to USB (adb reverse); then ./dev.sh launch
  warp [off|on]   disconnect Cloudflare WARP for a Wi-Fi session (it blocks the home network), reconnect after
EOF
        ;;
esac
