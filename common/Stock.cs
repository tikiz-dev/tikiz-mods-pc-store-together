using System;
using System.Collections.Generic;
using PcStore;
using PcStore.Audio;
using PcStore.Economy;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;

namespace Tikiz.Common
{
    internal sealed class Row
    {
        internal PartDefinition P;
        internal int Cap, Shelf, Units, Cartons, Incoming, InCart, PerBox, Week, Price, Trade, Reserve, Order;
        // Taken out of the suggestions in the game's shop (since game 1.4.0): the player does not want it reordered
        internal bool Unwanted;
        internal int Have { get { return Shelf + Units + Incoming; } }
        internal int Target { get { return Cap + Reserve * PerBox; } }
    }

    // What lies where. Counts like the stock planner of the game, but also places that are sold out and only carry a label.
    internal static class Stock
    {
        internal static readonly Dictionary<int, Row> Rows = new Dictionary<int, Row>();
        internal static int Bays, FreeBays, Waiting, Coming;
        // Spare cartons per product, set by the mod that keeps them
        internal static Func<int, int> ReserveOf = part => 1;
        private static readonly Dictionary<long, int> capacity = new Dictionary<long, int>();

        internal static ShopProgress Shop { get { StoreCareer c = StoreCareer.Instance; return c != null ? c.Shop : null; } }

        internal static bool Ready { get { ShopProgress s = Shop; return s != null && s.Object != null && s.Object.IsValid && s.IsReady && (bool)s.Seeded && s.Parts != null && !s.FreeBuildActive; } }

        // Game update 1.6.0: a box on the collections pallet waits for the van of a business order. It is no stock any more, and nobody may take it away.
        internal static bool ForCollection(StockBoxMobility m)
        {
            StoreCareer c = StoreCareer.Instance;
            return m != null && c != null && c.Business != null && c.Business.KeepsForCollection(m);
        }

        private static Row At(PartDefinition p)
        {
            if (!Rows.TryGetValue(p.partId, out Row r)) Rows[p.partId] = r = new Row { P = p };
            return r;
        }

        private static int Room(ShelfUnit u, int slot, PartDefinition p)
        {
            long key = ((long)u.Definition.shelfId << 40) | ((long)slot << 32) | (uint)p.partId;
            if (!capacity.TryGetValue(key, out int n))
            {
                n = u.Definition.TryGetSlot(slot, out ShelfDefinition.Slot s) ? s.CapacityFor(p) : 0;
                capacity[key] = n;
            }
            return n;
        }

        // Cartons to order. What is left after filling the shelf counts in cartons, an opened one is still a carton.
        // Without a reserve: only what fits on the shelf as a whole carton, or if there is nothing left at all.
        internal static int Needed(int cap, int have, int box, int reserve)
        {
            if (box <= 0 || cap <= 0) return 0;
            int rest = have - cap;
            int left = rest > 0 ? (rest + box - 1) / box : -((-rest) / box);
            int n = Math.Max(0, reserve - left);
            return n == 0 && have <= 0 ? 1 : n;
        }

