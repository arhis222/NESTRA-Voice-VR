using System.Collections;
using System.IO;
using UnityEngine;

namespace MemoryRoom
{
    /// <summary>
    /// Demo camera for documentation: a fixed, level virtual viewpoint that renders the room (and the
    /// HUD attached to it) into PNG frames, independent of where the headset is pointing. Driven by the
    /// developer steps of the launch hook (@demo, @cam, @shot, @rec).
    /// </summary>
    internal sealed class NestraDemoCapture : MonoBehaviour
    {
        private const int Width = 1280;
        private const int Height = 720;

        public Camera Cam { get; private set; }
        private RenderTexture target;
        private Texture2D readback;

        public static string OutputFolder => Path.Combine(Application.persistentDataPath, "shots");

        public static NestraDemoCapture Create()
        {
            var host = new GameObject("NESTRA Demo Camera");
            var capture = host.AddComponent<NestraDemoCapture>();
            capture.Cam = host.AddComponent<Camera>();
            capture.Cam.clearFlags = CameraClearFlags.SolidColor;
            capture.Cam.backgroundColor = new Color(0.05f, 0.06f, 0.08f);
            capture.Cam.nearClipPlane = 0.05f;
            capture.Cam.stereoTargetEye = StereoTargetEyeMask.None;
            capture.Cam.enabled = false;   // rendered manually, only when a frame is captured
            capture.target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            capture.Cam.targetTexture = capture.target;
            capture.readback = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            capture.SetPose(new Vector3(0f, 1.55f, -3.2f), 0f, 8f, 62f);
            Directory.CreateDirectory(OutputFolder);
            return capture;
        }

        public void SetPose(Vector3 position, float yaw, float pitch, float fov)
        {
            Cam.transform.position = position;
            Cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            Cam.fieldOfView = fov;
        }

        /// <summary>Renders one frame to a PNG path.</summary>
        private void Save(string path)
        {
            Cam.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            readback.Apply(false);
            RenderTexture.active = previous;
            File.WriteAllBytes(path, readback.EncodeToPNG());
        }

        public void Shot(string name) => StartCoroutine(ShotRoutine(name));

        private IEnumerator ShotRoutine(string name)
        {
            yield return new WaitForEndOfFrame();
            Save(Path.Combine(OutputFolder, name + ".png"));
            Debug.Log("NESTRA shot saved: " + name);
        }

        public void Record(string name, float seconds, float fps) => StartCoroutine(RecordRoutine(name, seconds, fps));

        private IEnumerator RecordRoutine(string name, float seconds, float fps)
        {
            string folder = Path.Combine(OutputFolder, name);
            Directory.CreateDirectory(folder);
            int frames = Mathf.Max(1, Mathf.RoundToInt(seconds * fps));
            float interval = 1f / Mathf.Max(1f, fps);
            for (int i = 0; i < frames; i++)
            {
                float next = Time.realtimeSinceStartup + interval;
                yield return new WaitForEndOfFrame();
                Save(Path.Combine(folder, $"frame_{i:D4}.png"));
                while (Time.realtimeSinceStartup < next) yield return null;
            }
            Debug.Log($"NESTRA recording saved: {name} ({frames} frames)");
        }

        private void OnDestroy()
        {
            if (target != null) target.Release();
        }
    }
}
