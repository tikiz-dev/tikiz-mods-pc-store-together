using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using Tikiz.Common;

namespace Tikiz.RackSigns
{
    // Signs above the PC storage shelves. Only drawn, nothing in the save file. Text and colour per shelf are kept in a text file in BepInEx\config.
    [BepInPlugin("tikiz.racksigns", "Tikiz Rack Signs", "1.6.1.0")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private const float Reach = 4f, Width = 0.78f, Height = 0.17f, Depth = 0.025f, BaseHeight = 0.3f;
        private static ManualLogSource L;
        private ConfigEntry<Key> key;
        private ConfigEntry<bool> cartons;
        private readonly Dictionary<int, string> signs = new Dictionary<int, string>();
        private readonly Dictionary<int, GameObject> boards = new Dictionary<int, GameObject>();
        private readonly Dictionary<int, string> drawn = new Dictionary<int, string>();
        private int slot = -1;
        private float next;
        private Material plate;

        private void Awake()
        {
            L = Logger;
            key = Config.Entry("Signs", "Key", Key.O, "Schild beschriften", "Write the sign", help: "Ein PC-Regal ansehen und drücken.|Look at a PC storage shelf and press it.");
            cartons = Config.Entry("Signs", "CartonRacks", false, "Auch über Kartonregalen", "Above carton racks too", help: "Schilder auch über den Regalen für Kartons.|Signs above the racks for cartons too.");
            I = this;
            InitHint();
            InitMove();
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Rack Signs ready");
        }

        private static string SignFile(int s) { return Path.Combine(Paths.ConfigPath, "tikiz.racksigns.slot" + s + ".txt"); }

        private static string UseFile(int s) { return Path.Combine(Paths.ConfigPath, "tikiz.racksigns.use.slot" + s + ".txt"); }

        private static int Slot
        {
            get
            {
                StoreCareer c = StoreCareer.Instance;
                return c != null && c.Shop != null && c.Shop.Object != null && c.Shop.Object.IsValid && c.Shop.IsReady && (bool)c.Shop.Seeded ? c.ActiveSlot : -1;
            }
        }

        private void Update()
        {
            try
            {
                int now = Slot;
                // A guest in a room waits for the host's signs and does not read a file of his own (Net.cs)
                if (now != slot) { slot = now; Close(); if (Guest) { signs.Clear(); RackUse.All.Clear(); } else Load(); Clear(); next = 0f; }
                if (slot < 0) return;
                NetTick();
                if (Open) { Window(); return; }
                Keyboard k = Keyboard.current;
                if (k != null && k[key.Value].wasPressedThisFrame && Usable() && !Typing()) { ShelfUnit u = Aimed(); if (u != null) { Show(u); return; } }
                if (Time.unscaledTime < next) return;
                next = Time.unscaledTime + 0.5f;
                Draw();
            }
            catch (Exception e) { next = Time.unscaledTime + 5f; L.LogWarning("Signs: " + e.Message); }
        }

        private static bool Typing()
        {
            GameObject g = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return g != null && g.TryGetComponent<TMP_InputField>(out TMP_InputField f) && f.isFocused;
        }

        private bool Wanted(ShelfUnit u)
        {
            ShelfDefinition d = u != null && u.IsDocumentReady ? u.Definition : null;
            return d != null && (d.pcStorage || d.customPcDisplay || (cartons.Value && d.cartonStorage));
        }

        // The shelf in the middle of the screen. Goes by direction, so PCs and boxes in front of it do not matter.
        private ShelfUnit Aimed()
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            Vector3 from = cam.transform.position, look = cam.transform.forward;
            ShelfUnit best = null;
            float bestAt = Reach;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (!Wanted(u)) continue;
                Transform t = u.transform;
                var local = new Ray(t.InverseTransformPoint(from), t.InverseTransformDirection(look));
                var box = new Bounds(u.Definition.colliderCenter, u.Definition.colliderSize);
                box.Encapsulate(new Vector3(box.center.x, box.max.y + Height + 0.1f, box.center.z));
                if (box.IntersectRay(local, out float at) && at < bestAt) { bestAt = at; best = u; }
            }
            return best;
        }

        private void Load()
        {
            signs.Clear();
            packed.Clear();
            RackUse.All.Clear();
            if (slot < 0) return;
            // On its own: if this file is locked, the signs must be read all the same, or the next sign would be saved without the others
            string[] uses = new string[0];
            try { uses = SlotFile.Read(UseFile(slot), L); } catch (Exception e) { L.LogWarning("Purposes: " + e.Message); }
            foreach (string line in uses)
            {
                string[] f = line.Split(' ');
                if (f.Length == 2 && int.TryParse(f[0], out int shelf) && RackUse.Parse(f[1], out int use) && use != 0) RackUse.All[shelf] = use;
            }
            foreach (string line in SlotFile.Read(SignFile(slot), L))
            {
                // "box <carton> <shelf>": a shelf that is packed up (Move.cs). Older versions skip the line.
                string[] f = line.Split(' ');
                if (f.Length == 3 && f[0] == "box" && int.TryParse(f[1], out int box) && int.TryParse(f[2], out int was)) { packed[box] = was; continue; }
                int cut = line.IndexOf(' ');
                if (cut > 0 && int.TryParse(line.Substring(0, cut), out int id)) signs[id] = line.Substring(cut + 1);
            }
        }

        private void Save()
        {
            if (SendToHost()) return;
            var b = new StringBuilder();
            foreach (KeyValuePair<int, string> s in signs) b.AppendLine(s.Key + " " + s.Value);
            foreach (KeyValuePair<int, int> s in packed) b.AppendLine("box " + s.Key + " " + s.Value);
            SlotFile.Write(SignFile(slot), b.ToString(), new UTF8Encoding(true));
            b.Clear();
            foreach (KeyValuePair<int, int> s in RackUse.All) b.AppendLine(s.Key + " m" + s.Value);
            if (b.Length > 0 || File.Exists(UseFile(slot))) SlotFile.Write(UseFile(slot), b.ToString());
        }

        private void OnSwitch(bool on) { Close(); if (!on) { Clear(); RackUse.All.Clear(); } slot = -2; next = 0f; }

        private void Clear()
        {
            foreach (GameObject g in boards.Values) if (g != null) Destroy(g);
            boards.Clear(); drawn.Clear();
            RestoreHeaders(null);
        }

        private void Draw()
        {
            var seen = new HashSet<int>();
            var onHeader = new HashSet<int>();
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (!Wanted(u) || !signs.TryGetValue(u.InstanceId, out string text)) continue;
                int id = u.InstanceId;
                string use = RackUse.Names(RackUse.Of(id));
                // a PC sales display shows it on its own header sign
                if (Header(u, text, use)) { onHeader.Add(id); continue; }
                seen.Add(id);
                boards.TryGetValue(id, out GameObject g);
                if (g == null || drawn[id] != text + use || g.transform.parent != u.transform) { if (g != null) Destroy(g); boards[id] = g = Board(u, text, use); drawn[id] = text + use; }
            }
            foreach (int id in new List<int>(boards.Keys))
                if (!seen.Contains(id)) { if (boards[id] != null) Destroy(boards[id]); boards.Remove(id); drawn.Remove(id); }
            RestoreHeaders(onHeader);
        }

        private Material Plate()
        {
            if (plate != null) return plate;
            Shader s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Universal Render Pipeline/Lit");
            if (s == null) s = Shader.Find("Sprites/Default");
            return plate = new Material(s);
        }

        private GameObject Board(ShelfUnit u, string line, string use)
        {
            string text = line;
            Color color = new Color32(43, 49, 56, 255);
            int cut = line.LastIndexOf('|');
            if (cut > 0 && ColorUtility.TryParseHtmlString(line.Substring(cut + 1).Trim(), out Color c)) { color = c; text = line.Substring(0, cut).Trim(); }
            ShelfDefinition d = u.Definition;
            Vector3 front = ShelfDefinition.FacingDirection(d.facing);
            var g = new GameObject("Tikiz rack sign");
            g.layer = u.gameObject.layer;
            g.transform.SetParent(u.transform, false);
            Vector3 size = d.colliderSize, top = d.colliderCenter + Vector3.up * (size.y * 0.5f + Height * 0.5f + 0.02f);
            float half = Mathf.Abs(front.x) > 0.5f ? size.x * 0.5f : size.z * 0.5f, wide = Mathf.Abs(front.x) > 0.5f ? size.z : size.x;
            g.transform.localPosition = top + front * (half - Depth);
            // A sales display for PCs is a counter: on top the sign would stand on the middle PC's place and hide that PC.
            // Normally the display's own header shows it (Header.cs). Should a display have none, the sign goes on the front of the base.
            if (d.customPcDisplay && !d.pcStorage)
                g.transform.localPosition = d.colliderCenter + Vector3.up * (-size.y * 0.5f + BaseHeight) + front * (half + Depth * 0.5f + 0.01f);
            // TextMeshPro is read from behind its forward axis
            g.transform.localRotation = Quaternion.LookRotation(-front, Vector3.up);
            float w = Mathf.Min(Width, wide - 0.02f);
            GameObject p = GameObject.CreatePrimitive(PrimitiveType.Cube);
            p.name = "Plate";
            Destroy(p.GetComponent<Collider>());
            p.layer = g.layer;
            p.transform.SetParent(g.transform, false);
            p.transform.localScale = new Vector3(w, Height, Depth);
            var r = p.GetComponent<MeshRenderer>();
            r.sharedMaterial = Plate();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", color); block.SetColor("_Color", color);
            r.SetPropertyBlock(block);
            // Below the text, smaller, what the shelf is for
            bool two = use.Length > 0 && use != text;
            Letters(g, text, color, w, two ? Height * 0.58f : Height - 0.02f, two ? Height * 0.17f : 0f, 1.1f);
            if (two) Letters(g, use, color, w, Height * 0.34f, -Height * 0.3f, 0.6f);
            return g;
        }

        private static void Letters(GameObject g, string text, Color color, float w, float h, float y, float most)
        {
            var t = new GameObject("Text").AddComponent<TextMeshPro>();
            t.gameObject.layer = g.layer;
            t.transform.SetParent(g.transform, false);
            t.rectTransform.sizeDelta = new Vector2(w - 0.04f, h);
            t.rectTransform.localPosition = new Vector3(0f, y, -Depth * 0.5f - 0.003f);
            TMP_FontAsset font = ShopStyle.DisplayFont != null ? ShopStyle.DisplayFont : ShopStyle.Font;
            if (font != null) t.font = font;
            t.text = text; t.richText = false; t.color = Ink(color); t.fontStyle = FontStyles.Bold;
            t.alignment = TextAlignmentOptions.Center; t.textWrappingMode = TextWrappingModes.Normal;
            t.enableAutoSizing = true; t.fontSizeMin = 0.2f; t.fontSizeMax = most; t.raycastTarget = false;
        }
    }
}
