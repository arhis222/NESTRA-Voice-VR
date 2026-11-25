using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.XR;

#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace MemoryRoom
{
    [Serializable]
    public sealed class NestraVector3
    {
        public float x;
        public float y;
        public float z;

        public static NestraVector3 From(Vector3 value) => new() { x = value.x, y = value.y, z = value.z };
        public Vector3 ToVector3() => new(x, y, z);
    }

    /// <summary>A fixed feature of the room (window, rug, a wall...) the planner can refer to.</summary>
    [Serializable]
    public sealed class NestraLandmark
    {
        public string name;
        public NestraVector3 position;
        public float extentX;
        public float extentZ;
    }

    [Serializable]
    public sealed class NestraLandmarkDistance
    {
        public string name;
        public float distance;
    }

    [Serializable]
    public sealed class NestraSceneObject
    {
        public string id;
        public string kind;
        public string color;
        public NestraVector3 position;
        public NestraVector3 scale;
        public float rotationY;
        // Planner context, computed from the snapshot when a request is sent (not stored for undo).
        public float distance;
        public string bearing;
        public string region;
        public string nearestId;
        public float gazeAngle;
        // Position relative to the player: metres to the right (+) or left (-), and metres straight ahead.
        public float lateral;
        public float ahead;
        // Rank among objects of the same kind, from the player's point of view (1 = leftmost / closest).
        public int leftRank;
        public int nearRank;
        public int kindCount;
        public List<NestraLandmarkDistance> landmarkDistances = new();
    }

    [Serializable]
    public sealed class NestraSceneSnapshot
    {
        public string gazeTargetId;
        public NestraVector3 gazePoint;
        public string gazeSurface;
        public NestraVector3 playerPosition;
        public NestraVector3 playerForward;
        public List<NestraSceneObject> objects = new();
        public float roomWidth = 8f;
        public float roomDepth = 8f;
        public string lightPreset = "neutral";
        public float lightIntensity = 1f;
        public List<NestraLandmark> landmarks = new();
    }

    [Serializable]
    public sealed class NestraAction
    {
        public string type;
        public string targetId;
        public List<string> targetIds = new();
        public string targetKind;
        public string furnitureType;
        public string color;
        public float scaleFactor = 1f;
        public string positionMode;
        public float x;
        public float z;
        public float rotationY;
        public int quantity = 1;
        public string relation;
        // Direction relative to the player when the request was made: left, right, forward, backward,
        // closer, farther. The app turns it into world coordinates, so the planner never has to.
        public string moveDirection;
        public float moveDistance;
        public string referenceId;
        public string referenceId2;
        public string lightPreset;
        public float lightIntensity = 1f;
    }

    [Serializable]
    public sealed class NestraActionPlan
    {
        public string assistantMessage;
        public string responseType = "plan";
        public List<NestraAction> actions = new();
    }

    [Serializable]
    internal sealed class NestraTurn
    {
        public string question;
        public string answer;
        public string selectedId;
    }

    [Serializable]
    internal sealed class NestraHealth
    {
        public bool llmConfigured;
    }

    [Serializable]
    internal sealed class NestraPlanRequest
    {
        public string command;
        public NestraSceneSnapshot scene;
        public List<NestraTurn> turns = new();
    }

    [Serializable]
    internal sealed class NestraTextResponse
    {
        public string text;
        public string error;
    }

    /// <summary>
    /// Voice-first assistant for NESTRA. It records speech in any language, sends scene context to
    /// a local bridge, previews constrained JSON actions, and requires confirmation.
    /// A deterministic English parser keeps the prototype usable without a network or API key.
    /// </summary>
    public sealed class NestraVoiceAssistant : MonoBehaviour
    {
        private const int SampleRate = 16000;
        private const int MaxRecordingSeconds = 12;
        private const float RoomLimit = 3.65f;

        private readonly Dictionary<string, Color> namedColors = new(StringComparer.OrdinalIgnoreCase)
        {
            ["blue"] = new Color(0.12f, 0.34f, 0.78f),
            ["navy"] = new Color(0.05f, 0.15f, 0.34f),
            ["red"] = new Color(0.72f, 0.12f, 0.10f),
            ["orange"] = new Color(0.91f, 0.34f, 0.12f),
            ["yellow"] = new Color(0.92f, 0.72f, 0.16f),
            ["green"] = new Color(0.15f, 0.58f, 0.32f),
            ["white"] = new Color(0.92f, 0.92f, 0.90f),
            ["black"] = new Color(0.08f, 0.08f, 0.09f),
            ["grey"] = new Color(0.45f, 0.48f, 0.52f),
            ["gray"] = new Color(0.45f, 0.48f, 0.52f),
            ["beige"] = new Color(0.72f, 0.62f, 0.48f),
            ["brown"] = new Color(0.35f, 0.20f, 0.11f),
            ["pink"] = new Color(0.86f, 0.38f, 0.56f),
            ["purple"] = new Color(0.48f, 0.22f, 0.66f),
        };

        private string serverUrl;
        private string typedCommand = "Replace the sofa with a bigger blue model";
        private string lastTranscript = "";
        private string status = "Ready. Press Y to speak or type a request.";
        private bool serverAvailable;
        private bool requestInFlight;
        private bool recording;
        private AudioClip recordingClip;
        private InputDevice leftDevice;
        private bool previousVoiceButton;
        private bool previousUndoClick;
        private InputDevice rightDevice;
        private bool previousConfirmButton;
        private bool previousCancelButton;
        private NestraSceneSnapshot pendingBefore;
        private NestraSceneSnapshot pendingAfter;
        private NestraSceneSnapshot undoSnapshot;

        private NestraSceneSnapshot recordingScene;
        private NestraPlanRequest conversation;
        private string question;
        private bool HasQuestion => !string.IsNullOrEmpty(question);

        private bool HasPending => pendingBefore != null && pendingAfter != null;

        private void Start()
        {
            serverUrl = PlayerPrefs.GetString("NestraServerUrl", "http://127.0.0.1:8787");
            EnsureDemoFurniture();
            ApplyLighting("neutral", 1f);
            StartCoroutine(RequestMicrophonePermission());
            StartCoroutine(RunLaunchCommand());
            StartCoroutine(CheckServer());
        }

        private void Update()
        {
            if (!leftDevice.isValid)
                leftDevice = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);

            bool voiceButton = ReadButton(leftDevice, CommonUsages.secondaryButton) || Input.GetKey(KeyCode.V);
            bool confirmButton = ReadFloat(leftDevice, CommonUsages.trigger) > 0.7f || Input.GetKey(KeyCode.Return);
            bool cancelButton = ReadFloat(leftDevice, CommonUsages.grip) > 0.7f || Input.GetKey(KeyCode.Escape);

            if (voiceButton && !previousVoiceButton && !requestInFlight)
                ToggleRecording();
            if (confirmButton && !previousConfirmButton && HasPending)
                ConfirmPreview();
            if (cancelButton && !previousCancelButton && (HasPending || HasQuestion))
                CancelInteraction();
            // Undo: right stick click on the Quest (the right Meta button belongs to the system and cannot
            // be read by apps), U on a keyboard, or say "undo".
            if (!rightDevice.isValid) rightDevice = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            bool undoClick = ReadButton(rightDevice, CommonUsages.primary2DAxisClick);
            if (!requestInFlight && !recording && ((undoClick && !previousUndoClick) || Input.GetKeyDown(KeyCode.U)))
                UndoLastChange();
            previousUndoClick = undoClick;

            if (Time.unscaledTime >= nextHealthCheck && !healthCheckRunning && !requestInFlight && !recording)
            {
                nextHealthCheck = Time.unscaledTime + 8f;
                StartCoroutine(CheckServer());
            }

            previousVoiceButton = voiceButton;
            previousConfirmButton = confirmButton;
            previousCancelButton = cancelButton;
        }

        private void OnGUI()
        {
            const float width = 540f;
            GUILayout.BeginArea(new Rect(18f, 18f, width, 238f), GUI.skin.box);
            GUILayout.Label("NESTRA VOICE");
            GUILayout.Label("Bridge: " + (serverAvailable ? "connected" : "offline fallback") + "   " + serverUrl);

            GUILayout.BeginHorizontal();
            serverUrl = GUILayout.TextField(serverUrl, GUILayout.Width(410f));
            if (GUILayout.Button("Save", GUILayout.Width(90f)))
            {
                PlayerPrefs.SetString("NestraServerUrl", serverUrl.TrimEnd('/'));
                PlayerPrefs.Save();
                StartCoroutine(CheckServer());
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            typedCommand = GUILayout.TextField(typedCommand, GUILayout.Width(410f));
            GUI.enabled = !requestInFlight && !recording;
            if (GUILayout.Button("Send", GUILayout.Width(90f))) SubmitCommand(typedCommand);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUI.enabled = !requestInFlight;
            if (GUILayout.Button(recording ? "Stop recording" : "Record voice", GUILayout.Width(150f))) ToggleRecording();
            GUI.enabled = HasPending;
            if (GUILayout.Button("Confirm", GUILayout.Width(105f))) ConfirmPreview();
            GUI.enabled = HasPending || HasQuestion;
            if (GUILayout.Button("Cancel", GUILayout.Width(105f))) CancelInteraction();
            GUI.enabled = undoSnapshot != null;
            if (GUILayout.Button("Undo", GUILayout.Width(105f))) UndoLastChange();
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Label("Status: " + status);
            if (!string.IsNullOrWhiteSpace(lastTranscript)) GUILayout.Label("You said: “" + lastTranscript + "”");
            GUILayout.EndArea();
        }

        public void SubmitCommand(string command) => SubmitCommand(command, CaptureScene());

        private void SubmitCommand(string command, NestraSceneSnapshot context)
        {
            if (requestInFlight || string.IsNullOrWhiteSpace(command)) return;
            // Spoken words are normalised (punctuation, quotes, apostrophes) before the local shortcuts.
            string normalized = command.Trim().Trim('"', '“', '”', '«', '»', ' ').TrimEnd('.', '?', '!', ',', '…')
                .Replace('’', '\'').ToLowerInvariant();
            lastTranscript = command.Trim();

            // Undo / confirm / cancel are handled here, in several languages, never by the LLM.
            // "annule" and "cancel" mean cancel while a preview is open, and undo once it was applied.
            if (UndoWords.IsMatch(normalized) || (CancelWords.IsMatch(normalized) && !HasPending && !HasQuestion && undoSnapshot != null))
            {
                if (HasPending || HasQuestion) CancelInteraction();
                else
                {
                    ClearConversation();
                    UndoLastChange();
                }
                return;
            }
            if (CancelWords.IsMatch(normalized))
            {
                CancelInteraction();
                return;
            }
            if (!HasQuestion && ConfirmWords.IsMatch(normalized))
            {
                ConfirmPreview();
                return;
            }
            if (HasPending)
            {
                status = "Confirm or cancel the current preview first.";
                return;
            }

            // "write call the electrician" edits the aimed note (or creates one with the Note tool).
            Match noteText = Regex.Match(command.Trim(), @"^(?:write|label|note\s*:|écris|ecris|étiquette|etiquette|yaz|not\s*:)\s*[:,\-]?\s*(.+)$", RegexOptions.IgnoreCase);
            if (noteText.Success && NoteTextHandler != null)
            {
                string text = noteText.Groups[1].Value.Trim().TrimEnd('.', '!', '?');
                if (text.Length > 0 && NoteTextHandler(text))
                {
                    status = "Note text set: \u201C" + text + "\u201D";
                    return;
                }
            }

            if (HasQuestion)
            {
                conversation.turns.Add(new NestraTurn {
                    question = question, answer = command.Trim(), selectedId = context.gazeTargetId
                });
                question = null;
            }
            else conversation = new NestraPlanRequest { command = command.Trim(), scene = context };
            StartCoroutine(RequestPlan(conversation));
        }

        private void ClearConversation()
        {
            conversation = null;
            question = null;
        }

        private void CancelInteraction()
        {
            if (requestInFlight) return;
            ClearConversation();
            if (HasPending) CancelPreview();
            else status = "Request cancelled.";
        }

        private IEnumerator RequestPlan(NestraPlanRequest payload)
        {
            requestInFlight = true;
            status = "Understanding the request…";
            NestraActionPlan plan = null;
            NestraContext.Enrich(payload.scene);
            planScene = payload.scene;
            foreach (NestraSceneObject item in payload.scene.objects)
            {
                NestraLandmarkDistance window = item.landmarkDistances.Find(l => l.name == "window");
                Debug.Log($"NESTRA scene: {item.kind} @({item.position.x:F1},{item.position.z:F1}) windowDistance={(window != null ? window.distance.ToString("F1") : "-")} " +
                          $"bearing={item.bearing} lateral={item.lateral:F1} leftRank={item.leftRank}/{item.kindCount} gazeAngle={item.gazeAngle:F0} via={(serverAvailable ? "bridge" : "offline")}");
            }
            if (serverAvailable)
            {
                byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
                using UnityWebRequest request = new(serverUrl.TrimEnd('/') + "/plan", "POST")
                {
                    uploadHandler = new UploadHandlerRaw(body),
                    downloadHandler = new DownloadHandlerBuffer(),
                    timeout = 55
                };
                request.SetRequestHeader("Content-Type", "application/json");
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success)
                {
                    try { plan = JsonUtility.FromJson<NestraActionPlan>(request.downloadHandler.text); }
                    catch (ArgumentException) { status = "Invalid bridge response."; }
                }
                else if (request.result == UnityWebRequest.Result.ConnectionError) serverAvailable = false;
            }

            plan ??= LocalEnglishPlanner.CreatePlan(payload);
            requestInFlight = false;
            if (plan.responseType == "clarification")
            {
                question = string.IsNullOrWhiteSpace(plan.assistantMessage)
                    ? "Which item do you mean? Describe it, for example the left chair." : plan.assistantMessage;
                status = question;
                yield break;
            }
            ClearConversation();
            if (plan.actions == null || plan.actions.Count == 0)
            {
                status = plan.assistantMessage ?? "No supported action.";
                yield break;
            }
            ApplyPreview(plan);
        }

        private void ToggleRecording()
        {
            if (recording)
            {
                StopRecordingAndTranscribe();
                return;
            }

#if UNITY_ANDROID
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                Permission.RequestUserPermission(Permission.Microphone);
                status = "Microphone permission requested. Press Y again after accepting.";
                return;
            }
#endif
            if (Microphone.devices.Length == 0)
            {
                status = "No microphone was detected. Use the text field.";
                return;
            }

            recordingScene = CaptureScene();
            recordingClip = Microphone.Start(null, false, MaxRecordingSeconds, SampleRate);
            recording = recordingClip != null;
            status = recording ? "Listening… Press Y again when you finish." : "Could not start the microphone.";
        }

        private void StopRecordingAndTranscribe()
        {
            if (!recording || recordingClip == null) return;
            int samplePosition = Microphone.GetPosition(null);
            if (samplePosition <= 0 && !Microphone.IsRecording(null)) samplePosition = recordingClip.samples;
            Microphone.End(null);
            recording = false;
            byte[] wav = WavEncoder.Encode(recordingClip, samplePosition);
            Destroy(recordingClip);
            recordingClip = null;

            StartCoroutine(Transcribe(wav, recordingScene));
        }

        private IEnumerator Transcribe(byte[] wav, NestraSceneSnapshot context)
        {
            requestInFlight = true;
            if (!serverAvailable)
            {
                yield return CheckServer();
                if (!serverAvailable)
                {
                    requestInFlight = false;
                    status = "Speech needs a configured bridge. Reconnect and try again, or type the command.";
                    yield break;
                }
            }
            status = "Transcribing speech…";
            WWWForm form = new();
            form.AddBinaryData("file", wav, "nestra-command.wav", "audio/wav");
            using UnityWebRequest request = UnityWebRequest.Post(serverUrl.TrimEnd('/') + "/transcribe", form);
            request.timeout = 70;
            yield return request.SendWebRequest();
            requestInFlight = false;

            if (request.result != UnityWebRequest.Result.Success)
            {
                if (request.result == UnityWebRequest.Result.ConnectionError) serverAvailable = false;
                status = "Transcription failed. Check the bridge and network connection.";
                yield break;
            }

            NestraTextResponse response = JsonUtility.FromJson<NestraTextResponse>(request.downloadHandler.text);
            if (response == null || string.IsNullOrWhiteSpace(response.text))
            {
                status = "No speech was detected.";
                yield break;
            }
            typedCommand = response.text;
            SubmitCommand(response.text, context);
        }

        /// <summary>Set by the room: applies dictated text to the aimed note. Returns false if there is no note to edit.</summary>
        public Func<string, bool> NoteTextHandler;

        /// <summary>Developer steps from the launch hook ("@face", "@mode=paint"...). Set by the room.</summary>
        public Action<string> DevCommandHandler;

        private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        private static readonly Regex UndoWords = new(
            @"^(?:please |s'il te pla[iî]t |s'il vous pla[iî]t )?(?:undo(?: (?:it|that|this|the last (?:change|action|one)))?|revert(?: (?:it|that|the last change))?|go back|take (?:it|that) back|restore(?: the)? (?:previous|last)(?: state| layout)?|"
            + @"d[ée]faire(?: (?:ça|cela|[çc]a|la derni[eè]re (?:modification|action)|le dernier changement))?|annule(?:r)? (?:ça|cela|[çc]a|tout|la derni[eè]re (?:modification|action)|le dernier changement|la modification)|"
            + @"retour en arri[eè]re|reviens en arri[eè]re|reviens|reviens en arri[eè]re|remets? comme avant|reprends comme avant|"
            + @"geri al|son de[gğ]i[sş]ikli[gğ]i geri al|[öo]nceki hale d[öo]n)$", Loose);

        private static readonly Regex CancelWords = new(
            @"^(?:cancel(?: it| that)?|no|nope|discard(?: it)?|never ?mind|non|annule(?:r)?|laisse tomber|oublie|hay[ıi]r|iptal(?: et)?|vazge[cç])$", Loose);

        private static readonly Regex ConfirmWords = new(
            @"^(?:please |s'il te pla[iî]t |s'il vous pla[iî]t )?(?:confirm(?: it| that)?|yes(?: please)?|apply(?: it| that)?|do it|go ahead|ok(?:ay)?|"
            + @"oui|confirme(?:r)?|valide(?:r)?|applique(?:r)?|d'accord|vas-y|c'est bon|evet|onayla|uygula|tamam)$", Loose);

        private bool healthCheckRunning;
        private bool healthKnown;
        private float nextHealthCheck;

        private IEnumerator CheckServer()
        {
            if (string.IsNullOrWhiteSpace(serverUrl) || healthCheckRunning) yield break;
            healthCheckRunning = true;
            using UnityWebRequest request = UnityWebRequest.Get(serverUrl.TrimEnd('/') + "/health");
            request.timeout = 5;
            yield return request.SendWebRequest();
            bool wasAvailable = serverAvailable;
            bool available = false;
            if (request.result == UnityWebRequest.Result.Success)
            {
                try { available = JsonUtility.FromJson<NestraHealth>(request.downloadHandler.text)?.llmConfigured == true; }
                catch (ArgumentException) { available = false; }
            }
            serverAvailable = available;
            healthCheckRunning = false;
            nextHealthCheck = Time.unscaledTime + (available ? 30f : 8f);

            // Only touch the visible status when nothing else is going on and the state changed.
            bool idle = !requestInFlight && !recording && !HasPending && !HasQuestion;
            if (idle && (!healthKnown || wasAvailable != available))
                status = available
                    ? "Bridge connected. Press Y to speak or type a request."
                    : "Offline mode. Retrying the bridge automatically; basic English commands still work.";
            healthKnown = true;
        }

        /// <summary>
        /// Developer hook: <c>adb shell am start ... -e nestra_command "make the sofa red"</c> submits
        /// that command a few seconds after launch, which makes the preview flow testable without speaking.
        /// </summary>
        private IEnumerator RunLaunchCommand()
        {
            string command = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var intent = activity.Call<AndroidJavaObject>("getIntent");
                command = intent.Call<string>("getStringExtra", "nestra_command");
            }
            catch (Exception) { command = null; }
