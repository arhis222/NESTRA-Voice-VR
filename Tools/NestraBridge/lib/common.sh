# Shared helpers for the NESTRA tools (sourced, not run directly).
NESTRA_DIR="${0:A:h}"
[[ "$NESTRA_DIR" == */lib ]] && NESTRA_DIR="${NESTRA_DIR:h}"
QUEST_IP_FILE="$HOME/.nestra_quest_ip"
BRIDGE_PORT="${NESTRA_PORT:-8787}"

find_adb() {
  command -v adb || ls /Applications/Unity/Hub/Editor/*/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb 2>/dev/null | tail -1
}

die() { echo "ERROR: $*"; echo; read -k 1 "?Press any key to close..."; exit 1; }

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
    if [[ -n "$ip" ]] && $ADB devices | grep -q "$ip:5555.*device"; then
      echo "Quest already connected ($ip)."; return 0
    fi
    [[ -z "$ip" ]] && die "No saved Quest. Plug it in with USB-C once, then run again."
  fi
  $ADB connect "$ip:5555" | grep -q "connected" || die "Could not reach Quest at $ip. Same Wi-Fi? Quest awake? If the Quest rebooted, plug in USB once."
  echo "Quest connected: $ip"
}

mirror_quest() {
  if ! command -v scrcpy >/dev/null; then
    echo "scrcpy is not installed. Installing with Homebrew..."
    brew install scrcpy || die "scrcpy install failed."
  fi
  ADB="$(find_adb)"; export ADB
  # Left-eye crop; adjust if the picture looks off (Quest 3: 2064x2208).
  scrcpy --crop="${NESTRA_CROP:-1832:1920:0:0}" --video-bit-rate=8M --max-fps=30 \
         --no-audio --window-title="NESTRA Quest" "$@"
}

start_bridge() { exec "$NESTRA_DIR/1-Start-Bridge.command"; }
