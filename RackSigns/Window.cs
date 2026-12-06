using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using PcStore.Frontend;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.RackSigns
{
    // The hint at the bottom of the screen and the window with text and colour
    public sealed partial class Plugin
    {
        private const string Glyph = "tikiz.racksigns";
        private static Plugin I;
        private static readonly string[] Colors = { "#2B3138", "#6B7280", "#2B5C9E", "#1C8FBF", "#0F6E6E", "#1E7B45", "#E0A800", "#B4560A", "#B3261E", "#B0306E", "#5B3E96", "#F2F2EE" };

        // ---------------------------------------------------------------- Hint
        private static readonly System.Reflection.MethodInfo Draws = AccessTools.Method(typeof(ControlGlyph), "Show");
        private ShelfUnit aimed;
        private float aimNext;

        private void InitHint()
        {
            var h = new Harmony("tikiz.racksigns");
            try
            {
                // The key comes first: without it an unknown action must never reach the bar
                h.Patch(AccessTools.Method(typeof(ControlGlyph), "Bind"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeBind)));
                h.Patch(AccessTools.Method(typeof(InteractionHud), "Show"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeHints)));
            }
            catch (Exception e) { L.LogWarning("Hint not possible: " + e.Message); }
        }

        private static bool BeforeBind(ControlGlyph __instance, string action)
        {
            if (action != Glyph || I == null) return true;
            __instance.actionName = action;
            string k = Game.KeyText(I.key.Value);
            Draws.Invoke(__instance, new object[] { k, Glyph + k });
            return false;
        }

        private static void BeforeHints(List<InteractionHint> hints)
        {
            if (I == null || !I.enabled || hints == null) return;
            try
            {
                if (Time.unscaledTime >= I.aimNext) { I.aimNext = Time.unscaledTime + 0.1f; I.aimed = I.slot >= 0 && !I.Open && I.Usable() ? I.Aimed() : null; }
                if (I.aimed == null) return;
                hints.Add(new InteractionHint(Glyph, I.signs.ContainsKey(I.aimed.InstanceId) ? T("Schild ändern", "Change sign") : T("Schild beschriften", "Write a sign")));
            }
            catch (Exception e) { I.aimNext = Time.unscaledTime + 5f; I.aimed = null; L.LogWarning("Hint: " + e.Message); }
        }

        private static PlayerController Me { get { StoreCareer c = StoreCareer.Instance; return c != null && c.Initialized ? c.LocalPlayer : null; } }

        private bool Usable()
        {
            PlayerController p = Me;
            return p != null && !p.UiCaptured && !p.InBenchMode && !p.InTerminalMode && !p.InCardEntry && !SettingsPanel.BlocksInput && !PricePanel.ModalOpen;
        }

        // Dark letters on light signs
        private static Color Ink(Color c) { return 0.3f * c.r + 0.59f * c.g + 0.11f * c.b > 0.6f ? new Color(0.1f, 0.12f, 0.14f) : Color.white; }

        private static Color Parse(string hex) { return ColorUtility.TryParseHtmlString(hex, out Color c) ? c : new Color32(43, 49, 56, 255); }

        // ---------------------------------------------------------------- Window
        private Canvas canvas;
        private PlayerController captured;
        private ShelfUnit target;
        private TMP_InputField input;
        private TMP_Text preview;
        private Image previewFace;
        private readonly List<Image> rims = new List<Image>();
        private string color = Colors[2];
        private int use;
        private readonly List<Image> useFaces = new List<Image>();
        private readonly List<TMP_Text> useTexts = new List<TMP_Text>();

        private bool Open { get { return canvas != null; } }

        private void Show(ShelfUnit u)
        {
            string text = "";
            if (signs.TryGetValue(u.InstanceId, out string line))
            {
                text = line;
                int cut = line.LastIndexOf('|');
                if (cut >= 0 && ColorUtility.TryParseHtmlString(line.Substring(cut + 1).Trim(), out _)) { color = line.Substring(cut + 1).Trim().ToUpperInvariant(); text = line.Substring(0, cut).Trim(); }
            }
            target = u;
            captured = Me;
            captured.SetUiCapture(this, true);
            canvas = StoreUi.Canvas("Tikiz sign window", 108);
            RectTransform back = StoreUi.Rect("Modal scrim", canvas.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            StoreUi.Fill(back);
            StoreUi.Surface(back, new Color(0f, 0f, 0f, 0.55f), true);
            RectTransform panel = StoreUi.Rect("Panel", canvas.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(760f, u.Definition.pcStorage ? 674f : u.Definition.customPcDisplay ? 622f : 520f), Vector2.zero);
            StoreUi.Surface(panel, TerminalUi.Theme.Surface, true);
            Label(panel, T("Schild über dem Regal", "Sign above the shelf"), 30, true, 32f, 20f, 696f, 44f);

            RectTransform plateRect = Box(panel, "Preview", 32f, 80f, 696f, 108f);
            previewFace = plateRect.gameObject.AddComponent<Image>(); previewFace.raycastTarget = false;
            preview = Label(plateRect, "", 44, true, 16f, 8f, 664f, 92f);
            preview.alignment = TextAlignmentOptions.Center;

            Label(panel, T("Text", "Text"), 18, true, 32f, 204f, 300f, 28f);
            RectTransform field = Box(panel, "Field", 32f, 236f, 696f, 60f);
            Image face = field.gameObject.AddComponent<Image>(); face.color = Color.white;
            input = field.gameObject.AddComponent<TMP_InputField>(); input.targetGraphic = face;
            RectTransform clip = StoreUi.Rect("Viewport", field, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            StoreUi.Fill(clip, 16f, 8f, 16f, 8f);
            clip.gameObject.AddComponent<RectMask2D>();
            TMP_Text body = StoreUi.Text("Text", clip, "", 24);
            StoreUi.Fill(body.rectTransform);
            body.color = new Color(0.1f, 0.12f, 0.14f); body.richText = false; body.textWrappingMode = TextWrappingModes.NoWrap; body.alignment = TextAlignmentOptions.MidlineLeft; body.margin = Vector4.zero; body.overflowMode = TextOverflowModes.Overflow;
            TMP_Text empty = StoreUi.Text("Placeholder", clip, "", 22);
            empty.text = T("Leer lassen: kein Schild", "Leave empty: no sign");
            StoreUi.Fill(empty.rectTransform);
            empty.color = new Color(0.45f, 0.48f, 0.52f); empty.alignment = TextAlignmentOptions.MidlineLeft; empty.margin = Vector4.zero;
            input.textViewport = clip; input.textComponent = (TextMeshProUGUI)body; input.placeholder = empty;
            input.characterLimit = 40; input.lineType = TMP_InputField.LineType.SingleLine; input.richText = false;
            input.customCaretColor = true; input.caretColor = body.color; input.selectionColor = new Color(0.4f, 0.62f, 0.9f, 0.5f);
            input.text = text;
            input.onValueChanged.AddListener(delegate { Paint(); });

            Label(panel, T("Farbe", "Colour"), 18, true, 32f, 308f, 300f, 28f);
            rims.Clear();
            for (int i = 0; i < Colors.Length; i++)
            {
                string hex = Colors[i];
                RectTransform rim = Box(panel, "Colour " + i, 32f + i * 58f, 340f, 52f, 52f);
                Image edge = rim.gameObject.AddComponent<Image>(); edge.color = Color.white;
                rims.Add(edge);
                RectTransform spot = StoreUi.Rect("Spot", rim, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                StoreUi.Fill(spot, 5f, 5f, 5f, 5f);
                Image fill = spot.gameObject.AddComponent<Image>(); fill.color = Parse(hex); fill.raycastTarget = false;
                Button b = rim.gameObject.AddComponent<Button>();
                b.targetGraphic = edge; b.transition = Selectable.Transition.None;
                b.onClick.AddListener(new UnityAction(delegate { color = hex; Paint(); Focus(); }));
            }
            useFaces.Clear(); useTexts.Clear();
            use = RackUse.Of(u.InstanceId);
            bottom = 412f;
            bool sale = u.Definition.customPcDisplay && !u.Definition.pcStorage;
            shownUses = new int[0];
            if (u.Definition.pcStorage || sale)
            {
                // Storage shelves: every purpose. Sales displays: bought or newly built PCs.
                shownUses = sale ? new[] { RackUse.Any, RackUse.Bought, RackUse.Built } : RackUse.Shown;
                Label(panel, sale ? T("Welche PCs die Filialleitung hier verkauft (mehrere möglich)", "Which PCs the branch manager sells here (several possible)") : T("Was die Filialleitung hier abstellt (mehrere möglich)", "What the branch manager puts here (several possible)"), 18, true, 32f, 404f, 696f, 28f);
                for (int i = 0; i < shownUses.Length; i++)
                {
                    int to = shownUses[i];
                    RectTransform r = Box(panel, "Use " + i, 32f + i % 4 * 176f, 436f + i / 4 * 52f, 168f, 46f);
                    Image side = r.gameObject.AddComponent<Image>();
                    useFaces.Add(side);
                    TMP_Text t = Label(r, RackUse.Name(to), 17, true, 8f, 3f, 152f, 40f);
                    t.alignment = TextAlignmentOptions.Center; t.raycastTarget = false;
                    useTexts.Add(t);
                    Button b = r.gameObject.AddComponent<Button>();
                    b.targetGraphic = side; b.transition = Selectable.Transition.None;
                    b.onClick.AddListener(new UnityAction(delegate { Choose(to); Focus(); }));
                }
                bottom = shownUses.Length > 4 ? 566f : 514f;
            }
            Action(panel, T("Speichern", "Save"), 32f, 236f, delegate { Keep(input.text); });
            Action(panel, T("Schild entfernen", "Remove sign"), 284f, 220f, delegate { use = RackUse.Any; Keep(""); });
            Action(panel, T("Abbrechen", "Cancel"), 520f, 208f, delegate { Close(); });
            Label(panel, T("Enter speichert, Esc bricht ab.", "Enter saves, Esc cancels."), 17, false, 32f, bottom + 62f, 696f, 30f).color = TerminalUi.Theme.TextMuted;
            Paint();
            StartCoroutine(Later());
        }

        private static float bottom = 412f;
        private int[] shownUses = new int[0];

        // An empty sign, or one that only names the old purpose, takes the name of the new one
        // Several purposes can be ticked. "Anything" clears them, "only for me" stands alone.
        private void Choose(int to)
        {
            int next;
            if (to == RackUse.Any) next = 0;
            else if (to == RackUse.Mine) next = RackUse.Has(use, to) ? 0 : RackUse.Bit(to);
            else next = (use & ~RackUse.Bit(RackUse.Mine)) ^ RackUse.Bit(to);
            string now = input.text.Trim();
            if (now.Length == 0 || now == Game.Cut(RackUse.Names(use), 40)) input.text = Game.Cut(RackUse.Names(next), 40);
            use = next;
            Paint();
        }

        // Two frames later, so the key that opened the window is not typed into it
        private IEnumerator Later()
        {
            yield return null;
            yield return null;
            Focus();
        }

        private void Focus() { if (Open && input != null) { input.Select(); input.ActivateInputField(); } }

        private void Paint()
        {
            if (!Open) return;
            Color c = Parse(color);
            bool any = input.text.Trim().Length > 0;
            previewFace.color = any ? c : new Color(1f, 1f, 1f, 0.08f);
            preview.text = any ? input.text.Trim() : T("kein Schild", "no sign");
            preview.color = any ? Ink(c) : TerminalUi.Theme.TextMuted;
            for (int i = 0; i < rims.Count; i++) rims[i].color = Colors[i] == color ? Color.white : new Color(1f, 1f, 1f, 0.12f);
            PaintUse();
        }

        private void PaintUse()
        {
            for (int i = 0; i < useFaces.Count; i++)
            {
                int p = i < shownUses.Length ? shownUses[i] : i;
                bool on = p == RackUse.Any ? use == 0 : RackUse.Has(use, p);
                useFaces[i].color = on ? Color.white : new Color(1f, 1f, 1f, 0.12f);
                useTexts[i].color = on ? new Color(0.1f, 0.12f, 0.14f) : Color.white;
            }
        }

        private void Window()
        {
            PlayerController p = Me;
            if (p == null || p != captured || p.InBenchMode || p.InTerminalMode || target == null) { Close(); return; }
            Keyboard k = Keyboard.current;
            if (k == null) return;
            if (k.escapeKey.wasPressedThisFrame) Close();
            else if (k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame) Keep(input.text);
        }

        private void Keep(string text)
        {
            text = text.Replace("\n", " ").Replace("\r", " ").Trim();
            if (text.Length == 0 && use != 0) text = Game.Cut(RackUse.Names(use), 40);
            try
            {
                if (target != null)
                {
                    if (text.Length == 0) signs.Remove(target.InstanceId); else signs[target.InstanceId] = text + " | " + color;
                    if (use == 0) RackUse.All.Remove(target.InstanceId); else RackUse.All[target.InstanceId] = use;
                    Save();
                    Draw();
                }
            }
            catch (Exception e) { L.LogWarning("Sign: " + e.Message); }
            Close();
        }

        private void Close()
        {
            if (canvas == null) return;
            SettingsPanel.ConsumeInput();
            Destroy(canvas.gameObject);
            canvas = null; input = null; preview = null; previewFace = null; target = null; rims.Clear();
            aimNext = 0f;
            // One frame later, so the same key does not open a menu of the game as well
            StartCoroutine(Release(captured));
            captured = null;
        }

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
            t.enableAutoSizing = true; t.fontSizeMax = size; t.fontSizeMin = Mathf.Min(14f, size); t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        private static void Action(RectTransform panel, string label, float x, float w, UnityAction click)
        {
            Button b = StoreUi.Button(panel, label, label, click, w);
            var r = (RectTransform)b.transform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -bottom); r.sizeDelta = new Vector2(w, 52f);
        }
    }
}
