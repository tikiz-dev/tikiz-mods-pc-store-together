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
        private int Claimed(int part, PcAssembly except, bool jobsOnly = false)
        {
            int n = OwnClaimed(part, except, jobsOnly);
            // What a worker has set aside for his PC stays his, later wishes of others do not count against it
            if (except == null || !firm.Contains(except)) n += Crew.Claimed(BookName, part, except, jobsOnly);
            return n;
        }

        // Workers only: PCs that belong to one of them, with their parts set aside until the work ends
        private readonly HashSet<PcAssembly> firm = new HashSet<PcAssembly>();

        internal void Firm(PcAssembly a) { Hold(a); if (claims.ContainsKey(a)) firm.Add(a); }

        internal void Drop(PcAssembly a) { if ((object)a == null) return; firm.Remove(a); Unhold(a); claims.Remove(a); rank.Remove(a); planNext = 0f; }

        private int OwnClaimed(int part, PcAssembly except, bool jobsOnly, bool asked = false)
        {
            int n = 0;
            int mine = except != null && (claims.ContainsKey(except) || firm.Contains(except)) && rank.TryGetValue(except, out int r) ? r : int.MaxValue;
            foreach (KeyValuePair<PcAssembly, List<int>> c in claims)
            {
                if (c.Key == except || !Host(c.Key) || Running(c.Key) != null || (jobsOnly && c.Key.RepairJobId == 0)) continue;
                if (!Team && Crew.Owned(c.Key)) continue;   // a worker has it now and counts its parts himself
                if (asked && BookName == "bench" && Crew.Held.Contains(c.Key)) continue;   // the branch manager has noted the same PC
                if (!held.Contains(c.Key))
                {
                    PcMobility m = c.Key.GetComponent<PcMobility>();
                    if (m == null || !m.IsBenched) continue;
                }
                if ((rank.TryGetValue(c.Key, out int other) ? other : 0) > mine) continue;
                n += Math.Max(0, Times(c.Value, part) - Inside(c.Key, part) - Reserved(c.Key, part));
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

        // How many of this part are set aside for this PC and not built in yet
        internal int Aside(PcAssembly a, int part) { return a != null && claims.TryGetValue(a, out List<int> l) ? Math.Max(0, Times(l, part) - Inside(a, part) - Reserved(a, part)) : 0; }

        // The branch manager sets the parts of the plan aside for this PC, wherever it stands
        internal void Hold(PcAssembly a)
        {
            planNext = 0f; Look(a);
            if (planReason.Length > 0 || planParts.Count == 0) return;
            Reserve(a, planParts);
            held.Add(a);
            if (BookName == "manager") Crew.Held.Add(a);
            planNext = 0f;
        }

        private void Unhold(PcAssembly a) { held.Remove(a); if (BookName == "manager" && (object)a != null) Crew.Held.Remove(a); }

        // The save is closed. The numbers of machines and jobs start again in every save, so nothing may be carried over.
        internal void Forget()
        {
            ForgetOwn();
            looked.Clear(); before.Clear(); stuck.Clear(); found.Clear(); planOf.Clear();
            Shared.Kept.Clear(); Shared.Needs.Clear();
        }

        // Switched off while playing: only what is noted here. What the workshop crew uses as well stays.
        internal void ForgetOwn()
        {
            StopWork(null);
            claims.Clear(); rank.Clear(); held.Clear(); firm.Clear(); coolerWant.Clear();
            if (BookName == "manager") Crew.Held.Clear();
            planNext = 0f;
        }

        private object of;

        // Another save than the last time, for example because it was changed while the mod was switched off
        internal bool Same(object shop)
        {
            if (shop == null || ReferenceEquals(of, shop)) return true;
            if (of != null) { ForgetOwn(); if (Crew.Known == null || !ReferenceEquals(Crew.Known[1], before)) { looked.Clear(); before.Clear(); stuck.Clear(); found.Clear(); planOf.Clear(); } }
            of = shop;
            Crew.NewSave(shop);
            return false;
        }

        // The player orders the parts for customer jobs himself. As long as some of them are missing, nothing of the same part is ordered for others:
        // it would go to the customers when it arrives, and then be ordered again.
        internal bool JobsSelf { get; set; }

        // Customers need more of this part than there is in the storage, in boxes and on the way together. need: what open jobs still need.
        internal bool JobsShort(int part, int need)
        {
            ShopProgress s = PcStore.SceneLookup.First<ShopProgress>();
            if (s == null) return false;
            var d = s.GetComponent<DeliveryService>();
            return s.AvailablePartCount(part, PartCondition.New) + s.PhysicalUnitsForJob(part) + (d != null ? d.IncomingUnits(part) : 0) < Math.Max(need, Promised(part, null, true) + Claimed(part, null, true));
        }

        // This PC waits for that
        internal bool JobsWait { get; private set; }

        // Only these PCs keep what the branch manager has set aside
        internal void Release(HashSet<PcAssembly> keep)
        {
            foreach (PcAssembly a in new List<PcAssembly>(held))
            {
                if (a != null && keep.Contains(a) && claims.ContainsKey(a)) continue;
                Unhold(a);
                if (a != null) { claims.Remove(a); rank.Remove(a); }
            }
            planNext = 0f;
        }

        private void LookOrder(PcAssembly a, ShopProgress s, int id, int open, int gap)
        {
            if (open <= 0) return;
            var d = s.GetComponent<DeliveryService>();
            int road = d != null ? d.IncomingUnits(id) : 0, box = s.PhysicalUnitsForJob(id), stock = s.AvailablePartCount(id, PartCondition.New), jobs = JobsFirst(id, a);
            int pool = stock + road + box - Promised(id, a) - Claimed(id, a) - jobs;
            int buy = Math.Max(0, open - Math.Max(0, pool));
            if (buy > 0 && JobsSelf && a.RepairJobId == 0 && JobsShort(id, Crew.JobNeed(id))) { JobsWait = true; return; }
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
