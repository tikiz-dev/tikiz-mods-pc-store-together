using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Parts;
using PcStore.Shop;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.StockManager
{
    // Sorting on the supplier page where stock is ordered. The game has a sort menu there but hides it.
    // We show it again and add two ways: by tier (cheap to high end) and by brand.
    internal static class SortMenu
    {
        internal static ConfigEntry<bool> on;
        private const int Tier = 5, Brand = 6;
        private static readonly AccessTools.FieldRef<StoreSiteController, TMP_Dropdown> Dropdown = AccessTools.FieldRefAccess<StoreSiteController, TMP_Dropdown>("sortDropdown");
        private static readonly System.Reflection.FieldInfo SortField = AccessTools.Field(typeof(StoreSiteController), "sort");
        private static readonly AccessTools.FieldRef<StoreSiteController, ShopOsBootstrap> Os = AccessTools.FieldRefAccess<StoreSiteController, ShopOsBootstrap>("os");

        internal static void Init(ConfigFile config, Harmony h)
        {
            on = config.Entry("Ordering", "SortMenu", true, "Sortieren beim Bestellen", "Sorting when ordering", help: "Ein Menü zum Sortieren im Großhandel (empfohlen, Preis, Marge, Name, Stufe, Marke) und im Teileladen (Lizenz, Preis, Name, Marke).|A sort menu in the stock store (featured, price, margin, name, tier, brand) and in the parts store (licence, price, name, brand).");
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreSiteController), "WireChrome"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterWire)));
                h.Patch(AccessTools.Method(typeof(StoreSiteController), "RefreshSortLanguage"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterLanguage)));
                h.Patch(AccessTools.Method(typeof(StoreSiteController), "SortProducts"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterSort)));
                // The list of the game's dropdown stays empty (probably why the game hides it): our own list instead
                h.Patch(AccessTools.Method(typeof(TMP_Dropdown), "Show"), prefix: new HarmonyMethod(typeof(SortMenu), nameof(BeforeShow)));
                on.SettingChanged += delegate { Show(); };
                InitParts(h);
            }
            catch (Exception e) { Plugin.L.LogWarning("Sort menu not possible: " + e.Message); }
        }

        private static void AfterWire(StoreSiteController __instance)
        {
            try
            {
                TMP_Dropdown d = Dropdown(__instance);
                if (d == null) return;
                mine.Add(d);
                if (d.options.Count == 5) d.AddOptions(new List<string> { T("Stufe", "Tier"), T("Marke", "Brand") });
                d.gameObject.SetActive(on.Value);
            }
            catch (Exception e) { Plugin.L.LogWarning("Sort menu: " + e.Message); }
        }

        private static void AfterLanguage(StoreSiteController __instance)
        {
            TMP_Dropdown d = Dropdown(__instance);
            if (d == null || d.options.Count < 7) return;
            d.options[Tier].text = T("Stufe", "Tier");
            d.options[Brand].text = T("Marke", "Brand");
            d.RefreshShownValue();
        }

        // Switched on or off in the settings: every open supplier page follows
        private static void Show()
        {
            foreach (StoreSiteController s in UnityEngine.Resources.FindObjectsOfTypeAll<StoreSiteController>())
            {
                TMP_Dropdown d = s != null ? Dropdown(s) : null;
                if (d == null) continue;
                if (!on.Value && Convert.ToInt32(SortField.GetValue(s)) != 0) { d.value = 0; }
                d.gameObject.SetActive(on.Value);
            }
        }

        private static void AfterSort(StoreSiteController __instance, List<PartDefinition> __0)
        {
            int s = Convert.ToInt32(SortField.GetValue(__instance));
            if (s != Tier && s != Brand || __0 == null) return;
            ShopOsBootstrap os = Os(__instance);
            Func<PartDefinition, long> price = delegate (PartDefinition p) { try { return os != null && os.Progress != null ? os.Progress.BoxCostCents(p) : p.basePrice; } catch (Exception) { return p.basePrice; } };
            Comparison<PartDefinition> byTier = delegate (PartDefinition a, PartDefinition b)
            {
                int c = a.marketTier.CompareTo(b.marketTier);
                return c != 0 ? c : price(a).CompareTo(price(b));
            };
            if (s == Tier) __0.Sort(byTier);
            else __0.Sort(delegate (PartDefinition a, PartDefinition b)
            {
                int c = string.Compare(a.brand ?? "", b.brand ?? "", StringComparison.CurrentCultureIgnoreCase);
                return c != 0 ? c : byTier(a, b);
            });
        }

        // ---------------------------------------------------------------- Own list under the menu
        private static GameObject list;
        private static RectTransform anchor;

        // The sort menus of the supplier pages, remembered when the page wires them
        private static readonly HashSet<TMP_Dropdown> mine = new HashSet<TMP_Dropdown>();

        private static bool Ours(TMP_Dropdown d) { mine.RemoveWhere(x => x == null); return d != null && mine.Contains(d); }

        private static bool BeforeShow(TMP_Dropdown __instance)
        {
            if (!on.Value || !Ours(__instance)) return true;
            try
            {
                if (list != null) { Close(); return false; }
                var labels = new List<string>();
                foreach (TMP_Dropdown.OptionData o in __instance.options) labels.Add(o.text);
                TMP_Dropdown d = __instance;
                Open((RectTransform)d.transform, labels, d.value, delegate (int i) { if (d != null) d.value = i; }, d.gameObject.layer);
            }
            catch (Exception e) { Plugin.L.LogWarning("Sort list: " + e.Message); Close(); }
            return false;
        }

        // A list of choices right under a control, in the colours of the shop pages
        private static void Open(RectTransform at, List<string> labels, int current, Action<int> pick, int layer)
        {
            Close();
            float w = Mathf.Max(220f, at.rect.width), row = 44f;
            int n = labels.Count;
            list = new GameObject("Tikiz sort list", typeof(RectTransform));
            anchor = at;
            var r = (RectTransform)list.transform;
            r.SetParent(at, false);
            r.anchorMin = r.anchorMax = new Vector2(1f, 0f); r.pivot = new Vector2(1f, 1f);
            r.anchoredPosition = new Vector2(0f, -6f); r.sizeDelta = new Vector2(w, n * row + 12f);
            list.AddComponent<LayoutElement>().ignoreLayout = true;
            Canvas c = list.AddComponent<Canvas>(); c.overrideSorting = true; c.sortingOrder = 32000;
            list.AddComponent<GraphicRaycaster>();
            Image back = list.AddComponent<Image>();
            ShopOs.Round(back, ShopPage.Surface, 10f);
            Outline edge = list.AddComponent<Outline>(); edge.effectColor = new Color(0f, 0f, 0f, 0.35f); edge.effectDistance = new Vector2(1f, -1f);
            for (int i = 0; i < n; i++)
            {
                int one = i;
                Button b = StoreUi.Button(r, "Sort " + i, labels[i], delegate { Close(); pick(one); }, w - 12f);
                var br = (RectTransform)b.transform;
                br.anchorMin = br.anchorMax = br.pivot = new Vector2(0f, 1f);
                br.anchoredPosition = new Vector2(6f, -6f - i * row); br.sizeDelta = new Vector2(w - 12f, row - 4f);
                bool now = i == current;
                TerminalUi.Desktop.StyleButton(b, now ? ShopPage.Apricot : ShopPage.Raised, now);
                foreach (TMP_Text t in b.GetComponentsInChildren<TMP_Text>(true)) { t.fontSize = 18f; t.enableAutoSizing = false; t.color = now ? Color.white : ShopPage.Text; }
            }
            Layer(list, layer);
            opened = Time.frameCount;
        }

        private static int opened = -10;

        // New objects start on the default layer, the camera of the terminal only draws the layer of its own UI
        private static void Layer(GameObject g, int layer) { foreach (Transform t in g.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer; }

        internal static void Close()
        {
            if (list != null) UnityEngine.Object.Destroy(list);
            list = null; anchor = null;
        }

        // Closes when the page goes away or the player clicks somewhere else
        internal static void Tick()
        {
            if (list == null) return;
            if (anchor == null || !anchor.gameObject.activeInHierarchy || !list.activeInHierarchy) { Close(); return; }
            // The click that opened the list must not close it again
            if (Time.frameCount - opened < 3) return;
            Mouse m = Mouse.current;
            if (m == null || !m.leftButton.wasPressedThisFrame) return;
            Vector2 p = m.position.ReadValue();
            Canvas near = anchor.GetComponentInParent<Canvas>(); Canvas root = near != null ? near.rootCanvas : null;
            Camera cam = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
            if (!RectTransformUtility.RectangleContainsScreenPoint((RectTransform)list.transform, p, cam) && !RectTransformUtility.RectangleContainsScreenPoint(anchor, p, cam)) Close();
        }

        // ---------------------------------------------------------------- Parts store (single components for the workshop)
        // The game lists the parts by licence and price. A button beside the search field sorts them otherwise.
        private static int partsSort;
        private static readonly System.Reflection.FieldInfo Cards = AccessTools.Field(typeof(PcPartsStoreApp), "cards");
        private static readonly AccessTools.FieldRef<PcPartsStoreApp, RectTransform> SearchRoot = AccessTools.FieldRefAccess<PcPartsStoreApp, RectTransform>("searchRoot");
        private static readonly AccessTools.FieldRef<PcPartsStoreApp, ShopProgress> PartsShop = AccessTools.FieldRefAccess<PcPartsStoreApp, ShopProgress>("shop");
        private static readonly Dictionary<PcPartsStoreApp, Button> partsButtons = new Dictionary<PcPartsStoreApp, Button>();
        private static Type cardType;
        private static System.Reflection.FieldInfo CardRoot, CardId;

        internal static void InitParts(Harmony h)
        {
            try
            {
                cardType = AccessTools.Inner(typeof(PcPartsStoreApp), "Card");
                CardRoot = AccessTools.Field(cardType, "Root"); CardId = AccessTools.Field(cardType, "Id");
                h.Patch(AccessTools.Method(typeof(PcPartsStoreApp), "LayoutStorefront"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterPartsLayout)));
                h.Patch(AccessTools.Method(typeof(PcPartsStoreApp), "Refresh"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterPartsRefresh)));
            }
            catch (Exception e) { Plugin.L.LogWarning("Sorting in the parts store not possible: " + e.Message); }
        }

        private static List<string> PartsLabels()
        {
            return new List<string> { T("Lizenz", "Licence"), T("Preis aufsteigend", "Price: low to high"), T("Preis absteigend", "Price: high to low"), T("Name", "Name"), T("Marke", "Brand") };
        }

        private static string PartsCaption() { return T("Sortieren: ", "Sort: ") + PartsLabels()[partsSort]; }

        private static void AfterPartsLayout(PcPartsStoreApp __instance)
        {
            try
            {
                RectTransform search = SearchRoot(__instance);
                if (search == null) return;
                partsButtons.TryGetValue(__instance, out Button b);
                if (!on.Value) { if (b != null) b.gameObject.SetActive(false); search.offsetMin = new Vector2(0f, search.offsetMin.y); search.offsetMax = new Vector2(0f, search.offsetMax.y); return; }
                const float w = 300f;
                if (b == null)
                {
                    PcPartsStoreApp app = __instance;
                    b = StoreUi.Button(search.parent, "Tikiz parts sort", PartsCaption(), delegate
                    {
                        Button me = partsButtons.TryGetValue(app, out Button x) ? x : null;
                        if (me == null) return;
                        if (list != null && anchor == (RectTransform)me.transform) { Close(); return; }
                        Open((RectTransform)me.transform, PartsLabels(), partsSort, delegate (int i) { partsSort = i; app.SendMessage("Refresh", true, SendMessageOptions.DontRequireReceiver); Repaint(app); }, me.gameObject.layer);
                    }, w);
                    partsButtons[__instance] = b;
                    TerminalUi.Desktop.StyleButton(b, ShopPage.Raised, false);
                    Layer(b.gameObject, __instance.gameObject.layer);
                }
                b.gameObject.SetActive(true);
                foreach (TMP_Text t in b.GetComponentsInChildren<TMP_Text>(true)) { t.text = PartsCaption(); t.fontSize = 18f; t.enableAutoSizing = false; t.color = ShopPage.Text; }
                var r = (RectTransform)b.transform;
                r.anchorMin = r.anchorMax = new Vector2(1f, 1f); r.pivot = new Vector2(1f, search.pivot.y);
                r.anchoredPosition = new Vector2(0f, search.anchoredPosition.y); r.sizeDelta = new Vector2(w, search.rect.height > 0f ? search.rect.height : 48f);
                search.offsetMin = new Vector2(0f, search.offsetMin.y); search.offsetMax = new Vector2(-(w + 12f), search.offsetMax.y);
                ShowWithSearch(__instance);
            }
            catch (Exception e) { Plugin.L.LogWarning("Parts sort button: " + e.Message); }
        }

        // On the page with the build plans the game hides its search field: the sort button goes with it
        private static void ShowWithSearch(PcPartsStoreApp app)
        {
            if (!partsButtons.TryGetValue(app, out Button b) || b == null) return;
            RectTransform search = SearchRoot(app);
            bool show = on.Value && search != null && search.gameObject.activeSelf;
            if (!show && list != null && anchor == (RectTransform)b.transform) Close();
            if (b.gameObject.activeSelf != show) b.gameObject.SetActive(show);
        }

        private static void Repaint(PcPartsStoreApp app)
        {
            if (partsButtons.TryGetValue(app, out Button b) && b != null) foreach (TMP_Text t in b.GetComponentsInChildren<TMP_Text>(true)) t.text = PartsCaption();
        }

        // The game fills its cards in its own order. Here the cards are put into the chosen order in the grid.
        private static void AfterPartsRefresh(PcPartsStoreApp __instance)
        {
            try
            {
                ShowWithSearch(__instance);
                var all = Cards.GetValue(__instance) as System.Collections.IList;
                ShopProgress shop = PartsShop(__instance);
                if (all == null || shop == null || shop.Parts == null) return;
                var shown = new List<object>();
                foreach (object c in all) { var root = CardRoot.GetValue(c) as RectTransform; if (root != null && root.gameObject.activeSelf) shown.Add(c); }
                if (on.Value && partsSort != 0)
                {
                    var start = new Dictionary<object, int>();
                    foreach (object c in shown) start[c] = start.Count;
                    Func<object, PartDefinition> part = c => shop.Parts.GetOrNull((int)CardId.GetValue(c));
                    shown.Sort((x, y) =>
                    {
                        PartDefinition a = part(x), b = part(y);
                        int r = 0;
                        if (a != null && b != null)
                        {
                            if (partsSort == 1) r = a.workshopPriceCents.CompareTo(b.workshopPriceCents);
                            else if (partsSort == 2) r = b.workshopPriceCents.CompareTo(a.workshopPriceCents);
                            else if (partsSort == 3) r = string.Compare(a.displayName ?? "", b.displayName ?? "", StringComparison.CurrentCultureIgnoreCase);
                            else { r = string.Compare(a.brand ?? "", b.brand ?? "", StringComparison.CurrentCultureIgnoreCase); if (r == 0) r = a.workshopPriceCents.CompareTo(b.workshopPriceCents); }
                        }
                        return r != 0 ? r : start[x].CompareTo(start[y]);
                    });
                }
                for (int i = 0; i < shown.Count; i++) ((RectTransform)CardRoot.GetValue(shown[i])).SetSiblingIndex(i);
            }
            catch (Exception e) { Plugin.L.LogWarning("Parts sort: " + e.Message); }
        }
    }
}