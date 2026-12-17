using System;
using System.Collections.Generic;
using PcStore;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.StockManager
{
    // Since the game update of 16.12.2026 a new customer goes for the product that has gone unsold the longest in 3 of 4 cases
    // (Customer.SeedIntentions: random.Next(4) != 0 -> Customer.LongestWaitingProduct), but only if its price is at most the normal price (SellPriceCents <= basePrice).
    // "Unsold" is the game's own count, ShopGoals.DaysSinceSale: days since the last sale from the networked SalesWeek, 7 = none in the
    // seven days the game keeps. Same choice as the game: sales shelves with stock (no carton storage, PC storage or PC displays), offered,
    // buyable at a checkout (CustomerSpawner.CanBuy), at least 1 day without a sale, the most days win, the game picks among them weighted.
    // Not mirrored: the game leaves out products other customers in the shop already go for, so with few candidates it may pick another.
    internal static class Unsold
    {
        // Days of the longest unsold product, 0 = none
        internal static int Top;
        // Every product at Top days, whatever its price. The game picks among those at most at the normal price.
        internal static readonly HashSet<int> Pool = new HashSet<int>();
        // At Top days but above the normal price: the game sends nobody there
        internal static readonly List<PartDefinition> Blocked = new List<PartDefinition>();
        private static float until, spawnerAt;
        private static CustomerSpawner spawner;
        private static bool warned;

        private static ShopGoals Goals { get { StoreCareer c = StoreCareer.Instance; ShopGoals g = c != null ? c.Goals : null; return g != null && g.IsReady ? g : null; } }

        // -1 while the game's count is not there
        internal static int Days(int part) { ShopGoals g = Goals; return g != null ? g.DaysSinceSale(part) : -1; }

        internal static string Text(int days) { return days < 0 ? "-" : days >= ShopGoals.SalesDays ? ShopGoals.SalesDays + "+" : days.ToString(PcStore.Localization.Loc.Culture); }

        internal static void Again() { until = 0f; }

        internal static void Look(bool on)
        {
            if (on && Time.unscaledTime < until) return;
            until = Time.unscaledTime + 1f;
            Top = 0; Pool.Clear(); Blocked.Clear();
            if (!on) return;
            try
            {
                ShopProgress shop = Stock.Shop;
                ShopGoals goals = Goals;
                if (!Stock.Ready || goals == null) return;
                CustomerSpawner home = Home(shop);
                var seen = new HashSet<int>();
                foreach (ShelfUnit u in ShelfUnit.All())
                {
                    if (u == null || !u.IsDocumentReady || u.Runner != shop.Runner || u.Definition == null) continue;
                    ShelfDefinition d = u.Definition;
                    if (d.cartonStorage || d.pcStorage || d.customPcDisplay) continue;
                    for (int j = 0; j < d.SlotCount; j++)
                    {
                        if (u.SlotCount(j) <= 0) continue;
                        PartDefinition p = u.SlotProduct(j);
                        if (p == null || !seen.Add(p.partId)) continue;
                        int days = goals.DaysSinceSale(p.partId);
                        if (days < 1 || days < Top || !shop.IsOffered(p) || !CanBuy(home, shop, p)) continue;
                        if (days > Top) { Top = days; Pool.Clear(); }
                        Pool.Add(p.partId);
                    }
                }
                foreach (int id in Pool)
                {
                    PartDefinition p = shop.Parts.GetOrNull(id);
                    if (p != null && shop.SellPriceCents(p) > p.basePrice) Blocked.Add(p);
                }
                Blocked.Sort((a, b) => string.Compare(CommerceText.Product(a), CommerceText.Product(b), StringComparison.CurrentCulture));
            }
            catch (Exception e)
            {
                Top = 0; Pool.Clear(); Blocked.Clear();
                if (!warned) { warned = true; Plugin.L.LogWarning("Longest unsold: " + e.Message); }
            }
        }

        private static bool CanBuy(CustomerSpawner home, ShopProgress shop, PartDefinition p)
        {
            if (home != null) return home.CanBuy(p);
            return p.IsSellable && shop.IsProductStocked(p) && shop.SellPriceCents(p) > 0;
        }

        // The customers' spawner of this session (Customer.Home), it knows the checkouts
        private static CustomerSpawner Home(ShopProgress shop)
        {
            if (spawner != null && spawner.Runner == shop.Runner) return spawner;
            spawner = null;
            if (Time.unscaledTime < spawnerAt) return null;
            spawnerAt = Time.unscaledTime + 5f;
            CustomerSpawner first = SceneLookup.First<CustomerSpawner>();
            if (first != null && first.Runner == shop.Runner) return spawner = first;
            foreach (CustomerSpawner s in UnityEngine.Object.FindObjectsOfType<CustomerSpawner>())
                if (s != null && s.Runner == shop.Runner) return spawner = s;
            return null;
        }
    }
}
