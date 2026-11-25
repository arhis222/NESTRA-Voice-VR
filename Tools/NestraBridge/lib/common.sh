# Shared helpers for the NESTRA tools (sourced, not run directly).
NESTRA_DIR="${0:A:h}"
[[ "$NESTRA_DIR" == */lib ]] && NESTRA_DIR="${NESTRA_DIR:h}"
QUEST_IP_FILE="$HOME/.nestra_quest_ip"
BRIDGE_PORT="${NESTRA_PORT:-8787}"

find_adb() {
  command -v adb || ls /Applications/Unity/Hub/Editor/*/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb 2>/dev/null | tail -1
}

die() { echo "ERROR: $*"; echo; read -k 1 "?Press any key to close..."; exit 1; }

# True only if the Quest actually answers (a listed device can be "offline").
quest_alive() { [[ "$(timeout 6 $ADB -s "$1:5555" shell echo ok 2>/dev/null)" == ok* ]]; }

# The app reaches the bridge at 127.0.0.1 through adb reverse: make sure that tunnel exists.
ensure_tunnel() {
  ADB="${ADB:-$(find_adb)}"
  local ip="$(cat "$QUEST_IP_FILE" 2>/dev/null)"
  [[ -n "$ip" ]] || return 1
  "$ADB" -s "$ip:5555" reverse --list 2>/dev/null | grep -q "tcp:$BRIDGE_PORT" ||
    "$ADB" -s "$ip:5555" reverse tcp:$BRIDGE_PORT tcp:$BRIDGE_PORT >/dev/null 2>&1
}

# Connects the Quest over Wi-Fi (plug in USB once to set it up / refresh the IP).
connect_quest() {
  ADB="$(find_adb)"; [[ -x "$ADB" ]] || die "adb not found (install Unity Android support)."
  local usb ip
  usb=$($ADB devices | awk 'NR>1 && $2=="device" && $1 !~ /:/ {print $1; exit}')
  if [[ -n "$usb" ]]; then
    ip=$($ADB -s $usb shell ip -f inet addr show wlan0 | awk '/inet /{sub(/\/.*/,"",$2); print $2; exit}')
    [[ -z "$ip" ]] && die "Quest has no Wi-Fi IP. Is Wi-Fi on?"
    echo "$ip" > "$QUEST_IP_FILE"
    $ADB -s $usb tcpip 5555 >/dev/null && sleep 2
  else
    ip=$(cat "$QUEST_IP_FILE" 2>/dev/null)
    if [[ -n "$ip" ]] && quest_alive "$ip"; then
      echo "Quest already connected ($ip)."; ensure_tunnel; return 0
    fi
    # Stale/offline entry: drop it so we reconnect cleanly.
    [[ -n "$ip" ]] && $ADB disconnect "$ip:5555" >/dev/null 2>&1
    [[ -z "$ip" ]] && die "No saved Quest. Plug it in with USB-C once, then run again."
  fi
  if ! { $ADB connect "$ip:5555" | grep -q "connected" && quest_alive "$ip"; }; then
    # A stale adb background server is the usual cause: restart it and retry once.
    $ADB kill-server; sleep 1
    $ADB connect "$ip:5555" | grep -q "connected" && quest_alive "$ip"
  fi || die "Could not reach Quest at $ip. Same Wi-Fi? Quest awake? If the Quest rebooted, plug in USB once."
  echo "Quest connected: $ip"
  ensure_tunnel && echo "Tunnel to the bridge ready (adb reverse tcp:$BRIDGE_PORT)."
}

mirror_quest() {
  if ! command -v scrcpy >/dev/null; then
    echo "scrcpy is not installed. Installing with Homebrew..."
    brew install scrcpy || die "scrcpy install failed."
  fi
  ADB="$(find_adb)"; export ADB
  # Left-eye crop; adjust if the picture looks off (Quest 3: 2064x2208).
  # Prefer the Wi-Fi device when the USB cable is also plugged in.
  local serial="$(cat "$QUEST_IP_FILE" 2>/dev/null):5555"
  scrcpy -s "$serial" --crop="${NESTRA_CROP:-1832:1920:0:0}" --video-bit-rate=8M --max-fps=30 \
         --no-audio --window-title="NESTRA Quest" "$@"
}

start_bridge() { exec "$NESTRA_DIR/1-Start-Bridge.command"; }