        internal static bool Collect(DeliveryService delivery, StoreCart cart)
        {
            Rows.Clear();
            Bays = FreeBays = Waiting = Coming = 0;
            if (!Ready) return false;
            ShopProgress shop = Shop;
            ShopGoals goals = StoreCareer.Instance.Goals;
            var used = new HashSet<long>();
            foreach (CarriedObject o in CarriedObject.All())
            {
                var m = o as StockBoxMobility;
                if (m == null || m.Object == null || !m.Object.IsValid) continue;
                StockBox b = m.Box;
                if (m.IsOnStorageRack) used.Add(((long)m.StorageRackId << 8) | (uint)m.StorageSlot);
                else if (b != null && b.IsDocumentReady && !b.IsEmpty && !b.IsFlatPack && !b.IsComponentParcel && !b.IsPackage && b.StockCondition == PartCondition.New && !ForCollection(m)) Waiting++;
            }
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Runner != shop.Runner || u.Definition == null) continue;
                ShelfDefinition d = u.Definition;
                if (d.cartonStorage)
                {
                    for (int j = 0; j < d.SlotCount; j++) { Bays++; if (!used.Contains(((long)u.InstanceId << 8) | (uint)j)) FreeBays++; }
                    continue;
                }
                if (d.customPcDisplay || d.pcStorage || d.decoration) continue;
                for (int j = 0; j < d.SlotCount; j++)
                {
                    PartDefinition p = u.RememberedProduct(j);
                    if (p == null) continue;
                    Row r = At(p);
                    r.Cap += Room(u, j, p);
                    r.Shelf += u.SlotCount(j);
                }
            }
            foreach (StockBox b in SceneSet<StockBox>.Active)
            {
                if (b == null || !b.IsDocumentReady || b.Runner != shop.Runner || b.IsComponentParcel || b.IsFlatPack || b.StockCondition != PartCondition.New || b.Count <= 0) continue;
                PartDefinition p = shop.Parts.GetOrNull(b.ContentsPartId);
                if (p == null || (b.TryGetComponent(out StockBoxMobility onPallet) && ForCollection(onPallet))) continue;
                Row r = At(p);
                r.Units += b.Count;
                if (!b.IsPackage) r.Cartons++;
            }
            if (delivery != null && delivery.IsReady)
                for (int k = 0; k < delivery.MaxOrdersInFlight; k++)
                {
                    if (!delivery.TryGetOrder(k, out DeliveryService.PendingOrder order)) continue;
                    for (int l = 0; l < order.LineCount; l++)
                    {
                        int line = delivery.LineAt(k, l);
                        if (OrderRules.IsUnitLine(line)) continue;
                        PartDefinition p = shop.Parts.GetOrNull(OrderRules.LinePartId(line));
                        if (p == null) continue;
                        At(p).Incoming += OrderRules.LineCartons(line) * shop.UnitsPerBox(p);
                        Coming += OrderRules.LineCartons(line);
                    }
                }
            foreach (Row r in Rows.Values)
            {
                r.PerBox = shop.UnitsPerBox(r.P);
                r.Units += shop.RecoveryUnits(r.P.partId);
                r.Price = shop.SellPriceCents(r.P);
                r.Trade = shop.WholesaleCents(r.P);
                r.Week = goals != null && goals.IsReady ? goals.SoldThisWeek(r.P.partId) : 0;
                r.Reserve = ReserveOf(r.P.partId);
                r.Unwanted = goals != null && goals.IsReady && goals.IsUnsuggested(r.P.partId);
                r.InCart = cart != null ? cart.CartonsOf(r.P.partId) : 0;
                r.Order = Needed(r.Cap, r.Have + r.InCart * r.PerBox, r.PerBox, r.Reserve);
            }
            return true;
        }

        // Retail products with a licence. Components count only if they are sold on shelves.
        internal static bool Sold(PartDefinition p) { return p != null && p.IsSellable && (!p.IsInstallable || RetailAisles.For(p) != 0) && Shop.IsProductStocked(p); }

        internal static bool Orderable(Row r) { return r.Cap > 0 && r.PerBox > 0 && !r.Unwanted && Sold(r.P); }

        internal static int Market(PartDefinition p, int percent) { return (int)Math.Max(1L, (long)p.basePrice * (100 + percent) / 100L); }

        // Most urgent first. Takes only what the delivery and the free storage bays can hold, shelves that swallow a whole carton need no bay.
        // cap: how many cartons the cart may hold in all. The player's cart fills several vans since game 1.6.1, one order of the mods is one van.
        internal static int ToCart(StoreCart cart, out int open, out bool full, long budget = long.MaxValue, int cap = 0, DeliveryService vans = null)
        {
            open = 0; full = false;
            var list = new List<Row>();
            foreach (Row r in Rows.Values) if (Orderable(r) && r.Order > 0) list.Add(r);
            list.Sort((a, b) =>
            {
                int c = (a.Have > 0).CompareTo(b.Have > 0);
                if (c == 0) c = ((float)a.Have / Math.Max(1, a.Target)).CompareTo((float)b.Have / Math.Max(1, b.Target));
                if (c == 0) c = b.Week.CompareTo(a.Week);
                return c != 0 ? c : a.P.partId.CompareTo(b.P.partId);
            });
            int bays = FreeBays - Waiting - Coming, added = 0;
            // Everything in the cart needs its bay too, also what is covered by it already and what has no place in the shop at all.
            // Without that a second press on the button would spend the same free bays once more.
            int placed = 0;
            foreach (Row r in Rows.Values)
            {
                if (r.InCart <= 0) continue;
                placed += r.InCart;
                bays -= Math.Max(0, r.InCart - (r.PerBox > 0 ? Math.Max(0, (r.Cap - r.Shelf - r.Units - r.Incoming) / r.PerBox) : 0));
            }
            bays -= Math.Max(0, cart.TotalCartons - placed);
            foreach (Row r in list)
            {
                int direct = Math.Max(0, (r.Cap - r.Shelf - r.Units - r.Incoming - r.InCart * r.PerBox) / r.PerBox);
                int want = Math.Min(r.Order, direct + Math.Max(0, bays));
                if (want < r.Order) full = true;
                long each = budget == long.MaxValue ? 0L : Shop.SupplierBoxCostCents(r.P);
                if (each > 0) want = (int)Math.Min(want, Math.Max(0L, budget / each));
                // Every further van has a delivery fee of its own
                int inCart = cart.TotalCartons, before = vans != null ? vans.FeeForCartons(inCart) : 0;
                if (each > 0 && vans != null) while (want > 0 && each * want + vans.FeeForCartons(inCart + want) - before > budget) want--;
                int got = want > 0 ? cart.Adjust(r.P.partId, want, cap > 0 ? cap : Shop.DeliveryCartonCap) : 0;
                if (each > 0) budget -= got * each + (vans != null ? vans.FeeForCartons(inCart + got) - before : 0);
                bays -= Math.Max(0, got - direct);
                added += got; open += r.Order - got;
            }
            return added;
        }
    }
}
