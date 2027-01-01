using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using HarmonyLib;
using PcStore.Frontend;
using PcStore.Parts;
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
using static Tikiz.Common.Game;

namespace Tikiz.Crate
{
    // The tile next to place 9 and the window with one tile per kind of item
    public sealed partial class Plugin
    {
        private static readonly AccessTools.FieldRef<CarryHotbarHud, RectTransform> HudRoot = AccessTools.FieldRefAccess<CarryHotbarHud, RectTransform>("root");
        private TMP_Text count, title;
        private Image picture, face;
        private RectTransform cell;
        private CanvasGroup border;
        private bool hudOff, shown;
        private float scaleFrom = 1f, since;

        private static void AfterHotbar(CarryHotbarHud __instance, PlayerRef player, bool visible)
        {
            if (!visible || I == null || !I.safe || I.hudOff) return;
            try { I.Display(__instance, player); } catch (Exception e) { L.LogWarning("Crate display: " + e.Message); I.hudOff = true; }
        }

        private void Display(CarryHotbarHud hud, PlayerRef player)
        {
            RectTransform root = HudRoot(hud);
            if (cell == null || cell.parent != root)
            {
                cell = StoreUi.Rect("Tikiz crate", root, new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(112f, 96f), new Vector2(72f, 8f));
                face = StoreUi.Surface(cell, new Color(1f, 1f, 1f, 0.1f));
                RectTransform frame = StoreUi.Rect("Selection border", cell, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                StoreUi.Fill(frame);
                border = frame.gameObject.AddComponent<CanvasGroup>();
                border.blocksRaycasts = false; border.interactable = false;
                Edge(frame, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -1f), Vector2.zero);
                Edge(frame, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, 1f));
                Edge(frame, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(1f, 0f));
                Edge(frame, new Vector2(1f, 0f), Vector2.one, new Vector2(-1f, 0f), Vector2.zero);
                RectTransform pic = StoreUi.Rect("Item picture", cell, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(52f, 36f), new Vector2(3f, 2f));
                picture = pic.gameObject.AddComponent<Image>(); picture.preserveAspect = true; picture.raycastTarget = false;
                TMP_Text k = Put(cell, "Key", KeyText(key.Value), new Vector2(0f, 1f), new Vector2(5f, -2f), new Vector2(40f, 22f), TextAlignmentOptions.TopLeft);
                key.SettingChanged += delegate { if (k != null) k.text = KeyText(key.Value); };
                count = Put(cell, "Count", "", Vector2.one, new Vector2(-5f, -2f), new Vector2(64f, 22f), TextAlignmentOptions.TopRight);
                title = Put(cell, "Name", "", new Vector2(0.5f, 0f), new Vector2(0f, 3f), new Vector2(104f, 28f), TextAlignmentOptions.Center);
                shown = false;
            }
            List<CarriedObject> inside = Inside(player);
            bool show = Ready && (Usable || inside.Count > 0);
            if (cell.gameObject.activeSelf != show) cell.gameObject.SetActive(show);
            if (!show) return;
            string t = inside.Count + " / " + Size;
            if (count.text != t) count.text = t;
            // Not only when the tile is made: the language can change while the game runs
            string n = T("KISTE", "CRATE");
            if (title.text != n) title.text = n;
            CarriedObject held = CarriedObject.CarriedByPlayer(player);
            CarriedObject top = InCrate(held, player) ? held : Pick(player, lastPart);
            Sprite s = top != null && top.InventoryPicture != null ? top.InventoryPicture : Icon.Crate;
            if (picture.sprite != s) picture.sprite = s;
            picture.enabled = s != null;
            picture.color = s == Icon.Crate ? new Color(1f, 1f, 1f, 0.7f) : Color.white;
            // Same look and bounce as the nine places of the game
            if (shown != active) { shown = active; scaleFrom = cell.localScale.x; since = Time.unscaledTime; }
            face.color = new Color(1f, 1f, 1f, active ? 0.24f : 0.1f);
            border.alpha = active ? 0.85f : 0.26f;
            float u = Mathf.Clamp01((Time.unscaledTime - since) / 0.28f) - 1f;
            cell.localScale = Vector3.one * Mathf.LerpUnclamped(scaleFrom, active ? 1.18f : 1f, 1f + 2.4f * u * u * u + 1.4f * u * u);
        }

