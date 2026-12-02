// Fehlende Teile der Vorlage direkt von der Werkbank bestellen, ueber die normale Bestellung des Spiels.
using System;
using System.Collections.Generic;
using PcStore.Bench;
using PcStore.Economy;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private readonly Dictionary<PcAssembly, List<int>> claims = new Dictionary<PcAssembly, List<int>>();
        private readonly List<int> orderIds = new List<int>(), orderCounts = new List<int>();
        private int orderUnits, comingUnits;
        private bool comingOnTheRoad;

        // Was andere PCs brauchen, fuer die schon bestellt wurde und deren Umbau noch nicht laeuft
        // Wer zuerst reserviert hat, bekommt zuerst: eine spaetere Reservierung nimmt einer frueheren nichts weg
        private int Claimed(int part, PcAssembly except)
        {
            int n = 0;
            int mine = except != null && claims.ContainsKey(except) && rank.TryGetValue(except, out int r) ? r : int.MaxValue;
            foreach (KeyValuePair<PcAssembly, List<int>> c in claims)
            {
                if (c.Key == except || !Host(c.Key) || Running(c.Key) != null) continue;
                if (!held.Contains(c.Key))
                {
                    PcMobility m = c.Key.GetComponent<PcMobility>();
                    if (m == null || !m.IsBenched) continue;
                }
                if ((rank.TryGetValue(c.Key, out int other) ? other : 0) > mine) continue;
                n += Math.Max(0, Times(c.Value, part) - Inside(c.Key, part));
            }
            return n;
        }

        // In welcher Reihenfolge reserviert wurde, und welche Reservierungen auch gelten, wenn der PC im Regal steht (Filialleitung)
        private readonly Dictionary<PcAssembly, int> rank = new Dictionary<PcAssembly, int>();
        private readonly HashSet<PcAssembly> held = new HashSet<PcAssembly>();
        private int rankNext;

        private void Reserve(PcAssembly a, List<int> parts)
        {
            if (!claims.ContainsKey(a) || !rank.ContainsKey(a)) rank[a] = ++rankNext;
            claims[a] = new List<int>(parts);
        }

        // The branch manager sets the parts of the plan aside for this PC, wherever it stands
        internal void Hold(PcAssembly a)
        {
            planNext = 0f; Look(a);
            if (planReason.Length > 0 || planParts.Count == 0) return;
            Reserve(a, planParts);
            held.Add(a);
            planNext = 0f;
        }

        // Only these PCs keep what the branch manager has set aside
        internal void Release(HashSet<PcAssembly> keep)
        {
            foreach (PcAssembly a in new List<PcAssembly>(held))
            {
                if (a != null && keep.Contains(a) && claims.ContainsKey(a)) continue;
                held.Remove(a);
                if (a != null) { claims.Remove(a); rank.Remove(a); }
            }
            planNext = 0f;
        }

        private void LookOrder(PcAssembly a, ShopProgress s, int id, int open, int gap)
        {
            if (open <= 0) return;
            var d = s.GetComponent<DeliveryService>();
            int road = d != null ? d.IncomingUnits(id) : 0, box = s.PhysicalUnitsForJob(id);
            int pool = s.AvailablePartCount(id, PartCondition.New) + road + box - Promised(id, a) - Claimed(id, a);
            int buy = Math.Max(0, open - Math.Max(0, pool));
            if (buy > 0) { orderIds.Add(id); orderCounts.Add(buy); orderUnits += buy; }
            int coming = Math.Max(0, gap - buy);
            comingUnits += coming;
            if (coming > 0 && box < coming) comingOnTheRoad = true;
        }

        // Preis samt Lieferung, steht schon vor dem Druck auf der Kachel
        private long orderCost;
        private void PriceOrder(ShopProgress s)
        {
            orderCost = 0;
            var d = s.GetComponent<DeliveryService>();
            if (orderUnits == 0 || d == null || !d.IsReady) return;
            for (int i = 0; i < orderIds.Count; i++) orderCost += (long)s.WholesaleCents(s.Parts.GetOrNull(orderIds[i])) * orderCounts[i];
            foreach (int[] b in Batches(d, s)) orderCost += d.FeeFor(b, b.Length);
        }

        private string OrderTile()
        {
            if (orderUnits > 0) return orderUnits + (orderUnits == 1 ? T(" Teil bestellen?", " part: order?") : T(" Teile bestellen?", " parts: order?")) + "\n" + Money(orderCost);
            string n = comingUnits + (comingUnits == 1 ? T(" Teil ", " part ") : T(" Teile ", " parts "));
            return n + (comingOnTheRoad ? T("unterwegs", "on the way") : T("einlagern", "to store"));
        }

        private List<int[]> Batches(DeliveryService d, ShopProgress s)
        {
            var all = new List<int[]>(); var now = new List<int>(); int cartons = 0;
            for (int i = 0; i < orderIds.Count; i++)
            {
                int line = OrderRules.PackUnitLine(orderIds[i], orderCounts[i]), c = d.CartonsForLine(line);
                if (now.Count > 0 && (cartons + c > s.DeliveryCartonCap || now.Count >= OrderRules.MaxLinesPerOrder)) { all.Add(now.ToArray()); now.Clear(); cartons = 0; }
                now.Add(line); cartons += c;
            }
            if (now.Count > 0) all.Add(now.ToArray());
            return all;
        }

        private void PressOrder(PcAssembly a)
        {
            if (Time.unscaledTime < orderedAt + 1f) return;
            ShopProgress s = a.WorkshopLedger;
            var d = s != null ? s.GetComponent<DeliveryService>() : null;
            if (orderUnits == 0)
            {
                Tell(comingOnTheRoad ? T("Schon bestellt, die Lieferung ist unterwegs. Danach die Teile ins Werkstattlager bringen.", "Already ordered, the delivery is on its way. Then bring the parts to workshop storage.") : T("Die Teile sind schon geliefert. Bring die Kartons ins Werkstattlager.", "The parts have been delivered. Bring the boxes to workshop storage."));
                return;
            }
            if (d == null || !d.IsReady) { Tell(T("Bestellen geht gerade nicht.", "Ordering is not possible right now.")); return; }
            List<int[]> batches = Batches(d, s);
            long sum = 0;
            foreach (int[] b in batches)
            {
                long t; string why;
                if (!d.ValidateOrder(b, b.Length, out t, out why)) { Tell(CommerceText.Refusal(why)); return; }
                sum += t;
            }
            if (sum > s.AvailableCashCents) { Tell(T("Die Bestellung kostet ", "The order costs ") + Money(sum) + T(", du hast ", ", you have ") + Money(s.AvailableCashCents) + "."); return; }
            if (d.OrdersInFlight + batches.Count > d.MaxOrdersInFlight) { Tell(T("Es sind schon zu viele Lieferungen unterwegs.", "Too many deliveries are already on the way.")); return; }
            string list = "";
            for (int i = 0; i < orderIds.Count; i++) list += (list.Length > 0 ? ", " : "") + (orderCounts[i] > 1 ? orderCounts[i] + "x " : "") + a.Catalog.GetOrNull(orderIds[i]).displayName;
            orderedAt = Time.unscaledTime;
            int units = orderUnits, placed = 0;
            foreach (int[] b in batches)
            {
                int before = d.OrdersInFlight;
                d.RequestPlaceOrder(b, b.Length);
                if (d.OrdersInFlight <= before) break;
                placed++;
            }
            if (placed > 0) Reserve(a, planParts);
            if (placed == batches.Count) { Tell(units + (units == 1 ? T(" Teil", " part") : T(" Teile", " parts")) + T(" für ", " for ") + Money(sum) + T(" bestellt.\n", " ordered.\n") + Cut(list, 66)); L.LogInfo("Bestellt: " + list + " für " + Money(sum)); }
            else { Tell(placed > 0 ? T("Nur ein Teil der Bestellung ging durch.", "Only part of the order went through.") : T("Das Spiel hat die Bestellung abgelehnt.", "The game refused the order.")); L.LogWarning("Bestellung " + placed + "/" + batches.Count + ": " + list); }
            planNext = 0f; tileNext = 0f;
        }
    }
}
