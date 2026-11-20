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
        private bool gazePointer = true;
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
        }

        private void Update()
        {
            RefreshDevices();
            UpdateTrackedPoses();
            UpdateLocomotion();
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
            dot.GetComponent<Renderer>().material = accentMaterial;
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

        private Ray AimRay => gazePointer
            ? new Ray(playerCamera.transform.position, playerCamera.transform.forward)
            : new Ray(rightController.position, rightController.forward);

        private Transform GrabAnchor => gazePointer ? playerCamera.transform : rightController;

        private void UpdateHudToggles()
        {
            bool stickRight = ReadButton(rightDevice, CommonUsages.primary2DAxisClick) || Input.GetKey(KeyCode.P);
            bool stickLeft = ReadButton(leftDevice, CommonUsages.menuButton) ||
                             ReadButton(leftDevice, CommonUsages.primary2DAxisClick) || Input.GetKey(KeyCode.H);

            if (stickRight && !previousStickRight) gazePointer = !gazePointer;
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

            LogTrackingState(head, left, right);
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
                    noteIndex = (noteIndex + 1) % noteTemplates.Count;
                }
            }

            if (secondary && !previousSecondary)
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
            // The gaze ray starts at the eyes; draw it from just below the view centre so the beam is visible.
            Vector3 visualStart = gazePointer
                ? ray.origin + ray.direction * 0.3f - playerCamera.transform.up * 0.12f
                : ray.origin;
            rightRay.SetPosition(0, visualStart);
            rightRay.SetPosition(1, end);
            if (rayReticle != null)
            {
                rayReticle.gameObject.SetActive(didHit);
                if (didHit)
                {
                    rayReticle.position = end;
                    rayReticle.localScale = Vector3.one * Mathf.Clamp(hit.distance * 0.012f, 0.02f, 0.08f);
                }
            }

            if (preview != null && mode == ToolMode.Furniture)
            {
                if (Physics.Raycast(ray, out hit, RayLength) && Vector3.Dot(hit.normal, Vector3.up) > 0.65f)
                {
                    preview.SetActive(true);
                    preview.transform.position = hit.point;
                    preview.transform.rotation = Quaternion.Euler(0f, previewYaw, 0f);
                }
                else
                {
                    preview.SetActive(false);
                }

                Vector2 rotate = Vector2.zero;
                rightDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out rotate);
                float keyboardRotation = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
                previewYaw += (rotate.x + keyboardRotation) * 90f * Time.deltaTime;
            }
        }

        private void UpdateToolAction()
        {
            bool trigger = ReadFloat(rightDevice, CommonUsages.trigger) > 0.65f || Input.GetMouseButton(0);

            switch (mode)
            {
                case ToolMode.Furniture:
                    if (trigger && activeStroke == null && preview != null && preview.activeSelf)
                    {
                        PlaceFurniture();
                        activeStroke = CreateSentinelStroke();
                    }
                    if (!trigger && activeStroke != null)
                    {
                        Destroy(activeStroke.gameObject);
                        activeStroke = null;
                    }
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
                }
            }
            else if (!grip && previousGrip && grabbed != null)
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
            foreach (Renderer renderer in preview.GetComponentsInChildren<Renderer>()) renderer.material = previewMaterial;
        }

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
            return sentinel.AddComponent<LineRenderer>();
        }

        private void PlaceNote()
        {
            Ray ray = AimRay;
            if (!Physics.Raycast(ray, out RaycastHit hit, RayLength)) return;

            var note = new GameObject("Spatial Note " + (++noteCounter));
            note.transform.position = hit.point + hit.normal * 0.025f;
            note.transform.rotation = Quaternion.LookRotation(-hit.normal, Vector3.up);
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = "Note Card";
            marker.transform.SetParent(note.transform, false);
            marker.transform.localScale = new Vector3(0.42f, 0.28f, 0.025f);
            marker.GetComponent<Renderer>().material = MakeMaterial(new Color(1f, 0.82f, 0.2f), "Note Material");
            CreateText("Note Text", note.transform, new Vector3(0f, 0f, -0.02f), 0.035f, Color.black,
                TextAnchor.MiddleCenter, TextAlignment.Center).text = noteTemplates[noteIndex];
            note.transform.Rotate(0f, 180f, 0f, Space.Self);
            SendHaptic(rightDevice);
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
            if (hit.collider.transform.parent != null && hit.collider.transform.parent.name.StartsWith("Spatial Note"))
            {
                Destroy(hit.collider.transform.parent.gameObject);
                SendHaptic(rightDevice, 0.65f, 0.12f);
            }
        }

        private void UpdateHud()
        {
            if (nestraHud == null) return;
            string selection = mode switch
            {
                ToolMode.Furniture => furnitureTemplates[furnitureIndex].name,
                ToolMode.Paint => "Red 3D brush",
                ToolMode.Note => noteTemplates[noteIndex],
                _ => string.Empty
            };
            nestraHud.SetToolLine($"{mode}  -  {selection}", "Pointer: " + (gazePointer ? "Head" : "Hand"));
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

    public sealed class FurnitureMarker : MonoBehaviour
    {
        public string Id;
        public string Kind;
        public string ColorName;
        public bool IsTemplate;
    }
}
