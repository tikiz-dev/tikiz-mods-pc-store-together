using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using PcStore.Frontend;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.StoragePlan
{
    // The hint at the bottom of the screen, the window with the product groups and the signs above the racks
    public sealed partial class Plugin
    {
        private const string Glyph = "tikiz.storageplan";
        private const float Reach = 4f, Height = 0.17f, Depth = 0.025f;

        // ---------------------------------------------------------------- Hint
        private static readonly System.Reflection.MethodInfo Draws = AccessTools.Method(typeof(ControlGlyph), "Show");
        private ShelfUnit aimed;
        private float aimNext;

        private static void InitHint(Harmony h)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(ControlGlyph), "Bind"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeBind)));
                h.Patch(AccessTools.Method(typeof(InteractionHud), "Show"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeHints)));
            }
            catch (Exception e) { L.LogWarning("Hint not possible: " + e.Message); }
        }

        private static bool BeforeBind(ControlGlyph __instance, string action)
        {
            if (action != Glyph || I == null) return true;
            __instance.actionName = action;
            string k = Game.KeyText(key.Value);
            Draws.Invoke(__instance, new object[] { k, Glyph + k });
            return false;
        }

        private static void BeforeHints(List<InteractionHint> hints)
        {
            if (I == null || !I.enabled || hints == null) return;
            try
            {
                if (Time.unscaledTime >= I.aimNext) { I.aimNext = Time.unscaledTime + 0.1f; I.aimed = I.slot >= 0 && !I.Open && I.Usable() ? I.Aimed() : null; }
                if (I.aimed != null) hints.Add(new InteractionHint(Glyph, RackPlan.Of(I.aimed.InstanceId) != 0 ? T("Lagerplan ändern", "Change storage plan") : T("Warengruppen festlegen", "Set product groups")));
            }
            catch (Exception e) { I.aimNext = Time.unscaledTime + 5f; I.aimed = null; L.LogWarning("Hint: " + e.Message); }
        }

        private static PlayerController Me { get { StoreCareer c = StoreCareer.Instance; return c != null && c.Initialized ? c.LocalPlayer : null; } }

        private bool Usable()
        {
            PlayerController p = Me;
            return p != null && !p.UiCaptured && !p.InBenchMode && !p.InTerminalMode && !p.InCardEntry && !SettingsPanel.BlocksInput && !PricePanel.ModalOpen;
        }

        private static bool Typing()
        {
            GameObject g = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return g != null && g.TryGetComponent<TMP_InputField>(out TMP_InputField f) && f.isFocused;
        }

        private static bool Rack(ShelfUnit u) { return u != null && u.IsDocumentReady && u.Definition != null && u.Definition.cartonStorage; }

        // The rack in the middle of the screen, by direction, so cartons in front of it do not matter
        private ShelfUnit Aimed()
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            Vector3 from = cam.transform.position, look = cam.transform.forward;
            ShelfUnit best = null;
            float bestAt = Reach;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (!Rack(u)) continue;
                Transform t = u.transform;
                var local = new Ray(t.InverseTransformPoint(from), t.InverseTransformDirection(look));
                var box = new Bounds(u.Definition.colliderCenter, u.Definition.colliderSize);
                box.Encapsulate(new Vector3(box.center.x, box.max.y + Height + 0.1f, box.center.z));
                if (box.IntersectRay(local, out float at) && at < bestAt) { bestAt = at; best = u; }
            }
            return best;
        }

        // ---------------------------------------------------------------- Window
        private Canvas canvas;
        private PlayerController captured;
        private ShelfUnit target;
        private long chosen;
        private readonly List<PartCategory> groups = new List<PartCategory>();
        private readonly List<Image> faces = new List<Image>();
        private readonly List<TMP_Text> texts = new List<TMP_Text>();
        private TMP_Text summary;

        private bool Open { get { return canvas != null; } }

        // Every group the shop can sell or build with, in the order of the game
        private void Groups()
        {
            groups.Clear();
            var has = new HashSet<PartCategory>();
            foreach (PartDefinition p in Stock.Shop.Parts.Parts) if (p != null && (p.IsSellable || p.IsInstallable) && p.Category != PartCategory.None && p.Category != PartCategory.CasePanel) has.Add(p.Category);
            foreach (PartCategory c in Enum.GetValues(typeof(PartCategory))) if (has.Contains(c)) groups.Add(c);
        }

        private void Show(ShelfUnit u)
        {
            Groups();
            target = u;
            chosen = RackPlan.Of(u.InstanceId);
            captured = Me;
            captured.SetUiCapture(this, true);
            canvas = StoreUi.Canvas("Tikiz storage plan", 108);
            RectTransform back = StoreUi.Rect("Modal scrim", canvas.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            StoreUi.Fill(back);
            StoreUi.Surface(back, new Color(0f, 0f, 0f, 0.55f), true);
            int rows = (groups.Count + 3) / 4;
            float under = 152f + rows * 52f;
            RectTransform panel = StoreUi.Rect("Panel", canvas.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(960f, under + 172f), Vector2.zero);
            StoreUi.Surface(panel, TerminalUi.Theme.Surface, true);
            Label(panel, T("Was gehört in dieses Regal?", "What belongs in this rack?"), 30, true, 32f, 20f, 896f, 44f);
            Label(panel, T("Die Lagerhelfer bringen diese Warengruppen hierher und nichts anderes. Nichts gewählt: alles ist erlaubt.", "The stock helpers bring these product groups here and nothing else. Nothing chosen: everything is allowed."), 18, false, 32f, 68f, 896f, 30f).color = TerminalUi.Theme.TextMuted;
            Label(panel, Inside(u), 18, true, 32f, 102f, 896f, 30f);
            faces.Clear(); texts.Clear();
            for (int i = 0; i < groups.Count; i++)
            {
                PartCategory c = groups[i];
                RectTransform r = Box(panel, "Group " + c, 32f + i % 4 * 226f, 144f + i / 4 * 52f, 218f, 46f);
                Image side = r.gameObject.AddComponent<Image>();
                faces.Add(side);
                TMP_Text t = Label(r, Group(c), 17, true, 8f, 3f, 202f, 40f);
                t.alignment = TextAlignmentOptions.Center; t.raycastTarget = false;
                texts.Add(t);
                Button b = r.gameObject.AddComponent<Button>();
                b.targetGraphic = side; b.transition = Selectable.Transition.None;
                b.onClick.AddListener(new UnityAction(delegate { chosen ^= RackPlan.Bit(c); Paint(); }));
            }
            summary = Label(panel, "", 18, true, 32f, under, 896f, 30f);
            Action(panel, T("Speichern", "Save"), 32f, under + 40f, 290f, Keep);
            Action(panel, T("Alles erlauben", "Allow everything"), 335f, under + 40f, 290f, delegate { chosen = 0; Keep(); });
            Action(panel, T("Abbrechen", "Cancel"), 638f, under + 40f, 290f, Close);
            Label(panel, T("Enter speichert, Esc bricht ab.", "Enter saves, Esc cancels."), 17, false, 32f, under + 106f, 896f, 30f).color = TerminalUi.Theme.TextMuted;
            Paint();
        }

        // What stands in the rack now
        private static string Inside(ShelfUnit u)
        {
            var n = new SortedDictionary<PartCategory, int>();
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || !m.IsOnStorageRack || m.StorageRackId != u.InstanceId || m.Box == null) continue;
                PartDefinition p = Part(m.Box.ContentsPartId);
                if (p == null) continue;
                n.TryGetValue(p.Category, out int k); n[p.Category] = k + 1;
            }
            if (n.Count == 0) return T("Im Regal: leer", "In the rack: empty");
            var l = new List<string>();
            foreach (KeyValuePair<PartCategory, int> k in n) l.Add(Group(k.Key) + " " + k.Value);
            return T("Im Regal: ", "In the rack: ") + string.Join(", ", l.ToArray());
        }

        // The game has no plural for groups it does not sell in the shop, then its key comes back
        private static string Group(PartCategory c)
        {
            string t = Loc.CategoryPlural(c);
            return string.IsNullOrEmpty(t) || t.StartsWith("category.") ? Game.Kind(c) : t;
        }

        private static string Names(long plan)
        {
            var l = new List<string>();
            foreach (PartCategory c in Enum.GetValues(typeof(PartCategory))) if (RackPlan.Has(plan, c)) l.Add(Group(c));
            return string.Join(", ", l.ToArray());
        }

        private void Paint()
        {
            for (int i = 0; i < faces.Count; i++)
            {
                bool on = RackPlan.Has(chosen, groups[i]);
                faces[i].color = on ? Color.white : new Color(1f, 1f, 1f, 0.12f);
                texts[i].color = on ? new Color(0.1f, 0.12f, 0.14f) : Color.white;
            }
            summary.text = chosen == 0 ? T("Alles ist erlaubt.", "Everything is allowed.") : T("Nur: ", "Only: ") + Names(chosen);
        }

        private void Window()
        {
            PlayerController p = Me;
            if (p == null || p != captured || p.InBenchMode || p.InTerminalMode || target == null) { Close(); return; }
            Keyboard k = Keyboard.current;
            if (k == null) return;
            if (k.escapeKey.wasPressedThisFrame) Close();
            else if (k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame) Keep();
        }

        private void Keep()
        {
            try
            {
                if (target != null)
                {
                    if (chosen == 0) RackPlan.All.Remove(target.InstanceId); else RackPlan.All[target.InstanceId] = chosen;
                    tried.Clear();
                    Save();
                    next = tidy = 0f;
                }
            }
            catch (Exception e) { L.LogWarning("Plan not saved: " + e.Message); }
            Close();
        }

        private void Close()
        {
            if (canvas == null) return;
            SettingsPanel.ConsumeInput();
            Destroy(canvas.gameObject);
            canvas = null; target = null; summary = null; faces.Clear(); texts.Clear();
            aimNext = 0f;
            StartCoroutine(Release(captured));
            captured = null;
        }

        // One frame later, so the same key does not open a menu of the game as well
        private IEnumerator Release(PlayerController c)
        {
            yield return null;
            if (c != null && !Open) c.SetUiCapture(this, false);
        }

        private static RectTransform Box(RectTransform parent, string name, float x, float y, float w, float h) { return StoreUi.Rect(name, parent, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(w, h), new Vector2(x, -y)); }

        private static TMP_Text Label(RectTransform parent, string value, int size, bool bold, float x, float y, float w, float h)
        {
            TMP_Text t = StoreUi.Text("Text", parent, "", size, bold);
            t.text = value;
            RectTransform r = t.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -y); r.sizeDelta = new Vector2(w, h);
            t.margin = Vector4.zero; t.alignment = TextAlignmentOptions.MidlineLeft; t.richText = false;
            t.enableAutoSizing = true; t.fontSizeMax = size; t.fontSizeMin = Mathf.Min(13f, size); t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        private static void Action(RectTransform panel, string label, float x, float y, float w, UnityAction click)
        {
            Button b = StoreUi.Button(panel, label, label, click, w);
            var r = (RectTransform)b.transform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -y); r.sizeDelta = new Vector2(w, 52f);
        }

        // ---------------------------------------------------------------- Signs
        private readonly Dictionary<int, GameObject> signs = new Dictionary<int, GameObject>();
        private readonly Dictionary<int, string> drawn = new Dictionary<int, string>();
        private Material plate;

        private void Clear()
        {
            foreach (GameObject g in signs.Values) if (g != null) Destroy(g);
            signs.Clear(); drawn.Clear();
        }

        private void Draw()
        {
            var seen = new HashSet<int>();
            if (boards.Value)
                foreach (ShelfUnit u in ShelfUnit.All())
                {
                    long plan = Rack(u) ? RackPlan.Of(u.InstanceId) : 0;
                    if (plan == 0) continue;
                    int id = u.InstanceId;
                    // A sign of the Rack Signs mod on the same rack: ours goes above it
                    bool above = u.transform.Find("Tikiz rack sign") != null;
                    string text = Names(plan), state = text + above;
                    seen.Add(id);
                    signs.TryGetValue(id, out GameObject g);
                    if (g != null && drawn[id] == state && g.transform.parent == u.transform) continue;
                    if (g != null) Destroy(g);
                    signs[id] = Board(u, text, above); drawn[id] = state;
                }
            foreach (int id in new List<int>(signs.Keys))
                if (!seen.Contains(id)) { if (signs[id] != null) Destroy(signs[id]); signs.Remove(id); drawn.Remove(id); }
        }

        private Material Plate()
        {
            if (plate != null) return plate;
            Shader s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Universal Render Pipeline/Lit");
            if (s == null) s = Shader.Find("Sprites/Default");
            return plate = new Material(s);
        }

        private GameObject Board(ShelfUnit u, string text, bool above)
        {
            ShelfDefinition d = u.Definition;
            Color color = new Color32(43, 49, 56, 255);
            Vector3 front = ShelfDefinition.FacingDirection(d.facing), size = d.colliderSize;
            bool side = Mathf.Abs(front.x) > 0.5f;
            float half = side ? size.x * 0.5f : size.z * 0.5f, w = Mathf.Min(1.1f, (side ? size.z : size.x) - 0.02f);
            var g = new GameObject("Tikiz storage plan sign");
            g.layer = u.gameObject.layer;
            g.transform.SetParent(u.transform, false);
            g.transform.localPosition = d.colliderCenter + Vector3.up * (size.y * 0.5f + Height * (above ? 1.5f : 0.5f) + (above ? 0.04f : 0.02f)) + front * (half - Depth);
            // TextMeshPro is read from behind its forward axis
            g.transform.localRotation = Quaternion.LookRotation(-front, Vector3.up);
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
            var t = new GameObject("Text").AddComponent<TextMeshPro>();
            t.gameObject.layer = g.layer;
            t.transform.SetParent(g.transform, false);
            t.rectTransform.sizeDelta = new Vector2(w - 0.04f, Height - 0.02f);
            t.rectTransform.localPosition = new Vector3(0f, 0f, -Depth * 0.5f - 0.003f);
            TMP_FontAsset font = ShopStyle.DisplayFont != null ? ShopStyle.DisplayFont : ShopStyle.Font;
            if (font != null) t.font = font;
            t.text = text; t.richText = false; t.color = Color.white; t.fontStyle = FontStyles.Bold;
            t.alignment = TextAlignmentOptions.Center; t.textWrappingMode = TextWrappingModes.Normal;
            t.enableAutoSizing = true; t.fontSizeMin = 0.2f; t.fontSizeMax = 1.1f; t.raycastTarget = false;
            return g;
        }
    }
}