using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.StockManager
{
    // Three more pages in the game's Stock Manager: reorder with a reserve, all prices in one place, lost sales.
    [BepInPlugin("tikiz.stockmanager", "Tikiz Stock Manager", "1.4.4.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource L;
        internal static ConfigEntry<bool> reorder, prices, lost, autoPrice, needPlanner;
        private static readonly MethodInfo Wanted = AccessTools.Method(typeof(Customer), "IsWanted");
        private static readonly MethodInfo Preferred = AccessTools.PropertyGetter(typeof(Customer), "PreferredProductId");
        private float nextAuto;

        private void Awake()
        {
            I = this; L = Logger;
            Stock.ReserveOf = Store.ReserveOf;
            reorder = Config.Entry("Pages", "Reorder", true, "Seite Nachbestellen", "Page Reorder", help: "Zeigt, was in den Regalen fehlt, und legt es in den Warenkorb.|Shows what is missing on the shelves and puts it into the cart.");
            prices = Config.Entry("Pages", "Prices", true, "Seite Preise", "Page Prices", help: "Schlägt Verkaufspreise vor.|Suggests prices.");
            lost = Config.Entry("Pages", "LostSales", true, "Seite Verlorene Verkäufe", "Page Lost sales", help: "Zeigt, was Kunden gesucht und nicht gefunden haben.|Shows what customers wanted and did not find.");
            autoPrice = Config.Entry("Prices", "AutoPrice", false, "Preise selbst setzen", "Set prices automatically", help: "Neue Ware bekommt ihren Preis von selbst.|New products get their price automatically.");
            needPlanner = Config.Entry("Reorder", "NeedsPlanner", true, "Erst mit Lagerplaner", "Needs the stock planner", help: "Die Seite gibt es erst, wenn du den Lagerplaner gekauft hast.|The page only shows once you own the stock planner.", needs: "Reorder");
            var h = new Harmony("tikiz.stockmanager");
            try
            {
                h.Patch(AccessTools.Method(typeof(StockManagerApp), "Build"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBuild)));
                h.Patch(AccessTools.Method(typeof(StockManagerApp), "Layout"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterLayout)));
            }
            catch (Exception e) { L.LogWarning("Pages not possible: " + e.Message); }
            try
            {
                h.Patch(AccessTools.Method(typeof(Customer), "NoteMiss"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeMiss)));
                h.Patch(AccessTools.Method(typeof(ShopProgress), "MasterMiss"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeQueue)));
            }
            catch (Exception e) { L.LogWarning("Lost sales not possible: " + e.Message); }
            SortMenu.Init(Config, h);
            ScannerKey.Init(Config, h);
            MailRules.Init(Config, h);
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Stock Manager ready");
        }

        private void Update()
        {
            Store.Tick();
            SortMenu.Tick();
            ScannerKey.Tick();
            if (!autoPrice.Value || Time.unscaledTime < nextAuto) return;
            nextAuto = Time.unscaledTime + 5f;
            try
            {
                // Only products that already have a place or stock, and never over an existing price
                if (!Stock.Ready || !Game.Server(Stock.Shop) || !Stock.Collect(null, null)) return;
                foreach (Row r in Stock.Rows.Values)
                    if (r.Price == 0 && r.P.basePrice > 0 && Stock.Sold(r.P) && !Stock.Shop.HasCustomPrice(r.P.partId)) Stock.Shop.RequestSetPrice(r.P.partId, Stock.Market(r.P, Store.Percent));
            }
            catch (Exception e) { L.LogWarning("Auto price: " + e.Message); }
        }

        internal static Plugin I;
        private const bool KeepPatches = true;

        private void OnSwitch(bool on)
        {
            foreach (Pages p in Resources.FindObjectsOfTypeAll<Pages>()) if (p != null) p.Switched();
        }

        private void OnApplicationQuit() { Store.Save(); }

        private static void AfterBuild(StockManagerApp __instance)
        {
            try { Pages.For(__instance).Build(); } catch (Exception e) { L.LogError(e); }
        }

        private static void AfterLayout(StockManagerApp __instance)
        {
            try { Pages.For(__instance).Arrange(); } catch (Exception e) { L.LogError(e); }
        }

        // The customer still holds the wish at this moment. Too expensive: the cheapest fitting product on a shelf, otherwise what they had in mind.
        private static void BeforeMiss(Customer __instance, SaleMiss reason, PartCategory category)
        {
            try
            {
                ShopProgress shop = Stock.Shop;
                if (!I.enabled || !Game.Server(shop)) return;
                int part = 0;
                if (category != PartCategory.Prebuilt)
                {
                    if (reason == SaleMiss.TooDear || reason == SaleMiss.Unpriced || reason == SaleMiss.Inaccessible)
                    {
                        float best = float.MaxValue;
                        foreach (ShelfUnit u in ShelfUnit.All())
                        {
                            if (u == null || !u.IsDocumentReady || u.Runner != shop.Runner || u.Definition == null || u.Definition.cartonStorage || u.Definition.customPcDisplay) continue;
                            for (int j = 0; j < u.Definition.SlotCount; j++)
                            {
                                PartDefinition p = u.SlotCount(j) > 0 ? u.SlotProduct(j) : null;
                                if (p == null || p.Category != category || p.basePrice <= 0 || !(bool)Wanted.Invoke(__instance, new object[] { p })) continue;
                                float ratio = (float)shop.SellPriceCents(p) / p.basePrice;
                                if (ratio < best) { best = ratio; part = p.partId; }
                            }
                        }
                    }
                    if (part == 0) part = (int)Preferred.Invoke(__instance, null);
                }
                Store.Miss(reason, (int)category, part, 1);
            }
            catch (Exception e) { L.LogWarning("Lost sale: " + e.Message); }
        }

        // Customers who gave up in the queue are only counted here
        private static void BeforeQueue(ShopProgress __instance, SaleMiss reason, int units)
        {
            try { if (I.enabled && reason == SaleMiss.Queue && units > 0 && Game.Server(__instance)) Store.Miss(reason, 0, 0, units); }
            catch (Exception e) { L.LogWarning("Lost sale: " + e.Message); }
        }
    }
}
