using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Economy;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Shop;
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
    // 1.4.4.1 (wishes on Nexus 54, December 2026): colour pairs (paper and fitting ink, so text never vanishes on its own colour),
    // the same colours for the big category signs above the shelves, the PC price tags and spec cards on the PC displays, and the
    // normal price with the change in percent on the tag when your price differs from it.
    // 1.4.5.0 (game update 16.12.2026, customers go for the slowest seller): "N d unsold" on the tag, red above the normal price.
    [BepInPlugin("tikiz.pricetags", "Tikiz Price Tags", "1.6.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        private static ManualLogSource L;
        private static ConfigEntry<string> size, colour, signColour, change, unsold;
        private static string[] UnsoldChoices() { return new[] { "off", "2", "3", "5", "7" }; }
        private float unsoldAt;
        private static ConfigEntry<bool> bold, pcTags;
        // The size of every tag as the shelf model brings it
        private static readonly Dictionary<Transform, Vector3> original = new Dictionary<Transform, Vector3>();
        private static readonly Dictionary<Transform, Vector3> place = new Dictionary<Transform, Vector3>();
        private static readonly Dictionary<TMP_Text, FontStyles> originalStyle = new Dictionary<TMP_Text, FontStyles>();
        // Colours as the game brought them, to go back to "like the game"
        private static readonly Dictionary<ShelfPriceTag, Color[]> tagColours = new Dictionary<ShelfPriceTag, Color[]>();
        private static readonly Dictionary<TMP_Text, Color> textColours = new Dictionary<TMP_Text, Color>();
        private static readonly Dictionary<TMP_Text, float> brandSize = new Dictionary<TMP_Text, float>();
        private static readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private static readonly FieldInfo LabelsField = AccessTools.Field(typeof(ShelfView), "labels");
        private float applyAt = -1f;

        private const string Backing = "Tikiz sign backing";

        private static string[] Sizes() { return new[] { "100", "125", "150", "175", "200" }; }
        // Light papers first (dark ink), then dark papers (light ink). "game" = the game's own white tag.
        private static readonly string[] Keys = { "game", "cream", "yellow", "orange", "mint", "sky", "silver", "dark", "navy", "forest", "wine", "plum" };
        private static string[] Colours() { return Keys; }
        private static string[] SignColours() { return Keys; }
        private static string[] Changes() { return new[] { "off", "discount", "both" }; }
        private const string ColourNames = "game=Weiß (Spiel)/White (game);cream=Creme/Cream;yellow=Gelb/Yellow;orange=Orange/Orange;mint=Mintgrün/Mint;sky=Hellblau/Light blue;silver=Hellgrau/Light grey;dark=Anthrazit/Charcoal;navy=Dunkelblau/Navy;forest=Dunkelgrün/Forest green;wine=Weinrot/Wine red;plum=Pflaume/Plum";

        private struct Pal { public Color Paper, Ink; public bool Dark; }

        private static Pal Palette(string k)
        {
            Color dark = new Color(0.055f, 0.07f, 0.09f), light = new Color(0.96f, 0.96f, 0.94f);
            switch (k)
            {
                case "cream": return new Pal { Paper = new Color(1f, 0.96f, 0.84f), Ink = dark };
                case "yellow": return new Pal { Paper = new Color(1f, 0.85f, 0.18f), Ink = dark };
                case "orange": return new Pal { Paper = new Color(1f, 0.62f, 0.22f), Ink = dark };
                case "mint": return new Pal { Paper = new Color(0.76f, 0.93f, 0.82f), Ink = dark };
                case "sky": return new Pal { Paper = new Color(0.76f, 0.87f, 0.98f), Ink = dark };
                case "silver": return new Pal { Paper = new Color(0.80f, 0.82f, 0.85f), Ink = dark };
                case "dark": return new Pal { Paper = new Color(0.09f, 0.1f, 0.12f), Ink = light, Dark = true };
                case "navy": return new Pal { Paper = new Color(0.07f, 0.13f, 0.30f), Ink = light, Dark = true };
                case "forest": return new Pal { Paper = new Color(0.06f, 0.24f, 0.14f), Ink = light, Dark = true };
                case "wine": return new Pal { Paper = new Color(0.36f, 0.06f, 0.11f), Ink = light, Dark = true };
                case "plum": return new Pal { Paper = new Color(0.25f, 0.11f, 0.34f), Ink = light, Dark = true };
                default: return new Pal { Paper = Color.white, Ink = dark };
            }
        }

        private void Awake()
        {
            I = this; L = Logger;
            size = Config.Entry("Tags", "Size", "150", "Größe der Preisschilder", "Size of the price tags", null, (Func<string[]>)Sizes, help: "Größer, aber nie so weit, dass ein Schild ins Nachbarfach ragt: an schmalen Fächern bleibt es kleiner.|Bigger, but never so far that a tag reaches into the next slot: at narrow slots it stays smaller.", names: "100=Wie im Spiel/Like the game;*=# %/# %");
            bold = Config.Entry("Tags", "BoldPrice", true, "Preis fett", "Bold price", help: "Der Preis steht fett auf dem Schild.|The price is printed in bold.");
            colour = Config.Entry("Tags", "Colour", "game", "Farbe der Schilder", "Colour of the tags", null, (Func<string[]>)Colours, help: "Jede Farbe bringt ihre passende Schrift mit: helle Schilder dunkle Schrift, dunkle Schilder helle Schrift.|Every colour comes with a fitting text colour: light tags dark text, dark tags light text.", names: ColourNames);
            pcTags = Config.Entry("Tags", "PcTags", true, "Auch PC-Regale", "PC displays too", help: "Preisschilder und Datenkarten an den Regalen für fertige PCs bekommen dieselbe Farbe.|Price tags and spec cards on the displays for finished PCs get the same colour.");
            signColour = Config.Entry("Signs", "Colour", "game", "Farbe der Kategorie-Schilder", "Colour of the category signs", null, (Func<string[]>)SignColours, help: "Die großen Schilder über den Regalen (Monitore, Peripherie, Individuelle PCs). Wo das Regal keine eigene Schildfläche hat, legt die Mod eine dahinter.|The big signs above the shelves (Monitors, Peripherals, Custom PCs). Where a shelf has no sign board of its own, the mod puts one behind the text.", names: ColourNames);
            change = Config.Entry("Prices", "ShowChange", "discount", "Preisänderung zeigen", "Show price change", null, (Func<string[]>)Changes, help: "Weicht dein Preis vom Normalpreis des Spiels ab, steht unten links klein der Normalpreis mit der Änderung in Prozent, bei Rabatt durchgestrichen. Statt der Marke.|If your price differs from the game's normal price, the normal price with the change in percent is shown small at the bottom left, crossed out for a discount. Instead of the brand.", names: "off=Aus/Off;discount=Nur Rabatte/Discounts only;both=Rabatte und Aufschläge/Discounts and mark-ups");
            unsold = Config.Entry("Prices", "UnsoldDays", "3", "Ladenhüter markieren", "Mark slow sellers", null, (Func<string[]>)UnsoldChoices, help: "Ein Produkt, das so viele Tage nicht verkauft wurde, bekommt unten links \"N T. unverkauft\" (die Zählung des Spiels, höchstens 7). Viele Kunden gehen gezielt zum Ladenhüter, aber nur, wenn sein Preis höchstens der Normalpreis ist: steht er darüber, wird der Hinweis rot.|A product unsold for this many days gets \"N d unsold\" at the bottom left (the game's own count, at most 7). Many customers go for the slowest seller, but only if its price is at most the normal price: above it the note turns red.", names: "off=Aus/Off;*=ab # Tagen/from # days");
            foreach (var e in new ConfigEntryBase[] { size, bold, colour, pcTags, signColour, change, unsold })
                if (e is ConfigEntry<string> s) s.SettingChanged += delegate { applyAt = Time.unscaledTime + 0.2f; };
                else if (e is ConfigEntry<bool> b) b.SettingChanged += delegate { applyAt = Time.unscaledTime + 0.2f; };
            var h = new Harmony("tikiz.pricetags");
            try { h.Patch(AccessTools.Method(typeof(ShelfView), "BindLabels"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBind))); }
            catch (Exception e) { L.LogWarning("Price tags not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(ShelfView), "SpawnModel"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterSpawn))); }
            catch (Exception e) { L.LogWarning("Sign colours not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(ShelfView), "SyncLabels"), transpiler: new HarmonyMethod(typeof(Plugin), nameof(SyncLabelsBrand))); }
            catch (Exception e) { L.LogWarning("Price change on the tags not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Price Tags ready");
        }

        private static bool On { get { return I != null && I.enabled; } }

        private void OnSwitch(bool on) { applyAt = Time.unscaledTime; }

        // After a change in the settings (or switching the mod off and on) every shelf in the shop is done again, once
        private void Update()
        {
            // The days without a sale change with the game's day and with every sale: the bottom lines again every 20 s
            if (On && unsold.Value != "off" && Time.unscaledTime >= unsoldAt)
            {
                unsoldAt = Time.unscaledTime + 20f;
                try { foreach (ShelfView v in UnityEngine.Object.FindObjectsByType<ShelfView>(FindObjectsSortMode.None)) if (v != null && v.Shelf != null && v.Shelf.Definition != null) Decorated(v); }
                catch (Exception e) { L.LogWarning("Slow sellers: " + e.Message); }
            }
            if (applyAt < 0f || Time.unscaledTime < applyAt) return;
            applyAt = -1f;
            try
            {
                foreach (ShelfView v in UnityEngine.Object.FindObjectsByType<ShelfView>(FindObjectsSortMode.None))
                {
                    if (v == null || v.Shelf == null || v.Shelf.Definition == null) continue;
                    Apply(v, v.Shelf.Definition);
                    Decorated(v);
                    Signs(v, v.Shelf.Definition);
                }
            }
            catch (Exception e) { L.LogWarning("Price tags: " + e.Message); }
        }

        private static void AfterBind(ShelfView __instance, ShelfDefinition definition)
        {
            try { Apply(__instance, definition); } catch (Exception e) { L.LogWarning("Price tags: " + e.Message); }
        }

        private static void AfterSpawn(ShelfView __instance, ShelfDefinition definition)
        {
            try { Signs(__instance, definition); } catch (Exception e) { L.LogWarning("Sign colours: " + e.Message); }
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
                float top = BackingBounds(t).max.y;
                float factor = want;
                if (factor > 1f)
                {
                    Bounds b = BackingBounds(t);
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
                if (factor > 1f) t.position += new Vector3(0f, top - BackingBounds(t).max.y, 0f);
                Paint(t, def.barcodePriceTextName, On ? colour.Value : "game");
            }
        }

        // From the mesh itself: the shelf hides every tag while it binds them (ShelfView.BindLabels), and a hidden renderer reports no bounds
        private static Bounds BackingBounds(Transform tag)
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

        private static void Paint(Transform tag, string priceName, string key)
        {
            Pal p = Palette(key);
            bool game = key == "game";
            // Tags with the game's own component keep their colours in it (it paints them again whenever a tag is shown)
            ShelfPriceTag own = tag.GetComponentInChildren<ShelfPriceTag>(true) ?? tag.GetComponentInParent<ShelfPriceTag>();
            if (own != null)
            {
                if (!tagColours.ContainsKey(own)) tagColours[own] = new[] { own.paperColor, own.textColor };
                own.paperColor = game ? tagColours[own][0] : p.Paper;
                own.textColor = game ? tagColours[own][1] : p.Ink;
                own.Apply();
            }
            else
            {
                Transform back = ArtPath.FindDeep(tag, "Label backing");
                MeshRenderer r = back != null ? back.GetComponent<MeshRenderer>() : null;
                if (r != null) { block.Clear(); block.SetColor("_BaseColor", p.Paper); r.SetPropertyBlock(game ? null : block); }
                foreach (TMP_Text t in tag.GetComponentsInChildren<TMP_Text>(true)) t.color = t.name == "Slot Brand" ? Color.Lerp(p.Ink, p.Paper, 0.3f) : p.Ink;
            }
            if (priceName == null) return;
            foreach (TMP_Text t in tag.GetComponentsInChildren<TMP_Text>(true))
            {
                if (t.name != priceName) continue;
                if (!originalStyle.ContainsKey(t)) originalStyle[t] = t.fontStyle;
                t.fontStyle = On && bold.Value ? originalStyle[t] | FontStyles.Bold : originalStyle[t];
            }
        }

        // ---- Category signs, PC price tags and spec cards

        private static void Signs(ShelfView view, ShelfDefinition def)
        {
            if (view == null || def == null || view.ModelInstance == null || def.cartonStorage || def.pcStorage) return;
            Transform model = view.ModelInstance.transform;
            string key = On ? signColour.Value : "game";
            // The paper of the price tags is the material for a sign board where the shelf has none
            Transform paper = ArtPath.FindDeep(model, "Label backing");
            Material mat = paper != null && paper.GetComponent<MeshRenderer>() != null ? paper.GetComponent<MeshRenderer>().sharedMaterial : null;
            foreach (string name in new[] { "Shelf Sign Text", "Showcase Title Text" })
            {
                Transform t = ArtPath.FindDeep(model, name);
                TMP_Text text = t != null ? t.GetComponent<TMP_Text>() : null;
                if (text != null) Sign(model, text, key, mat);
            }
            if (!def.customPcDisplay) return;
            string tagKey = On && pcTags.Value ? colour.Value : "game";
            for (int i = 1; i <= def.SlotCount; i++)
            {
                Transform tag = model.Find("Slot " + i + " Barcode");
                if (tag != null) Paint(tag, null, tagKey);
                Transform card = model.Find("Spec card " + i);
                if (card != null) Card(card, tagKey);
            }
        }

        private static void Sign(Transform model, TMP_Text text, string key, Material mat)
        {
            if (!textColours.ContainsKey(text)) textColours[text] = text.color;
            Transform header = ArtPath.FindDeep(model, "Shelf Header");
            MeshRenderer board = header != null ? header.GetComponent<MeshRenderer>() : null;
            Transform own = text.transform.Find(Backing);
            if (textPlace.ContainsKey(text)) text.transform.localPosition = textPlace[text];
            if (key == "game")
            {
                text.color = textColours[text];
                if (board != null) board.SetPropertyBlock(null);
                if (own != null) UnityEngine.Object.Destroy(own.gameObject);
                return;
            }
            Pal p = Palette(key);
            text.color = p.Ink;
            block.Clear(); block.SetColor("_BaseColor", p.Paper);
            if (board != null) { board.SetPropertyBlock(block); if (own != null) UnityEngine.Object.Destroy(own.gameObject); return; }
            if (mat == null) { text.color = textColours[text]; return; }
            // Many shelves print the sign on a board of their own model (monitor wall, peg wall). A plate of ours goes in front of that
            // board, right behind the text: the text moves 4 mm towards the viewer (it faces -Z), the plate sits 2 mm behind it.
            if (!textPlace.ContainsKey(text)) textPlace[text] = text.transform.localPosition;
            text.transform.localPosition = textPlace[text];
            text.transform.position -= text.transform.forward * 0.004f;
            if (own == null)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
                go.name = Backing;
                UnityEngine.Object.Destroy(go.GetComponent<Collider>());
                go.transform.SetParent(text.transform, false);
                own = go.transform;
            }
            var mr = own.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.SetPropertyBlock(block);
            plates[text] = "";
            Fit(text);
        }

        private static readonly Dictionary<TMP_Text, Vector3> textPlace = new Dictionary<TMP_Text, Vector3>();
        // Signs with a plate of ours and the text the plate was fitted to (the game can change the category later)
        private static readonly Dictionary<TMP_Text, string> plates = new Dictionary<TMP_Text, string>();
        private float fitAt;

        // The plate as wide as the written text plus a margin, never wider than the text area
        private static void Fit(TMP_Text text)
        {
            Transform own = text.transform.Find(Backing);
            if (own == null) return;
            plates[text] = text.text;
            text.ForceMeshUpdate();
            Rect r = text.rectTransform.rect;
            Bounds b = text.textBounds;
            float h = r.height;
            float w = b.size.x > 0.0001f ? Mathf.Min(r.width + h * 0.6f, b.size.x + h * 1.2f) : r.width + h * 0.6f;
            float cx = b.size.x > 0.0001f ? b.center.x : r.center.x;
            own.localPosition = new Vector3(cx, r.center.y, 0.002f);
            own.localRotation = Quaternion.identity;
            own.localScale = new Vector3(w, h * 1.35f, 1f);
        }

        private void LateUpdate()
        {
            if (plates.Count == 0 || Time.unscaledTime < fitAt) return;
            fitAt = Time.unscaledTime + 1f;
            var gone = new List<TMP_Text>();
            foreach (var kv in new List<KeyValuePair<TMP_Text, string>>(plates))
            {
                if (kv.Key == null || kv.Key.transform.Find(Backing) == null) { gone.Add(kv.Key); continue; }
                if (kv.Key.text != kv.Value) Fit(kv.Key);
            }
            foreach (var t in gone) plates.Remove(t);
        }

        // The spec card behind a PC: its holder carries the printed paper, the texts sit in "Card print"
        private static void Card(Transform card, string key)
        {
            bool game = key == "game";
            Pal p = Palette(key);
            Transform holder = card.Find("Holder");
            MeshRenderer r = holder != null ? holder.GetComponent<MeshRenderer>() : null;
            if (r != null) { block.Clear(); block.SetColor("_BaseColor", p.Paper); r.SetPropertyBlock(game ? null : block); }
            foreach (TMP_Text t in card.GetComponentsInChildren<TMP_Text>(true))
            {
                if (!textColours.ContainsKey(t)) textColours[t] = t.color;
                // The spec lines colour their labels grey with tags in the text; on a dark card that grey would be too faint
                t.overrideColorTags = !game && p.Dark;
                if (game) t.color = textColours[t];
                else if (t.name == "Spec Price") t.color = p.Dark ? new Color(0.62f, 0.82f, 1f) : new Color(0.03f, 0.3f, 0.55f);
                else t.color = p.Ink;
            }
        }

        // ---- The normal price on the tag
        // ShelfView.SyncLabels writes price, name and brand only when the product, the price or the language changes. Right after it
        // has written the brand, Decorate is called with the brand text and the product (both already on the stack there before).

        private static IEnumerable<CodeInstruction> SyncLabelsBrand(IEnumerable<CodeInstruction> code)
        {
            var list = new List<CodeInstruction>(code);
            FieldInfo partBrand = AccessTools.Field(typeof(PartDefinition), "brand");
            MethodInfo setText = AccessTools.PropertySetter(typeof(TMP_Text), "text");
            MethodInfo decorate = AccessTools.Method(typeof(Plugin), nameof(Decorate));
            for (int i = 3; i < list.Count - 1; i++)
            {
                if (!list[i].LoadsField(partBrand) || !list[i + 1].Calls(setText)) continue;
                // i-3 loads the label, i-2 its brand text, i-1 the product
                var add = new List<CodeInstruction> { new CodeInstruction(list[i - 3].opcode, list[i - 3].operand), new CodeInstruction(list[i - 2].opcode, list[i - 2].operand), new CodeInstruction(list[i - 1].opcode, list[i - 1].operand), new CodeInstruction(OpCodes.Call, decorate) };
                list.InsertRange(i + 2, add);
                L.LogInfo("Price change on the tags ready");
                return list;
            }
            L.LogWarning("Price change on the tags: place in ShelfView.SyncLabels not found");
            return list;
        }

        public static void Decorate(TMP_Text brand, PartDefinition part)
        {
            try
            {
                if (brand == null || part == null) return;
                if (!brandSize.ContainsKey(brand)) brandSize[brand] = brand.fontSize;
                string mode = On ? change.Value : "off";
                ShopProgress shop = StoreCareer.Instance != null ? StoreCareer.Instance.Shop : null;
                int now = shop != null ? shop.SellPriceCents(part) : 0, normal = part.basePrice;
                int pct = normal > 0 && now > 0 ? Mathf.RoundToInt((now - normal) * 100f / normal) : 0;
                bool show = mode != "off" && pct != 0 && (pct < 0 || mode == "both");
                // Slow seller (17.12.2026, game update 16.12.: customers go for the product unsold the longest, Customer.LongestWaitingProduct,
                // only at most at the normal price): the game's own count ShopGoals.DaysSinceSale, 7 = none in the week it keeps
                string slow = null;
                int from = On && unsold.Value != "off" ? Number(unsold.Value) : 0;
                if (from > 0 && shop != null)
                {
                    ShopGoals goals = StoreCareer.Instance.Goals;
                    int days = goals != null && goals.IsReady ? goals.DaysSinceSale(part.partId) : -1;
                    if (days >= from)
                    {
                        string d = days >= ShopGoals.SalesDays ? ShopGoals.SalesDays + "+" : days.ToString(Loc.Culture);
                        string txt = d + " " + Lang.T("T. unverkauft", "d unsold");
                        // above the normal price the game sends nobody for it: red, so the player sees why
                        slow = now > normal && normal > 0 ? "<color=#D42A2A><b>" + txt + "</b></color>" : "<b>" + txt + "</b>";
                    }
                }
                if (!show && slow == null)
                {
                    brand.enableAutoSizing = false; brand.fontSize = brandSize[brand];
                    if (brandWrap.TryGetValue(brand, out var was)) { brand.textWrappingMode = was.Key; brand.overflowMode = was.Value; }
                    brand.text = part.brand;
                    return;
                }
                string line = slow ?? "";
                if (show)
                {
                    string money = MoneyFormat.Localized(normal, "$", 100, Loc.Culture);
                    string ch = pct < 0 ? "<s>" + money + "</s>  <b>−" + (-pct) + " %</b>" : money + "  <b>+" + pct + " %</b>";
                    // Both in one line were too long and shrank until nobody could read them: with the note only the percent stays, the new price stands next to it
                    line = slow != null ? "<b>" + (pct < 0 ? "−" : "+") + Mathf.Abs(pct) + " %</b>  ·  " + slow : ch;
                }
                brand.text = line;
                Room(brand);
            }
            catch (Exception e) { L.LogWarning("Price change: " + e.Message); }
        }

        private static readonly Dictionary<TMP_Text, KeyValuePair<TextWrappingModes, TextOverflowModes>> brandWrap = new Dictionary<TMP_Text, KeyValuePair<TextWrappingModes, TextOverflowModes>>();
        private static readonly Dictionary<TMP_Text, TMP_Text> priceOf = new Dictionary<TMP_Text, TMP_Text>();

        // The field for the brand is narrow, a longer note wrapped in it and shrank to half its size. The line may use everything up to the price that is really written there.
        private static void Room(TMP_Text brand)
        {
            if (!brandWrap.ContainsKey(brand)) brandWrap[brand] = new KeyValuePair<TextWrappingModes, TextOverflowModes>(brand.textWrappingMode, brand.overflowMode);
            brand.enableAutoSizing = false; brand.fontSize = brandSize[brand]; brand.textWrappingMode = TextWrappingModes.NoWrap; brand.overflowMode = TextOverflowModes.Overflow;
            if (!priceOf.TryGetValue(brand, out TMP_Text price) || price == null)
            {
                for (Transform up = brand.transform.parent; up != null && price == null; up = up.parent)
                    foreach (TMP_Text t in up.GetComponentsInChildren<TMP_Text>(true)) if (t.name == "Slot Price") { price = t; break; }
                priceOf[brand] = price;
            }
            float left = brand.rectTransform.rect.xMin + brand.margin.x, room = brand.rectTransform.rect.width, need = brand.GetPreferredValues(brand.text, 100000f, 100000f).x;
            if (price != null)
            {
                price.ForceMeshUpdate(true);
                if (price.textBounds.size.x > 0f) room = Mathf.Max(room, (brand.transform.InverseTransformPoint(price.transform.TransformPoint(price.textBounds.min)).x - left) * 0.94f);
            }
            if (need > room && need > 0f) brand.fontSize = brandSize[brand] * Mathf.Max(0.55f, room / need);
        }

        // After a change in the settings: every tag on the shelf once more, with the product the shelf shows there
        private static void Decorated(ShelfView v)
        {
            if (LabelsField == null || v.Shelf == null || v.Shelf.PartCatalog == null) return;
            var list = LabelsField.GetValue(v) as IList;
            if (list == null) return;
            foreach (object o in list)
            {
                var t = o.GetType();
                var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var brand = t.GetField("brand", flags).GetValue(o) as TMP_Text;
                int id = (int)t.GetField("shownPart", flags).GetValue(o);
                if (brand != null && id != 0) Decorate(brand, v.Shelf.PartCatalog.GetOrNull(id));
            }
        }

        private static int Number(string s) { int n; return int.TryParse(s, out n) ? n : 100; }
    }
}