#endif
            if (string.IsNullOrWhiteSpace(command)) yield break;
            yield return new WaitForSecondsRealtime(5f);
            // Several commands can be chained with "||" (for example "add two chairs||confirm||remove ...").
            foreach (string raw in command.Split(new[] { "||" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string part = raw.Trim();
                while (requestInFlight) yield return null;
                if (part.StartsWith("wait=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(part.Substring(5), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float seconds))
                        yield return new WaitForSecondsRealtime(seconds);
                    continue;
                }
                if (part.StartsWith("@"))
                {
                    DevCommandHandler?.Invoke(part.Substring(1));   // room-level steps such as @face or @mode=note
                    yield return new WaitForSecondsRealtime(0.5f);
                    continue;
                }
                SubmitCommand(part);
                yield return new WaitForSecondsRealtime(4f);
            }
        }

        private IEnumerator RequestMicrophonePermission()
        {
#if UNITY_ANDROID
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
                Permission.RequestUserPermission(Permission.Microphone);
#endif
            yield return null;
        }

        private void ApplyPreview(NestraActionPlan plan)
        {
            if (HasPending) CancelPreview();
            if (plan.actions.Count > 12 || plan.actions.Any(action => action == null ||
                (action.type is not ("add" or "lighting") && FindTargets(action).Count == 0)))
            {
                status = "The target is no longer available. Please select it again.";
                return;
            }
            pendingBefore = CaptureScene();

            foreach (NestraAction action in plan.actions.Take(12))
            {
                FurnitureMarker first = FindTargets(action).FirstOrDefault();
                Debug.Log($"NESTRA plan: {action.type} target={(first != null ? first.Kind + " @" + first.transform.position.ToString("F1") : action.targetId)} " +
                          $"targets={(action.targetIds != null ? action.targetIds.Count : 0)} relation={action.relation}");
                Vector3 beforePosition = first != null ? first.transform.position : Vector3.zero;
                ExecuteAction(action);
                if (first != null && action.type == "move")
                    Debug.Log($"NESTRA move: {first.Kind} {beforePosition.ToString("F1")} -> {first.transform.position.ToString("F1")} direction={action.moveDirection} distance={action.moveDistance:F1}");
            }
            ValidateSceneLayout();

            pendingAfter = CaptureScene();
            StylePreview();
            status = string.IsNullOrWhiteSpace(plan.assistantMessage)
                ? "Preview ready. Pull the left trigger to confirm or squeeze the left grip to cancel."
                : plan.assistantMessage + "  Confirm with the left trigger or cancel with the left grip.";


        }

        private void ConfirmPreview()
        {
            if (!HasPending)
            {
                status = "There is no preview to confirm.";
                return;
            }
            ClearPreviewOverlay();
            // The user may have moved or rotated pieces by hand while previewing: keep those adjustments.
            pendingAfter = CaptureScene();
            undoSnapshot = pendingBefore;
            RestoreSnapshot(pendingAfter);
            pendingBefore = null;
            pendingAfter = null;
            status = "Changes applied. Say “undo” or click the right stick to restore the previous layout.";
            SendHaptic(leftDevice, 0.45f, 0.09f);
        }

        private void CancelPreview()
        {
            if (!HasPending)
            {
                status = "There is no preview to cancel.";
                return;
            }
            ClearPreviewOverlay();
            RestoreSnapshot(pendingBefore);
            pendingBefore = null;
            pendingAfter = null;
            status = "Preview cancelled. The previous room was restored.";
        }

        private void UndoLastChange()
        {
            if (HasPending)
            {
                CancelPreview();
                return;
            }
            if (undoSnapshot == null)
            {
                status = "There is no committed change to undo.";
                return;
            }
            NestraSceneSnapshot current = CaptureScene();
            RestoreSnapshot(undoSnapshot);
            undoSnapshot = current;
            status = "The previous room state was restored.";
        }

        private void ExecuteAction(NestraAction action)
        {
            if (action == null || string.IsNullOrWhiteSpace(action.type)) return;
            string type = action.type.Trim().ToLowerInvariant();
            if (type is "add" or "lighting")
            {
                ExecuteOn(action, type, null);
                return;
            }
            foreach (FurnitureMarker item in FindTargets(action))
                if (item != null) ExecuteOn(action, type, item);
        }

        private void ExecuteOn(NestraAction action, string type, FurnitureMarker target)
        {
            switch (type)
            {
                case "replace":
                    if (target == null) return;
                    Vector3 oldPosition = target.transform.position;
                    Quaternion oldRotation = target.transform.rotation;
                    Vector3 oldScale = target.transform.localScale;
                    string replacementKind = NormalizeKind(action.furnitureType, target.Kind);
                    string replacementColor = NormalizeColor(action.color, target.ColorName);
                    string id = target.Id;
                    target.gameObject.SetActive(false);
                    Destroy(target.gameObject);
                    GameObject replacement = CreateFurniture(replacementKind, replacementColor, id);
                    replacement.transform.SetPositionAndRotation(oldPosition, oldRotation);
                    replacement.transform.localScale = ClampScale(oldScale * SafeScale(action.scaleFactor));
                    break;

                case "move":
                    if (target == null) return;
                    Vector3 position = target.transform.position;
                    if (TryResolveRelation(action, target, GetFootprintRadius(target.gameObject), out Vector3 relatedPosition))
                        position = relatedPosition;
                    else if (TryDirectionalOffset(action, position, out Vector3 movedPosition))
                        position = movedPosition;
                    else if (string.Equals(action.positionMode, "absolute", StringComparison.OrdinalIgnoreCase))
                        position = new Vector3(action.x, 0f, action.z);
                    else
                        position += new Vector3(action.x, 0f, action.z);
                    target.transform.position = ClampPosition(position);
                    break;

                case "rotate":
                    if (target == null) break;
                    FurnitureMarker lookAt = FindById(action.referenceId);
                    if (lookAt != null && lookAt != target)
                    {
                        Vector3 toward = lookAt.transform.position - target.transform.position;
                        toward.y = 0f;
                        if (toward.sqrMagnitude > 0.0001f)
                            target.transform.rotation = FaceRotation(target.Kind, toward);
                    }
                    else
                        target.transform.rotation = Quaternion.Euler(0f, action.rotationY, 0f);
                    break;

                case "lighting":
                    ApplyLighting(string.IsNullOrWhiteSpace(action.lightPreset) ? lightPreset : action.lightPreset,
                        action.lightIntensity <= 0.01f ? 1f : action.lightIntensity);
                    break;

                case "scale":
                    if (target != null)
                        target.transform.localScale = ClampScale(target.transform.localScale * SafeScale(action.scaleFactor));
                    break;

                case "recolor":
                    if (target != null)
                    {
                        target.ColorName = NormalizeColor(action.color, target.ColorName);
                        ApplyNamedColor(target.gameObject, target.ColorName);
                    }
                    break;

                case "remove":
                    if (target != null)
                    {
                        target.gameObject.SetActive(false);
                        Destroy(target.gameObject);
                    }
                    break;

                case "add":
                    int quantity = Mathf.Clamp(action.quantity, 1, 4);
                    for (int i = 0; i < quantity; i++)
                    {
                        string newKind = NormalizeKind(action.furnitureType, "chair");
                        GameObject added = CreateFurniture(newKind, NormalizeColor(action.color, "default"), Guid.NewGuid().ToString("N"));
                        Vector3 requested = new(action.x + i * 0.65f, 0f, action.z);
                        if (TryResolveRelation(action, added.GetComponent<FurnitureMarker>(), GetFootprintRadius(added) + i * 0.7f, out Vector3 relatedSpot))
                            requested = relatedSpot;
                        else if (TryDirectionalSpot(action, i, out Vector3 directionalSpot))
                            requested = directionalSpot;
                        else if (Mathf.Abs(requested.x) < 0.01f && Mathf.Abs(requested.z) < 0.01f)
                            requested = FindOpenPosition(i);
                        added.transform.position = ClampPosition(requested);
                        added.transform.rotation = Quaternion.Euler(0f, action.rotationY, 0f);
                        added.transform.localScale = Vector3.one * SafeScale(action.scaleFactor);
                    }
                    break;
            }
        }

        private FurnitureMarker FindById(string id) =>
            string.IsNullOrEmpty(id) ? null : ActiveFurniture().FirstOrDefault(item => item.Id == id);

        /// <summary>Half the longer horizontal side of an object, used for spacing.</summary>
        private static float GetFootprintRadius(GameObject root)
        {
            Bounds bounds = GetBounds(root);
            return Mathf.Max(0.25f, Mathf.Max(bounds.extents.x, bounds.extents.z));
        }

        /// <summary>
        /// Converts a semantic relation (near, next_to, in_front_of, between) into a free floor position.
        /// The model names the objects; the application chooses the coordinates and checks collisions.
        /// </summary>
        private bool TryResolveRelation(NestraAction action, FurnitureMarker mover, float selfRadius, out Vector3 position)
        {
            position = Vector3.zero;
            string relation = (action.relation ?? string.Empty).Trim().ToLowerInvariant();
            if (relation == string.Empty || relation == "face") return false;
            FurnitureMarker reference = FindById(action.referenceId);
            if (reference == null) return false;

            Vector3 center = reference.transform.position;
            if (relation == "between")
            {
                FurnitureMarker second = FindById(action.referenceId2);
                if (second == null) return false;
                position = FindFreeSpot((center + second.transform.position) * 0.5f, 0f, selfRadius, mover, null);
                return true;
            }

            float gap = GetFootprintRadius(reference.gameObject) + selfRadius + 0.12f;
            if (relation is "left_of" or "right_of")
            {
                // "to the left of the sofa", as seen by the player who gave the command.
                TryPlayerDirection(relation == "left_of" ? "left" : "right", center, out Vector3 side);
                position = FindFreeSpot(center, gap, selfRadius, mover, side);
                return true;
            }
            Camera camera = NestraView.Main;
            Vector3 preferred = camera != null ? camera.transform.position - center : Vector3.back;
            preferred.y = 0f;
            if (relation == "in_front_of")
                preferred = reference.transform.forward * (reference.Kind == "sofa" ? -1f : 1f);
            if (preferred.sqrMagnitude < 0.01f) preferred = Vector3.back;
            position = FindFreeSpot(center, gap, selfRadius, mover, preferred.normalized);
            return true;
        }

        private Vector3 FindFreeSpot(Vector3 center, float distance, float selfRadius, FurnitureMarker ignore, Vector3? preferred)
        {
            Vector3 best = ClampPosition(center);
            if (distance <= 0.001f && !IsBlocked(best, selfRadius, ignore)) return best;
            Vector3 baseDirection = preferred ?? Vector3.right;
            for (float extra = 0f; extra <= 1.2f; extra += 0.3f)
            {
                for (int step = 0; step < 12; step++)
                {
                    float angle = (step % 2 == 0 ? 1 : -1) * Mathf.CeilToInt(step / 2f) * 30f;
                    Vector3 candidate = ClampPosition(center + Quaternion.Euler(0f, angle, 0f) * baseDirection * (distance + extra));
                    if (!IsBlocked(candidate, selfRadius, ignore)) return candidate;
                }
            }
            return ClampPosition(center + baseDirection * (distance + 0.3f));
        }

        private bool IsBlocked(Vector3 point, float radius, FurnitureMarker ignore)
        {
            foreach (FurnitureMarker other in ActiveFurniture())
            {
                if (other == ignore) continue;
                Vector3 delta = other.transform.position - point;
                delta.y = 0f;
                if (delta.magnitude < radius + GetFootprintRadius(other.gameObject) * 0.85f) return true;
            }
            return false;
        }

        /// <summary>Rotation that makes the front of a piece of furniture look toward a direction.</summary>
        private static Quaternion FaceRotation(string kind, Vector3 direction)
        {
            // The sofa and chair fronts point along -Z in their local space; other kinds use +Z.
            Quaternion look = Quaternion.LookRotation(direction.normalized, Vector3.up);
            return kind is "sofa" or "chair" ? look * Quaternion.Euler(0f, 180f, 0f) : look;
        }

        // ----- Atmosphere -----

        private string lightPreset = "neutral";
        private float lightIntensity = 1f;

        /// <summary>Applies a named lighting mood to the room and to every lamp.</summary>
        private void ApplyLighting(string preset, float intensity)
        {
            preset = string.IsNullOrWhiteSpace(preset) ? "neutral" : preset.Trim().ToLowerInvariant();
            intensity = Mathf.Clamp(intensity <= 0.01f ? 1f : intensity, 0.3f, 1.6f);
            lightPreset = preset;
            lightIntensity = intensity;

            Color sun, ambient, lampColor;
            float sunLevel, lampLevel;
            switch (preset)
            {
                case "warm":   sun = new Color(1f, 0.74f, 0.45f);  ambient = new Color(0.52f, 0.38f, 0.28f); lampColor = new Color(1f, 0.68f, 0.35f); sunLevel = 0.75f; lampLevel = 1.6f; break;
                case "cool":   sun = new Color(0.72f, 0.86f, 1f);  ambient = new Color(0.42f, 0.5f, 0.64f);  lampColor = new Color(0.8f, 0.9f, 1f);    sunLevel = 1.1f;  lampLevel = 0.8f; break;
                case "dim":    sun = new Color(1f, 0.82f, 0.62f);  ambient = new Color(0.22f, 0.2f, 0.24f);  lampColor = new Color(1f, 0.72f, 0.42f);  sunLevel = 0.3f;  lampLevel = 1.8f; break;
                case "bright": sun = new Color(1f, 0.98f, 0.94f);  ambient = new Color(0.68f, 0.7f, 0.76f);  lampColor = new Color(1f, 0.95f, 0.85f);  sunLevel = 1.6f;  lampLevel = 0.9f; break;
                default:       sun = Color.white;                  ambient = new Color(0.66f, 0.67f, 0.71f); lampColor = new Color(1f, 0.88f, 0.62f);  sunLevel = 0.95f; lampLevel = 1.0f; preset = "neutral"; break;
            }

            GameObject sunObject = GameObject.Find("Main Light");
            if (sunObject != null && sunObject.TryGetComponent(out Light sunLight))
            {
                sunLight.color = sun;
                sunLight.intensity = sunLevel * intensity;
            }
            RenderSettings.ambientLight = Color.Lerp(Color.black, ambient, Mathf.Clamp01(0.4f + 0.6f * intensity));

            foreach (Light lamp in FindObjectsByType<Light>(FindObjectsInactive.Exclude).Where(l => l.type == LightType.Point))
            {
                lamp.color = lampColor;
                lamp.intensity = lampLevel * intensity;
            }
            currentLampColor = lampColor;
            currentLampIntensity = lampLevel * intensity;
        }

        private Color currentLampColor = new(1f, 0.88f, 0.62f);
        private float currentLampIntensity = 1f;

        private void AddLampGlow(Transform lamp)
        {
            var glow = new GameObject("Lamp Light").AddComponent<Light>();
            glow.transform.SetParent(lamp, false);
            glow.transform.localPosition = new Vector3(0f, 1.55f, 0f);
            glow.type = LightType.Point;
            glow.range = 4.5f;
            glow.color = currentLampColor;
            glow.intensity = currentLampIntensity;
            glow.shadows = LightShadows.None;
        }

        // Pose of the player when the request was sent, so "my left" means the left at that moment.
        private NestraSceneSnapshot planScene;

        private bool TryPlayerDirection(string name, Vector3 from, out Vector3 direction)
        {
            direction = Vector3.zero;
            if (string.IsNullOrWhiteSpace(name)) return false;
            Camera camera = NestraView.Main;
            Vector3 forward = planScene != null ? planScene.playerForward.ToVector3()
                : camera != null ? camera.transform.forward : Vector3.forward;
            Vector3 player = planScene != null ? planScene.playerPosition.ToVector3()
                : camera != null ? camera.transform.position : Vector3.zero;
            forward.y = 0f;
            forward = forward.sqrMagnitude < 0.0001f ? Vector3.forward : forward.normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward);

            Vector3 towardPlayer = player - from;
            towardPlayer.y = 0f;
            towardPlayer = towardPlayer.sqrMagnitude < 0.0001f ? -forward : towardPlayer.normalized;

            switch (name.Trim().ToLowerInvariant())
            {
                case "left": direction = -right; return true;
                case "right": direction = right; return true;
                case "forward": direction = forward; return true;
                case "backward": direction = -forward; return true;
                case "closer": direction = towardPlayer; return true;
                case "farther": direction = -towardPlayer; return true;
                default: return false;
            }
        }

        private bool TryDirectionalOffset(NestraAction action, Vector3 from, out Vector3 result)
        {
            result = from;
            if (!TryPlayerDirection(action.moveDirection, from, out Vector3 direction)) return false;
            float distance = action.moveDistance > 0.01f ? Mathf.Clamp(action.moveDistance, 0.1f, 6f) : 0.6f;
            result = from + direction * distance;
            return true;
        }

        /// <summary>Where to add a new piece when it is placed "on my left" or "in front of me".</summary>
        private bool TryDirectionalSpot(NestraAction action, int index, out Vector3 spot)
        {
            spot = Vector3.zero;
            string name = (action.moveDirection ?? string.Empty).Trim().ToLowerInvariant();
            if (name is not ("left" or "right" or "forward" or "backward")) return false;
            Camera camera = NestraView.Main;
            Vector3 player = planScene != null ? planScene.playerPosition.ToVector3() : camera != null ? camera.transform.position : Vector3.zero;
            player.y = 0f;
            if (!TryPlayerDirection(name, player, out Vector3 direction)) return false;
            float distance = action.moveDistance > 0.01f ? Mathf.Clamp(action.moveDistance, 0.5f, 6f) : 1.6f;
            Vector3 across = Vector3.Cross(Vector3.up, direction);
            spot = player + direction * distance + across * (index * 0.7f);
            return true;
        }

        /// <summary>Every object an action applies to: targetIds plus targetId, without duplicates.</summary>
        private List<FurnitureMarker> FindTargets(NestraAction action)
        {
            var ids = new List<string>();
            if (!string.IsNullOrEmpty(action.targetId)) ids.Add(action.targetId);
            if (action.targetIds != null)
                foreach (string id in action.targetIds)
                    if (!string.IsNullOrEmpty(id) && !ids.Contains(id)) ids.Add(id);
            FurnitureMarker[] active = ActiveFurniture();
            return ids.Select(id => active.FirstOrDefault(m => m.Id == id)).Where(m => m != null).ToList();
        }

        private FurnitureMarker FindTarget(NestraAction action)
        {
            if (string.IsNullOrEmpty(action.targetId)) return null;
            return ActiveFurniture().FirstOrDefault(item => item.Id == action.targetId);
        }

        public NestraSceneSnapshot CaptureScene()
        {
            Camera camera = NestraView.Main;
            var snapshot = new NestraSceneSnapshot {
                gazeTargetId = GetGazeTargetId(),
                playerPosition = NestraVector3.From(camera != null ? camera.transform.position : Vector3.zero),
                playerForward = NestraVector3.From(camera != null ? camera.transform.forward : Vector3.forward),
                lightPreset = lightPreset,
                lightIntensity = lightIntensity
            };
            if (camera != null && Physics.Raycast(camera.transform.position, camera.transform.forward, out RaycastHit gazeHit, 12f))
            {
                snapshot.gazePoint = NestraVector3.From(gazeHit.point);
                FurnitureMarker looked = gazeHit.collider.GetComponentInParent<FurnitureMarker>();
                snapshot.gazeSurface = looked != null ? looked.Kind : gazeHit.collider.name.ToLowerInvariant();
            }
            else
            {
                snapshot.gazePoint = NestraVector3.From(Vector3.zero);
                snapshot.gazeSurface = "nothing";
            }
            CollectLandmarks(snapshot);
            foreach (FurnitureMarker marker in ActiveFurniture())
            {
                snapshot.objects.Add(new NestraSceneObject
                {
                    id = marker.Id,
                    kind = marker.Kind,
                    color = marker.ColorName,
                    position = NestraVector3.From(marker.transform.position),
                    scale = NestraVector3.From(marker.transform.localScale),
                    rotationY = marker.transform.eulerAngles.y,
                });
            }
            return snapshot;
        }

        // Room features the user can refer to ("near the window"). Names match the generated room.
        private static readonly (string objectName, string landmark)[] LandmarkObjects =
        {
            ("Window Glass", "window"), ("Rug", "rug"), ("Ceiling Light", "ceiling light"),
            ("Left Wall", "left wall"), ("Right Wall", "right wall"),
            ("Back Wall", "back wall"), ("Front Wall", "front wall")
        };

        private static void CollectLandmarks(NestraSceneSnapshot snapshot)
        {
            foreach ((string objectName, string landmark) in LandmarkObjects)
            {
                GameObject found = GameObject.Find(objectName);
                if (found == null || !found.TryGetComponent(out Renderer renderer)) continue;
                Bounds bounds = renderer.bounds;
                snapshot.landmarks.Add(new NestraLandmark
                {
                    name = landmark,
                    position = NestraVector3.From(bounds.center),
                    extentX = bounds.extents.x,
                    extentZ = bounds.extents.z
                });
            }
        }

        private void RestoreSnapshot(NestraSceneSnapshot snapshot)
        {
            if (snapshot == null) return;
            ApplyLighting(snapshot.lightPreset, snapshot.lightIntensity);
            foreach (FurnitureMarker marker in ActiveFurniture())
            {
                marker.gameObject.SetActive(false);
                Destroy(marker.gameObject);
            }

            foreach (NestraSceneObject state in snapshot.objects)
            {
                GameObject item = CreateFurniture(state.kind, state.color, state.id);
                item.transform.position = state.position.ToVector3();
                item.transform.localScale = state.scale.ToVector3();
                item.transform.rotation = Quaternion.Euler(0f, state.rotationY, 0f);
            }
        }

        private void EnsureDemoFurniture()
        {
            if (ActiveFurniture().Length > 0) return;
            PlaceDemo("sofa", "beige", new Vector3(0f, 0f, 2.8f), 0f);
            PlaceDemo("table", "brown", new Vector3(0f, 0f, 1.25f), 0f);
            PlaceDemo("chair", "orange", new Vector3(-2f, 0f, 1.9f), 288f);
            PlaceDemo("lamp", "yellow", new Vector3(2.65f, 0f, 2.7f), 0f);
        }

        private void PlaceDemo(string kind, string color, Vector3 position, float yaw)
        {
            GameObject item = CreateFurniture(kind, color, Guid.NewGuid().ToString("N"));
            item.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        }

        private GameObject CreateFurniture(string kind, string colorName, string id)
        {
            kind = NormalizeKind(kind, "chair");
            GameObject root = new(char.ToUpperInvariant(kind[0]) + kind[1..]);
            FurnitureMarker marker = root.AddComponent<FurnitureMarker>();
            marker.Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
            marker.Kind = kind;
            marker.ColorName = NormalizeColor(colorName, "default");
            marker.IsTemplate = false;

            Color baseColor = ResolveColor(marker.ColorName, kind);
            switch (kind)
            {
                case "sofa":
                    AddPart(root.transform, "Base", new Vector3(0f, 0.32f, 0f), new Vector3(2.2f, 0.55f, 0.9f), baseColor);
                    AddPart(root.transform, "Back", new Vector3(0f, 0.9f, 0.35f), new Vector3(2.2f, 0.8f, 0.22f), baseColor * 0.92f);
                    AddPart(root.transform, "Left Arm", new Vector3(-1.02f, 0.68f, 0f), new Vector3(0.2f, 0.68f, 0.9f), baseColor * 0.86f);
                    AddPart(root.transform, "Right Arm", new Vector3(1.02f, 0.68f, 0f), new Vector3(0.2f, 0.68f, 0.9f), baseColor * 0.86f);
                    break;
                case "table":
                    AddPart(root.transform, "Top", new Vector3(0f, 0.76f, 0f), new Vector3(1.55f, 0.12f, 0.9f), baseColor);
                    foreach (Vector3 p in new[] { new Vector3(-0.65f, 0.38f, -0.33f), new Vector3(0.65f, 0.38f, -0.33f), new Vector3(-0.65f, 0.38f, 0.33f), new Vector3(0.65f, 0.38f, 0.33f) })
                        AddPart(root.transform, "Leg", p, new Vector3(0.1f, 0.76f, 0.1f), baseColor * 0.72f);
                    break;
                case "lamp":
                    AddPart(root.transform, "Base", new Vector3(0f, 0.08f, 0f), new Vector3(0.45f, 0.16f, 0.45f), Color.black);
                    AddPart(root.transform, "Stem", new Vector3(0f, 0.85f, 0f), new Vector3(0.08f, 1.55f, 0.08f), Color.black);
                    AddPart(root.transform, "Shade", new Vector3(0f, 1.62f, 0f), new Vector3(0.7f, 0.55f, 0.7f), baseColor);
                    AddLampGlow(root.transform);
                    break;
                default:
                    AddPart(root.transform, "Seat", new Vector3(0f, 0.48f, 0f), new Vector3(0.65f, 0.12f, 0.65f), baseColor);
                    AddPart(root.transform, "Back", new Vector3(0f, 0.92f, 0.28f), new Vector3(0.65f, 0.78f, 0.1f), baseColor * 0.92f);
                    foreach (Vector3 p in new[] { new Vector3(-0.25f, 0.22f, -0.24f), new Vector3(0.25f, 0.22f, -0.24f), new Vector3(-0.25f, 0.22f, 0.24f), new Vector3(0.25f, 0.22f, 0.24f) })
                        AddPart(root.transform, "Leg", p, new Vector3(0.09f, 0.44f, 0.09f), new Color(0.25f, 0.15f, 0.08f));
                    break;
            }
            return root;
        }

        private static void AddPart(Transform root, string partName, Vector3 position, Vector3 scale, Color color)
        {
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = partName;
            part.transform.SetParent(root, false);
            part.transform.localPosition = position;
            part.transform.localScale = scale;
            part.GetComponent<Renderer>().material = MakeMaterial(color, partName + " Material");
        }

        private void ApplyNamedColor(GameObject root, string colorName)
        {
            Color color = ResolveColor(colorName, root.GetComponent<FurnitureMarker>()?.Kind);
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
                renderer.material = MakeMaterial(color, colorName + " Material");
        }

        // ----- Preview styling -----

        private Transform previewOverlay;
        private static readonly Color AddRim = new(0.37f, 0.9f, 0.66f, 1f);
        private static readonly Color RemoveRim = new(1f, 0.42f, 0.42f, 1f);
        private static readonly Color BeforeRim = new(0.7f, 0.76f, 0.85f, 0.6f);

        private void ClearPreviewOverlay()
        {
            if (previewOverlay == null) return;
            Destroy(previewOverlay.gameObject);
            previewOverlay = null;
        }

        /// <summary>
        /// Shows the proposed result as translucent pieces in their real colours with a soft rim,
        /// the previous position of moved pieces as a faint ghost joined by a line, and pieces
        /// that will disappear in red. Nothing is tinted, so the true look of the change is visible.
        /// </summary>
        private void StylePreview()
        {
            ClearPreviewOverlay();
            previewOverlay = new GameObject("Preview Overlay").transform;

            var changed = new List<(FurnitureMarker marker, NestraSceneObject before, bool added)>();
            foreach (FurnitureMarker marker in ActiveFurniture())
            {
                NestraSceneObject before = pendingBefore.objects.Find(o => o.id == marker.Id);
                NestraSceneObject after = pendingAfter.objects.Find(o => o.id == marker.Id);
                if (before == null) changed.Add((marker, null, true));
                else if (JsonUtility.ToJson(before) != JsonUtility.ToJson(after)) changed.Add((marker, before, false));
            }

            foreach (var entry in changed)
            {
                MakeGhost(entry.marker.gameObject, 0.62f, AddRim);
                if (entry.before == null) continue;
                Vector3 oldPosition = entry.before.position.ToVector3();
                Vector3 newPosition = entry.marker.transform.position;
                if (Vector3.Distance(oldPosition, newPosition) > 0.08f)
                {
                    BuildGhostFrom(entry.before, 0.2f, BeforeRim);
                    DrawMoveLine(oldPosition, newPosition);
                }
            }

            foreach (NestraSceneObject gone in pendingBefore.objects)
                if (pendingAfter.objects.Find(o => o.id == gone.id) == null)
                    BuildGhostFrom(gone, 0.5f, RemoveRim);
        }

        private void MakeGhost(GameObject root, float alpha, Color rim)
        {
            Shader ghost = Resources.Load<Shader>("NestraGhost");
            if (ghost == null) return;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
            {
                Color baseColor = renderer.sharedMaterial != null ? renderer.sharedMaterial.color : Color.white;
                var material = new Material(ghost) { name = "Preview Ghost", color = new Color(baseColor.r, baseColor.g, baseColor.b, alpha) };
                material.SetColor("_RimColor", rim);
                renderer.sharedMaterial = material;
            }
        }

        private void BuildGhostFrom(NestraSceneObject state, float alpha, Color rim)
        {
            GameObject ghost = CreateFurniture(state.kind, state.color, "preview-ghost");
            // Make it purely visual: no marker (so it is never selected or saved), no colliders, no lamp light.
            DestroyImmediate(ghost.GetComponent<FurnitureMarker>());
            foreach (Collider collider in ghost.GetComponentsInChildren<Collider>()) DestroyImmediate(collider);
            foreach (Light light in ghost.GetComponentsInChildren<Light>()) DestroyImmediate(light.gameObject);
            ghost.transform.SetParent(previewOverlay, false);
            ghost.transform.SetPositionAndRotation(state.position.ToVector3(), Quaternion.Euler(0f, state.rotationY, 0f));
            ghost.transform.localScale = state.scale.ToVector3();
            MakeGhost(ghost, alpha, rim);
        }

        private void DrawMoveLine(Vector3 from, Vector3 to)
        {
            var go = new GameObject("Move Path");
            go.transform.SetParent(previewOverlay, false);
            var line = go.AddComponent<LineRenderer>();
            Shader unlit = Resources.Load<Shader>("NestraRuntimeColor") ?? Shader.Find("Unlit/Color");
            line.material = new Material(unlit) { color = AddRim };
            line.positionCount = 2;
            line.useWorldSpace = true;
            line.startWidth = 0.02f;
            line.endWidth = 0.008f;
            line.SetPosition(0, from + Vector3.up * 0.04f);
            line.SetPosition(1, to + Vector3.up * 0.04f);
        }

        private void ValidateSceneLayout()
        {
            FurnitureMarker[] objects = ActiveFurniture();
            foreach (FurnitureMarker item in objects)
                item.transform.position = ClampPosition(item.transform.position);

            for (int i = 0; i < objects.Length; i++)
            {
                for (int j = i + 1; j < objects.Length; j++)
                {
                    int attempts = 0;
                    while (GetBounds(objects[i].gameObject).Intersects(GetBounds(objects[j].gameObject)) && attempts++ < 8)
                    {
                        Vector3 moved = objects[j].transform.position + new Vector3(0.35f, 0f, 0f);
                        objects[j].transform.position = ClampPosition(moved);
                    }
                }
            }
        }

        private Vector3 FindOpenPosition(int offset)
        {
            Vector3 origin = NestraView.Main?.transform.position ?? Vector3.zero;
            return new Vector3(Mathf.Clamp(origin.x + (offset - 1) * 0.8f, -2.8f, 2.8f), 0f, Mathf.Clamp(origin.z + 2.2f, -2.8f, 2.8f));
        }

        private string GetGazeTargetId()
        {
            Camera camera = NestraView.Main;
            if (camera == null) return "";
            if (!Physics.Raycast(camera.transform.position, camera.transform.forward, out RaycastHit hit, 12f)) return "";
            FurnitureMarker marker = hit.collider.GetComponentInParent<FurnitureMarker>();
            return marker != null && !marker.IsTemplate ? marker.Id : "";
        }

        private FurnitureMarker[] ActiveFurniture() => FindObjectsByType<FurnitureMarker>(FindObjectsInactive.Exclude)
            .Where(item => !item.IsTemplate && item.gameObject.activeInHierarchy).ToArray();

        /// <summary>Short state label shown in the head-attached HUD.</summary>
        public string HudMode => recording ? "LISTENING" : requestInFlight ? "THINKING" : HasPending ? "PREVIEW" : HasQuestion ? "QUESTION" : "READY";

        /// <summary>Latest assistant reply, without the instruction suffix (the HUD shows hints separately).</summary>
        public string HudMessage => (status ?? string.Empty)
            .Replace("  Confirm with the left trigger or cancel with the left grip.", string.Empty).Trim();

        /// <summary>What the user last said or typed.</summary>
        public string HudTranscript => lastTranscript ?? string.Empty;

        private static Bounds GetBounds(GameObject root)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return new Bounds(root.transform.position, Vector3.zero);
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            return bounds;
        }

        private Color ResolveColor(string colorName, string kind)
        {
            if (!string.IsNullOrWhiteSpace(colorName) && namedColors.TryGetValue(colorName, out Color value)) return value;
            return kind switch
            {
                "sofa" => new Color(0.22f, 0.52f, 0.62f),
                "table" => new Color(0.55f, 0.31f, 0.15f),
                "lamp" => new Color(0.95f, 0.82f, 0.42f),
                _ => new Color(0.85f, 0.48f, 0.22f),
            };
        }

        private static Material MakeMaterial(Color color, string materialName)
        {
            Shader shader = Resources.Load<Shader>("NestraRuntimeLit")
                ?? Resources.Load<Shader>("NestraRuntimeColor")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");
            if (shader == null)
                throw new InvalidOperationException("NESTRA runtime shader is missing from the build.");
            return new Material(shader) { name = materialName, color = color };
        }

        private static string NormalizeKind(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string lower = value.Trim().ToLowerInvariant();
            if (lower.Contains("sofa") || lower.Contains("couch")) return "sofa";
            if (lower.Contains("table") || lower.Contains("desk")) return "table";
            if (lower.Contains("lamp") || lower.Contains("light")) return "lamp";
            if (lower.Contains("chair") || lower.Contains("seat")) return "chair";
            return fallback;
        }

        private string NormalizeColor(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string lower = value.Trim().ToLowerInvariant();
            return namedColors.ContainsKey(lower) ? lower : fallback;
        }

        private static float SafeScale(float value) => value <= 0.01f ? 1f : Mathf.Clamp(value, 0.65f, 1.5f);
        private static Vector3 ClampScale(Vector3 value) => new(Mathf.Clamp(value.x, 0.65f, 1.5f), Mathf.Clamp(value.y, 0.65f, 1.5f), Mathf.Clamp(value.z, 0.65f, 1.5f));
        private static Vector3 ClampPosition(Vector3 value) => new(Mathf.Clamp(value.x, -RoomLimit, RoomLimit), 0f, Mathf.Clamp(value.z, -RoomLimit, RoomLimit));

        private static bool ReadButton(InputDevice device, InputFeatureUsage<bool> usage) =>
            device.isValid && device.TryGetFeatureValue(usage, out bool value) && value;

        private static float ReadFloat(InputDevice device, InputFeatureUsage<float> usage) =>
            device.isValid && device.TryGetFeatureValue(usage, out float value) ? value : 0f;

        private static void SendHaptic(InputDevice device, float amplitude, float duration)
        {
            if (device.isValid) device.SendHapticImpulse(0u, amplitude, duration);
        }
    }

    /// <summary>The camera that stands for the user's eyes (the headset, or the demo camera during demos).</summary>
    public static class NestraView
    {
        public static Camera Main;
    }

    /// <summary>
    /// Adds spatial context to a scene snapshot so the planner can resolve "the left chair" or
    /// "the lamp near the sofa" from the situation, without the user having to look at the target.
    /// </summary>
    internal static class NestraContext
    {
        internal static void Enrich(NestraSceneSnapshot scene)
        {
            if (scene == null || scene.playerPosition == null || scene.playerForward == null) return;
            Vector3 eye = scene.playerPosition.ToVector3();
            Vector3 gaze = scene.playerForward.ToVector3();
            Vector3 forward = new(gaze.x, 0f, gaze.z);
            forward = forward.sqrMagnitude < 0.0001f ? Vector3.forward : forward.normalized;

            foreach (NestraSceneObject item in scene.objects)
            {
                Vector3 position = item.position.ToVector3();
                Vector3 flat = new(position.x - eye.x, 0f, position.z - eye.z);
                item.distance = Mathf.Round(flat.magnitude * 10f) / 10f;
                item.lateral = Mathf.Round(Vector3.Dot(Vector3.Cross(Vector3.up, forward), flat) * 10f) / 10f;
                item.ahead = Mathf.Round(Vector3.Dot(forward, flat) * 10f) / 10f;
                item.bearing = Bearing(Vector3.SignedAngle(forward, flat, Vector3.up));
                item.region = Region(position);
                item.gazeAngle = Mathf.Round(Vector3.Angle(gaze, position + Vector3.up * 0.7f - eye));

                NestraSceneObject nearest = null;
                float best = float.MaxValue;
                foreach (NestraSceneObject other in scene.objects)
                {
                    if (other == item) continue;
                    float d = Vector3.Distance(position, other.position.ToVector3());
                    if (d < best) { best = d; nearest = other; }
                }
                item.nearestId = nearest?.id ?? string.Empty;

                // Distance on the floor plan from the object to each landmark's footprint.
                item.landmarkDistances = new List<NestraLandmarkDistance>();
                foreach (NestraLandmark landmark in scene.landmarks)
                {
                    float dx = Mathf.Max(Mathf.Abs(position.x - landmark.position.x) - landmark.extentX, 0f);
                    float dz = Mathf.Max(Mathf.Abs(position.z - landmark.position.z) - landmark.extentZ, 0f);
                    item.landmarkDistances.Add(new NestraLandmarkDistance
                    {
                        name = landmark.name,
                        distance = Mathf.Round(Mathf.Sqrt(dx * dx + dz * dz) * 10f) / 10f
                    });
                }
            }
            AssignRanks(scene);
        }

        /// <summary>Ranks objects of the same kind from the player's point of view (1 = leftmost, 1 = closest).</summary>
        private static void AssignRanks(NestraSceneSnapshot scene)
        {
            foreach (var group in scene.objects.GroupBy(o => o.kind))
            {
                List<NestraSceneObject> members = group.ToList();
                int index = 1;
                foreach (NestraSceneObject o in members.OrderBy(o => o.lateral)) { o.leftRank = index++; o.kindCount = members.Count; }
                index = 1;
                foreach (NestraSceneObject o in members.OrderBy(o => o.distance)) o.nearRank = index++;
            }
        }

        private static string Bearing(float signedAngle)
        {
            float a = signedAngle;
            if (Mathf.Abs(a) < 22.5f) return "front";
            if (Mathf.Abs(a) > 157.5f) return "behind";
            string side = a > 0f ? "right" : "left";
            if (Mathf.Abs(a) < 67.5f) return "front-" + side;
            if (Mathf.Abs(a) < 112.5f) return side;
            return "behind-" + side;
        }

        // The room is 8 x 8 m; the player enters at the near (low z) side. Regions use room axes.
        private static string Region(Vector3 p)
        {
            string depth = p.z < -1.3f ? "near" : p.z > 1.3f ? "far" : "middle";
            string side = p.x < -1.3f ? "left" : p.x > 1.3f ? "right" : "center";
            return depth == "middle" && side == "center" ? "center" : depth + "-" + side;
        }
    }

    internal static class LocalEnglishPlanner
    {
        private static readonly string[] Kinds = { "sofa", "couch", "table", "desk", "chair", "seat", "lamp", "light" };
        private static readonly string[] Colors = { "blue", "navy", "red", "orange", "yellow", "green", "white", "black", "grey", "gray", "beige", "brown", "pink", "purple" };

        private static bool Has(string text, string word) =>
            Regex.IsMatch(text, @"\b" + Regex.Escape(word) + (Kinds.Contains(word) ? @"s?\b" : @"\b"), RegexOptions.IgnoreCase);

        internal static NestraActionPlan Ask(string message) =>
            new() { responseType = "clarification", assistantMessage = message };

        internal static NestraActionPlan CreatePlan(NestraPlanRequest request)
        {
            var result = new NestraActionPlan();
            var scene = request.scene;
            NestraTurn turn = request.turns.LastOrDefault();
            string selectedId = turn == null ? scene.gazeTargetId : turn.selectedId;
            var selected = scene.objects.Find(o => o.id == selectedId);
            if (turn != null && (selected == null ||
                !Regex.IsMatch(turn.answer.Trim(), @"^(this( one)?|that( one)?|it)[.!?]?$", RegexOptions.IgnoreCase)))
                return Ask("Offline: please say the full request again (for example, make the left chair blue), or cancel.");

            foreach (string clause in Regex.Split(request.command.ToLowerInvariant(), @"\s*(?:,\s*(?:and\s+)?|\band then\b|\band\b(?=\s*(?:add|place|remove|delete|move|rotate|replace|change|make|scale|recolor)\b))\s*"))
            {
                string kind = NormalizeKind(Kinds.FirstOrDefault(k => Has(clause, k)) ?? "");
                string color = Colors.FirstOrDefault(c => Has(clause, c)) ?? "";
                float size = Regex.IsMatch(clause, @"\b(bigger|larger|wider)\b") ? 1.2f
                    : Regex.IsMatch(clause, @"\b(smaller|narrower)\b") ? 0.82f : 1f;
                string mood = Regex.IsMatch(clause, @"\b(warmer|cozier|cosier|romantic)\b") ? "warm"
                    : Regex.IsMatch(clause, @"\b(cooler|fresher)\b") ? "cool"
                    : Regex.IsMatch(clause, @"\b(dim|darker|movie)\b") ? "dim"
                    : Regex.IsMatch(clause, @"\b(brighter|lighter)\b") ? "bright"
                    : Regex.IsMatch(clause, @"\breset (?:the )?light") ? "neutral" : "";
                if (mood != "" && !Regex.IsMatch(clause, @"\b(chair|table|sofa|couch|lamp)\b"))
                {
                    result.actions.Add(new NestraAction { type = "lighting", lightPreset = mood, lightIntensity = mood == "warm" ? 0.85f : 1f });
                    var sofa = scene.objects.FirstOrDefault(o => o.kind == "sofa");
                    if (mood == "warm" && sofa != null && !scene.objects.Any(o => o.kind == "lamp" && Vector3.Distance(o.position.ToVector3(), sofa.position.ToVector3()) < 2.4f))
                        result.actions.Add(new NestraAction { type = "add", furnitureType = "lamp", color = "yellow", relation = "near", referenceId = sofa.id });
                    continue;
                }
                var relationMatch = Regex.Match(clause, @"\b(?:next to|near|beside|by)\s+(?:the\s+)?(sofa|couch|table|desk|chair|seat|lamp|light)\b");
                if ((Has(clause, "add") || Has(clause, "place") || Has(clause, "put")) && relationMatch.Success)
                {
                    string referenceKind = NormalizeKind(relationMatch.Groups[1].Value);
                    string itemKind = NormalizeKind(Kinds.FirstOrDefault(k => Has(clause.Substring(0, relationMatch.Index), k)) ?? "");
                    var referenceObject = scene.objects.FirstOrDefault(o => o.kind == referenceKind);
                    if (itemKind == "") return Unsupported();
                    if (referenceObject == null) return new NestraActionPlan { assistantMessage = $"There is no {referenceKind} in the room." };
                    result.actions.Add(new NestraAction { type = "add", furnitureType = itemKind, color = color, relation = "near",
                        referenceId = referenceObject.id, quantity = Has(clause, "two") || Has(clause, "2") ? 2 : 1 });
                    continue;
                }
                if (Has(clause, "add") || Has(clause, "place"))
                {
                    if (kind == "") return Unsupported();
                    result.actions.Add(new NestraAction { type = "add", furnitureType = kind, color = color,
                        quantity = Has(clause, "two") || Has(clause, "2") ? 2 : 1, scaleFactor = size });
                    continue;
                }
                bool replace = Regex.IsMatch(clause, @"\b(replace|swap|change)\b");
                string replacement = kind;
                if (replace)
                {
                    string[] parts = Regex.Split(clause, @"\b(?:with|into|to)\b", RegexOptions.IgnoreCase);
                    kind = NormalizeKind(Kinds.FirstOrDefault(k => Has(parts[0], k)) ?? "");
                    replacement = parts.Length > 1 ? NormalizeKind(Kinds.FirstOrDefault(k => Has(parts[1], k)) ?? kind) : kind;
                }
                List<NestraSceneObject> targets = ResolveTargets(scene, kind, clause, selected);
                if (targets == null)
                    return new NestraActionPlan { assistantMessage = $"There is no {(kind == "" ? "item" : kind)} in the room." };
                int previousCount = result.actions.Count;
                foreach (NestraSceneObject target in targets)
                {
                    if (Has(clause, "remove") || Has(clause, "delete"))
                        result.actions.Add(new NestraAction { type = "remove", targetId = target.id });
                    else if (replace)
                        result.actions.Add(new NestraAction { type = "replace", targetId = target.id,
                            furnitureType = replacement == "" ? target.kind : replacement, color = color, scaleFactor = size });
                    else
                    {
                        if (color != "") result.actions.Add(new NestraAction { type = "recolor", targetId = target.id, color = color });
                        if (size != 1f) result.actions.Add(new NestraAction { type = "scale", targetId = target.id, scaleFactor = size });
                        if (Has(clause, "rotate")) result.actions.Add(new NestraAction {
                            type = "rotate", targetId = target.id, rotationY = target.rotationY + (Has(clause, "left") ? -45f : 45f) });
                        if (Has(clause, "move") || Has(clause, "closer"))
                        {
                            Vector3 direction = scene.playerForward.ToVector3();
                            direction.y = 0;
                            direction.Normalize();
                            string directionName;
                            if (Has(clause, "closer")) directionName = "closer";
                            else if (Has(clause, "right")) directionName = "right";
                            else if (Has(clause, "left")) directionName = "left";
                            else if (Has(clause, "forward")) directionName = "forward";
                            else if (Regex.IsMatch(clause.Trim(), @"^move (the |this )?(lamp|chair|sofa|table|item|one|it)$")) directionName = "forward";
                            else return Unsupported();
                            result.actions.Add(new NestraAction { type = "move", targetId = target.id,
                                moveDirection = directionName, moveDistance = 0.45f });
                        }
                    }
                }
                if (result.actions.Count == previousCount) return Unsupported();
            }
            result.assistantMessage = $"Offline preview: {result.actions.Count} proposed action(s).";
            return result;
        }

        private static readonly Regex PluralKind = new(@"\b(?:sofa|couch|table|desk|chair|seat|lamp|light)s\b|\b(?:all|both|every|each)\b");

        /// <summary>
        /// Picks the objects a clause refers to without asking the user to look at anything:
        /// all of a kind for plurals, descriptors (closest, left...), then gaze, then proximity.
        /// </summary>
        private static List<NestraSceneObject> ResolveTargets(NestraSceneSnapshot scene, string kind, string clause, NestraSceneObject selected)
        {
            NestraContext.Enrich(scene);
            List<NestraSceneObject> candidates = kind == "" ? scene.objects.ToList() : scene.objects.Where(o => o.kind == kind).ToList();
            if (candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates;
            if (kind != "" && PluralKind.IsMatch(clause)) return candidates;

            // "the chair that is the most to my left", "the leftmost chair", "the rightmost lamp"
            Match side = Regex.Match(clause, @"\b(leftmost|rightmost)\b|\b(?:most|furthest|farthest)\s+(?:to\s+)?(?:my\s+|the\s+)?(left|right)\b");
            if (side.Success)
            {
                bool wantsLeft = side.Value.Contains("left");
                return new List<NestraSceneObject>
                {
                    wantsLeft ? candidates.OrderBy(o => o.lateral).First() : candidates.OrderByDescending(o => o.lateral).First()
                };
            }

            Match descriptor = Regex.Match(clause, @"\b(closest|nearest|farthest|furthest|left|right|front|back)\s+(?:sofa|couch|table|desk|chair|seat|lamp|light)\b");
            if (descriptor.Success)
            {
                string word = descriptor.Groups[1].Value;
                Vector3 forward = scene.playerForward.ToVector3();
                forward.y = 0f;
                Vector3 player = scene.playerPosition.ToVector3();
                float Side(NestraSceneObject o) => Vector3.Dot(Vector3.Cross(Vector3.up, forward.normalized), o.position.ToVector3() - player);
                float Ahead(NestraSceneObject o) => Vector3.Dot(forward.normalized, o.position.ToVector3() - player);
                return new List<NestraSceneObject>
                {
                    word switch
                    {
                        "closest" or "nearest" => candidates.OrderBy(o => o.distance).First(),
                        "farthest" or "furthest" => candidates.OrderByDescending(o => o.distance).First(),
                        "left" => candidates.OrderBy(Side).First(),
                        "right" => candidates.OrderByDescending(Side).First(),
                        "front" => candidates.OrderByDescending(Ahead).First(),
                        _ => candidates.OrderBy(Ahead).First()
                    }
                };
            }

            Match landmark = Regex.Match(clause, @"\b(?:near|by|next to|close to|beside)\s+(?:the\s+)?(window|rug|ceiling light|left wall|right wall|back wall|front wall)\b");
            if (landmark.Success)
            {
                string name = landmark.Groups[1].Value;
                NestraSceneObject closest = candidates
                    .Select(o => (o, d: o.landmarkDistances.FirstOrDefault(l => l.name == name)))
                    .Where(t => t.d != null)
                    .OrderBy(t => t.d.distance)
                    .Select(t => t.o)
                    .FirstOrDefault();
                if (closest != null) return new List<NestraSceneObject> { closest };
            }

            if (selected != null && candidates.Contains(selected)) return new List<NestraSceneObject> { selected };
            return new List<NestraSceneObject> { candidates.OrderBy(o => o.gazeAngle > 40f ? 1000f + o.distance : o.gazeAngle).First() };
        }

        private static NestraActionPlan Unsupported() =>
            new() { assistantMessage = "Offline: try a simple command such as make this blue or add two lamps." };

        private static string NormalizeKind(string value)
        {
            if (value is "couch") return "sofa";
            if (value is "desk") return "table";
            if (value is "seat") return "chair";
            if (value is "light") return "lamp";
            return value;
        }
    }

    internal static class WavEncoder
    {
        public static byte[] Encode(AudioClip clip, int sampleCount)
        {
            int channels = clip.channels;
            sampleCount = Mathf.Clamp(sampleCount, 1, clip.samples);
            float[] samples = new float[sampleCount * channels];
            clip.GetData(samples, 0);

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            int byteRate = clip.frequency * channels * 2;
            int dataLength = samples.Length * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataLength);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(clip.frequency);
            writer.Write(byteRate);
            writer.Write((short)(channels * 2));
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataLength);
            foreach (float sample in samples)
                writer.Write((short)Mathf.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue));
            writer.Flush();
            return stream.ToArray();
        }
    }
}
