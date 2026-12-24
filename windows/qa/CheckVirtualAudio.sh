#!/usr/bin/env bash
# Use only the temporary X server and two private synthetic audio endpoints.
# Run through xvfb-run on an isolated Linux runner. No desktop audio is used.
set -euo pipefail
[[ $GITHUB_ACTIONS == true && $RUNNER_OS == Linux && -n $DISPLAY && $EUID -ne 0 ]]
stage=${1:?Select probe, rapid or full}
[[ $stage == probe || $stage == rapid || $stage == full ]]
root=$(mktemp -d)
report="$RUNNER_TEMP/audio-report"
mkdir -p "$report"
# Keep the initialization log even if the runner cannot start a Wine process.
note() { printf '%s  %s\n' "$(date -u +%T)" "$*" | tee -a "$report/$stage-clock.txt"; }
note 'Preparing private desktop and synthetic audio'
export HOME="$root/home" XDG_RUNTIME_DIR="$root/runtime" WINEPREFIX="$root/prefix"
export WINEDEBUG=-all WINEARCH=win64 WINEDLLOVERRIDES='winealsa.drv,mscoree,mshtml,winedbg.exe,winemenubuilder.exe='
export PULSE_RUNTIME_PATH="$XDG_RUNTIME_DIR" PULSE_SERVER="unix:$XDG_RUNTIME_DIR/private"
mkdir -m 700 "$HOME" "$XDG_RUNTIME_DIR"
export OPENBLAS_NUM_THREADS=1
cat > "$root/synthetic.pa" <<EOF
load-module module-native-protocol-unix socket=$XDG_RUNTIME_DIR/private
load-module module-null-sink sink_name=FoxRecSystem rate=48000 channels=2
load-module module-null-sink sink_name=FoxRecVoice rate=44100 channels=1
load-module module-remap-source master=FoxRecVoice.monitor source_name=FoxRecMic
set-default-sink FoxRecSystem
set-default-source FoxRecMic
load-module module-sine sink=FoxRecSystem rate=48000 frequency=880
load-module module-sine sink=FoxRecVoice rate=44100 frequency=440
EOF
pulseaudio -n -F "$root/synthetic.pa" --daemonize=no --use-pid-file=no --exit-idle-time=-1 --log-level=warning >"$root/pulse.log" 2>&1 &
pulse=$!
cleanup() {
    timeout -k 2s 10s wineserver -k || true
    kill "$pulse" 2>/dev/null || true
    if [[ -f $root/pulse.log ]]; then tail -8 "$root/pulse.log"; fi
}
trap cleanup EXIT
for _ in {1..100}; do [[ -S "$XDG_RUNTIME_DIR/private" ]] && break; sleep .1; done
pactl list short sources
pactl list short sink-inputs
[[ $(pactl get-default-sink) == FoxRecSystem && $(pactl get-default-source) == FoxRecMic ]]
[[ $(pactl list short sinks | wc -l) == 2 && $(pactl list short sources | wc -l) == 3 ]]
wine --version
note 'Initializing Wine prefix for the native recorder'
# No .NET, browser installation or interactive prompts are needed. A prefix
# service can outlive reg.exe indefinitely, so do not wait for server exit.
timeout -k 10s 75s wine reg add 'HKCU\Software\Wine\Drivers' /v Audio /d pulse /f
note 'Wine is ready'
run_capture() {
    local name=$1 seconds=$2 folder="$root/$1"
    local exe="$PWD/audio-bin/FoxRec.Capture.exe"
    local failed=0
    local -a video_options=()
    if [[ ${FOXREC_QA_DESKTOP_TIMING:-} == 1 ]]; then
        video_options+=(--desktop-timing)
    fi
    if [[ ${FOXREC_QA_60:-} == 1 ]]; then
        video_options+=(--fps60)
    fi
    if [[ $name == rapid ]]; then
        export FOXREC_QA_RAPID_CHART=1
        video_options+=(--rapid)
    fi
    note "Testing $name, $seconds active seconds"
    timeout -k 20s "$((seconds + 210))" wine audio-bin/LongCapture.exe "Z:${exe//\//\\}" "Z:${folder//\//\\}" "$seconds" --audio || failed=1
    note "Recorder exited, failure flag $failed"
    if [[ -f "$folder/capture.log" ]]; then tail -10 "$folder/capture.log"; fi
    if [[ -f "$folder/encoder.log" ]]; then tail -10 "$folder/encoder.log"; fi
    for file in system-stats.json mic-stats.json capture-stats.json soak.csv; do
        if [[ -f $folder/$file ]]; then
            cp "$folder/$file" "$report/$name-$file"
            tail -1 "$folder/$file"
        else
            echo "Missing $file"
            failed=1
        fi
    done
    note 'Decoding all video frames and checking pause colors'
    timeout -k 5s 300s /usr/bin/python3 windows/qa/CheckLongCapture.py "$folder" --seconds "$seconds" "${video_options[@]}" 2>&1 | tee "$report/$name-video.txt" || failed=1
    note 'Checking the spectrum of each second of both channels'
    timeout -k 5s 300s /usr/bin/python3 windows/qa/CheckAudioTones.py "$folder" 2>&1 | tee "$report/$name-audio.txt" || failed=1
    note "Completed $name, failure flag $failed"
    return "$failed"
}
case "$stage" in
    probe)
        /usr/bin/python3 -B windows/qa/TestAudioTones.py
        run_capture probe 24 ;;
    rapid) run_capture rapid 180 ;;
    full) run_capture full 3600 ;;
esac
