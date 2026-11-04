using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

    [Serializable]
    public sealed class NestraSceneObject
    {
        public string id;
        public string kind;
        public string color;
        public NestraVector3 position;
        public NestraVector3 scale;
        public float rotationY;
    }

    [Serializable]
    public sealed class NestraSceneSnapshot
    {
        public string gazeTargetId;
        public List<NestraSceneObject> objects = new();
        public float roomWidth = 8f;
        public float roomDepth = 8f;
    }

    [Serializable]
    public sealed class NestraAction
    {
        public string type;
        public string targetId;
        public string targetKind;
        public string furnitureType;
        public string color;
        public float scaleFactor = 1f;
        public string positionMode;
        public float x;
        public float z;
        public float rotationY;
        public int quantity = 1;
    }

    [Serializable]
    public sealed class NestraActionPlan
    {
        public string assistantMessage;
        public bool requiresConfirmation = true;
        public List<NestraAction> actions = new();
    }

    [Serializable]
    internal sealed class NestraPlanRequest
    {
        public string command;
        public NestraSceneSnapshot scene;
    }

    [Serializable]
    internal sealed class NestraTextResponse
    {
        public string text;
        public string error;
    }

    /// <summary>
    /// Voice-first assistant for NESTRA. It records English speech, sends scene context to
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
        private string status = "Ready. Press Y to speak or type an English request.";
        private bool serverAvailable;
        private bool requestInFlight;
        private bool recording;
        private AudioClip recordingClip;
        private InputDevice leftDevice;
        private bool previousVoiceButton;
        private bool previousConfirmButton;
        private bool previousCancelButton;
        private TextMesh statusBoard;
        private NestraSceneSnapshot pendingBefore;
        private NestraSceneSnapshot pendingAfter;
        private NestraSceneSnapshot undoSnapshot;

        private bool HasPending => pendingBefore != null && pendingAfter != null;

        private void Start()
        {
            serverUrl = PlayerPrefs.GetString("NestraServerUrl", "http://127.0.0.1:8787");
            EnsureDemoFurniture();
            BuildStatusBoard();
            StartCoroutine(RequestMicrophonePermission());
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
            if (cancelButton && !previousCancelButton && HasPending)
                CancelPreview();
            if (Input.GetKeyDown(KeyCode.U))
                UndoLastChange();

            previousVoiceButton = voiceButton;
            previousConfirmButton = confirmButton;
            previousCancelButton = cancelButton;
            UpdateStatusBoard();
        }

        private void OnGUI()
        {
            const float width = 540f;
            GUILayout.BeginArea(new Rect(18f, 18f, width, 238f), GUI.skin.box);
            GUILayout.Label("NESTRA VOICE — English commands");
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
            if (GUILayout.Button(recording ? "Stop recording" : "Record voice", GUILayout.Width(150f))) ToggleRecording();
            GUI.enabled = HasPending;
            if (GUILayout.Button("Confirm", GUILayout.Width(105f))) ConfirmPreview();
            if (GUILayout.Button("Cancel", GUILayout.Width(105f))) CancelPreview();
            GUI.enabled = undoSnapshot != null;
            if (GUILayout.Button("Undo", GUILayout.Width(105f))) UndoLastChange();
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Label("Status: " + status);
            if (!string.IsNullOrWhiteSpace(lastTranscript)) GUILayout.Label("You said: “" + lastTranscript + "”");
            GUILayout.EndArea();
        }

        public void SubmitCommand(string command)
        {
            if (requestInFlight || string.IsNullOrWhiteSpace(command)) return;
            string normalized = command.Trim().ToLowerInvariant();
            lastTranscript = command.Trim();

            if (normalized is "confirm" or "yes" or "apply it")
            {
                ConfirmPreview();
                return;
            }
            if (normalized is "cancel" or "no" or "discard it")
            {
                CancelPreview();
                return;
            }
            if (normalized.Contains("undo"))
            {
                UndoLastChange();
                return;
            }

            StartCoroutine(RequestPlan(command.Trim()));
        }

        private IEnumerator RequestPlan(string command)
        {
            requestInFlight = true;
            status = "Understanding the request…";

            if (serverAvailable)
            {
                var requestPayload = new NestraPlanRequest { command = command, scene = CaptureScene() };
                byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(requestPayload));
                using UnityWebRequest request = new(serverUrl.TrimEnd('/') + "/plan", "POST")
                {
                    uploadHandler = new UploadHandlerRaw(body),
                    downloadHandler = new DownloadHandlerBuffer(),
                    timeout = 25,
                };
                request.SetRequestHeader("Content-Type", "application/json");
                yield return request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    NestraActionPlan plan = JsonUtility.FromJson<NestraActionPlan>(request.downloadHandler.text);
                    if (plan != null && plan.actions != null && plan.actions.Count > 0)
                    {
                        ApplyPreview(plan);
                        requestInFlight = false;
                        yield break;
                    }
                }

                serverAvailable = false;
                status = "Bridge unavailable. Using the offline English command parser.";
            }

            NestraActionPlan fallback = LocalEnglishPlanner.CreatePlan(command, CaptureScene());
            if (fallback.actions.Count == 0)
                status = fallback.assistantMessage;
            else
                ApplyPreview(fallback);
            requestInFlight = false;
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
                status = "No microphone was detected. Use the English text field.";
                return;
            }

            recordingClip = Microphone.Start(null, false, MaxRecordingSeconds, SampleRate);
            recording = recordingClip != null;
            status = recording ? "Listening… Press Y again when you finish." : "Could not start the microphone.";
        }

        private void StopRecordingAndTranscribe()
        {
            if (!recording || recordingClip == null) return;
            int samplePosition = Mathf.Max(1, Microphone.GetPosition(null));
            Microphone.End(null);
            recording = false;
            byte[] wav = WavEncoder.Encode(recordingClip, samplePosition);
            Destroy(recordingClip);
            recordingClip = null;

            if (!serverAvailable)
            {
                status = "Voice transcription needs the bridge. Start it on the Mac or type a command.";
                return;
            }
            StartCoroutine(Transcribe(wav));
        }

        private IEnumerator Transcribe(byte[] wav)
        {
            requestInFlight = true;
            status = "Transcribing English speech…";
            WWWForm form = new();
            form.AddBinaryData("file", wav, "nestra-command.wav", "audio/wav");
            using UnityWebRequest request = UnityWebRequest.Post(serverUrl.TrimEnd('/') + "/transcribe", form);
            request.timeout = 35;
            yield return request.SendWebRequest();
            requestInFlight = false;

            if (request.result != UnityWebRequest.Result.Success)
            {
                serverAvailable = false;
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
            SubmitCommand(response.text);
        }

        private IEnumerator CheckServer()
        {
            if (string.IsNullOrWhiteSpace(serverUrl)) yield break;
            using UnityWebRequest request = UnityWebRequest.Get(serverUrl.TrimEnd('/') + "/health");
            request.timeout = 3;
            yield return request.SendWebRequest();
            serverAvailable = request.result == UnityWebRequest.Result.Success;
            status = serverAvailable
                ? "Bridge connected. Press Y to speak or type an English request."
                : "Offline parser ready. Start the bridge to enable speech and LLM planning.";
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
            pendingBefore = CaptureScene();

            foreach (NestraAction action in plan.actions.Take(12))
                ExecuteAction(action);
            ValidateSceneLayout();

            pendingAfter = CaptureScene();
            TintFurnitureForPreview();
            status = string.IsNullOrWhiteSpace(plan.assistantMessage)
                ? "Preview ready. Pull the left trigger to confirm or squeeze the left grip to cancel."
                : plan.assistantMessage + "  Confirm with the left trigger or cancel with the left grip.";

            if (!plan.requiresConfirmation) ConfirmPreview();
        }

        private void ConfirmPreview()
        {
            if (!HasPending)
            {
                status = "There is no preview to confirm.";
                return;
            }
            undoSnapshot = pendingBefore;
            RestoreSnapshot(pendingAfter);
            pendingBefore = null;
            pendingAfter = null;
            status = "Changes applied. Say “undo” or press U to restore the previous layout.";
            SendHaptic(leftDevice, 0.45f, 0.09f);
        }

        private void CancelPreview()
        {
            if (!HasPending)
            {
                status = "There is no preview to cancel.";
                return;
            }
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
            FurnitureMarker target = FindTarget(action);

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
                    if (string.Equals(action.positionMode, "absolute", StringComparison.OrdinalIgnoreCase))
                        position = new Vector3(action.x, 0f, action.z);
                    else
                        position += new Vector3(action.x, 0f, action.z);
                    target.transform.position = ClampPosition(position);
                    break;

                case "rotate":
                    if (target != null)
                        target.transform.rotation = Quaternion.Euler(0f, action.rotationY, 0f);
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
                        if (Mathf.Abs(requested.x) < 0.01f && Mathf.Abs(requested.z) < 0.01f)
                            requested = FindOpenPosition(i);
                        added.transform.position = ClampPosition(requested);
                        added.transform.rotation = Quaternion.Euler(0f, action.rotationY, 0f);
                        added.transform.localScale = Vector3.one * SafeScale(action.scaleFactor);
                    }
                    break;
            }
        }

        private FurnitureMarker FindTarget(NestraAction action)
        {
            FurnitureMarker[] furniture = ActiveFurniture();
            if (!string.IsNullOrWhiteSpace(action.targetId))
            {
                FurnitureMarker byId = furniture.FirstOrDefault(item => item.Id == action.targetId);
                if (byId != null) return byId;
            }

            string kind = NormalizeKind(action.targetKind, "");
            if (!string.IsNullOrWhiteSpace(kind))
            {
                FurnitureMarker byKind = furniture.FirstOrDefault(item => item.Kind == kind);
                if (byKind != null) return byKind;
            }

            string gazeId = GetGazeTargetId();
            return furniture.FirstOrDefault(item => item.Id == gazeId) ?? furniture.FirstOrDefault();
        }

        public NestraSceneSnapshot CaptureScene()
        {
            var snapshot = new NestraSceneSnapshot { gazeTargetId = GetGazeTargetId() };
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

        private void RestoreSnapshot(NestraSceneSnapshot snapshot)
        {
            if (snapshot == null) return;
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
            PlaceDemo("sofa", "beige", new Vector3(0f, 0f, 2.8f), 180f);
            PlaceDemo("table", "brown", new Vector3(0f, 0f, 1.25f), 0f);
            PlaceDemo("chair", "orange", new Vector3(-2f, 0f, 1.9f), 140f);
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

        private void TintFurnitureForPreview()
        {
            Color tint = new(0.20f, 0.92f, 0.55f);
            foreach (FurnitureMarker marker in ActiveFurniture())
                foreach (Renderer renderer in marker.GetComponentsInChildren<Renderer>())
                    renderer.material = MakeMaterial(Color.Lerp(renderer.material.color, tint, 0.38f), "Preview Material");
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
            Vector3 origin = FindAnyObjectByType<Camera>()?.transform.position ?? Vector3.zero;
            return new Vector3(Mathf.Clamp(origin.x + (offset - 1) * 0.8f, -2.8f, 2.8f), 0f, Mathf.Clamp(origin.z + 2.2f, -2.8f, 2.8f));
        }

        private string GetGazeTargetId()
        {
            Camera camera = FindAnyObjectByType<Camera>();
            if (camera == null) return "";
            if (!Physics.Raycast(camera.transform.position, camera.transform.forward, out RaycastHit hit, 12f)) return "";
            FurnitureMarker marker = hit.collider.GetComponentInParent<FurnitureMarker>();
            return marker != null && !marker.IsTemplate ? marker.Id : "";
        }

        private FurnitureMarker[] ActiveFurniture() => FindObjectsByType<FurnitureMarker>(FindObjectsInactive.Exclude)
            .Where(item => !item.IsTemplate && item.gameObject.activeInHierarchy).ToArray();

        private void BuildStatusBoard()
        {
            GameObject board = GameObject.CreatePrimitive(PrimitiveType.Cube);
            board.name = "NESTRA Voice Status";
            board.transform.position = new Vector3(0f, 2.68f, 3.88f);
            board.transform.localScale = new Vector3(3.7f, 0.42f, 0.055f);
            board.GetComponent<Collider>().enabled = false;
            board.GetComponent<Renderer>().material = MakeMaterial(new Color(0.05f, 0.12f, 0.18f), "Voice Board");

            GameObject textObject = new("Voice Status Text");
            textObject.transform.SetParent(board.transform, false);
            textObject.transform.localPosition = new Vector3(0f, 0f, -0.56f);
            textObject.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            statusBoard = textObject.AddComponent<TextMesh>();
            statusBoard.anchor = TextAnchor.MiddleCenter;
            statusBoard.alignment = TextAlignment.Center;
            statusBoard.fontSize = 48;
            statusBoard.characterSize = 0.05f;
            statusBoard.color = Color.white;
        }

        private void UpdateStatusBoard()
        {
            if (statusBoard == null) return;
            string mode = recording ? "LISTENING" : requestInFlight ? "THINKING" : HasPending ? "PREVIEW" : "READY";
            statusBoard.text = $"NESTRA VOICE  |  {mode}\n{TrimForBoard(status, 92)}\nY speak  •  Left trigger confirm  •  Left grip cancel";
        }

        private static string TrimForBoard(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string clean = value.Replace('\n', ' ').Trim();
            return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
        }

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
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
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

    internal static class LocalEnglishPlanner
    {
        private static readonly string[] Kinds = { "sofa", "couch", "table", "desk", "chair", "seat", "lamp", "light" };
        private static readonly string[] Colors = { "blue", "navy", "red", "orange", "yellow", "green", "white", "black", "grey", "gray", "beige", "brown", "pink", "purple" };

        public static NestraActionPlan CreatePlan(string command, NestraSceneSnapshot scene)
        {
            string text = command.ToLowerInvariant();
            var plan = new NestraActionPlan { requiresConfirmation = true };
            string targetKind = Detect(text, Kinds);
            targetKind = NormalizeKind(targetKind);
            string color = Detect(text, Colors);
            NestraSceneObject target = scene.objects.FirstOrDefault(item => item.id == scene.gazeTargetId)
                                       ?? scene.objects.FirstOrDefault(item => item.kind == targetKind)
                                       ?? scene.objects.FirstOrDefault();

            float size = text.Contains("bigger") || text.Contains("larger") || text.Contains("wider") ? 1.2f
                : text.Contains("smaller") || text.Contains("narrower") ? 0.82f : 1f;

            if (text.Contains("warmer") || text.Contains("cozier") || text.Contains("cosier"))
            {
                NestraSceneObject sofa = scene.objects.FirstOrDefault(item => item.kind == "sofa");
                if (sofa != null) plan.actions.Add(new NestraAction { type = "recolor", targetId = sofa.id, color = "orange" });
                plan.actions.Add(new NestraAction { type = "add", furnitureType = "lamp", color = "yellow", quantity = 1, x = 2.7f, z = 2.5f });
                plan.assistantMessage = "I prepared a warmer layout with a warmer sofa tone and an additional lamp.";
                return plan;
            }

            if (text.Contains("add") || text.Contains("place"))
            {
                int quantity = text.Contains("two") || text.Contains("2") ? 2 : 1;
                plan.actions.Add(new NestraAction { type = "add", furnitureType = string.IsNullOrWhiteSpace(targetKind) ? "chair" : targetKind, color = color, quantity = quantity, scaleFactor = size });
            }
            else if (text.Contains("remove") || text.Contains("delete"))
            {
                plan.actions.Add(new NestraAction { type = "remove", targetId = target?.id, targetKind = targetKind });
            }
            else if (text.Contains("replace") || text.Contains("change") || text.Contains("swap"))
            {
                plan.actions.Add(new NestraAction
                {
                    type = "replace",
                    targetId = target?.id,
                    targetKind = targetKind,
                    furnitureType = string.IsNullOrWhiteSpace(targetKind) ? target?.kind : targetKind,
                    color = color,
                    scaleFactor = size,
                });
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(color) && target != null)
                    plan.actions.Add(new NestraAction { type = "recolor", targetId = target.id, color = color });
                if (Mathf.Abs(size - 1f) > 0.01f && target != null)
                    plan.actions.Add(new NestraAction { type = "scale", targetId = target.id, scaleFactor = size });
                if (text.Contains("rotate") && target != null)
                    plan.actions.Add(new NestraAction { type = "rotate", targetId = target.id, rotationY = text.Contains("left") ? -45f : 45f });
                if ((text.Contains("move") || text.Contains("closer")) && target != null)
                    plan.actions.Add(new NestraAction { type = "move", targetId = target.id, positionMode = "relative", z = text.Contains("closer") ? -0.45f : 0.45f });
            }

            if (plan.actions.Count == 0)
            {
                plan.assistantMessage = "I could not map that request to a safe action. Try: “Replace the sofa with a bigger blue model.”";
                return plan;
            }

            plan.assistantMessage = "I created a reversible preview from your request.";
            return plan;
        }

        private static string Detect(string text, IEnumerable<string> candidates) => candidates.FirstOrDefault(text.Contains) ?? "";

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
