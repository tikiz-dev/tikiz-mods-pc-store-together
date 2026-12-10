using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Parts;
using PcStore.World;
using TMPro;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.PriceTags
{
    // Bigger, easier to read price tags on the sales shelves (wish from the Steam forum, December 2026: "the price tag and wording
    // needs to be bigger or at least give us an option to resize them").
    // The tags are part of every shelf model; the shelf finds them per slot (ShelfDefinition.ResolveBarcode) when it binds its labels
    // (ShelfView.BindLabels) and only writes price, name and brand into them. This mod scales each tag, but never so far that it
    // would reach the tag of the next slot, can bold the price, and can give the tags another colour.
    [BepInPlugin("tikiz.pricetags", "Tikiz Price Tags", "1.4.4.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        private static ManualLogSource L;
        private static ConfigEntry<string> size, colour;
        private static ConfigEntry<bool> bold;
        // The size of every tag as the shelf model brings it
        private static readonly Dictionary<Transform, Vector3> original = new Dictionary<Transform, Vector3>();
        private static readonly Dictionary<Transform, Vector3> place = new Dictionary<Transform, Vector3>();
        private static readonly Dictionary<TMP_Text, FontStyles> originalStyle = new Dictionary<TMP_Text, FontStyles>();
        private static readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private float applyAt = -1f;

        private static string[] Sizes() { return new[] { "100", "125", "150", "175", "200" }; }
        private static string[] Colours() { return new[] { "game", "yellow", "dark" }; }

        private void Awake()
        {
            I = this; L = Logger;
            size = Config.Entry("Tags", "Size", "150", "Größe der Preisschilder", "Size of the price tags", null, (Func<string[]>)Sizes, help: "Größer, aber nie so weit, dass ein Schild ins Nachbarfach ragt: an schmalen Fächern bleibt es kleiner.|Bigger, but never so far that a tag reaches into the next slot: at narrow slots it stays smaller.", names: "100=Wie im Spiel/Like the game;*=# %/# %");
            bold = Config.Entry("Tags", "BoldPrice", true, "Preis fett", "Bold price", help: "Der Preis steht fett auf dem Schild.|The price is printed in bold.");
            colour = Config.Entry("Tags", "Colour", "game", "Farbe der Schilder", "Colour of the tags", null, (Func<string[]>)Colours, help: "Weiß wie im Spiel, gelb wie ein Angebotsschild oder dunkel mit heller Schrift.|White like the game, yellow like a deal tag, or dark with light text.", names: "game=Weiß (Spiel)/White (game);yellow=Gelb/Yellow;dark=Dunkel/Dark");
            size.SettingChanged += delegate { applyAt = Time.unscaledTime + 0.2f; };
            bold.SettingChanged += delegate { applyAt = Time.unscaledTime + 0.2f; };
            colour.SettingChanged += delegate { applyAt = Time.unscaledTime + 0.2f; };
            var h = new Harmony("tikiz.pricetags");
            try { h.Patch(AccessTools.Method(typeof(ShelfView), "BindLabels"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBind))); }
            catch (Exception e) { L.LogWarning("Price tags not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Price Tags ready");
        }

        private static bool On { get { return I != null && I.enabled; } }

        private void OnSwitch(bool on) { applyAt = Time.unscaledTime; }

        // After a change in the settings (or switching the mod off and on) every shelf in the shop is done again, once
        private void Update()
        {
            if (applyAt < 0f || Time.unscaledTime < applyAt) return;
            applyAt = -1f;
            try
            {
                foreach (ShelfView v in UnityEngine.Object.FindObjectsByType<ShelfView>(FindObjectsSortMode.None))
                    if (v != null && v.Shelf != null && v.Shelf.Definition != null) Apply(v, v.Shelf.Definition);
            }
            catch (Exception e) { L.LogWarning("Price tags: " + e.Message); }
        }

        private static void AfterBind(ShelfView __instance, ShelfDefinition definition)
        {
            try { Apply(__instance, definition); } catch (Exception e) { L.LogWarning("Price tags: " + e.Message); }
        }

        private static void Apply(ShelfView view, ShelfDefinition def)
        {
            if (view == null || def == null || def.customPcDisplay || def.cartonStorage || view.ModelInstance == null) return;
            Transform model = view.ModelInstance.transform;
            var tags = new List<Transform>();
            for (int i = 0; i < def.SlotCount; i++)
            {
                Transform t = def.ResolveBarcode(model, i);
                if (t != null && !tags.Contains(t)) tags.Add(t);
            }
            if (tags.Count == 0) return;
            foreach (Transform t in tags) if (!original.ContainsKey(t)) { original[t] = t.localScale; place[t] = t.localPosition; }
            float want = On ? Number(size.Value) / 100f : 1f;
            Vector3 right = model.right;
            foreach (Transform t in tags)
            {
                // First back to the model's size, then measure there
                t.localScale = original[t];
                t.localPosition = place[t];
                float top = Backing(t).max.y;
                float factor = want;
                if (factor > 1f)
                {
                    Bounds b = Backing(t);
                    float width = Mathf.Abs(Vector3.Dot(b.size, new Vector3(Mathf.Abs(right.x), Mathf.Abs(right.y), Mathf.Abs(right.z))));
                    float height = b.size.y;
                    // The nearest tag beside it on the same board: centre to centre is the room this tag may take
                    float room = float.MaxValue;
                    foreach (Transform o in tags)
                    {
                        if (o == t) continue;
                        Vector3 d = o.position - t.position;
                        if (Mathf.Abs(d.y) > Mathf.Max(0.02f, height * 0.6f)) continue;
                        room = Mathf.Min(room, Mathf.Abs(Vector3.Dot(d, right)));
                    }
                    if (width > 0.001f && room < float.MaxValue) factor = Mathf.Clamp((room - 0.006f) / width, 1f, want);
                    else if (width <= 0.001f) factor = 1f;   // nothing to measure: leave it as it is
                }
                t.localScale = original[t] * factor;
                // The tag keeps its top edge: it grows down into the gap under the board, not up over the boxes standing on it
                if (factor > 1f) t.position += new Vector3(0f, top - Backing(t).max.y, 0f);
                Paint(t, def);
            }
        }

        // From the mesh itself: the shelf hides every tag while it binds them (ShelfView.BindLabels), and a hidden renderer reports no bounds
        private static Bounds Backing(Transform tag)
        {
            Transform back = ArtPath.FindDeep(tag, "Label backing");
            MeshFilter mf = back != null ? back.GetComponent<MeshFilter>() : null;
            if (mf == null || mf.sharedMesh == null) mf = tag.GetComponentInChildren<MeshFilter>(true);
            if (mf == null || mf.sharedMesh == null) return new Bounds(tag.position, Vector3.zero);
            Bounds local = mf.sharedMesh.bounds;
            Matrix4x4 m = mf.transform.localToWorldMatrix;
            var world = new Bounds(m.MultiplyPoint3x4(local.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = local.center + Vector3.Scale(local.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                world.Encapsulate(m.MultiplyPoint3x4(corner));
            }
            return world;
        }

        private static void Paint(Transform tag, ShelfDefinition def)
        {
            string c = On ? colour.Value : "game";
            Color paper = c == "yellow" ? new Color(1f, 0.85f, 0.18f) : c == "dark" ? new Color(0.09f, 0.1f, 0.12f) : Color.white;
            Color ink = c == "dark" ? new Color(0.96f, 0.96f, 0.94f) : new Color(0.055f, 0.07f, 0.09f);
            // Tags with the game's own component keep their colours in it (it paints them again whenever a tag is shown)
            ShelfPriceTag own = tag.GetComponentInChildren<ShelfPriceTag>(true) ?? tag.GetComponentInParent<ShelfPriceTag>();
            if (own != null)
            {
                own.paperColor = paper; own.textColor = ink;
                own.Apply();
            }
            else
            {
                Transform back = ArtPath.FindDeep(tag, "Label backing");
                MeshRenderer r = back != null ? back.GetComponent<MeshRenderer>() : null;
                if (r != null) { block.Clear(); block.SetColor("_BaseColor", paper); r.SetPropertyBlock(c == "game" ? null : block); }
                foreach (TMP_Text t in tag.GetComponentsInChildren<TMP_Text>(true)) t.color = t.name == "Slot Brand" ? Color.Lerp(ink, paper, 0.3f) : ink;
            }
            foreach (TMP_Text t in tag.GetComponentsInChildren<TMP_Text>(true))
            {
                if (t.name != def.barcodePriceTextName) continue;
                if (!originalStyle.ContainsKey(t)) originalStyle[t] = t.fontStyle;
                t.fontStyle = On && bold.Value ? originalStyle[t] | FontStyles.Bold : originalStyle[t];
            }
        }

        private static int Number(string s) { int n; return int.TryParse(s, out n) ? n : 100; }
    }
}
