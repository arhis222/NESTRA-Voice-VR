#!/bin/zsh
# Captures demo-camera frames (level, well framed, no passthrough) from the Quest and builds GIFs + stills.
# Needs: Quest on Wi-Fi adb with the app installed, headset awake, bridge running. No one has to wear the headset.
HERE="${0:A:h}"
ADB="${ADB:-/Applications/Unity/Hub/Editor/6000.4.4f1/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb}"
SERIAL="${SERIAL:-$(cat ~/.nestra_quest_ip):5555}"
PKG=com.group5.nestravoice
ACT="$PKG/com.unity3d.player.UnityPlayerGameActivity"
REMOTE="/sdcard/Android/data/$PKG/files/shots"
CAM="@demo=1||@cam=0,1.55,-3.3,0,8,62"
FPS=6
mkdir -p "$HERE/frames" "$HERE/gifs" "$HERE/stills"
adbq() { "$ADB" -s "$SERIAL" "$@"; }

# name  seconds  chain
capture() {
  local name="$1" seconds="$2" chain="$3"
  echo "== $name (${seconds}s)"
  adbq shell am force-stop $PKG
  adbq shell rm -rf "$REMOTE/$name" 2>/dev/null
  adbq reverse tcp:8787 tcp:8787 >/dev/null 2>&1 || true
  adbq logcat -c
  adbq shell "am start -n $ACT -e nestra_command '$CAM||@rec=$name,$seconds,$FPS||$chain'" >/dev/null 2>&1
  # wait for the recording to report completion
  for i in {1..400}; do
    if adbq logcat -d -s Unity | grep -q "NESTRA recording saved: $name"; then break; fi
    sleep 1
  done
  rm -rf "$HERE/frames/$name"; mkdir -p "$HERE/frames/$name"
  adbq pull "$REMOTE/$name/." "$HERE/frames/$name/" >/dev/null 2>&1
  echo "   frames: $(ls "$HERE/frames/$name" | wc -l | tr -d ' ')"
}

make_gif() {   # name  width
  local name="$1" width="${2:-800}"
  ffmpeg -v error -y -framerate $FPS -i "$HERE/frames/$name/frame_%04d.png" \
    -vf "scale=$width:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=bayer:bayer_scale=3" \
    "$HERE/gifs/$name.gif"
  echo "   gif: $(ls -la "$HERE/gifs/$name.gif" | awk '{print $5}') bytes"
}

grab_stills() {
  echo "== stills"
  adbq shell am force-stop $PKG
  adbq shell rm -f "$REMOTE/final-room.png" "$REMOTE/manuel-1.png" "$REMOTE/manuel-2.png" 2>/dev/null
  adbq reverse tcp:8787 tcp:8787 >/dev/null 2>&1 || true
  adbq logcat -c
  adbq shell "am start -n $ACT -e nestra_command '$CAM||wait=2||@shot=final-room||@help=1||wait=1.5||@shot=manuel-1||@help=2||wait=1.5||@shot=manuel-2||@help=0||wait=1'" >/dev/null 2>&1
  for i in {1..120}; do
    if adbq logcat -d -s Unity | grep -q "NESTRA shot saved: manuel-2"; then break; fi
    sleep 1
  done
  for n in final-room manuel-1 manuel-2; do adbq pull "$REMOTE/$n.png" "$HERE/stills/$n.png" >/dev/null 2>&1; done
  ls "$HERE/stills" | tr '\n' ' '; echo
}

case "${1:-all}" in
  stills)   grab_stills ;;
  multi)    capture g2-plusieurs-objets 52 "wait=2||ajoute deux chaises à côté du canapé||wait=4||confirme||wait=3||change la couleur de toutes les chaises en bleu||wait=5||confirme||wait=3||défaire||wait=3" ; make_gif g2-plusieurs-objets ;;
  relative) capture g3-gauche-droite 40 "wait=2||déplace le canapé à ma gauche||wait=5||confirme||wait=3||déplace la table à ma droite||wait=5||confirme||wait=3" ; make_gif g3-gauche-droite ;;
  lighting) capture g4-ambiance 44 "wait=2||rends la pièce plus chaleureuse||wait=5||confirme||wait=3||tamise les lumières||wait=5||confirme||wait=3||remets la lumière normale||wait=5||confirme||wait=2" ; make_gif g4-ambiance ;;
  landmark) capture g5-pres-de-la-fenetre 44 "wait=2||ajoute deux chaises||wait=4||confirme||wait=3||supprime la chaise près de la fenêtre||wait=6||confirme||wait=3" ; make_gif g5-pres-de-la-fenetre ;;
  tools)    capture g6-notes-et-peinture 18 "@cam=0,1.5,-2.3,180,0,58||wait=1||@mode=note||@note=Remplacer cette lampe||wait=3||@mode=paint||@paint||wait=4" ; make_gif g6-notes-et-peinture ;;
  all)      "$0" stills; for s in multi relative lighting landmark tools; do "$0" $s; done ;;
esac
