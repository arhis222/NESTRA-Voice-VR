#!/bin/zsh
# NESTRA: starts the OpenAI bridge and KEEPS it alive. The key is kept in the macOS Keychain (asked once).
#   - restarts the server automatically if it ever stops or crashes
#   - keeps the Quest tunnel (adb reverse) in place, so the app always finds the bridge
#   - starting it twice does not kill a bridge that is already healthy (it restarts only if server.py changed)
# Stop with Ctrl+C. Reset the stored key: ./1-Start-Bridge.command --reset-key
cd "${0:A:h}" || exit 1
source "${0:A:h}/lib/common.sh"
KC_SERVICE="nestra-openai"
PORT="${NESTRA_PORT:-8787}"
STATE="${NESTRA_STATE:-$HOME/.nestra_bridge}"          # $STATE.pid and $STATE.stamp

if [[ "$1" == "--reset-key" ]]; then
  security delete-generic-password -s "$KC_SERVICE" >/dev/null 2>&1
  echo "Stored key removed."
fi

# --- already running? keep it, unless server.py changed since it was started -------------------
stamp="$(md5 -q server.py 2>/dev/null)"
if curl -sf "http://127.0.0.1:$PORT/health" >/dev/null 2>&1 && [[ "$(cat "$STATE.stamp" 2>/dev/null)" == "$stamp" ]]; then
  echo "Bridge already running on port $PORT (up to date). Nothing to do."
  sleep 2
  exit 0
fi

# --- API key -------------------------------------------------------------------------------
[[ -z "$OPENAI_API_KEY" ]] && OPENAI_API_KEY="$(security find-generic-password -s "$KC_SERVICE" -w 2>/dev/null)"
if [[ -z "$OPENAI_API_KEY" ]]; then
  read -s "OPENAI_API_KEY?OpenAI API key (saved to Keychain, asked once): "
  echo
  [[ -z "$OPENAI_API_KEY" ]] && { echo "No key entered."; exit 1; }
  security add-generic-password -U -s "$KC_SERVICE" -a "$USER" -w "$OPENAI_API_KEY"
fi
export OPENAI_API_KEY
export NESTRA_LLM_MODEL="${NESTRA_LLM_MODEL:-gpt-4o-mini}"
export NESTRA_TRANSCRIBE_MODEL="${NESTRA_TRANSCRIBE_MODEL:-gpt-transcribe}"
export NESTRA_PORT="$PORT"

# --- replace an older bridge (its supervisor first, then anything left on the port) ---------
oldpid="$(cat "$STATE.pid" 2>/dev/null)"
if [[ -n "$oldpid" ]] && kill -0 "$oldpid" 2>/dev/null && [[ "$oldpid" != "$$" ]]; then
  kill "$oldpid" 2>/dev/null; sleep 1
fi
leftover=$(lsof -ti tcp:$PORT 2>/dev/null)
[[ -n "$leftover" ]] && kill $leftover 2>/dev/null && sleep 1
echo $$ > "$STATE.pid"
echo "$stamp" > "$STATE.stamp"

# --- tunnel keeper: the app reaches the bridge at 127.0.0.1 through adb reverse -----------------
keep_tunnel() {
  ADB="$(find_adb)"; [[ -x "$ADB" ]] || return
  local was_ok=1
  while true; do
    local ip="$(cat "$QUEST_IP_FILE" 2>/dev/null)"
    if [[ -n "$ip" ]]; then
      if ! "$ADB" -s "$ip:5555" reverse --list 2>/dev/null | grep -q "tcp:$PORT"; then
        "$ADB" connect "$ip:5555" >/dev/null 2>&1
        if "$ADB" -s "$ip:5555" reverse tcp:$PORT tcp:$PORT >/dev/null 2>&1; then
          echo "[tunnel] Quest $ip: adb reverse tcp:$PORT restored"; was_ok=1
        elif [[ $was_ok -eq 1 ]]; then
          echo "[tunnel] Quest $ip not reachable (headset asleep or Wi-Fi?). Retrying..."; was_ok=0
        fi
      fi
    fi
    sleep 5
  done
}
keep_tunnel &
KEEPER=$!

stop_all() {
  echo; echo "Stopping bridge..."
  kill $KEEPER 2>/dev/null
  [[ -n "$SERVER" ]] && kill $SERVER 2>/dev/null
  rm -f "$STATE.pid" "$STATE.stamp"
  exit 0
}
trap stop_all INT TERM HUP

echo "NESTRA bridge on port $PORT (restarts itself if it stops). Quest: tunnel kept automatically; nothing to type in the app."
echo "Stop with Ctrl+C."

# --- supervisor: run the server, restart it whenever it exits -------------------------------------
while true; do
  /usr/bin/env python3 server.py &
  SERVER=$!
  wait $SERVER
  code=$?
  SERVER=""
  echo "[bridge] server stopped (exit $code). Restarting in 2 s..."
  sleep 2
done
