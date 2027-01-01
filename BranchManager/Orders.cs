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
        private ConfigEntry<bool> orderParts, orderStock, soldOut, orderPlan;
        private ConfigEntry<string> minCartons, perDay, spare;
        private long stockSpent;
        private readonly Dictionary<int, int> reserve = new Dictionary<int, int>();
        private int reserveAll;
        private float stockNext;

        private void InitOrders()
        {
            orderParts = Config.Entry("Orders", "Parts", true, "Teile für Aufträge bestellen", "Order parts for jobs", group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Bestellt, was für angenommene Aufträge noch fehlt.|Orders what is still missing for accepted jobs.");
            orderStock = Config.Entry("Orders", "Stock", true, "Ware für die Regale bestellen", "Order stock for the shelves", group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Bestellt nach, was in den Verkaufsregalen fehlt.|Reorders what is missing on the shelves.");
            minCartons = Choice("Orders", "MinCartons", "full", "Ware: Bestellung ab", "Stock: order from", List("1", "3", "5", "8", "full"), group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Sammelt erst so viele Kartons, dann wird bestellt. Spart Lieferkosten.|Collects this many cartons before ordering. Saves delivery fees.", needs: "Stock", names: "full=Volle Lieferung/Full delivery;1=1 Karton/1 carton;*=# Kartons/# cartons");
            perDay = Choice("Orders", "StockPerDay", "∞", "Ware: höchstens pro Tag", "Stock: at most per day", List("$500", "$1000", "$2500", "$5000", "$10000", "$25000", "$50000", "∞"), group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Höchstens so viel Geld für Ware an einem Tag.|At most this much for stock per day.", needs: "Stock", names: "∞=Keine Grenze/No limit");
            spare = Choice("Orders", "SpareCartons", "1", "Ware: Reservekartons", "Stock: spare cartons", List("0", "1", "2", "3", "4", "5", "6", "8", "10"), group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "So viele Kartons je Produkt bleiben zusätzlich im Lager, wenn das Regal voll ist. Nutzt du die Mod Stock Manager, gelten die Werte von dort.|This many cartons per product stay in the storage on top of a full shelf. If you use the Stock Manager mod, its values apply.", needs: "Stock", names: "0=Keine/None;1=1 Karton/1 carton;*=# Kartons/# cartons");
            soldOut = Config.Entry("Orders", "SoldOutAtOnce", true, "Ausverkauftes sofort bestellen", "Order sold out products at once", group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Ausverkauftes wartet nicht, bis genug Kartons zusammen sind.|Sold out products do not wait for a full order.", needs: "Stock");
            Stock.ReserveOf = part => reserve.TryGetValue(part, out int n) ? n : reserveAll;
        }

        private static DeliveryService Delivery { get { return Shop.GetComponent<DeliveryService>(); } }

        // Her own setting, unless Stock Manager is used: then the spare cartons set there count
        private void ReadReserve()
        {
            reserve.Clear(); reserveAll = Number(spare.Value);
            string p = Path.Combine(Paths.ConfigPath, "tikiz.stockmanager.slot" + Career.ActiveSlot + ".txt");
            bool runs = BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("tikiz.stockmanager", out BepInEx.PluginInfo info) && info.Instance != null && info.Instance.enabled;
            foreach (string line in SlotFile.Peek(p, runs))
            {
                string[] f = line.Split(' ');
                if (f.Length == 2 && f[0] == "reserve") int.TryParse(f[1], out reserveAll);
                else if (f.Length == 3 && f[0] == "own" && int.TryParse(f[1], out int id) && int.TryParse(f[2], out int n)) reserve[id] = n;
            }
        }

        // What the open jobs still need, with everything that is in storage, in boxes or on the way taken off once
        private Dictionary<int, int> missingLast;
        private float missingAt = -100f;

        // For showing: a few seconds old is fine
        private Dictionary<int, int> MissingShown()
        {
            if (missingLast != null && Time.unscaledTime - missingAt < 3f) return missingLast;
            missingAt = Time.unscaledTime;
            return missingLast = Missing();
        }

        // What has to be ordered: without what she can take from the shop's own stock
        private Dictionary<int, int> Missing() { return NotInStock(MissingRaw()); }

        // What the open jobs still need and what is not set aside for them, wherever it lies
        private Dictionary<int, int> jobNeed;
        private float jobNeedAt = -100f;

        private int JobNeed(int part)
        {
            if (jobNeed == null || Time.unscaledTime - jobNeedAt > 0.5f) { jobNeedAt = Time.unscaledTime; jobNeed = JobNeeds(); }
            return jobNeed.TryGetValue(part, out int n) ? n : 0;
        }

        private Dictionary<int, int> JobNeeds()
        {
            var need = new Dictionary<int, int>();
            foreach (Dictionary<int, int> job in NeedsByJob()) foreach (KeyValuePair<int, int> q in job) Add(need, q.Key, q.Value);
            return need;
        }

        // The same job by job, in the order they were accepted
        private List<Dictionary<int, int>> NeedsByJob()
        {
            ShopProgress s = Shop;
            var all = new List<Dictionary<int, int>>();
            var open = new List<RepairJob>(); s.CopyRepairs(open);
            open.Sort((a, b) => Turn(a).CompareTo(Turn(b)));
            foreach (RepairJob j in open)
            {
                if (!j.InHand || (j.IsPerformanceContract && !ForList(s, j))) continue;
                var need = new Dictionary<int, int>();
                all.Add(need);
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
            return all;
        }

        // In the storage and free, in boxes or on the way
        private static int JobStock(int part)
        {
            return Shop.AvailablePartCount(part, PartCondition.New) + Shop.PhysicalUnitsForJob(part) + Delivery.IncomingUnits(part);
        }

        private Dictionary<int, int> MissingRaw()
        {
            Dictionary<int, int> need = JobNeeds();
            var missing = new Dictionary<int, int>();
            foreach (KeyValuePair<int, int> q in need)
            {
                int n = q.Value - JobStock(q.Key);
                if (n > 0) missing[q.Key] = Math.Min(n, 200);
            }
            return missing;
        }

        // A custom PC she builds. What the player has started with his own parts is left alone.
        private bool ForList(ShopProgress s, RepairJob j)
        {
            if (custom.Value != "build" || !s.JobCompletableNow(j, out _) || s.PerformanceBuildCovered(j)) return false;
            PcStore.Bench.PcAssembly pc = s.RepairMachine(j.Id);
            if (pc == null || !pc.IsDocumentReady) return true;
            Dictionary<int, int> list = s.RequiredJobParts(j);
            foreach (SlotInfo q in pc.Slots)
            {
                int id = pc.GetInstalledPartId(q.Id);
                if (id > 0 && !s.IsServiceTool(id) && !list.ContainsKey(id)) return false;
            }
            return true;
        }

        private static void Add(Dictionary<int, int> l, int id, int n) { l.TryGetValue(id, out int old); l[id] = old + n; }

        // For all jobs in one order. If the money is not enough for all, for as many of those accepted first as it is enough, and if it is not even
        // enough for the first one, for the next one it is enough for: that one brings money. Kept back is only what the first one costs.
        private bool DoJobParts()
        {
            if (!orderParts.Value) { held.Remove("jobs"); return false; }
            if (Throttled("jobs")) return false;
            held.Remove("jobs");
            // With all deliveries on the way nothing is ordered (see Order), but the money is still kept back
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady) return false;
            // The customer pays for these parts, so only the buffer holds them back and not the bills of the week
            long free = Shop.AvailableCashCents - Cents(buffer.Value) - Ahead("jobs");
            // What each job lacks after those before it have had their share, and entry k of the sums is for the first k + 1 of them together.
            // What she can take from the shop's own stock is not ordered.
            var left = new Dictionary<int, int>();
            var sum = new Dictionary<int, int>();
            List<Dictionary<int, int>> parts = new List<Dictionary<int, int>>(), tries = new List<Dictionary<int, int>>();
            foreach (Dictionary<int, int> need in NeedsByJob())
            {
                var lacks = new Dictionary<int, int>();
                foreach (KeyValuePair<int, int> q in need)
                {
                    if (!left.TryGetValue(q.Key, out int have)) have = JobStock(q.Key) + (Pulls ? InStock(q.Key) : 0);
                    left[q.Key] = Math.Max(0, have - q.Value);
                    if (q.Value > have) lacks[q.Key] = Math.Min(q.Value - have, 200);
                }
                if (lacks.Count == 0) continue;
                parts.Add(lacks);
                foreach (KeyValuePair<int, int> q in lacks) { sum.TryGetValue(q.Key, out int old); sum[q.Key] = Math.Min(old + q.Value, 200); }
                tries.Insert(0, new Dictionary<int, int>(sum));
            }
            for (int k = 1; k < parts.Count; k++) tries.Add(parts[k]);
            // No delivery slot is free: what could be paid now is kept back too, or a PC would be bought with it before the slot is free.
            // On top of that comes the first job the rest is not enough for, just as if the affordable ones had been ordered already.
            if (d.OrdersInFlight >= d.MaxOrdersInFlight)
                for (int i = 0; i < tries.Count; i++)
                {
                    long cost = Cost(tries[i]);
                    if (cost <= 0L || cost > free) continue;
                    long keep = cost;
                    for (int k = 0; k < parts.Count; k++)
                    {
                        if (i < parts.Count ? k < parts.Count - i : k == i - parts.Count + 1) continue;   // is in this one already
                        long more = Cost(parts[k]);
                        if (more <= free - cost) continue;
                        keep += more;
                        break;
                    }
                    held["jobs"] = keep;
                    jobsShort = "";   // something can be ordered as soon as a slot is free, so she goes then
                    return false;
                }
            foreach (Dictionary<int, int> what in tries)
            {
                if (!Affordable("jobs", what, free, false) || !Order("jobs", what, T("Teile bestellt für ", "Parts ordered for "), free)) continue;
                held.Remove("jobs"); tryNext.Remove("jobs");
                return true;
            }
            foreach (Dictionary<int, int> what in parts) if (!Affordable("jobs", what, free, true)) break;
            jobsShort = NeedKey();
            return false;
        }

        // What was missing when she last looked for it in vain
        private string jobsShort = "";

        private string NeedKey()
        {
            var l = new List<string>();
            foreach (KeyValuePair<int, int> q in Missing()) l.Add(q.Key + ":" + q.Value);
            l.Sort(StringComparer.Ordinal);
            return string.Join(",", l.ToArray());
        }

        // For all bought PCs that wait in one order. If the money is not enough for all, for as many as it is enough.
        private bool DoBoughtParts()
        {
            if (engine == null || !orderPlan.Value || !(ownPcs.Value || buildOwn.Value)) { held.Remove("bought"); return false; }
            if (Throttled("bought")) return false;
            held.Remove("bought");
            if (LastKept()) return false;
            List<Dictionary<int, int>> sets = Wanted(true);
            long free = Free - Ahead("bought");
            for (int k = sets.Count - 1; k >= 0; k--)
            {
                if (!Affordable("bought", sets[k], free, k == 0)) continue;
                string text = k == 0 ? T("Teile für einen angekauften PC bestellt, ", "Parts for a bought PC ordered, ") : T("Teile für ", "Parts for ") + (k + 1) + T(" angekaufte PCs bestellt, ", " bought PCs ordered, ");
                if (!Order("bought", sets[k], text, free)) continue;
                held.Remove("bought");
                return true;
            }
            return false;
        }

        // The case and the parts for the next PC she builds for sale
        private bool DoOwnParts()
        {
            if (engine == null || !buildOwn.Value) { held.Remove("own"); return false; }
            if (Throttled("own")) return false;
            held.Remove("own");
            if (LastKept()) return false;
            // All missing PCs in one order. If the money is not enough for all, for as many as it is enough.
            long free = Free - Ahead("own");
            for (int k = OwnSets(); k > 0; k--)
            {
                Dictionary<int, int> own = NotInStock(OwnNeeds(k));
                if (own.Count == 0) return false;
                if (!Affordable("own", own, free, k == 1)) continue;
                if (!Order("own", own, k == 1 ? T("Teile für einen neuen PC bestellt, ", "Parts for a new PC ordered, ") : T("Teile für ", "Parts for ") + k + T(" neue PCs bestellt, ", " new PCs ordered, "), free)) continue;
                held.Remove("own");
                return true;
            }
            return false;
        }

        // What the bought PCs that wait still need: entry k is for the first k + 1 of them together.
        // Every PC keeps what is meant for it, so parts that lie in the storage for one are not counted for the next.
        private List<Dictionary<int, int>> wantedLast;
        private float wantedAt = -100f;

        private List<Dictionary<int, int>> Wanted(bool fresh = false)
        {
            if (!fresh && wantedLast != null && Time.unscaledTime - wantedAt < 3f) return wantedLast;
            wantedAt = Time.unscaledTime;
            wantedRaw = WantedNow();
            // for ordering: without what she can take from the shop's own stock
            wantedLast = new List<Dictionary<int, int>>();
            foreach (Dictionary<int, int> set in wantedRaw) { Dictionary<int, int> rest = NotInStock(set); if (rest.Count > 0) wantedLast.Add(rest); }
            return wantedLast;
        }

        private int customersFirst;   // bought PCs that wait because customers lack the same part
        private List<Dictionary<int, int>> wantedRaw = new List<Dictionary<int, int>>();

        private List<Dictionary<int, int>> WantedNow()
        {
            var sets = new List<Dictionary<int, int>>();
            var keep = new HashSet<PcStore.Bench.PcAssembly>();
            var sum = new Dictionary<int, int>();
            customersFirst = 0;
            for (int round = 0; round < 2; round++)
                foreach (PcStore.Bench.PcMobility pc in PcStore.SceneSet<PcStore.Bench.PcMobility>.Active)
                {
                    if (!Mine(pc) || pc.Assembly.RepairJobId != 0 || pc.IsBenched != (round == 0)) continue;
                    if (pc.Assembly.TradeInId != 0 && !ownPcs.Value) continue;   // switched off: she carries them for the crew, but buys nothing for them
                    if (CrewLeaves(pc.Assembly)) continue;   // nobody works on this kind while the crew is on duty
                    string state = Bench(pc.Assembly, false);
                    if (state != "parts" && state != "start") continue;
                    keep.Add(pc.Assembly);
                    engine.Hold(pc.Assembly);
                    if (state != "parts") continue;
                    Dictionary<int, int> gaps = engine.Gaps(pc.Assembly);
                    if (engine.JobsWait) customersFirst++;
                    if (gaps.Count == 0) continue;
                    foreach (KeyValuePair<int, int> q in gaps) Add(sum, q.Key, q.Value);
                    sets.Add(new Dictionary<int, int>(sum));
                }
            engine.Release(keep);
            return sets;
        }

        // A large order goes out in several deliveries. It is only begun if the money is there for all of it, otherwise half a PC would lie around.
        // last: there is no smaller one, so the money is kept back for this one.
        private bool Affordable(string post, Dictionary<int, int> what, long free, bool last)
        {
            if (Delivery == null || what.Count == 0) return true;
            long sum = Cost(what);
            if (sum <= free) return true;
            if (last) { held[post] = sum; tryNext[post] = Time.time + 20f; Tight(sum); }
            return false;
        }

        // The parts together with the fees of all the deliveries they need
        private long Cost(Dictionary<int, int> what)
        {
            DeliveryService d = Delivery;
            ShopProgress s = Shop;
            long sum = 0L;
            var rest = new Dictionary<int, int>();
            foreach (KeyValuePair<int, int> q in what)
            {
                PartDefinition p = s.Parts.GetOrNull(q.Key);
                if (p == null || q.Value <= 0 || !s.WorkshopPartUnlocked(p)) continue;
                sum += (long)s.WholesaleCents(p) * q.Value;
                rest[q.Key] = q.Value;
            }
            // packed trip by trip the way Order does it, and the fee of each is the one the game takes
            for (int trip = 0; rest.Count > 0 && trip < 50; trip++)
            {
                var lines = new List<int>();
                int cartons = 0;
                foreach (int id in new List<int>(rest.Keys))
                {
                    int n = rest[id], line = OrderRules.PackUnitLine(id, n), c = d.CartonsForLine(line);
                    while (n > 1 && cartons + c > s.DeliveryCartonCap) { line = OrderRules.PackUnitLine(id, --n); c = d.CartonsForLine(line); }
                    if (lines.Count >= OrderRules.MaxLinesPerOrder || cartons + c > s.DeliveryCartonCap) break;
                    lines.Add(line); cartons += c;
                    if ((rest[id] -= n) <= 0) rest.Remove(id);
                }
                if (lines.Count == 0) break;
                sum += d.FeeFor(lines.ToArray(), lines.Count);
            }
            return sum;
        }

        // what: without what lies in the shop's own stock, she fetches that from there
        private bool Order(string post, Dictionary<int, int> what, string text, long free)
        {
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady || d.OrdersInFlight >= d.MaxOrdersInFlight) return false;
            if (what.Count == 0) return false;
            ShopProgress s = Shop;
            var lines = new List<int>();
            int cartons = 0, units = 0;
            string list = "";
            foreach (KeyValuePair<int, int> q in what)
            {
                // What does not fit into this delivery comes with the next one
                int n = q.Value, line = OrderRules.PackUnitLine(q.Key, n), c = d.CartonsForLine(line);
                while (n > 1 && cartons + c > s.DeliveryCartonCap) { line = OrderRules.PackUnitLine(q.Key, --n); c = d.CartonsForLine(line); }
                if (lines.Count >= OrderRules.MaxLinesPerOrder || cartons + c > s.DeliveryCartonCap) break;
                PartDefinition p = s.Parts.GetOrNull(q.Key);
                if (p == null || !s.WorkshopPartUnlocked(p)) continue;
                lines.Add(line); cartons += c; units += n;
                list += (list.Length > 0 ? ", " : "") + (n > 1 ? n + "x " : "") + p.displayName;
            }
            if (lines.Count == 0) { tryNext[post] = Time.time + 20f; return false; }   // nothing of it can be ordered: no reason to go to the office again and again
            if (!Place(d, lines.ToArray(), free, out long total))
            {
                // Not enough money: it is kept back for this, and what comes after it in the order gets only the rest
                if (total > free) held[post] = total;
                tryNext[post] = Time.time + 20f;
                return false;
            }
            Did(text + Money(total) + ": " + Cut(list, 70));
            return true;
        }

        // The last free delivery is kept for customers: for parts of their jobs and for the goods of a business order.
        // Otherwise shelf stock takes it, and what has a deadline waits until one of the vans has been there.
        private bool lastKept;
        private float lastKeptAt = -100f;

        private bool LastKept(bool shown = false)
        {
            if (shown && Time.unscaledTime - lastKeptAt < 3f) return lastKept;
            lastKeptAt = Time.unscaledTime; lastKept = false;
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady || d.MaxOrdersInFlight < 2 || d.OrdersInFlight != d.MaxOrdersInFlight - 1) return false;
            if (orderParts.Value)
                foreach (int part in (shown ? MissingShown() : Missing()).Keys)
                {
                    PartDefinition p = Shop.Parts.GetOrNull(part);
                    if (p != null && Shop.WorkshopPartUnlocked(p)) return lastKept = true;
                }
            return lastKept = Accepted(out BusinessOrderRow r) && BizMissing(r, null) > 0;
        }

        private static string Reserved { get { return T("der letzte Lieferplatz bleibt für Kundenware frei", "the last delivery is kept for customer goods"); } }

        // Why nothing was ordered last time
        private string stockWhy = "";

        private bool DoStock()
        {
            if (!orderStock.Value || Time.time < stockNext) return false;
            stockNext = Time.time + 30f;
            stockWhy = T("nichts fehlt", "nothing is missing");
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady || d.OrdersInFlight >= d.MaxOrdersInFlight) { stockWhy = T("alle Lieferplätze belegt", "all deliveries are taken"); return false; }
            if (LastKept()) { stockWhy = Reserved; return false; }
            ReadReserve();
            var cart = new StoreCart();
            if (!Stock.Collect(d, cart)) return false;
            long free = Free - d.FeeForCartons(Shop.DeliveryCartonCap);
            if (perDay.Value != "∞") free = Math.Min(free, Cents(perDay.Value) - stockSpent);
            free -= Ahead("stock");
            if (free <= 0) { stockWhy = T("kein Geld dafür frei", "no money free for it"); return false; }
            bool empty = false;
            foreach (Row r in Stock.Rows.Values) if (Stock.Orderable(r) && r.Order > 0 && r.Have <= 0) empty = true;
            int n = Stock.ToCart(cart, out _, out _, free);
            if (n == 0) return false;
            int least = minCartons.Value == "full" ? Shop.DeliveryCartonCap : Number(minCartons.Value);
            if (n < least && !(soldOut.Value && empty)) { stockWhy = n + T(" Kartons fehlen, bestellt ab ", " cartons missing, orders from ") + least; return false; }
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
            string t = T("Bestellung wartet, dafür ist gerade kein Geld frei: ", "Order waits, no money is free for it right now: ") + Money(total);
            if (last == t) return;
            last = t; version++;
            L.LogInfo(t);
        }
    }
}