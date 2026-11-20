#!/bin/zsh
# NESTRA: starts the OpenAI bridge. The key is kept in the macOS Keychain (asked once).
# Reset key: ./1-Start-Bridge.command --reset-key
cd "${0:A:h}" || exit 1
KC_SERVICE="nestra-openai"

if [[ "$1" == "--reset-key" ]]; then
  security delete-generic-password -s "$KC_SERVICE" >/dev/null 2>&1
  echo "Stored key removed."
fi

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

old=$(lsof -ti tcp:${NESTRA_PORT:-8787} 2>/dev/null)
[[ -n "$old" ]] && kill $old 2>/dev/null && sleep 1

echo "Mac Wi-Fi IP (use in the app): $(ipconfig getifaddr en0 2>/dev/null || echo unknown)"
exec /usr/bin/env python3 server.py