        private static void Edge(RectTransform parent, Vector2 min, Vector2 max, Vector2 a, Vector2 b)
        {
            RectTransform r = StoreUi.Rect("Edge", parent, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            r.anchorMin = min; r.anchorMax = max; r.offsetMin = a; r.offsetMax = b;
            StoreUi.Surface(r, new Color(1f, 1f, 1f, 0.9f));
        }

        private static TMP_Text Put(RectTransform parent, string name, string value, Vector2 anchor, Vector2 pos, Vector2 size, TextAlignmentOptions align)
        {
            TMP_Text t = StoreUi.Text(name, parent, value, 16, bold: true);
            RectTransform r = t.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = anchor;
            r.anchoredPosition = pos; r.sizeDelta = size;
            t.margin = Vector4.zero; t.enableAutoSizing = false; t.textWrappingMode = TextWrappingModes.NoWrap; t.alignment = align; t.raycastTarget = false;
            return t;
        }

        // ---------------------------------------------------------------- Window
        // Ten places of the crate and the eight of the game, one item each. Items are dragged with the mouse.
        private const int Columns = 5;
        private const float TileW = 176f, TileH = 148f, Gap = 12f;

        private sealed class Tile { internal RectTransform Rect; internal int Slot; internal CarriedObject Item; internal Image Face; internal bool Lifted; internal readonly List<GameObject> Content = new List<GameObject>(); }

        private Canvas canvas;
        private RectTransform panel, ghost;
        private readonly List<Tile> tiles = new List<Tile>();
        private PlayerController captured;
        private Tile pressed;
        private Vector2 pressedAt;
        private string state, message = "";
        private float messageUntil;
        private TMP_Text note;
        private bool dropping;

        private bool MenuOpen { get { return canvas != null; } }

        private void OpenMenu(PlayerRef p)
        {
            captured = Me;
            captured.SetUiCapture(this, true);
            canvas = StoreUi.Canvas("Tikiz crate window", 108);
            RectTransform back = StoreUi.Rect("Modal scrim", canvas.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            StoreUi.Fill(back);
            StoreUi.Surface(back, new Color(0f, 0f, 0f, 0.55f), true);
            state = null; message = "";
            Draw(p);
        }

        private void CloseMenu()
        {
            if (canvas == null) return;
            Destroy(canvas.gameObject);
            canvas = null; panel = null; note = null; ghost = null; pressed = null; tiles.Clear();
            // One frame later, so the same Esc does not open the pause menu as well
            StartCoroutine(Release(captured));
            captured = null;
        }

        private IEnumerator Release(PlayerController c)
        {
            yield return null;
            if (c != null && !MenuOpen) c.SetUiCapture(this, false);
        }

        private static string NameOf(CarriedObject c) { return c != null && c.TryGetComponent<StockBox>(out StockBox b) && b.Contents != null ? CommerceText.Product(b.Contents) : ""; }

        private static string State(PlayerRef p)
        {
            var s = new System.Text.StringBuilder();
            foreach (CarriedObject c in CarriedObject.All()) if (c != null && c.IsOwnedBy(p)) s.Append(c.SlotIndex).Append(':').Append(PartOf(c)).Append(c.IsCarriedBy(p) ? "* " : " ");
            return s.ToString();
        }

        private void Draw(PlayerRef p)
        {
            EndDrag();
            if (panel != null) Destroy(panel.gameObject);
            tiles.Clear();
            state = State(p);
            float w = Columns * TileW + (Columns - 1) * Gap, h = 92f + 2f * TileH + Gap + 44f + 112f + 92f;
            panel = StoreUi.Rect("Panel", canvas.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(w + 64f, h), Vector2.zero);
            StoreUi.Surface(panel, TerminalUi.Theme.Surface, true);
            Text(panel, T("Tragekiste", "Carry crate"), 30, true, 32f, 20f, 400f, 44f, TextAlignmentOptions.MidlineLeft);
            Text(panel, Inside(p).Count + " / " + Size, 24, true, w + 32f - 160f, 20f, 160f, 44f, TextAlignmentOptions.MidlineRight);
            for (int i = 0; i < Size; i++)
                Make(p, First + i, 32f + i % Columns * (TileW + Gap), 92f + i / Columns * (TileH + Gap), TileW, TileH, "");
            float y = 92f + 2f * TileH + Gap;
            Text(panel, T("Deine acht Plätze", "Your eight places"), 18, true, 32f, y + 10f, w, 28f, TextAlignmentOptions.MidlineLeft);
            float sw = (w - 7 * Gap) / 8f;
            for (int s = 0; s < 8; s++) Make(p, s, 32f + s * (sw + Gap), y + 44f, sw, 100f, (s + 1).ToString());
            note = Text(panel, "", 18, false, 32f, y + 156f, w, 64f, TextAlignmentOptions.MidlineLeft);
            Hint();
        }

        private void Hint()
        {
            if (note == null) return;
            note.text = Time.unscaledTime < messageUntil && message.Length > 0 ? message : T("Ziehen: auf einen anderen Platz, aus dem Fenster heraus auf den Boden.  Klick in der Kiste: in die Hand.\n1 bis 8: in diesen Platz.  G: auf den Boden.  ", "Drag: to another place, out of the window onto the floor.  Click in the crate: into the hand.\n1 to 8: into that place.  G: onto the floor.  ") + KeyText(key.Value) + T(" oder Esc: schließen.", " or Esc: close.");
        }

        private static TMP_Text Text(RectTransform parent, string value, int size, bool bold, float x, float y, float w, float h, TextAlignmentOptions align)
        {
            TMP_Text t = StoreUi.Text("Text", parent, value, size, bold);
            t.text = value;
            RectTransform r = t.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -y); r.sizeDelta = new Vector2(w, h);
            t.margin = Vector4.zero; t.alignment = align; t.richText = false;
            t.enableAutoSizing = true; t.fontSizeMax = size; t.fontSizeMin = Mathf.Max(12f, size * 0.7f); t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        private void Make(PlayerRef p, int slot, float x, float y, float w, float h, string corner)
        {
            CarriedObject item = CarriedObject.InCarrySlot(p, slot);
            RectTransform r = StoreUi.Rect("Place " + slot, panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(w, h), new Vector2(x, -y));
            Image face = StoreUi.Surface(r, TerminalUi.Theme.SurfaceRaised, false);
            var tile = new Tile { Rect = r, Slot = slot, Item = item, Face = face };
            if (item != null && item.InventoryPicture != null) tile.Content.Add(Picture(r, item, w - 40f, h - 70f, -14f));
            if (corner.Length > 0) Text(r, corner, 18, true, 8f, 4f, w - 16f, 26f, TextAlignmentOptions.TopLeft);
            if (item != null && item.IsCarriedBy(p)) tile.Content.Add(Text(r, T("in der Hand", "in hand"), 14, true, 8f, 4f, w - 16f, 22f, TextAlignmentOptions.TopRight).gameObject);
            string name = NameOf(item);
            if (name.Length > 0) tile.Content.Add(Text(r, name, 16, false, 8f, h - 50f, w - 16f, 46f, TextAlignmentOptions.Center).gameObject);
            tiles.Add(tile);
            Paint(tile, false);
        }

        private static GameObject Picture(RectTransform parent, CarriedObject item, float w, float h, float y)
        {
            RectTransform r = StoreUi.Rect("Picture", parent, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(w, h), new Vector2(0f, y));
            Image i = r.gameObject.AddComponent<Image>();
            i.sprite = item.InventoryPicture; i.preserveAspect = true; i.raycastTarget = false;
            return r.gameObject;
        }

        // While it is dragged, the place it came from is empty
        private static void Lift(Tile t, bool up)
        {
            if (t == null) return;
            t.Lifted = up;
            foreach (GameObject g in t.Content) if (g != null) g.SetActive(!up);
        }

        private static void Paint(Tile t, bool over)
        {
            Color c = over ? TerminalUi.Theme.SurfaceHover : TerminalUi.Theme.SurfaceRaised;
            c.a = (t.Item != null && !t.Lifted) || over ? 1f : 0.45f;
            t.Face.color = c;
        }

        private void Say(string t) { message = t; messageUntil = Time.unscaledTime + 4f; Hint(); }

        private Tile At(Vector2 m)
        {
            foreach (Tile t in tiles) if (t.Rect != null && RectTransformUtility.RectangleContainsScreenPoint(t.Rect, m, null)) return t;
            return null;
        }

        private static bool Alive(CarriedObject c, PlayerRef p) { return c != null && c.Object != null && c.Object.IsValid && c.IsOwnedBy(p); }

        // Into another place, what lies there changes places with it
        private void Swap(Tile from, int to, PlayerRef p)
        {
            CarriedObject a = from.Item, b = CarriedObject.InCarrySlot(p, to);
            if (from.Slot == to || !Alive(a, p) || a.SlotIndex != from.Slot) return;
            SetSlot.Invoke(a, new object[] { to });
            Stow(a, p, to);
            if (b != null) { SetSlot.Invoke(b, new object[] { from.Slot }); Stow(b, p, from.Slot); }
        }

        // Only an item of the crate may stay in the hand while the crate is selected
        private static void Stow(CarriedObject c, PlayerRef p, int slot)
        {
            if (slot >= First || !c.IsCarriedBy(p)) return;
            SetSelected.Invoke(c, new object[] { (NetworkBool)false });
            Visuals.Invoke(c, new object[] { true });
        }

        private void EndDrag()
        {
            if (ghost != null) Destroy(ghost.gameObject);
            ghost = null;
            Lift(pressed, false);
            pressed = null;
        }

        private void Mouse_(PlayerRef p)
        {
            Mouse m = Mouse.current;
            if (m == null) return;
            Vector2 at = m.position.ReadValue();
            Tile over = At(at);
            foreach (Tile t in tiles) Paint(t, t == over && (ghost != null || t.Item != null));
            if (m.leftButton.wasPressedThisFrame) { pressed = over != null && Alive(over.Item, p) ? over : null; pressedAt = at; return; }
            if (pressed == null) return;
            if (ghost == null && m.leftButton.isPressed && (at - pressedAt).magnitude > 10f)
            {
                ghost = StoreUi.Rect("Dragged", canvas.transform, Vector2.zero, new Vector2(0.5f, 0.5f), new Vector2(120f, 92f), Vector2.zero);
                Lift(pressed, true);
                if (pressed.Item.InventoryPicture != null) Picture(ghost, pressed.Item, 120f, 92f, 0f); else StoreUi.Surface(ghost, TerminalUi.Theme.SurfaceHover, false);
            }
            if (ghost != null) ghost.position = at;
            if (!m.leftButton.wasReleasedThisFrame && m.leftButton.isPressed) return;
            Tile from = pressed;
            bool dragged = ghost != null, inside = panel != null && RectTransformUtility.RectangleContainsScreenPoint(panel, at, null);
            EndDrag();
            if (!Alive(from.Item, p) || from.Item.SlotIndex != from.Slot) return;
            if (!dragged)
            {
                if (from.Slot >= First) { active = true; Hold(from.Item, p); CloseMenu(); }
                return;
            }
            if (over != null) Swap(from, over.Slot, p);
            else if (!inside) { Lift(from, true); StartCoroutine(Drop(from.Item, p)); }
        }

        private void Menu(PlayerRef p)
        {
            PlayerController me = Me;
            if (me != captured || me.InBenchMode || me.InTerminalMode || me.InCardEntry) { CloseMenu(); return; }
            Keyboard k = Keyboard.current;
            if (!dropping)
            {
                if (k != null && (k.escapeKey.wasPressedThisFrame || k[key.Value].wasPressedThisFrame)) { SettingsPanel.ConsumeInput(); CloseMenu(); return; }
                Mouse_(p);
                if (!MenuOpen) return;
                Tile t = ghost == null && Mouse.current != null ? At(Mouse.current.position.ReadValue()) : null;
                if (k != null && t != null && Alive(t.Item, p) && t.Item.SlotIndex == t.Slot)
                {
                    for (int s = 0; s < 8; s++) if (k[(Key)((int)Key.Digit1 + s)].wasPressedThisFrame) { Swap(t, s, p); break; }
                    if (StoreControls.Pressed("Drop")) StartCoroutine(Drop(t.Item, p));
                }
            }
            if (ghost == null && !dropping && State(p) != state) Draw(p);
            else if (message.Length > 0 && Time.unscaledTime >= messageUntil) { message = ""; Hint(); }
        }

        // The game drops what is in the hand, and the hand needs a moment to hold it
        private IEnumerator Drop(CarriedObject c, PlayerRef p)
        {
            dropping = true;
            CarriedObject before = CarriedObject.CarriedByPlayer(p);
            int keep = before != null && before != c ? PartOf(before) : PartOf(c);
            if (Alive(c, p))
            {
                Hold(c, p);
                float end = Time.unscaledTime + 0.15f;
                while (Time.unscaledTime < end) yield return null;
                if (Ready && Alive(c, p))
                {
                    if (c.ValidateDrop(p, out string why)) c.RequestDrop(); else Say(why);
                    // Not dropped and back in one of the eight places: out of the hand again
                    if (Alive(c, p)) Stow(c, p, c.SlotIndex);
                    if (Alive(before, p) && before != c) Hold(before, p);
                    lastPart = keep;
                }
            }
            dropping = false;
            // Dropped or not, the places show what is really there
            if (MenuOpen) state = null;
        }
    }
}