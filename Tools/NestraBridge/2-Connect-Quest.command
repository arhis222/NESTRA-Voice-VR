#!/bin/zsh
# NESTRA: connects the Quest over Wi-Fi (adb). Plug in USB-C only the first time / after a Quest reboot.
source "${0:A:h}/lib/common.sh"
connect_quest
sleep 2
