using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace MemoryRoom
{
    public enum ToolMode
    {
        Furniture,
        Paint,
        Note
    }

    /// <summary>
    /// Self-contained Quest/OpenXR prototype. The scene is generated at runtime so the
    /// project remains easy to open, test, and replace with a reconstructed room later.
    /// </summary>
    public sealed class MemoryRoomRuntime : MonoBehaviour
    {
        private const float EyeHeight = 1.65f;
        private const float RayLength = 12f;

        private readonly List<GameObject> furnitureTemplates = new();
        private readonly List<string> noteTemplates = new()
        {
            "Replace this item",
            "Measure this area",
            "Keep this object"
        };

        private Transform rig;
        private Camera playerCamera;
        private Transform leftController;
        private Transform rightController;
        private LineRenderer rightRay;

        private InputDevice leftDevice;
        private InputDevice rightDevice;
        private ToolMode mode;
        private int furnitureIndex;
        private int noteIndex;
        private GameObject preview;
        private GameObject grabbed;
        private Transform grabbedOriginalParent;
        private LineRenderer activeStroke;
        private Vector3 lastStrokePoint;

        private bool previousPrimary;
        private bool previousSecondary;
        private bool previousLeftPrimary;
        private bool previousGrip;
        private float previewYaw;
        private float desktopPitch;
        private float desktopYaw;
        private int noteCounter;

        private readonly List<XRInputSubsystem> inputSubsystems = new();
        private bool trackingOriginResolved;
        private float trackingHeightOffset;
        private float nextTrackingLog;
        private Transform rayReticle;

        private NestraHud nestraHud;
        // Manual tools (place, paint, note, grab, delete) use the right controller's ray by default.
        // Head gaze stays available as an optional, subtle pointer and always feeds the voice context.
        private Material reticleMaterial;

        // Hand ray comes from the controller's aim (pointer) pose; the head ray is always computed
        // for the voice assistant and drawn faintly.
        private static readonly InputFeatureUsage<Vector3> PointerPosition = new("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> PointerRotation = new("PointerRotation");
        private Vector3 aimPosition;
        private Quaternion aimRotation = Quaternion.identity;
        private bool hasAimPose;
        private bool loggedUsages;
        private bool showGaze = true;
        private Transform gazeDot;
        private Material gazeMaterial;
        private bool previousStickLeft;
        private bool previousStickRight;
        private NestraVoiceAssistant assistant;

        private Material roomMaterial;
        private Material floorMaterial;
        private Material ceilingMaterial;
        private Material trimMaterial;
        private Material accentMaterial;
        private Material previewMaterial;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureRuntime()
        {
            if (FindAnyObjectByType<MemoryRoomRuntime>() == null)
            {
                new GameObject("MemoryRoom Runtime").AddComponent<MemoryRoomRuntime>();
            }
        }

        private void Awake()
        {
            Application.targetFrameRate = 72;
            QualitySettings.vSyncCount = 0;
            CreateMaterials();
            BuildRoom();
            BuildFurnitureTemplates();
            BuildRig();
            SetMode(ToolMode.Furniture);
            assistant = GetComponent<NestraVoiceAssistant>();
            if (assistant == null)
                assistant = gameObject.AddComponent<NestraVoiceAssistant>();
            nestraHud = NestraHud.Create(playerCamera, assistant);
            NestraView.Main = playerCamera;
            assistant.NoteTextHandler = HandleNoteText;
            assistant.DevCommandHandler = HandleDevCommand;
        }

        private void Update()
        {
            RefreshDevices();
            UpdateTrackedPoses();
            UpdateLocomotion();
            UpdateRotation();
            UpdateToolSelection();
            UpdateHudToggles();
            UpdateRay();
            UpdateToolAction();
            UpdateGrab();
            UpdateHud();
        }

        private void CreateMaterials()
        {
            roomMaterial = MakeMaterial(new Color(0.9f, 0.88f, 0.84f), "Wall Material");
            floorMaterial = MakeMaterial(new Color(0.56f, 0.42f, 0.3f), "Floor Material");
            ceilingMaterial = MakeMaterial(new Color(0.96f, 0.96f, 0.95f), "Ceiling Material");
            trimMaterial = MakeMaterial(new Color(0.97f, 0.96f, 0.93f), "Trim Material");
            accentMaterial = MakeUnlitMaterial(new Color(0.2f, 0.82f, 0.95f), "Accent Material");
            previewMaterial = MakeMaterial(new Color(0.22f, 0.86f, 0.55f, 0.42f), "Preview Material");
            previewMaterial.SetFloat("_Surface", 1f);
            previewMaterial.color = new Color(0.22f, 0.86f, 0.55f, 0.42f);
        }

        private static Material MakeMaterial(Color color, string materialName)
        {
            Shader shader = Resources.Load<Shader>("NestraRuntimeLit")
                ?? Resources.Load<Shader>("NestraRuntimeColor")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");
            if (shader == null)
                throw new InvalidOperationException("NESTRA runtime shader is missing from the build.");
            var material = new Material(shader) { name = materialName, color = color };
            return material;
        }

        /// <summary>Flat, light-independent material for glowing surfaces such as the window and ceiling panel.</summary>
        private static Material MakeUnlitMaterial(Color color, string materialName)
        {
            Shader shader = Resources.Load<Shader>("NestraRuntimeColor") ?? Shader.Find("Unlit/Color");
            if (shader == null)
                throw new InvalidOperationException("NESTRA unlit shader is missing from the build.");
            return new Material(shader) { name = materialName, color = color };
        }

        private void BuildRoom()
        {
            var environment = new GameObject("Generated Room").transform;
            // A fully enclosed 8 x 8 x 3 m room: floor, four walls and a ceiling.
            CreateCube("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(8.2f, 0.1f, 8.2f), floorMaterial, environment);
            CreateCube("Ceiling", new Vector3(0f, 3.05f, 0f), new Vector3(8.2f, 0.1f, 8.2f), ceilingMaterial, environment);
            CreateCube("Back Wall", new Vector3(0f, 1.5f, 4f), new Vector3(8.2f, 3.1f, 0.1f), roomMaterial, environment);
            CreateCube("Front Wall", new Vector3(0f, 1.5f, -4f), new Vector3(8.2f, 3.1f, 0.1f), roomMaterial, environment);
            CreateCube("Left Wall", new Vector3(-4f, 1.5f, 0f), new Vector3(0.1f, 3.1f, 8.2f), roomMaterial, environment);
            CreateCube("Right Wall", new Vector3(4f, 1.5f, 0f), new Vector3(0.1f, 3.1f, 8.2f), roomMaterial, environment);

            // Skirting boards give the walls a finished edge.
            DecorCube("Baseboard Back", new Vector3(0f, 0.08f, 3.93f), new Vector3(7.9f, 0.16f, 0.05f), trimMaterial, environment);
            DecorCube("Baseboard Front", new Vector3(0f, 0.08f, -3.93f), new Vector3(7.9f, 0.16f, 0.05f), trimMaterial, environment);
            DecorCube("Baseboard Left", new Vector3(-3.93f, 0.08f, 0f), new Vector3(0.05f, 0.16f, 7.9f), trimMaterial, environment);
            DecorCube("Baseboard Right", new Vector3(3.93f, 0.08f, 0f), new Vector3(0.05f, 0.16f, 7.9f), trimMaterial, environment);

            // A window on the left wall and a ceiling light panel.
            Material frame = MakeMaterial(new Color(0.32f, 0.22f, 0.15f), "Window Frame");
            Material glass = MakeUnlitMaterial(new Color(0.78f, 0.9f, 1f), "Window Glass");
            DecorCube("Window Frame", new Vector3(-3.93f, 1.65f, 0.6f), new Vector3(0.04f, 1.6f, 2.5f), frame, environment);
            DecorCube("Window Glass", new Vector3(-3.9f, 1.65f, 0.6f), new Vector3(0.02f, 1.4f, 2.3f), glass, environment);
            DecorCube("Window Mullion V", new Vector3(-3.885f, 1.65f, 0.6f), new Vector3(0.03f, 1.4f, 0.06f), frame, environment);
            DecorCube("Window Mullion H", new Vector3(-3.885f, 1.65f, 0.6f), new Vector3(0.03f, 0.06f, 2.3f), frame, environment);
            DecorCube("Ceiling Light", new Vector3(0f, 2.98f, 0.5f), new Vector3(1.6f, 0.03f, 1.6f),
                MakeUnlitMaterial(new Color(1f, 0.98f, 0.92f), "Ceiling Light"), environment);

            var rug = CreateCube("Rug", new Vector3(0f, 0.015f, 1f), new Vector3(3.5f, 0.025f, 2.4f),
                MakeMaterial(new Color(0.16f, 0.34f, 0.42f), "Rug"), environment);
            rug.GetComponent<Collider>().enabled = false;

            Texture2D panorama = Resources.Load<Texture2D>("Panorama");
            if (panorama != null)
            {
                GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = "Panorama Backdrop";
                sphere.transform.SetParent(environment);
                sphere.transform.position = new Vector3(0f, EyeHeight, 0f);
                sphere.transform.localScale = new Vector3(22f, 22f, -22f);
                Destroy(sphere.GetComponent<Collider>());
                Shader unlit = Resources.Load<Shader>("NestraRuntimeColor")
                    ?? Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Texture");
                if (unlit == null)
                    throw new InvalidOperationException("NESTRA panorama shader is missing from the build.");
                Material panoMaterial = new Material(unlit) { name = "Panorama Material", mainTexture = panorama };
                sphere.GetComponent<Renderer>().material = panoMaterial;
            }

            var lightObject = new GameObject("Main Light");
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 0.95f;
            lightObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.66f, 0.67f, 0.71f);
            QualitySettings.pixelLightCount = 4;
        }

        private static GameObject DecorCube(string objectName, Vector3 position, Vector3 scale, Material material, Transform parent)
        {
            GameObject cube = CreateCube(objectName, position, scale, material, parent);
            cube.GetComponent<Collider>().enabled = false;
            return cube;
        }

        private void BuildFurnitureTemplates()
        {
            furnitureTemplates.Add(CreateChairTemplate());
            furnitureTemplates.Add(CreateTableTemplate());
            furnitureTemplates.Add(CreateLampTemplate());
            furnitureTemplates.Add(CreateSofaTemplate());
            foreach (GameObject template in furnitureTemplates)
            {
                FurnitureMarker marker = template.GetComponent<FurnitureMarker>();
                marker.Id = "template-" + template.name.ToLowerInvariant();
                marker.Kind = template.name.ToLowerInvariant();
                marker.ColorName = "default";
                marker.IsTemplate = true;
                template.SetActive(false);
            }
        }

        private GameObject CreateChairTemplate()
        {
            var root = NewFurnitureRoot("Chair");
            AddFurniturePart(root.transform, "Seat", new Vector3(0f, 0.48f, 0f), new Vector3(0.65f, 0.12f, 0.65f), new Color(0.85f, 0.48f, 0.22f));
            AddFurniturePart(root.transform, "Back", new Vector3(0f, 0.92f, 0.28f), new Vector3(0.65f, 0.78f, 0.1f), new Color(0.85f, 0.48f, 0.22f));
            foreach (Vector3 p in new[] { new Vector3(-0.25f, 0.22f, -0.24f), new Vector3(0.25f, 0.22f, -0.24f), new Vector3(-0.25f, 0.22f, 0.24f), new Vector3(0.25f, 0.22f, 0.24f) })
                AddFurniturePart(root.transform, "Leg", p, new Vector3(0.09f, 0.44f, 0.09f), new Color(0.32f, 0.20f, 0.13f));
            return root;
        }

        private GameObject CreateTableTemplate()
        {
            var root = NewFurnitureRoot("Table");
            AddFurniturePart(root.transform, "Top", new Vector3(0f, 0.76f, 0f), new Vector3(1.55f, 0.12f, 0.9f), new Color(0.55f, 0.31f, 0.15f));
            foreach (Vector3 p in new[] { new Vector3(-0.65f, 0.38f, -0.33f), new Vector3(0.65f, 0.38f, -0.33f), new Vector3(-0.65f, 0.38f, 0.33f), new Vector3(0.65f, 0.38f, 0.33f) })
                AddFurniturePart(root.transform, "Leg", p, new Vector3(0.1f, 0.76f, 0.1f), new Color(0.30f, 0.18f, 0.1f));
            return root;
        }

        private GameObject CreateLampTemplate()
        {
            var root = NewFurnitureRoot("Lamp");
            AddFurniturePart(root.transform, "Base", new Vector3(0f, 0.08f, 0f), new Vector3(0.45f, 0.16f, 0.45f), new Color(0.18f, 0.18f, 0.2f));
            AddFurniturePart(root.transform, "Stem", new Vector3(0f, 0.85f, 0f), new Vector3(0.08f, 1.55f, 0.08f), new Color(0.18f, 0.18f, 0.2f));
            AddFurniturePart(root.transform, "Shade", new Vector3(0f, 1.62f, 0f), new Vector3(0.7f, 0.55f, 0.7f), new Color(0.95f, 0.82f, 0.42f));
            return root;
        }

        private GameObject CreateSofaTemplate()
        {
            var root = NewFurnitureRoot("Sofa");
            AddFurniturePart(root.transform, "Base", new Vector3(0f, 0.32f, 0f), new Vector3(2.2f, 0.55f, 0.9f), new Color(0.22f, 0.52f, 0.62f));
            AddFurniturePart(root.transform, "Back", new Vector3(0f, 0.9f, 0.35f), new Vector3(2.2f, 0.8f, 0.22f), new Color(0.22f, 0.52f, 0.62f));
            AddFurniturePart(root.transform, "Left Arm", new Vector3(-1.02f, 0.68f, 0f), new Vector3(0.2f, 0.68f, 0.9f), new Color(0.18f, 0.45f, 0.54f));
            AddFurniturePart(root.transform, "Right Arm", new Vector3(1.02f, 0.68f, 0f), new Vector3(0.2f, 0.68f, 0.9f), new Color(0.18f, 0.45f, 0.54f));
            return root;
        }

        private static GameObject NewFurnitureRoot(string furnitureName)
        {
            var root = new GameObject(furnitureName);
            root.AddComponent<FurnitureMarker>();
            return root;
        }

        private static void AddFurniturePart(Transform root, string partName, Vector3 localPosition, Vector3 localScale, Color color)
        {
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = partName;
            part.transform.SetParent(root, false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = localScale;
            part.GetComponent<Renderer>().material = MakeMaterial(color, partName + " Material");
        }

        private void BuildRig()
        {
            rig = new GameObject("XR Rig").transform;
            rig.position = new Vector3(0f, 0f, -2.6f);

            var cameraObject = new GameObject("XR Camera");
            cameraObject.transform.SetParent(rig, false);
            cameraObject.transform.localPosition = new Vector3(0f, EyeHeight, 0f);
            playerCamera = cameraObject.AddComponent<Camera>();
            playerCamera.nearClipPlane = 0.05f;
            playerCamera.clearFlags = CameraClearFlags.SolidColor;
            playerCamera.backgroundColor = new Color(0.05f, 0.06f, 0.08f);
            cameraObject.AddComponent<AudioListener>();

            leftController = CreateController("Left Controller", new Color(0.9f, 0.42f, 0.28f), new Vector3(-0.25f, 1.25f, 0.45f));
            rightController = CreateController("Right Controller", new Color(0.15f, 0.75f, 0.9f), new Vector3(0.25f, 1.25f, 0.45f));

            rightRay = rightController.gameObject.AddComponent<LineRenderer>();
            rightRay.positionCount = 2;
            rightRay.startWidth = 0.008f;
            rightRay.endWidth = 0.002f;
            rightRay.material = accentMaterial;
            rightRay.useWorldSpace = true;

            GameObject dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = "Ray Reticle";
            Destroy(dot.GetComponent<Collider>());
            // Centre pointer: a small ring with a dot, placed where the head ray lands so it always
            // appears in the middle of the view. The head ray itself is only used to know where you look.
            GameObject pointer = GameObject.CreatePrimitive(PrimitiveType.Quad);
            pointer.name = "Centre Pointer";
            Destroy(pointer.GetComponent<Collider>());
            Shader overlay = Resources.Load<Shader>("NestraOverlay") ?? Shader.Find("Sprites/Default");
            gazeMaterial = new Material(overlay) { mainTexture = MakePointerTexture(), color = new Color(1f, 1f, 1f, 0.6f), renderQueue = 3900 };
            pointer.GetComponent<Renderer>().sharedMaterial = gazeMaterial;
            gazeDot = pointer.transform;

            reticleMaterial = new Material(accentMaterial);
            dot.GetComponent<Renderer>().material = reticleMaterial;
            dot.transform.localScale = Vector3.one * 0.03f;
            rayReticle = dot.transform;
        }

        private Transform CreateController(string controllerName, Color color, Vector3 fallbackLocalPosition)
        {
            var root = new GameObject(controllerName).transform;
            root.SetParent(rig, false);
            root.localPosition = fallbackLocalPosition;
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "Visual";
            body.transform.SetParent(root, false);
            body.transform.localScale = new Vector3(0.06f, 0.06f, 0.18f);
            body.transform.localPosition = new Vector3(0f, 0f, 0.06f);
            body.GetComponent<Renderer>().material = MakeMaterial(color, controllerName + " Material");
            Destroy(body.GetComponent<Collider>());
            return root;
        }

        private Ray AimRay => hasAimPose
            ? new Ray(aimPosition, aimRotation * Vector3.forward)
            : new Ray(rightController.position, rightController.forward);

        private Transform GrabAnchor => rightController;

        private void UpdateHudToggles()
        {
            // Right stick click is "undo" (handled by the assistant); the left stick click toggles the centre pointer.
            bool stickRight = ReadButton(leftDevice, CommonUsages.primary2DAxisClick) || Input.GetKey(KeyCode.P);
            // The manual opens with the Menu button (or H on a keyboard).
            bool stickLeft = ReadButton(leftDevice, CommonUsages.menuButton) || Input.GetKey(KeyCode.H);

            if (stickRight && !previousStickRight) showGaze = !showGaze;
            if (stickLeft && !previousStickLeft && nestraHud != null)
                nestraHud.ToggleHelp();
            previousStickRight = stickRight;
            previousStickLeft = stickLeft;
        }

        private void RefreshDevices()
        {
            if (!leftDevice.isValid) leftDevice = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (!rightDevice.isValid) rightDevice = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        }

        private void UpdateTrackedPoses()
        {
            EnsureFloorTrackingOrigin();

            bool head = TryApplyPose(XRNode.CenterEye, playerCamera.transform) ||
                        TryApplyPose(XRNode.Head, playerCamera.transform);
            bool left = TryApplyPose(XRNode.LeftHand, leftController);
            bool right = TryApplyPose(XRNode.RightHand, rightController);

            if (!head) UpdateDesktopCamera();

            // A hand that is not tracked (controller asleep, profile not bound, desktop play)
            // follows the head so the pointer ray always stays in view instead of freezing in space.
            if (!right) PlaceHandOnHead(rightController, 1f);
            if (!left) PlaceHandOnHead(leftController, -1f);

            UpdateAimPose(right);
            LogTrackingState(head, left, right);
        }

        /// <summary>
        /// The grip pose points along the handle, not where the user aims. When the runtime exposes the
        /// OpenXR aim (pointer) pose, use it for the ray; otherwise fall back to the grip pose.
        /// </summary>
        /// <summary>
        /// The head ray tells the voice assistant where the user is looking. It is shown only as a small
        /// pointer in the middle of the view (ring and dot), which turns green over a piece of furniture.
        /// </summary>
        private void UpdateGazeVisual()
        {
            if (gazeDot == null) return;
            gazeDot.gameObject.SetActive(showGaze);
            if (!showGaze) return;

            Transform head = playerCamera.transform;
            bool hit = Physics.Raycast(head.position, head.forward, out RaycastHit gazeHit, RayLength);
            float distance = hit ? gazeHit.distance : 6f;
            gazeDot.position = head.position + head.forward * Mathf.Max(0.3f, distance - 0.01f);
            gazeDot.rotation = head.rotation;
            // Constant apparent size, so it feels like a fixed crosshair at any distance.
            gazeDot.localScale = Vector3.one * Mathf.Clamp(distance * 0.022f, 0.02f, 0.18f);

            bool onFurniture = hit && gazeHit.collider.GetComponentInParent<FurnitureMarker>() != null;
            gazeMaterial.color = onFurniture ? new Color(0.4f, 0.95f, 0.7f, 0.95f) : new Color(1f, 1f, 1f, 0.6f);
        }

        private static Texture2D MakePointerTexture()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "NESTRA Pointer"
            };
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float r = new Vector2(x + 0.5f - half, y + 0.5f - half).magnitude / half;
                    float ring = Mathf.Clamp01(0.5f - Mathf.Abs(r - 0.78f) / 0.07f + 0.5f * 0.0f);
                    ring = Mathf.Clamp01(1f - Mathf.Abs(r - 0.78f) / 0.07f);
                    float dot = Mathf.Clamp01((0.12f - r) / 0.04f);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Max(ring, dot)));
                }
            }
            texture.Apply(false, true);
            return texture;
        }

        private void UpdateAimPose(bool rightTracked)
        {
            hasAimPose = false;
            if (!rightTracked || !rightDevice.isValid) return;

            if (!loggedUsages)
            {
                loggedUsages = true;
                var usages = new List<InputFeatureUsage>();
                if (rightDevice.TryGetFeatureUsages(usages))
                {
                    var names = new List<string>();
                    foreach (InputFeatureUsage usage in usages) names.Add(usage.name);
                    Debug.Log("NESTRA right controller features: " + string.Join(", ", names));
                }
            }

            if (rightDevice.TryGetFeatureValue(PointerPosition, out Vector3 position) &&
                rightDevice.TryGetFeatureValue(PointerRotation, out Quaternion rotation))
            {
                aimPosition = rig.TransformPoint(position + Vector3.up * trackingHeightOffset);
                aimRotation = rig.rotation * rotation;
                hasAimPose = true;
            }
        }

        private bool TryApplyPose(XRNode node, Transform target)
        {
            InputDevice device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.isValid ||
                (device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked) ||
                !device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 position) ||
                !device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion rotation))
                return false;
            target.localPosition = position + Vector3.up * trackingHeightOffset;
            target.localRotation = rotation;
            return true;
        }

        /// <summary>
        /// Quest starts in a device-relative origin on some runtimes, which puts the user on the
        /// floor. Request a floor-relative origin and compensate with the eye height if refused.
        /// </summary>
        private void EnsureFloorTrackingOrigin()
        {
            if (trackingOriginResolved) return;
            inputSubsystems.Clear();
            SubsystemManager.GetSubsystems(inputSubsystems);
            foreach (XRInputSubsystem subsystem in inputSubsystems)
            {
                if (!subsystem.running) continue;
                bool floor = (subsystem.GetSupportedTrackingOriginModes() & TrackingOriginModeFlags.Floor) != 0 &&
                             subsystem.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);
                trackingHeightOffset = floor || subsystem.GetTrackingOriginMode() == TrackingOriginModeFlags.Floor
                    ? 0f
                    : EyeHeight;
                trackingOriginResolved = true;
                Debug.Log("NESTRA tracking origin: " + subsystem.GetTrackingOriginMode() + ", height offset " + trackingHeightOffset);
            }
        }

        private void LogTrackingState(bool head, bool left, bool right)
        {
            if (Time.unscaledTime < nextTrackingLog) return;
            nextTrackingLog = Time.unscaledTime + 5f;
            Debug.Log($"NESTRA tracking head={head} left={left} right={right} " +
                      $"rightPos={rightController.position} camPos={playerCamera.transform.position}");
        }

        private void PlaceHandOnHead(Transform hand, float side)
        {
            Transform head = playerCamera.transform;
            hand.position = head.position + head.right * (0.22f * side) - head.up * 0.18f + head.forward * 0.35f;
            hand.rotation = head.rotation;
        }

        private void UpdateDesktopCamera()
        {
            if (Input.GetMouseButton(1))
            {
                desktopYaw += Input.GetAxis("Mouse X") * 2.5f;
                desktopPitch = Mathf.Clamp(desktopPitch - Input.GetAxis("Mouse Y") * 2.5f, -75f, 75f);
            }
            playerCamera.transform.localRotation = Quaternion.Euler(desktopPitch, desktopYaw, 0f);
        }

        private float nextRotateLog;
        private const float ObjectTurnSpeed = 110f;   // degrees per second at full stick
        private const float ViewTurnSpeed = 80f;      // degrees per second at full stick

        /// <summary>
        /// Right stick left/right:
        /// - while holding an object (grip), it rotates that object;
        /// - with the left trigger held, it rotates the object you aim at, or the placement preview;
        /// - otherwise it turns your view smoothly (proportional to how far you push).
        /// </summary>
        private void UpdateRotation()
        {
            Vector2 stick = Vector2.zero;
            rightDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out stick);
            // Dead zone with a smooth ramp so small drifts do nothing.
            float x = Mathf.Abs(stick.x) < 0.15f ? 0f : Mathf.Sign(stick.x) * (Mathf.Abs(stick.x) - 0.15f) / 0.85f;
            if (x == 0f) return;

            // While the assistant shows a preview the left trigger means "apply", so it is not a modifier then.
            bool previewPending = assistant != null && assistant.HudMode == "PREVIEW";
            // Right grip held while a placement preview is showing makes the right stick rotate the preview.
            bool rightGripHeld = ReadFloat(rightDevice, CommonUsages.grip) > 0.65f || Input.GetKey(KeyCode.G);
            bool previewShowing = mode == ToolMode.Furniture && preview != null && preview.activeSelf;
            // An object held in the right hand is also rotated by the stick.
            bool rotateObject = grabbed != null || grabbedNote != null || (rightGripHeld && previewShowing) ||
                                (!previewPending && ReadFloat(leftDevice, CommonUsages.trigger) > 0.5f);

            if (rotateObject)
            {
                if (Time.unscaledTime >= nextRotateLog)
                {
                    nextRotateLog = Time.unscaledTime + 1f;
                    Debug.Log($"NESTRA rotate: stick={x:F2} rightGrip={rightGripHeld} previewShowing={previewShowing} " +
                              $"grabbed={(grabbed != null)} yaw={previewYaw:F0}");
                }
                RotateTarget(x * ObjectTurnSpeed * Time.deltaTime);
                return;
            }

            rig.RotateAround(playerCamera.transform.position, Vector3.up, x * ViewTurnSpeed * Time.deltaTime);
        }

        private void RotateTarget(float degrees)
        {
            if (grabbed != null)
            {
                grabbed.transform.Rotate(Vector3.up, degrees, Space.World);
                return;
            }
            if (grabbedNote != null)
            {
                noteRoll += degrees;   // turns the note on its own surface
                return;
            }
            if (Physics.Raycast(AimRay, out RaycastHit hit, RayLength))
            {
                FurnitureMarker aimed = hit.collider.GetComponentInParent<FurnitureMarker>();
                if (aimed != null && !aimed.IsTemplate)
                {
                    aimed.transform.Rotate(Vector3.up, degrees, Space.World);
                    return;
                }
            }
            if (preview != null && mode == ToolMode.Furniture) previewYaw += degrees;
        }

        private void UpdateLocomotion()
        {
            Vector2 move = Vector2.zero;
            leftDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out move);
            if (move.sqrMagnitude < 0.01f)
                move = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));

            Vector3 forward = Vector3.ProjectOnPlane(playerCamera.transform.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(playerCamera.transform.right, Vector3.up).normalized;
            rig.position += (forward * move.y + right * move.x) * (2f * Time.deltaTime);

            // Keep the head inside the walls (the rig moves, the headset adds its own offset).
            Vector3 head = playerCamera.transform.position;
            Vector3 offset = head - rig.position;
            float limit = 3.55f;
            rig.position = new Vector3(Mathf.Clamp(head.x, -limit, limit) - offset.x, rig.position.y,
                Mathf.Clamp(head.z, -limit, limit) - offset.z);
        }

        private void UpdateToolSelection()
        {
            bool primary = ReadButton(rightDevice, CommonUsages.primaryButton) || Input.GetKey(KeyCode.Tab);
            bool secondary = ReadButton(rightDevice, CommonUsages.secondaryButton) || Input.GetKey(KeyCode.Backspace) || Input.GetKey(KeyCode.Delete);
            bool leftPrimary = ReadButton(leftDevice, CommonUsages.primaryButton) || Input.GetKey(KeyCode.C);

            if (primary && !previousPrimary)
                SetMode((ToolMode)(((int)mode + 1) % Enum.GetValues(typeof(ToolMode)).Length));

            if (leftPrimary && !previousLeftPrimary)
            {
                if (mode == ToolMode.Furniture)
                {
                    furnitureIndex = (furnitureIndex + 1) % furnitureTemplates.Count;
                    RebuildPreview();
                }
                else if (mode == ToolMode.Note)
                {
                    // On a note: cycle its text. Otherwise: choose the text of the next note to place.
                    NoteMarker aimed = AimedNote();
                    if (aimed != null)
                    {
                        int next = (noteTemplates.IndexOf(aimed.Text) + 1) % noteTemplates.Count;
                        SetNoteText(aimed, noteTemplates[next]);
                        lastNote = aimed;
                        SendHaptic(rightDevice);
                    }
                    else noteIndex = (noteIndex + 1) % noteTemplates.Count;
                }
            }

            // In Paint mode B is an eraser (hold to keep erasing); elsewhere it deletes the aimed object.
            eraserActive = mode == ToolMode.Paint && secondary;
            if (eraserActive)
            {
                if (Time.unscaledTime >= nextErase)
                {
                    nextErase = Time.unscaledTime + 0.1f;
                    EraseStrokesNearAim();
                }
            }
            else if (secondary && !previousSecondary)
                DeleteAimedObject();

            previousPrimary = primary;
            previousSecondary = secondary;
            previousLeftPrimary = leftPrimary;
        }

        private void UpdateRay()
        {
            Ray ray = AimRay;
            Vector3 end = ray.origin + ray.direction * RayLength;
            bool didHit = Physics.Raycast(ray, out RaycastHit hit, RayLength);
            if (didHit) end = hit.point;
            rightRay.SetPosition(0, ray.origin);
            rightRay.SetPosition(1, end);

            Color toolColor = mode switch
            {
                ToolMode.Paint => new Color(1f, 0.45f, 0.3f),
                ToolMode.Note => new Color(1f, 0.85f, 0.3f),
                _ => new Color(0.2f, 0.82f, 0.95f)
            };
            rightRay.startWidth = 0.006f;
            rightRay.endWidth = 0.0024f;
            rightRay.material.color = new Color(toolColor.r, toolColor.g, toolColor.b, 0.9f);
            if (rayReticle != null)
            {
                rayReticle.gameObject.SetActive(didHit);
                if (didHit)
                {
                    rayReticle.position = end;
                    rayReticle.localScale = Vector3.one * (eraserActive
                        ? EraserRadius(hit.distance) * 2f
                        : Mathf.Clamp(hit.distance * 0.012f, 0.02f, 0.08f));
                    reticleMaterial.color = eraserActive
                        ? new Color(1f, 1f, 1f, 0.35f)
                        : new Color(toolColor.r, toolColor.g, toolColor.b, 1f);
                }
            }

            UpdateGazeVisual();
            if (demoMode)
            {
                rightRay.enabled = false;
                if (rayReticle != null) rayReticle.gameObject.SetActive(false);
                if (gazeDot != null) gazeDot.gameObject.SetActive(false);
            }
            else rightRay.enabled = true;

            if (preview != null && mode == ToolMode.Furniture)
            {
                if (demoMode) preview.SetActive(false);
                else if (Physics.Raycast(ray, out hit, RayLength) && Vector3.Dot(hit.normal, Vector3.up) > 0.65f)
                {
                    preview.SetActive(true);
                    preview.transform.position = hit.point;
                    preview.transform.rotation = Quaternion.Euler(0f, previewYaw, 0f);
                }
                else
                {
                    preview.SetActive(false);
                }

                // Controller rotation is handled in UpdateRotation (left trigger + right stick).
                float keyboardRotation = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
                previewYaw += keyboardRotation * 90f * Time.deltaTime;
            }
        }

        private void UpdateToolAction()
        {
            bool trigger = ReadFloat(rightDevice, CommonUsages.trigger) > 0.65f || Input.GetMouseButton(0);

            switch (mode)
            {
                case ToolMode.Furniture:
                    // The trigger only places the piece where the preview is. It never rotates anything:
                    // rotation is done with the right grip + right stick.
                    if (trigger && !furnitureTriggerHeld && preview != null && preview.activeSelf)
                        PlaceFurniture();
                    furnitureTriggerHeld = trigger;
                    break;

                case ToolMode.Paint:
                    if (trigger) AddPaintPoint();
                    else activeStroke = null;
                    break;

                case ToolMode.Note:
                    if (trigger && activeStroke == null)
                    {
                        PlaceNote();
                        activeStroke = CreateSentinelStroke();
                    }
                    if (!trigger && activeStroke != null)
                    {
                        Destroy(activeStroke.gameObject);
                        activeStroke = null;
                    }
                    break;
            }
        }

        private NoteMarker grabbedNote;
        private float noteRoll;

        /// <summary>A grabbed note slides along whatever surface the pointer hits, staying flush with it.</summary>
        private void FollowAimWithNote()
        {
            if (!Physics.Raycast(AimRay, out RaycastHit hit, RayLength)) return;
            Vector3 up = Mathf.Abs(hit.normal.y) > 0.9f
                ? Vector3.ProjectOnPlane(playerCamera.transform.forward, Vector3.up).normalized   // floor or ceiling
                : Vector3.up;
            grabbedNote.transform.position = hit.point + hit.normal * 0.02f;
            grabbedNote.transform.rotation = Quaternion.LookRotation(-hit.normal, up) * Quaternion.Euler(0f, 0f, noteRoll);
        }

        private void UpdateGrab()
        {
            bool grip = ReadFloat(rightDevice, CommonUsages.grip) > 0.65f || Input.GetKey(KeyCode.G);
            if (grip && !previousGrip)
            {
                Ray ray = AimRay;
                if (Physics.Raycast(ray, out RaycastHit hit, RayLength))
                {
                    FurnitureMarker marker = hit.collider.GetComponentInParent<FurnitureMarker>();
                    if (marker != null)
                    {
                        grabbed = marker.gameObject;
                        grabbedOriginalParent = grabbed.transform.parent;
                        grabbed.transform.SetParent(GrabAnchor, true);
                        SendHaptic(rightDevice);
                    }
                    else
                    {
                        NoteMarker note = hit.collider.GetComponentInParent<NoteMarker>();
                        if (note != null)
                        {
                            grabbedNote = note;
                            noteRoll = 0f;
                            // The card must not block the ray that positions it.
                            foreach (Collider collider in note.GetComponentsInChildren<Collider>()) collider.enabled = false;
                            SendHaptic(rightDevice);
                        }
                    }
                }
            }

            if (grabbedNote != null)
            {
                if (grip) FollowAimWithNote();
                else
                {
                    foreach (Collider collider in grabbedNote.GetComponentsInChildren<Collider>()) collider.enabled = true;
                    grabbedNote = null;
                    SendHaptic(rightDevice, 0.2f, 0.04f);
                }
            }

            if (!grip && previousGrip && grabbed != null)
            {
                grabbed.transform.SetParent(grabbedOriginalParent, true);
                Vector3 p = grabbed.transform.position;
                grabbed.transform.position = new Vector3(p.x, 0f, p.z);
                grabbed.transform.rotation = Quaternion.Euler(0f, grabbed.transform.eulerAngles.y, 0f);
                grabbed = null;
            }
            previousGrip = grip;
        }

        private void SetMode(ToolMode newMode)
        {
            mode = newMode;
            furnitureTriggerHeld = false;
            if (preview != null) Destroy(preview);
            preview = null;
            activeStroke = null;
            if (mode == ToolMode.Furniture) RebuildPreview();
        }

        private void RebuildPreview()
        {
            if (preview != null) Destroy(preview);
            preview = Instantiate(furnitureTemplates[furnitureIndex]);
            preview.name = "Placement Preview";
            preview.SetActive(true);
            foreach (Collider collider in preview.GetComponentsInChildren<Collider>()) collider.enabled = false;
            // Translucent hologram in the piece's real colour, like the assistant's previews.
            Shader ghost = Resources.Load<Shader>("NestraGhost");
            foreach (Renderer renderer in preview.GetComponentsInChildren<Renderer>())
            {
                if (ghost == null) { renderer.material = previewMaterial; continue; }
                Color baseColor = renderer.sharedMaterial != null ? renderer.sharedMaterial.color : Color.white;
                var material = new Material(ghost) { name = "Placement Ghost", color = new Color(baseColor.r, baseColor.g, baseColor.b, 0.5f) };
                material.SetColor("_RimColor", new Color(0.3f, 0.85f, 1f, 1f));
                renderer.sharedMaterial = material;
            }
        }

        private bool furnitureTriggerHeld;

        private void PlaceFurniture()
        {
            GameObject placed = Instantiate(furnitureTemplates[furnitureIndex]);
            placed.name = furnitureTemplates[furnitureIndex].name + " " + DateTime.Now.Ticks;
            placed.transform.SetPositionAndRotation(preview.transform.position, preview.transform.rotation);
            FurnitureMarker marker = placed.GetComponent<FurnitureMarker>();
            marker.Id = Guid.NewGuid().ToString("N");
            marker.Kind = furnitureTemplates[furnitureIndex].name.ToLowerInvariant();
            marker.ColorName = "default";
            marker.IsTemplate = false;
            placed.SetActive(true);
            SendHaptic(rightDevice);
        }

        private void AddPaintPoint()
        {
            // Paint on the surface the pointer hits (slightly lifted to avoid z-fighting), or in the
            // air at a comfortable distance when nothing is hit.
            Ray aim = AimRay;
            Vector3 point = Physics.Raycast(aim, out RaycastHit paintHit, RayLength)
                ? paintHit.point + paintHit.normal * 0.012f
                : aim.GetPoint(1.2f);
            if (activeStroke == null)
            {
                GameObject stroke = new("Paint Stroke");
                activeStroke = stroke.AddComponent<LineRenderer>();
                activeStroke.material = MakeUnlitMaterial(new Color(1f, 0.28f, 0.18f), "Paint");
                strokes.Add(activeStroke);
                activeStroke.numCapVertices = 6;
                activeStroke.numCornerVertices = 4;
                activeStroke.startWidth = 0.025f;
                activeStroke.endWidth = 0.025f;
                activeStroke.useWorldSpace = true;
                activeStroke.positionCount = 1;
                activeStroke.SetPosition(0, point);
                lastStrokePoint = point;
                SendHaptic(rightDevice, 0.15f, 0.08f);
                return;
            }

            if (Vector3.Distance(point, lastStrokePoint) < 0.015f) return;
            activeStroke.positionCount++;
            activeStroke.SetPosition(activeStroke.positionCount - 1, point);
            lastStrokePoint = point;
        }

        private LineRenderer CreateSentinelStroke()
        {
            GameObject sentinel = new("Input Debounce");
            sentinel.hideFlags = HideFlags.HideInHierarchy;
            // It only marks "trigger already handled". A LineRenderer has two default points and no
            // material, which is drawn as a large pink quad, so it must stay empty and disabled.
            var line = sentinel.AddComponent<LineRenderer>();
            line.positionCount = 0;
            line.enabled = false;
            return line;
        }

        private const float NoteEm = 0.032f;
        private NoteMarker lastNote;

        private readonly List<LineRenderer> strokes = new();
        private bool eraserActive;
        private float nextErase;

        /// <summary>Removes every paint stroke that passes close to the pointing ray.</summary>
        private void EraseStrokesNearAim()
        {
            Ray ray = AimRay;
            bool erased = false;
            for (int i = strokes.Count - 1; i >= 0; i--)
            {
                LineRenderer stroke = strokes[i];
                if (stroke == null) { strokes.RemoveAt(i); continue; }
                if (stroke == activeStroke) continue;

                var points = new Vector3[stroke.positionCount];
                stroke.GetPositions(points);
                foreach (Vector3 point in points)
                {
                    float along = Vector3.Dot(point - ray.origin, ray.direction);
                    if (along < 0f) continue;
                    float distance = Vector3.Distance(point, ray.origin + ray.direction * along);
                    if (distance < EraserRadius(along))
                    {
                        Destroy(stroke.gameObject);
                        strokes.RemoveAt(i);
                        erased = true;
                        break;
                    }
                }
            }
            if (erased) SendHaptic(rightDevice, 0.5f, 0.06f);
        }

        // A cone around the ray: forgiving up close and far away.
        private static float EraserRadius(float distance) => 0.06f + 0.015f * distance;

        private void PlaceNote()
        {
            Ray ray = AimRay;
            if (!Physics.Raycast(ray, out RaycastHit hit, RayLength)) return;
            lastNote = CreateNote(hit.point, hit.normal, noteTemplates[noteIndex]);
            SendHaptic(rightDevice);
        }

        private NoteMarker CreateNote(Vector3 point, Vector3 normal, string text)
        {
            var note = new GameObject("Spatial Note " + (++noteCounter));
            note.transform.position = point + normal * 0.02f;
            // +Z points into the wall, so text placed on the -Z side is read from the front, not mirrored.
            note.transform.rotation = Quaternion.LookRotation(-normal, Vector3.up);

            var card = GameObject.CreatePrimitive(PrimitiveType.Cube);
            card.name = "Note Card";
            card.transform.SetParent(note.transform, false);
            card.GetComponent<Renderer>().material = MakeMaterial(new Color(1f, 0.85f, 0.35f), "Note Material");

            TextMesh label = CreateText("Note Text", note.transform, Vector3.zero, 0.01f, new Color(0.14f, 0.1f, 0.04f),
                TextAnchor.MiddleCenter, TextAlignment.Center);
            var marker = note.AddComponent<NoteMarker>();
            marker.Card = card.transform;
            marker.Label = label;
            SetNoteText(marker, text);
            return marker;
        }

        /// <summary>Sets a note's text, wrapping it and resizing the card so it always fits.</summary>
        private static void SetNoteText(NoteMarker note, string text)
        {
            text = string.IsNullOrWhiteSpace(text) ? "Note" : text.Trim();
            note.Text = text;

            const int maxChars = 20;
            const int maxLines = 6;
            var lines = new List<string>();
            var current = new System.Text.StringBuilder();
            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string piece = word;
                while (piece.Length > maxChars)
                {
                    if (current.Length > 0) { lines.Add(current.ToString()); current.Clear(); }
                    lines.Add(piece.Substring(0, maxChars));
                    piece = piece.Substring(maxChars);
                }
                if (current.Length + piece.Length + (current.Length > 0 ? 1 : 0) > maxChars)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                }
                if (current.Length > 0) current.Append(' ');
                current.Append(piece);
            }
            if (current.Length > 0) lines.Add(current.ToString());
            if (lines.Count > maxLines)
            {
                lines = lines.GetRange(0, maxLines);
                lines[maxLines - 1] = lines[maxLines - 1].TrimEnd().TrimEnd('.') + "...";
            }

            int longest = 0;
            foreach (string line in lines) longest = Mathf.Max(longest, line.Length);
            float width = Mathf.Clamp(longest * NoteEm * 0.55f + 0.08f, 0.24f, 0.5f);
            float height = lines.Count * NoteEm * 1.25f + 0.07f;
            note.Card.localScale = new Vector3(width, height, 0.02f);
            note.Label.text = string.Join("\n", lines);
            note.Label.fontSize = 48;
            note.Label.characterSize = NoteEm / (48f * 0.1f);
            note.Label.transform.localPosition = new Vector3(0f, 0f, -0.016f);
        }

        private NoteMarker AimedNote()
        {
            return Physics.Raycast(AimRay, out RaycastHit hit, RayLength) ? hit.collider.GetComponentInParent<NoteMarker>() : null;
        }

        /// <summary>Voice edit: "write call the electrician" sets the aimed note, or creates one with the Note tool.</summary>
        /// <summary>
        /// Developer steps used to script demos from the launch hook:
        /// face (turn toward the room centre), stand=x,z (move there), mode=furniture|paint|note,
        /// note=text (pin a note where you look), paint (draw a sample stroke), clearpaint.
        /// </summary>
        private void HandleDevCommand(string command)
        {
            int eq = command.IndexOf('=');
            string key = (eq < 0 ? command : command.Substring(0, eq)).Trim().ToLowerInvariant();
            string value = eq < 0 ? string.Empty : command.Substring(eq + 1).Trim();
            // In demo mode the demo camera stands for the user's eyes.
            Transform head = (NestraView.Main != null ? NestraView.Main : playerCamera).transform;
            switch (key)
            {
                case "face":
                {
                    Vector3 toCentre = new Vector3(0f, 0f, 1.5f) - new Vector3(head.position.x, 0f, head.position.z);
                    Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                    float delta = Vector3.SignedAngle(forward, toCentre, Vector3.up);
                    rig.RotateAround(head.position, Vector3.up, delta);
                    break;
                }
                case "stand":
                {
                    string[] xz = value.Split(',');
                    if (xz.Length == 2 &&
                        float.TryParse(xz[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(xz[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                        rig.position += new Vector3(x - head.position.x, 0f, z - head.position.z);
                    break;
                }
                case "demo":
                    SetDemoMode(value != "0");
                    break;
                case "cam":
                {
                    string[] v = value.Split(',');
                    float F(int i, float fallback) => i < v.Length && float.TryParse(v[i], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float r) ? r : fallback;
                    if (demoCapture != null)
                        demoCapture.SetPose(new Vector3(F(0, 0f), F(1, 1.55f), F(2, -3.2f)), F(3, 0f), F(4, 8f), F(5, 62f));
                    break;
                }
                case "shot":
                    if (demoCapture != null) demoCapture.Shot(value);
                    break;
                case "rec":
                {
                    string[] v = value.Split(',');
                    if (demoCapture != null && v.Length >= 3 &&
                        float.TryParse(v[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float seconds) &&
                        float.TryParse(v[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fps))
                        demoCapture.Record(v[0], seconds, fps);
                    break;
                }
                case "help":
                    if (int.TryParse(value, out int page) && nestraHud != null) nestraHud.SetHelpPage(page);
                    break;
                case "mode":
                    SetMode(value.ToLowerInvariant() switch { "paint" => ToolMode.Paint, "note" => ToolMode.Note, _ => ToolMode.Furniture });
                    break;
                case "note":
                    if (Physics.Raycast(head.position, head.forward, out RaycastHit hit, RayLength))
                        lastNote = CreateNote(hit.point, hit.normal, value);
                    break;
                case "paint":
                    DrawSampleStroke();
                    break;
                case "clearpaint":
                    foreach (LineRenderer stroke in strokes) if (stroke != null) Destroy(stroke.gameObject);
                    strokes.Clear();
                    break;
            }
        }

        private NestraDemoCapture demoCapture;
        private bool demoMode;

        /// <summary>Demo mode: a fixed virtual camera stands in for the headset for the HUD, gaze and captures.</summary>
        private void SetDemoMode(bool on)
        {
            demoMode = on;
            if (on && demoCapture == null) demoCapture = NestraDemoCapture.Create();
            Camera view = on && demoCapture != null ? demoCapture.Cam : playerCamera;
            NestraView.Main = view;
            if (nestraHud != null)
            {
                nestraHud.SetHeadCamera(view);
                nestraHud.SetScale(on ? 1.4f : 1f);
            }
        }

        private void DrawSampleStroke()
        {
            Transform head = (NestraView.Main != null ? NestraView.Main : playerCamera).transform;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            // Stay in front of whatever wall is ahead.
            float reach = Physics.Raycast(head.position, forward, out RaycastHit wall, 6f) ? Mathf.Min(1.6f, wall.distance - 0.15f) : 1.6f;
            var go = new GameObject("Paint Stroke");
            LineRenderer line = go.AddComponent<LineRenderer>();
            line.material = MakeUnlitMaterial(new Color(1f, 0.28f, 0.18f), "Paint");
            line.startWidth = line.endWidth = 0.025f;
            line.numCapVertices = 6;
            line.numCornerVertices = 4;
            line.useWorldSpace = true;
            const int steps = 40;
            line.positionCount = steps;
            for (int i = 0; i < steps; i++)
            {
                float t = i / (steps - 1f);
                Vector3 p = head.position + forward * reach + right * Mathf.Lerp(-0.5f, 0.5f, t);
                p.y = head.position.y - 0.1f + Mathf.Sin(t * Mathf.PI * 2f) * 0.12f;
                line.SetPosition(i, p);
            }
            strokes.Add(line);
        }

        private bool HandleNoteText(string text)
        {
            NoteMarker target = AimedNote();
            if (target != null)
            {
                SetNoteText(target, text);
                lastNote = target;
                return true;
            }
            if (mode == ToolMode.Note && Physics.Raycast(AimRay, out RaycastHit hit, RayLength))
            {
                lastNote = CreateNote(hit.point, hit.normal, text);
                return true;
            }
            if (lastNote != null)
            {
                SetNoteText(lastNote, text);
                return true;
            }
            return false;
        }

        private void DeleteAimedObject()
        {
            Ray ray = AimRay;
            if (!Physics.Raycast(ray, out RaycastHit hit, RayLength)) return;
            FurnitureMarker marker = hit.collider.GetComponentInParent<FurnitureMarker>();
            if (marker != null)
            {
                Destroy(marker.gameObject);
                SendHaptic(rightDevice, 0.65f, 0.12f);
                return;
            }
            NoteMarker note = hit.collider.GetComponentInParent<NoteMarker>();
            if (note != null)
            {
                Destroy(note.gameObject);
                SendHaptic(rightDevice, 0.65f, 0.12f);
            }
        }

        private void UpdateHud()
        {
            if (nestraHud == null) return;
            string selection = mode switch
            {
                ToolMode.Furniture => furnitureTemplates[furnitureIndex].name,
                ToolMode.Paint => "Red brush  (B: eraser)",
                ToolMode.Note => noteTemplates[noteIndex],
                _ => string.Empty
            };
            nestraHud.SetToolLine($"{mode}  -  {selection}", "Centre pointer: " + (showGaze ? "on" : "off"));
        }

        private static bool ReadButton(InputDevice device, InputFeatureUsage<bool> usage)
        {
            return device.isValid && device.TryGetFeatureValue(usage, out bool value) && value;
        }

        private static float ReadFloat(InputDevice device, InputFeatureUsage<float> usage)
        {
            return device.isValid && device.TryGetFeatureValue(usage, out float value) ? value : 0f;
        }

        private static void SendHaptic(InputDevice device, float amplitude = 0.35f, float duration = 0.06f)
        {
            if (device.isValid) device.SendHapticImpulse(0u, amplitude, duration);
        }

        private static GameObject CreateCube(string objectName, Vector3 position, Vector3 scale, Material material, Transform parent = null)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = objectName;
            cube.transform.position = position;
            cube.transform.localScale = scale;
            if (parent != null) cube.transform.SetParent(parent, true);
            cube.GetComponent<Renderer>().material = material;
            return cube;
        }

        private static TextMesh CreateText(string objectName, Transform parent, Vector3 localPosition, float characterSize,
            Color color, TextAnchor anchor, TextAlignment alignment)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            var text = go.AddComponent<TextMesh>();
            text.characterSize = characterSize;
            text.fontSize = 48;
            text.color = color;
            text.anchor = anchor;
            text.alignment = alignment;
            return text;
        }
    }

    public sealed class NoteMarker : MonoBehaviour
    {
        public string Text;
        public Transform Card;
        public TextMesh Label;
    }

    public sealed class FurnitureMarker : MonoBehaviour
    {
        public string Id;
        public string Kind;
        public string ColorName;
        public bool IsTemplate;
    }
}
