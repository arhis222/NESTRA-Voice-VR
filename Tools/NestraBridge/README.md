# NESTRA tools (double-click in Finder)

| File | What it does |
|---|---|
| `0-Start-Demo.command` | One click: bridge + Quest Wi-Fi connect + screen mirror |
| `1-Start-Bridge.command` | OpenAI bridge only (key stored in Keychain; `--reset-key` to change) |
| `2-Connect-Quest.command` | Wireless adb. USB-C needed only the first time / after Quest reboot |
| `3-Mirror-Quest.command` | Shows headset view on the Mac (installs scrcpy if missing) |
| `Test-Bridge.command` | Checks `/health` and a sample `/plan` request |

Mac and Quest must be on the same Wi-Fi. Mirror crop can be changed with `NESTRA_CROP`.
