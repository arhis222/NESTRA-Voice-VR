# NESTRA Voice

Meta Quest 3 prototype for voice-first interior decoration. Speak in your own language.

Private repository collaborators can clone the project with:

```bash
git clone https://github.com/arhis222/NESTRA-Voice-VR.git
cd NESTRA-Voice-VR
```

The user can say or type a request such as:

> Replace the sofa with a bigger blue model, move the table closer, and add two lamps.

NESTRA sends the request together with a structured description of the current room to a local bridge. The bridge asks an LLM for a constrained JSON plan. Unity validates the plan, displays a green preview, and applies it only after confirmation.

The API key stays on the Mac and is never stored in the Quest APK.

## Implemented MVP

- Runtime-generated room and user interface.
- Sofa, table, chair, and lamp library.
- Voice recording on Quest or macOS.
- Speech-to-text in any language through the local bridge (automatic language detection).
- Scene-aware LLM planning with gaze target context.
- Safe actions: add, replace, remove, recolor, move, rotate, and scale.
- Multi-object actions in a single request.
- Relative placement: next to, near, between, in front of, and face (the app computes a free position).
- Atmosphere: warm, cool, dim, bright, and neutral lighting; lamps emit real light.
- Room-bound and basic collision validation.
- Green preview before execution.
- Confirm, cancel, and undo.
- Offline parser (basic English commands) when the bridge is unavailable.
- Existing controller placement, painting, notes, grab, delete, and locomotion tools.

## Open the project

Use Unity `6000.4.4f1`, which is already associated with this project.

1. Clone the private repository or download it through GitHub.
2. Open Unity Hub.
3. Select **Add > Add project from disk**.
4. Choose the cloned `MemoryRoomVR` directory.
5. Open `Assets/Scenes/MemoryRoomDemo.unity`.
6. Press Play.

Desktop controls:

- `WASD`: move.
- Hold the right mouse button: look.
- Type a command in the NESTRA panel and select **Send**.
- `V`: start or stop voice recording.
- `Enter`: confirm a preview.
- `Escape`: cancel a preview.
- `U`: undo the last confirmed change.
- `Tab`: change the original manual tool.
- `C`: change the selected manual furniture item.
- Left click: use the current manual tool.
- `G`: grab the aimed furniture.
- `Delete`: remove the aimed furniture or note.

Quest controls:

- Left stick click: show or hide the controls panel.
- Right stick click: switch the pointer between head gaze and the right hand.
- Left `Y`: start or stop voice recording.
- Left trigger: confirm the LLM preview.
- Left grip: cancel the LLM preview.
- Right `A`: change the original manual tool.
- Left `X`: change the selected manual item.
- Right trigger: use the manual tool.
- Right grip: grab furniture.
- Right `B`: delete the aimed furniture or note.
- Left stick: move.

## Start the LLM and speech bridge

The offline parser works without any account. Start the bridge to enable real speech transcription and LLM planning.

In Terminal:

```bash
cd "Tools/NestraBridge"
export OPENAI_API_KEY="your-api-key"
python3 server.py
```

Optional model overrides:

```bash
export NESTRA_LLM_MODEL="gpt-4o-mini"
export NESTRA_TRANSCRIBE_MODEL="gpt-4o-mini-transcribe"
```

The bridge listens on port `8787`. Keep the API key only in the Terminal environment. Do not put it in a Unity asset, source file, APK, or Git repository.

Test the bridge:

```bash
curl http://127.0.0.1:8787/health
```

## Connect Quest to the bridge

For a USB-only development connection, use Android Debug Bridge port reversal:

```bash
adb reverse tcp:8787 tcp:8787
```

Then keep the application server address as:

```text
http://127.0.0.1:8787
```

This avoids school Wi-Fi restrictions and is the recommended demo setup.

For a wireless connection, connect the Mac and Quest to the same network, find the Mac address with:

```bash
ipconfig getifaddr en0
```

Enter `http://MAC_IP:8787` in the NESTRA panel and select **Save**. Some school networks block communication between devices. If that happens, use USB port reversal or a phone hotspot.

## Build the Quest APK

The project already contains OpenXR configuration and a build command.

From Unity:

1. Open **MemoryRoom > Configure OpenXR for Quest**.
2. Open **NESTRA > Build Quest APK**.
3. Wait for Unity to switch to Android and compile the IL2CPP ARM64 build.

The resulting APK is written to:

```text
Builds/Quest/NESTRA-Voice-Quest.apk
```

You can also build from Terminal:

```bash
UNITY_EDITOR="/Applications/Unity/Hub/Editor/6000.4.4f1/Unity.app/Contents/MacOS/Unity"
"$UNITY_EDITOR" \
  -batchmode -quit \
  -projectPath "$PWD" \
  -executeMethod MemoryRoom.Editor.MemoryRoomProjectSetup.BuildQuestApk \
  -logFile -
```

## Install on Meta Quest 3

1. Create or join a Meta developer organization and verify the Meta account.
2. Pair the headset with the Meta Horizon mobile app.
3. Enable **Developer Mode** for the headset in the mobile app.
4. Connect the Quest to the Mac with a USB-C data cable.
5. Put on the headset and choose **Always allow from this computer** for USB debugging.
6. Verify the connection:

```bash
adb devices
```

7. Install or update the application:

```bash
adb install -r "Builds/Quest/NESTRA-Voice-Quest.apk"
```

8. If you use the local bridge, enable USB port reversal:

```bash
adb reverse tcp:8787 tcp:8787
```

9. In the headset, open **Library > Unknown Sources > NESTRA Voice**.
10. Accept the microphone permission request.

For this Mac, the same installation and port-forwarding steps are automated by:

```bash
open "Tools/install_quest.command"
```

If the script reports that no authorized Quest was found, put on the headset and accept the USB debugging prompt, then run it again.

Meta Quest Link does not run on macOS. Use APK deployment, Meta Quest Developer Hub, or Meta XR Simulator.

## Team workflow

The repository contains only source files and reproducible Unity settings. Generated folders such as `Library`, `Temp`, `UserSettings`, and `Builds` are intentionally excluded.

Before starting work:

```bash
git pull --rebase
```

Create a short branch for each change:

```bash
git switch -c feature/short-description
```

After testing in Unity:

```bash
git add Assets Packages ProjectSettings Tools README.md
git commit -m "Describe the change"
git push -u origin HEAD
```

Open a pull request on GitHub instead of editing `main` directly. Never commit an OpenAI API key, `.env` file, keystore, Unity `Library` folder, or generated APK.

## Safety model

The LLM never runs arbitrary C# code. It can only return a validated list of predefined JSON actions. Unity clamps scale and room positions, performs a basic overlap correction, shows a preview, and requires confirmation. The current collision handling is suitable for a classroom prototype, not for purchase or architectural decisions.

## Main project files

- `Assets/MemoryRoom/Scripts/MemoryRoomRuntime.cs`: room, XR rig, and manual interactions.
- `Assets/MemoryRoom/Scripts/NestraVoiceAssistant.cs`: voice, LLM requests, previews, scene actions, and offline parser.
- `Assets/MemoryRoom/Editor/MemoryRoomProjectSetup.cs`: OpenXR setup and Quest APK build.
- `Assets/Plugins/Android/AndroidManifest.xml`: Internet and microphone permissions.
- `Tools/NestraBridge/server.py`: local speech and LLM bridge.
