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
            on = config.Entry("Ordering", "SortMenu", true, "Sortieren beim Bestellen", "Sorting when ordering", help: "Zeigt auf der Bestellseite ein Menü zum Sortieren: empfohlen, Preis, Gewinn, Name, Stufe, Marke.|Shows a sort menu on the ordering page: featured, price, margin, name, tier, brand.");
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreSiteController), "WireChrome"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterWire)));
                h.Patch(AccessTools.Method(typeof(StoreSiteController), "RefreshSortLanguage"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterLanguage)));
                h.Patch(AccessTools.Method(typeof(StoreSiteController), "SortProducts"), postfix: new HarmonyMethod(typeof(SortMenu), nameof(AfterSort)));
                // The list of the game's dropdown stays empty (probably why the game hides it): our own list instead
                h.Patch(AccessTools.Method(typeof(TMP_Dropdown), "Show"), prefix: new HarmonyMethod(typeof(SortMenu), nameof(BeforeShow)));
                on.SettingChanged += delegate { Show(); };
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
        private static TMP_Dropdown listOf;

        // The sort menus of the supplier pages, remembered when the page wires them
        private static readonly HashSet<TMP_Dropdown> mine = new HashSet<TMP_Dropdown>();

        private static bool Ours(TMP_Dropdown d) { mine.RemoveWhere(x => x == null); return d != null && mine.Contains(d); }

        private static bool BeforeShow(TMP_Dropdown __instance)
        {
            if (!on.Value || !Ours(__instance)) return true;
            try { if (list != null) Close(); else { Open(__instance); Plugin.L.LogInfo("Sort list open"); } }
            catch (Exception e) { Plugin.L.LogWarning("Sort list: " + e.Message); Close(); }
            return false;
        }

        private static void Open(TMP_Dropdown d)
        {
            var at = (RectTransform)d.transform;
            float w = Mathf.Max(220f, at.rect.width), row = 44f;
            int n = d.options.Count;
            list = new GameObject("Tikiz sort list", typeof(RectTransform));
            listOf = d;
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
                int pick = i;
                Button b = StoreUi.Button(r, "Sort " + i, d.options[i].text, delegate { TMP_Dropdown dd = listOf; Close(); if (dd != null) dd.value = pick; }, w - 12f);
                var br = (RectTransform)b.transform;
                br.anchorMin = br.anchorMax = br.pivot = new Vector2(0f, 1f);
                br.anchoredPosition = new Vector2(6f, -6f - i * row); br.sizeDelta = new Vector2(w - 12f, row - 4f);
                bool now = i == d.value;
                TerminalUi.Desktop.StyleButton(b, now ? ShopPage.Apricot : ShopPage.Raised, now);
                foreach (TMP_Text t in b.GetComponentsInChildren<TMP_Text>(true)) { t.fontSize = 18f; t.enableAutoSizing = false; t.color = now ? Color.white : ShopPage.Text; }
            }
            Layer(list, d.gameObject.layer);
        }

        // New objects start on the default layer, the camera of the terminal only draws the layer of its own UI
        private static void Layer(GameObject g, int layer) { foreach (Transform t in g.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer; }

        internal static void Close()
        {
            if (list != null) UnityEngine.Object.Destroy(list);
            list = null; listOf = null;
        }

        // Closes when the page goes away or the player clicks somewhere else
        internal static void Tick()
        {
            if (list == null) return;
            if (listOf == null || !listOf.isActiveAndEnabled || !list.activeInHierarchy) { Close(); return; }
            Mouse m = Mouse.current;
            if (m == null || !m.leftButton.wasPressedThisFrame) return;
            Vector2 p = m.position.ReadValue();
            Canvas near = listOf.GetComponentInParent<Canvas>(); Canvas root = near != null ? near.rootCanvas : null;
            Camera cam = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
            if (!RectTransformUtility.RectangleContainsScreenPoint((RectTransform)list.transform, p, cam) && !RectTransformUtility.RectangleContainsScreenPoint((RectTransform)listOf.transform, p, cam)) Close();
        }
    }
}