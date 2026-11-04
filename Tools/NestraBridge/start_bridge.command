#!/bin/zsh
set -e
cd "${0:A:h}"
if [[ -z "$OPENAI_API_KEY" ]]; then
  echo "Set OPENAI_API_KEY before starting the bridge."
  echo 'Example: export OPENAI_API_KEY="your-key"'
  exit 1
fi
exec /usr/bin/env python3 server.py
