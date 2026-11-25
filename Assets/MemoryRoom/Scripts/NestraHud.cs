using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace MemoryRoom
{
    /// <summary>
    /// Head-attached interface: a compact status chip (upper right), a conversation card that shows
    /// the complete assistant reply, and a toggleable controls panel. Panels are dark rounded
    /// glass cards that always render on top of the room; the anchor trails the head smoothly.
    /// </summary>
    internal sealed class NestraHud : MonoBehaviour
    {
        private const int FontPx = 64;
        private const float DefaultScale = 0.1f;
        private const float PanelDistance = 1.5f;
        private const float CardIdleSeconds = 9f;
        private const float HelpAutoHideSeconds = 14f;

        private static readonly Color Ink = new(0.96f, 0.97f, 0.99f);
        private static readonly Color Muted = new(0.62f, 0.68f, 0.76f);
        private static readonly Color Glass = new(0.055f, 0.07f, 0.1f, 0.9f);

        private Font font;
        private float unitsPerPixel = DefaultScale;
        private bool calibrated;
        private Transform anchor;
        private Camera headCamera;
        private NestraVoiceAssistant assistant;
        private Texture2D roundedTexture;

        private Panel chip;
        private Panel card;
        private Panel help;
        private int helpPage;   // 0 closed, 1 controls, 2 voice commands
        private bool helpVisible => helpPage > 0;
        private string toolLine = string.Empty;
        private string pointerLine = string.Empty;

        private string lastReply = string.Empty;
        private string lastTranscript = string.Empty;
        private float lastChange = -100f;
        private float helpAutoHideAt;

        /// <summary>Enlarges the whole HUD (used for screenshots taken with a narrower field of view).</summary>
        public void SetScale(float scale) => uiScale = Mathf.Max(0.5f, scale);

        // Panels grow in place (their distance stays the same), so they look larger on screen.
        private float uiScale = 1f;

        /// <summary>Attaches the HUD to another camera (used by the demo camera).</summary>
        public void SetHeadCamera(Camera camera) => headCamera = camera;

        public static NestraHud Create(Camera camera, NestraVoiceAssistant assistant)
        {
            var host = new GameObject("NESTRA HUD");
            NestraHud hud = host.AddComponent<NestraHud>();
            hud.headCamera = camera;
            hud.assistant = assistant;
            return hud;
        }

        public void SetToolLine(string tool, string pointer)
        {
            toolLine = tool;
            pointerLine = pointer;
        }

        /// <summary>Shows a manual page directly (0 closed, 1 controls, 2 voice commands). Used by demo scripts.</summary>
        public void SetHelpPage(int page)
        {
            helpPage = Mathf.Clamp(page, 0, 2);
            helpAutoHideAt = 0f;
        }

        public bool ToggleHelp()
        {
            helpPage = (helpPage + 1) % 3;   // controls -> voice commands -> closed
            helpAutoHideAt = 0f;              // A manual toggle cancels the first-launch auto-hide.
            return helpVisible;
        }

        private void Awake()
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            roundedTexture = MakeRoundedTexture();
            // First launch: show the controls once so new users see them without hunting for a button.
            try
            {
                helpPage = PlayerPrefs.GetInt("NestraHelpSeen", 0) == 0 ? 1 : 0;
                if (helpVisible) helpAutoHideAt = Time.unscaledTime + HelpAutoHideSeconds;
                PlayerPrefs.SetInt("NestraHelpSeen", 1);
                PlayerPrefs.Save();
            }
            catch (System.Exception)
            {
                helpPage = 1;
            }
            anchor = new GameObject("HUD Anchor").transform;
            anchor.SetParent(transform, false);
            chip = new Panel(this, "Status Chip", new Vector2(1f, 1f));
            card = new Panel(this, "Conversation Card", new Vector2(0.5f, 1f));
            help = new Panel(this, "Controls Panel", new Vector2(0.5f, 0.5f));
            StartCoroutine(Calibrate());
        }

        /// <summary>Measures how many world units one font pixel occupies in a TextMesh.</summary>
        private IEnumerator Calibrate()
        {
            const float probeSize = 0.01f;
            const string probe = "MMMMMMMMMM";
            var probeObject = new GameObject("HUD Probe");
            probeObject.transform.SetParent(transform, false);
            var mesh = probeObject.AddComponent<TextMesh>();
            mesh.font = font;
            mesh.fontSize = FontPx;
            mesh.characterSize = probeSize;
            mesh.text = probe;
            probeObject.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();

            float width = probeObject.GetComponent<MeshRenderer>().bounds.size.x;
            float advance = MeasureAdvance(probe);
            float measured = advance > 0f ? width / (advance * probeSize) : 0f;
            if (measured > 0.02f && measured < 0.5f) unitsPerPixel = measured;
            Debug.Log($"NESTRA HUD text scale {unitsPerPixel:F4} (probe width {width:F4}, advance {advance:F1})");
            Destroy(probeObject);
            calibrated = true;
        }

        private void LateUpdate()
        {
            if (headCamera == null || anchor == null) return;
            Transform head = headCamera.transform;
            anchor.position = head.position;
            anchor.rotation = Quaternion.Slerp(anchor.rotation, head.rotation, 1f - Mathf.Exp(-7f * Time.deltaTime));

            if (!calibrated || assistant == null)
            {
                chip.SetVisible(false);
                card.SetVisible(false);
                help.SetVisible(false);
                return;
            }

            if (helpVisible && helpAutoHideAt > 0f && Time.unscaledTime > helpAutoHideAt) helpPage = 0;

            UpdateChip();
            UpdateCard();
            UpdateHelp();

            chip.Tick(Time.unscaledDeltaTime);
            card.Tick(Time.unscaledDeltaTime);
            help.Tick(Time.unscaledDeltaTime);
        }

        // ----- Panels -----

        private void UpdateChip()
        {
            if (helpVisible)
            {
                chip.SetVisible(false);
                return;
            }
            Color accent = StateColor(assistant.HudMode);
            var blocks = new List<Block>
            {
                new("● " + assistant.HudMode, 0.034f, accent),
                new(toolLine, 0.026f, Ink),
                new(pointerLine + (helpVisible ? string.Empty : "   |   Menu: help"), 0.021f, Muted)
            };
            chip.Layout(blocks, accent, 0.5f, 0.78f, 0.018f);
            chip.Place(anchor, new Vector3(0.62f, 0.36f, PanelDistance));
        }

        private void UpdateCard()
        {
            string reply = assistant.HudMessage ?? string.Empty;
            string transcript = assistant.HudTranscript ?? string.Empty;
            if (reply != lastReply || transcript != lastTranscript)
            {
                lastReply = reply;
                lastTranscript = transcript;
                lastChange = Time.unscaledTime;
            }

            bool active = assistant.HudMode != "READY";
            bool visible = !helpVisible && (active || Time.unscaledTime - lastChange < CardIdleSeconds) &&
                           (reply.Length > 0 || transcript.Length > 0 || active);
            if (!visible)
            {
                card.SetVisible(false);
                return;
            }

            Color accent = StateColor(assistant.HudMode);
            var blocks = new List<Block> { new("NESTRA  -  " + assistant.HudMode, 0.022f, accent) };
            if (transcript.Length > 0) blocks.Add(new("You: “" + transcript + "”", 0.027f, Muted));
            if (reply.Length > 0) blocks.Add(new(reply, 0.033f, Ink));
            blocks.Add(new(HintFor(assistant.HudMode), 0.023f, accent));

            // Compact and low in the view so it never covers what the user is working on.
            card.Layout(blocks, accent, 0.5f, 0.8f, 0.02f);
            card.Place(anchor, new Vector3(0f, -0.3f + (uiScale - 1f) * 0.3f, PanelDistance));
        }

        private void UpdateHelp()
        {
            if (!helpVisible)
            {
                help.SetVisible(false);
                return;
            }
            Color accent = StateColor("READY");
            List<Block> blocks;
            if (helpPage == 1)
            {
                blocks = new List<Block>
                {
                    new("CONTROLS  (1/2)", 0.024f, accent),
                    new("Y   speak to NESTRA", 0.028f, Ink),
                    new("Left trigger   apply the preview", 0.028f, Ink),
                    new("Left grip   cancel", 0.028f, Ink),
                    new("Right trigger   use the tool (furniture: hold and aim to rotate)", 0.028f, Ink),
                    new("Right grip   grab furniture or a note", 0.028f, Ink),
                    new("B   delete aimed object  (Paint: eraser)", 0.028f, Ink),
                    new("A   change tool        X   change item", 0.028f, Ink),
                    new("Left stick   move        Right stick   turn the view", 0.028f, Ink),
                    new("Holding an object: right stick rotates it", 0.028f, Ink),
                    new("Right grip + right stick   rotate the placement preview", 0.028f, Ink),
                    new("Left trigger + right stick   rotate aimed object", 0.028f, Ink),
                    new("Right stick click   undo the last change", 0.028f, Ink),
                    new("Left stick click   show / hide centre pointer", 0.028f, Ink),
                    new("TOOLS", 0.022f, accent),
                    new("Furniture places items where your hand points", 0.026f, Muted),
                    new("Paint draws where your hand points; hold B to erase", 0.026f, Muted),
                    new("Note pins a label; aim at one and press X to change it", 0.026f, Muted),
                    new("Menu button: next page, then close", 0.024f, Muted)
                };
            }
            else
            {
                blocks = new List<Block>
                {
                    new("VOICE COMMANDS  (2/2)", 0.024f, accent),
                    new("Press Y and speak naturally, in your language:", 0.026f, Muted),
                    new("\u2022 Make all the chairs blue", 0.028f, Ink),
                    new("\u2022 Make the left chair red", 0.028f, Ink),
                    new("\u2022 Add two lamps next to the sofa", 0.028f, Ink),
                    new("\u2022 Move the closest table closer to the sofa", 0.028f, Ink),
                    new("\u2022 Replace the chair with a bigger sofa", 0.028f, Ink),
                    new("\u2022 Turn the sofa to face the table", 0.028f, Ink),
                    new("\u2022 Make the room warmer  /  Dim the lights", 0.028f, Ink),
                    new("\u2022 Remove the lamp near the window", 0.028f, Ink),
                    new("Also: confirm, cancel, undo", 0.026f, Muted),
                    new("Menu button: close", 0.024f, Muted)
                };
            }
            help.Layout(blocks, accent, 0.85f, 1.05f, 0.02f);
            help.Place(anchor, new Vector3(0f, 0f, PanelDistance));
        }

        private static string HintFor(string mode) => mode switch
        {
            "LISTENING" => "Press Y again to stop",
            "THINKING" => "Working on it...",
            "PREVIEW" => "Left trigger  apply      Left grip  cancel",
            "QUESTION" => "Answer by voice (Y)      Left grip  cancel",
            _ => "Y  speak"
        };

        private static Color StateColor(string mode) => mode switch
        {
            "LISTENING" => new Color(1f, 0.42f, 0.42f),
            "THINKING" => new Color(1f, 0.78f, 0.34f),
            "PREVIEW" => new Color(0.37f, 0.9f, 0.66f),
            "QUESTION" => new Color(0.5f, 0.72f, 1f),
            _ => new Color(0.6f, 0.74f, 0.9f)
        };

        // ----- Text measuring -----

        private float MeasureAdvance(string text)
        {
            font.RequestCharactersInTexture(text, FontPx, FontStyle.Normal);
            float total = 0f;
            foreach (char c in text)
                if (font.GetCharacterInfo(c, out CharacterInfo info, FontPx, FontStyle.Normal)) total += info.advance;
            return total;
        }

        private float MeasureWidth(string text, float em) => MeasureAdvance(text) * unitsPerPixel * (em / (FontPx * unitsPerPixel));

        private List<string> Wrap(string text, float em, float maxWidth)
        {
            var lines = new List<string>();
            foreach (string paragraph in text.Split('\n'))
            {
                var line = new StringBuilder();
                foreach (string word in paragraph.Split(' '))
                {
                    string candidate = line.Length == 0 ? word : line + " " + word;
                    if (MeasureWidth(candidate, em) <= maxWidth || line.Length == 0)
                    {
                        line.Clear();
                        line.Append(candidate);
                        while (MeasureWidth(line.ToString(), em) > maxWidth && line.Length > 4)
                        {
                            // A single very long token: split it.
                            int cut = line.Length - 1;
                            while (cut > 1 && MeasureWidth(line.ToString(0, cut), em) > maxWidth) cut--;
                            lines.Add(line.ToString(0, cut));
                            string rest = line.ToString(cut, line.Length - cut);
                            line.Clear();
                            line.Append(rest);
                        }
                    }
                    else
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                        line.Append(word);
                    }
                }
                lines.Add(line.ToString());
            }
            return lines;
        }

        private struct Block
        {
            public string Text;
            public float Em;
            public Color Color;
            public Block(string text, float em, Color color)
            {
                Text = text;
                Em = em;
                Color = color;
            }
        }

        // ----- Panel implementation -----

        private sealed class Panel
        {
            private const float Padding = 0.024f;
            private const float BarWidth = 0.007f;
            private const float Corner = 0.024f;
            private const float LineFactor = 1.2f;
            private const float RightGutter = 0.03f;

            private readonly NestraHud owner;
            private readonly Vector2 pivot;
            private readonly Transform root;
            private readonly MeshFilter backdropFilter;
            private readonly Mesh backdropMesh = new();
            private readonly Material backdropMaterial;
            private readonly Material barMaterial;
            private readonly Transform bar;
            private readonly List<TextMesh> texts = new();
            private readonly List<Color> textBase = new();
            private Vector2 lastSize = Vector2.zero;
            private Color accentColor = Color.white;
            private float alpha;
            private bool wantVisible;

            public Panel(NestraHud owner, string name, Vector2 pivot)
            {
                this.owner = owner;
                this.pivot = pivot;
                root = new GameObject(name).transform;
                root.SetParent(owner.anchor, false);

                Shader shader = Resources.Load<Shader>("NestraOverlay") ?? Shader.Find("Sprites/Default");
                var backdrop = new GameObject("Backdrop");
                backdrop.transform.SetParent(root, false);
                backdropFilter = backdrop.AddComponent<MeshFilter>();
                backdropFilter.sharedMesh = backdropMesh;
                var renderer = backdrop.AddComponent<MeshRenderer>();
                backdropMaterial = new Material(shader) { mainTexture = owner.roundedTexture, color = Glass, renderQueue = 4000 };
                renderer.sharedMaterial = backdropMaterial;

                var barObject = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Object.Destroy(barObject.GetComponent<Collider>());
                bar = barObject.transform;
                bar.SetParent(root, false);
                barMaterial = new Material(shader) { mainTexture = Texture2D.whiteTexture, renderQueue = 4001 };
                barObject.GetComponent<MeshRenderer>().sharedMaterial = barMaterial;
                root.gameObject.SetActive(false);
            }

            public void SetVisible(bool visible) => wantVisible = visible;

            /// <summary>Fades the panel in and out and applies the current alpha to every part.</summary>
            public void Tick(float deltaTime)
            {
                alpha = Mathf.MoveTowards(alpha, wantVisible ? 1f : 0f, deltaTime * 5f);
                bool active = alpha > 0.002f;
                if (root.gameObject.activeSelf != active) root.gameObject.SetActive(active);
                if (!active) return;

                backdropMaterial.color = new Color(Glass.r, Glass.g, Glass.b, Glass.a * alpha);
                barMaterial.color = new Color(accentColor.r, accentColor.g, accentColor.b, alpha);
                for (int i = 0; i < texts.Count && i < textBase.Count; i++)
                {
                    Color c = textBase[i];
                    texts[i].color = new Color(c.r, c.g, c.b, c.a * alpha);
                }
            }

            public void Place(Transform anchor, Vector3 anchorLocalPosition)
            {
                root.localPosition = anchorLocalPosition;
                root.localRotation = Quaternion.identity;
                root.localScale = Vector3.one * owner.uiScale;
            }

            public void Layout(List<Block> blocks, Color accent, float minWidth, float maxWidth, float gap)
            {
                float contentMax = maxWidth - Padding * 2f - BarWidth - 0.012f - RightGutter;
                var wrapped = new List<List<string>>();
                float widest = 0f;
                float height = Padding * 2f;
                foreach (Block block in blocks)
                {
                    List<string> lines = string.IsNullOrEmpty(block.Text) ? new List<string>() : owner.Wrap(block.Text, block.Em, contentMax);
                    wrapped.Add(lines);
                    foreach (string line in lines) widest = Mathf.Max(widest, owner.MeasureWidth(line, block.Em));
                    if (lines.Count > 0) height += lines.Count * block.Em * LineFactor + gap;
                }
                height -= gap;

                float width = Mathf.Clamp(widest + Padding * 2f + BarWidth + 0.012f + RightGutter, minWidth, maxWidth);
                BuildBackdrop(width, height);
                accentColor = accent;

                float left = -pivot.x * width;
                float bottom = -pivot.y * height;
                bar.localPosition = new Vector3(left + Padding * 0.55f + BarWidth * 0.5f, bottom + height * 0.5f, -0.001f);
                bar.localScale = new Vector3(BarWidth, height - Padding * 1.4f, 1f);

                float cursor = bottom + height - Padding;
                int used = 0;
                for (int i = 0; i < blocks.Count; i++)
                {
                    if (wrapped[i].Count == 0) continue;
                    TextMesh text = TextAt(used++);
                    Block block = blocks[i];
                    text.gameObject.SetActive(true);
                    text.text = string.Join("\n", wrapped[i]);
                    while (textBase.Count <= used - 1) textBase.Add(Color.white);
                    textBase[used - 1] = block.Color;
                    text.characterSize = block.Em / (FontPx * owner.unitsPerPixel);
                    text.transform.localPosition = new Vector3(left + Padding + BarWidth + 0.012f, cursor, -0.003f);
                    cursor -= wrapped[i].Count * block.Em * LineFactor + gap;
                }
                for (int i = used; i < texts.Count; i++) texts[i].gameObject.SetActive(false);
                wantVisible = true;
                if (!root.gameObject.activeSelf && alpha <= 0.002f) alpha = 0.002f;
            }

            private TextMesh TextAt(int index)
            {
                while (texts.Count <= index)
                {
                    var go = new GameObject("Text");
                    go.transform.SetParent(root, false);
                    var mesh = go.AddComponent<TextMesh>();
                    mesh.font = owner.font;
                    mesh.fontSize = FontPx;
                    mesh.anchor = TextAnchor.UpperLeft;
                    mesh.alignment = TextAlignment.Left;
                    mesh.richText = false;
                    var renderer = go.GetComponent<MeshRenderer>();
                    renderer.material = new Material(owner.font.material) { renderQueue = 4002 };
                    texts.Add(mesh);
                }
                return texts[index];
            }

            private void BuildBackdrop(float width, float height)
            {
                var size = new Vector2(width, height);
                if ((size - lastSize).sqrMagnitude < 0.0000001f && backdropMesh.vertexCount > 0) return;
                lastSize = size;

                float x0 = -pivot.x * width;
                float y0 = -pivot.y * height;
                float b = Mathf.Min(Corner, width * 0.5f, height * 0.5f);
                float[] xs = { x0, x0 + b, x0 + width - b, x0 + width };
                float[] ys = { y0, y0 + b, y0 + height - b, y0 + height };
                float ub = RoundedBorderUv;
                float[] us = { 0f, ub, 1f - ub, 1f };

                var vertices = new Vector3[16];
                var uvs = new Vector2[16];
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        vertices[y * 4 + x] = new Vector3(xs[x], ys[y], 0f);
                        uvs[y * 4 + x] = new Vector2(us[x], us[y]);
                    }

                var triangles = new List<int>(54);
                for (int y = 0; y < 3; y++)
                    for (int x = 0; x < 3; x++)
                    {
                        int i = y * 4 + x;
                        triangles.AddRange(new[] { i, i + 4, i + 1, i + 1, i + 4, i + 5 });
                    }

                backdropMesh.Clear();
                backdropMesh.vertices = vertices;
                backdropMesh.uv = uvs;
                backdropMesh.triangles = triangles.ToArray();
                backdropMesh.RecalculateBounds();
            }
        }

        // ----- Rounded rectangle texture (9-slice) -----

        private const int TextureSize = 64;
        private const float TextureRadius = 22f;
        private static float RoundedBorderUv => (TextureRadius + 1f) / TextureSize;

        private static Texture2D MakeRoundedTexture()
        {
            var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "NESTRA Rounded Panel"
            };
            float half = TextureSize * 0.5f;
            for (int y = 0; y < TextureSize; y++)
            {
                for (int x = 0; x < TextureSize; x++)
                {
                    float px = Mathf.Abs(x + 0.5f - half) - (half - TextureRadius);
                    float py = Mathf.Abs(y + 0.5f - half) - (half - TextureRadius);
                    float distance = new Vector2(Mathf.Max(px, 0f), Mathf.Max(py, 0f)).magnitude +
                                     Mathf.Min(Mathf.Max(px, py), 0f) - TextureRadius;
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(0.5f - distance)));
                }
            }
            texture.Apply(false, true);
            return texture;
        }
    }
}
