#!/bin/zsh
# NESTRA: shows the Quest view on the Mac (connects wirelessly first).
source "${0:A:h}/lib/common.sh"
connect_quest
mirror_quest || die "Mirroring stopped unexpectedly."
