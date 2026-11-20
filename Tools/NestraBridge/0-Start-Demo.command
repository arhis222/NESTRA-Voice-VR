#!/bin/zsh
# NESTRA: ONE CLICK DEMO. Starts the bridge (new Terminal window), connects the Quest
# over Wi-Fi, checks the bridge, then mirrors the headset view on this Mac.
source "${0:A:h}/lib/common.sh"

echo "1/3 Starting bridge..."
osascript -e "tell application \"Terminal\" to do script \"'$NESTRA_DIR/1-Start-Bridge.command'\"" >/dev/null
for i in {1..30}; do
  curl -sf "http://127.0.0.1:$BRIDGE_PORT/health" >/dev/null && break
  sleep 1
done
curl -sf "http://127.0.0.1:$BRIDGE_PORT/health" >/dev/null || die "Bridge did not start. Check the bridge window (API key?)."
echo "    Bridge OK."

echo "2/3 Connecting Quest..."
connect_quest

echo "3/3 Mirroring Quest..."
mirror_quest
echo "Mirror closed. Bridge is still running in its own window."
sleep 3
