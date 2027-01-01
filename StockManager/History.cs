using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.StockManager
{
    // Sales per product and day, beyond the seven days the game keeps (wish on Nexus 19, December 2026). The game counts the last
    // seven days per product (ShopGoals.SoldOn); every minute those days are copied into a file of our own per career slot, so the
    // history grows from the day the mod runs. Also the first day a product was seen on a sales shelf.
    internal static class History
    {
        internal const int Keep = 120;
        // part -> first day on a shelf; parts already on a shelf when the mod first looked are marked "or earlier"
        internal static readonly Dictionary<int, int> First = new Dictionary<int, int>();
        internal static readonly HashSet<int> Earlier = new HashSet<int>();
        // part -> day -> units sold
        internal static readonly Dictionary<int, Dictionary<int, int>> Sold = new Dictionary<int, Dictionary<int, int>>();
        private static int slot = -1;
        private static bool dirty, begun;
        private static float next;
        private static readonly List<int> scratch = new List<int>();

        private static string FilePath(int s) { return Path.Combine(Paths.ConfigPath, "tikiz.stockmanager.history.slot" + s + ".txt"); }

        internal static void Tick()
        {
            StoreCareer c = StoreCareer.Instance;
            int now = c != null && Stock.Ready ? c.ActiveSlot : -1;
            if (now != slot) { Save(); slot = now; Load(); next = Time.unscaledTime + 10f; }
            if (slot < 0 || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 60f;
            try { Look(c); } catch (Exception e) { Plugin.L.LogWarning("History: " + e.Message); }
            Save();
        }

        internal static void Leave() { if (slot >= 0) { Save(); slot = -1; } }

        private static void Look(StoreCareer c)
        {
            ShopGoals goals = c.Goals;
            ShopProgress shop = Stock.Shop;
            int day = Store.Day;
            if (goals == null || !goals.IsReady || shop == null || day <= 0) return;
            // On a shelf now
            var shelf = new HashSet<int>();
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Runner != shop.Runner || u.Definition == null) continue;
                ShelfDefinition d = u.Definition;
                if (d.cartonStorage || d.customPcDisplay || d.pcStorage || d.decoration) continue;
                for (int j = 0; j < d.SlotCount; j++) { PartDefinition p = u.RememberedProduct(j); if (p != null) shelf.Add(p.partId); }
            }
            foreach (int id in shelf)
                if (!First.ContainsKey(id)) { First[id] = day; if (!begun) Earlier.Add(id); dirty = true; }
            begun = true;
            // The seven days the game knows, for everything it has sold
            goals.CopySoldProducts(scratch);
            foreach (int id in shelf) if (!scratch.Contains(id)) scratch.Add(id);
            // The game counts its seven days from its own sales day, which follows the clock at the day change (ShopGoals.TickSales)
            int salesDay = goals.SalesDay > 0 ? goals.SalesDay : day;
            foreach (int id in scratch)
                for (int ago = 0; ago < ShopGoals.SalesDays; ago++)
                {
                    int d = salesDay - ago;
                    if (d <= 0) break;
                    int n = goals.SoldOn(id, ago);
                    if (!Sold.TryGetValue(id, out Dictionary<int, int> days)) { if (n == 0) continue; Sold[id] = days = new Dictionary<int, int>(); }
                    days.TryGetValue(d, out int was);
                    if (was != n) { days[d] = n; dirty = true; }
                }
        }

        internal static int Units(int part, int fromDay, int toDay)
        {
            if (!Sold.TryGetValue(part, out Dictionary<int, int> days)) return 0;
            int n = 0;
            foreach (KeyValuePair<int, int> d in days) if (d.Key >= fromDay && d.Key <= toDay) n += d.Value;
            return n;
        }

        private static void Load()
        {
            First.Clear(); Earlier.Clear(); Sold.Clear(); dirty = false; begun = false;
            if (slot < 0) return;
            try
            {
                string[] lines = SlotFile.Read(FilePath(slot), Plugin.L);
                begun = lines.Length > 0;
                foreach (string line in lines)
                {
                    string[] f = line.Split(' ');
                    if (f.Length == 4 && f[0] == "first") { int id = int.Parse(f[1]); First[id] = int.Parse(f[2]); if (f[3] == "1") Earlier.Add(id); }
                    else if (f.Length == 4 && f[0] == "sold")
                    {
                        int id = int.Parse(f[1]);
                        if (!Sold.TryGetValue(id, out Dictionary<int, int> days)) Sold[id] = days = new Dictionary<int, int>();
                        days[int.Parse(f[2])] = int.Parse(f[3]);
                    }
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("History file: " + e.Message); }
        }

        internal static void Save()
        {
            if (!dirty || slot < 0) return;
            dirty = false;
            try
            {
                int today = Store.Day;
                var b = new StringBuilder();
                foreach (KeyValuePair<int, int> f in First) b.AppendLine("first " + f.Key + " " + f.Value + " " + (Earlier.Contains(f.Key) ? "1" : "0"));
                foreach (KeyValuePair<int, Dictionary<int, int>> p in Sold)
                    foreach (KeyValuePair<int, int> d in p.Value)
                        // Only the last days; days after today come from a save that was not kept
                        if (today <= 0 || (d.Key > today - Keep && d.Key <= today)) b.AppendLine("sold " + p.Key + " " + d.Key + " " + d.Value);
                SlotFile.Write(FilePath(slot), b.ToString());
            }
            catch (Exception e) { Plugin.L.LogWarning("History file: " + e.Message); }
        }
    }
}
