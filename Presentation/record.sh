#!/bin/zsh
# Records scripted NESTRA demo clips from the Quest and converts them to GIFs.
# Needs: adb (Unity's), scrcpy, ffmpeg, a Quest on Wi-Fi adb, the bridge running, the headset worn.
#
# Each clip launches the app with a chain of steps (nestra_command extra):
#   "typed command"   a voice request, as if it had been spoken
#   wait=N            pause N seconds
#   @face / @stand=x,z / @mode=note|paint|furniture / @note=text / @paint / @clearpaint   room steps
set -e
HERE="${0:A:h}"
ADB="${ADB:-/Applications/Unity/Hub/Editor/6000.4.4f1/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb}"
SERIAL="${SERIAL:-$(cat ~/.nestra_quest_ip):5555}"
PKG=com.group5.nestravoice
ACT="$PKG/com.unity3d.player.UnityPlayerGameActivity"
CROP="${CROP:-1360:1360:236:280}"      # centre of the left eye, avoids the black lens corners
mkdir -p "$HERE/raw" "$HERE/gifs" "$HERE/stills"

adbq() { "$ADB" -s "$SERIAL" "$@"; }

# name  total-seconds  chain
# Recording starts only after the app is rendering (so the headset's camera view of the real room is
# never captured); the chain gets a leading pause so its first step happens just after recording begins.
clip() {
  local name="$1" seconds="$2" chain="$3"
  echo "== $name (${seconds}s)"
  adbq shell am force-stop $PKG
  adbq reverse tcp:8787 tcp:8787 >/dev/null 2>&1 || true
  adbq logcat -c
  adbq shell "am start -n $ACT -e nestra_command 'wait=8||$chain'" >/dev/null 2>&1
  # Wait until the app reports that it is running and tracking.
  local ready=0
  for i in {1..60}; do
    if adbq logcat -d -s Unity | grep -q "NESTRA tracking origin"; then ready=1; break; fi
    sleep 0.5
  done
  if [[ $ready -ne 1 ]]; then echo "App did not start (is a Guardian dialog showing?). Skipping $name."; return 1; fi
  scrcpy -s "$SERIAL" --crop="$CROP" --video-bit-rate=8M --max-fps=30 --no-audio --no-playback \
         --record="$HERE/raw/$name.mp4" --time-limit="$seconds" >/dev/null 2>&1 || true
}

gif() {   # name  [fps]  [width]
  local name="$1" fps="${2:-10}" width="${3:-640}"
  ffmpeg -v error -y -i "$HERE/raw/$name.mp4" \
    -vf "fps=$fps,scale=$width:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=96[p];[b][p]paletteuse=dither=bayer:bayer_scale=4" \
    "$HERE/gifs/$name.gif"
}

sheet() { # name  seconds-between-frames  -> contact sheet to pick still frames
  local name="$1" every="${2:-3}"
  ffmpeg -v error -y -i "$HERE/raw/$name.mp4" -vf "fps=1/$every,scale=420:-1,tile=4x3" -frames:v 1 "$HERE/stills/_sheet_$name.png"
}

START="@stand=0,-2.4||@face"

case "${1:-all}" in
  intro)     clip 01-intro-room-and-manual 30 "$START||wait=3||@help=1||wait=6||@help=2||wait=6||@help=0||wait=4" ;;
  multi)     clip 02-voice-several-objects 52 "$START||wait=3||add two chairs next to the sofa||wait=5||confirm||wait=3||make all the chairs blue||wait=6||confirm||wait=4||undo||wait=4" ;;
  relative)  clip 03-left-right-from-my-view 44 "$START||wait=3||move the sofa to my left||wait=6||confirm||wait=3||move the table to my right||wait=6||confirm||wait=4" ;;
  lighting)  clip 04-atmosphere-lighting 46 "$START||wait=3||make the room warmer||wait=6||confirm||wait=4||dim the lights||wait=6||confirm||wait=4||reset the lighting||wait=6||confirm||wait=3" ;;
  landmark)  clip 05-near-the-window 46 "$START||wait=3||add two chairs||wait=5||confirm||wait=3||remove the chair near the window||wait=6||confirm||wait=4" ;;
  tools)     clip 06-notes-and-paint 30 "$START||wait=2||@mode=note||@note=Replace this lamp||wait=4||@mode=paint||@paint||wait=6" ;;
  gifs)      for f in "$HERE"/raw/[0-9]*.mp4; do n="${f:t:r}"; gif "$n"; sheet "$n"; done ;;
  all)       "$0" intro; "$0" multi; "$0" relative; "$0" lighting; "$0" landmark; "$0" tools; "$0" gifs ;;
esac
