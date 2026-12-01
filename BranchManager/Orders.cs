using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using PcStore.Economy;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Parts for accepted jobs, and stock for the shelves
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> orderParts, orderStock, soldOut;
        private ConfigEntry<string> minCartons, perDay;
        private long stockSpent;
        private readonly Dictionary<int, int> reserve = new Dictionary<int, int>();
        private int reserveAll;
        private float stockNext, partsNext;

        private void InitOrders()
        {
            orderParts = Config.Entry("Orders", "Parts", true, "Teile für Aufträge bestellen", "Order parts for jobs");
            orderStock = Config.Entry("Orders", "Stock", true, "Ware für die Regale bestellen", "Order stock for the shelves");
            minCartons = Choice("Orders", "MinCartons", "5", "Ware: erst ab so vielen Kartons", "Stock: only from this many cartons", List("1", "3", "5", "10", "15", "20"));
            perDay = Choice("Orders", "StockPerDay", "$2500", "Ware: höchstens je Tag", "Stock: at most per day", List("$500", "$1000", "$2500", "$5000", "$10000", "$25000", "$50000", "∞"));
            soldOut = Config.Entry("Orders", "SoldOutAtOnce", true, "Ware: Ausverkauftes sofort bestellen", "Stock: order sold out products at once");
            Stock.ReserveOf = part => reserve.TryGetValue(part, out int n) ? n : reserveAll;
        }

        private static DeliveryService Delivery { get { return Shop.GetComponent<DeliveryService>(); } }

        // The spare cartons set in Stock Manager count here too
        private void ReadReserve()
        {
            reserve.Clear(); reserveAll = 1;
            string p = Path.Combine(Paths.ConfigPath, "tikiz.stockmanager.slot" + Career.ActiveSlot + ".txt");
            if (!File.Exists(p)) return;
            foreach (string line in File.ReadAllLines(p))
            {
                string[] f = line.Split(' ');
                if (f.Length == 2 && f[0] == "reserve") int.TryParse(f[1], out reserveAll);
                else if (f.Length == 3 && f[0] == "own" && int.TryParse(f[1], out int id) && int.TryParse(f[2], out int n)) reserve[id] = n;
            }
        }

        // What the open jobs still need, with everything that is in storage, in boxes or on the way taken off once
        private Dictionary<int, int> Missing()
        {
            ShopProgress s = Shop;
            DeliveryService d = Delivery;
            var need = new Dictionary<int, int>();
            s.CopyRepairs(all);
            foreach (RepairJob j in all)
            {
                if (!j.InHand || j.IsPerformanceContract) continue;
                if (Shared.Needs.TryGetValue(j.Id, out int[] told) && j.Status == RepairStatus.InWorkshop && !j.Diagnosed)
                {
                    foreach (int id in told) Add(need, id, 1);
                    continue;
                }
                foreach (KeyValuePair<int, int> q in s.RequiredJobParts(j))
                {
                    int n = s.NeededWorkshopPart(j, q.Key);
                    // Set aside for this job already
                    n -= Math.Max(0, s.AvailablePartCount(q.Key, PartCondition.New, j.Id) - s.AvailablePartCount(q.Key, PartCondition.New));
                    if (n > 0) Add(need, q.Key, n);
                }
            }
            var missing = new Dictionary<int, int>();
            foreach (KeyValuePair<int, int> q in need)
            {
                int n = q.Value - s.AvailablePartCount(q.Key, PartCondition.New) - s.PhysicalUnitsForJob(q.Key) - d.IncomingUnits(q.Key);
                if (n > 0) missing[q.Key] = Math.Min(n, 200);
            }
            return missing;
        }

        private static void Add(Dictionary<int, int> l, int id, int n) { l.TryGetValue(id, out int old); l[id] = old + n; }

        private bool DoParts()
        {
            if (!orderParts.Value || Time.time < partsNext) return false;
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady || d.OrdersInFlight >= d.MaxOrdersInFlight) return false;
            ShopProgress s = Shop;
            var lines = new List<int>();
            int cartons = 0, units = 0;
            string list = "";
            foreach (KeyValuePair<int, int> q in Missing())
            {
                int line = OrderRules.PackUnitLine(q.Key, q.Value), c = d.CartonsForLine(line);
                if (lines.Count >= OrderRules.MaxLinesPerOrder || cartons + c > s.DeliveryCartonCap) break;
                PartDefinition p = s.Parts.GetOrNull(q.Key);
                if (p == null || !s.WorkshopPartUnlocked(p)) continue;
                lines.Add(line); cartons += c; units += q.Value;
                list += (list.Length > 0 ? ", " : "") + (q.Value > 1 ? q.Value + "x " : "") + p.displayName;
            }
            if (lines.Count == 0) return false;
            if (!Place(d, lines.ToArray(), Free, out long total)) { partsNext = Time.time + 20f; return false; }
            Did(T("Teile bestellt für ", "Parts ordered for ") + Money(total) + ": " + Cut(list, 70));
            return true;
        }

        private bool DoStock()
        {
            if (!orderStock.Value || Time.time < stockNext) return false;
            stockNext = Time.time + 30f;
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady || d.OrdersInFlight >= d.MaxOrdersInFlight) return false;
            ReadReserve();
            var cart = new StoreCart();
            if (!Stock.Collect(d, cart)) return false;
            long free = Free - d.FeeForCartons(Shop.DeliveryCartonCap);
            if (perDay.Value != "∞") free = Math.Min(free, Cents(perDay.Value) - stockSpent);
            if (free <= 0) return false;
            bool empty = false;
            foreach (Row r in Stock.Rows.Values) if (Stock.Orderable(r) && r.Order > 0 && r.Have <= 0) empty = true;
            int n = Stock.ToCart(cart, out _, out _, free);
            if (n == 0 || (n < Number(minCartons.Value) && !(soldOut.Value && empty))) return false;
            int[] lines = cart.ToPackedLines();
            if (lines.Length > OrderRules.MaxLinesPerOrder) Array.Resize(ref lines, OrderRules.MaxLinesPerOrder);
            if (!Place(d, lines, Free, out long total)) return false;
            stockSpent += total;
            int boxes = 0;
            foreach (int l in lines) boxes += OrderRules.LineCartons(l);
            Did(T("Ware bestellt: ", "Stock ordered: ") + boxes + (boxes == 1 ? T(" Karton", " carton") : T(" Kartons", " cartons")) + T(" für ", " for ") + Money(total));
            return true;
        }

        private bool Place(DeliveryService d, int[] lines, long free, out long total)
        {
            if (!d.ValidateOrder(lines, lines.Length, out total, out string why)) { L.LogInfo("Order refused: " + why); return false; }
            if (total > free) { Tight(total); return false; }
            int before = d.OrdersInFlight;
            d.RequestPlaceOrder(lines, lines.Length);
            if (d.OrdersInFlight <= before) return false;
            orders++; spent += total;
            return true;
        }

        private void Tight(long total)
        {
            string t = T("Bestellung wartet, der Geldpuffer wäre angebrochen: ", "Order waits, it would eat into the cash buffer: ") + Money(total);
            if (last == t) return;
            last = t; version++;
            L.LogInfo(t);
        }
    }
}