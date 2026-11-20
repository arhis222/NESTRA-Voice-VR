#!/bin/zsh
# Quick check of the running bridge.
curl -s http://127.0.0.1:8787/health | python3 -m json.tool
curl -s -X POST http://127.0.0.1:8787/plan -H "Content-Type: application/json" \
  -d '{"command":"Replace the sofa with a bigger blue model","scene":{"gazeTargetId":"sofa-1","objects":[{"id":"sofa-1","kind":"sofa"}]}}' | python3 -m json.tool

echo; read -k 1 "?Press any key to close..."
