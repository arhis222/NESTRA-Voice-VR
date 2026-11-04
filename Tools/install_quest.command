#!/bin/zsh
set -e

PROJECT_DIR="${0:A:h:h}"
APK_PATH="$PROJECT_DIR/Builds/Quest/NESTRA-Voice-Quest.apk"
UNITY_ADB="/Applications/Unity/Hub/Editor/6000.4.4f1/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb"

if command -v adb >/dev/null 2>&1; then
  ADB="$(command -v adb)"
elif [[ -x "$UNITY_ADB" ]]; then
  ADB="$UNITY_ADB"
else
  echo "Android Debug Bridge was not found. Install Android Build Support in Unity Hub."
  exit 1
fi

if [[ ! -f "$APK_PATH" ]]; then
  echo "Quest APK was not found at:"
  echo "$APK_PATH"
  echo "Build it first with NESTRA > Build Quest APK in Unity."
  exit 1
fi

DEVICE_COUNT="$($ADB devices | awk 'NR > 1 && $2 == "device" { count++ } END { print count + 0 }')"
if [[ "$DEVICE_COUNT" -eq 0 ]]; then
  echo "No authorized Quest was found."
  echo "Enable Developer Mode, reconnect the USB-C data cable, then accept the USB debugging prompt inside the headset."
  exit 1
fi

echo "Installing NESTRA Voice..."
"$ADB" install -r "$APK_PATH"
echo "Forwarding the Quest app's port 8787 to this Mac..."
"$ADB" reverse tcp:8787 tcp:8787
echo "Done. Open App Library > Unknown Sources > NESTRA Voice on the headset."
