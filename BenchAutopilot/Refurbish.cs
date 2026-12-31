// Bought PCs are made fit for sale as they are: cleaned, the broken part replaced, a missing part fitted, fresh thermal paste where it is needed, system and stress test.
// Parts come from the workshop storage first, used ones too if wanted, and are only ordered when nothing there fits.
using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using PcStore.Bench;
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
        private ConfigEntry<bool> refurb, useUsed, spareCase;
        // same, equal, cheapest
        private ConfigEntry<string> swap;
        private static string[] SwapModes() { return new[] { "same", "equal", "cheapest" }; }
        // Bought PCs that have been looked into. Only then is known what they need.
        private HashSet<int> looked = new HashSet<int>();
        // What was in a PC and worked before it was taken apart, by machine: slot, part, condition. So everything that has to come out on the way goes back in.
        private Dictionary<int, List<int[]>> before = new Dictionary<int, List<int[]>>();
        // Refurbished as far as the autopilot can, but the game still refuses the sale: why
        private Dictionary<int, string> stuck = new Dictionary<int, string>();
        private float keptNext;

        // One part that has to go into a bought PC
        private sealed class Fix
        {
            internal int Slot, Old, Part;
            internal PartCondition Cond = PartCondition.New;
            internal bool Have, Broken, Back, Better;
        }

        private bool IsRefurb(PcAssembly a) { return refurb != null && refurb.Value && a != null && a.RepairJobId == 0 && a.TradeInId != 0 && !a.IsTheShopPc; }

        // What lies in the storage for this PC right now, with everything that is meant for other PCs taken off
        private int InStock(PcAssembly a, ShopProgress s, int part, PartCondition c, Dictionary<long, int> taken)
        {
            long code = Seller.Code(part, c);
            int n = s.AvailablePartCount(part, c) - Shared.KeptCount(code, a.MachineId);
            if (c == PartCondition.New) n -= Promised(part, a) + Claimed(part, a) + JobsFirst(part, a);
            taken.TryGetValue(code, out int t);
            return n - t;
        }

        private bool Take(PcAssembly a, ShopProgress s, int part, PartCondition c, Dictionary<long, int> taken)
        {
            if (InStock(a, s, part, c, taken) <= 0) return false;
            long code = Seller.Code(part, c);
            taken.TryGetValue(code, out int t); taken[code] = t + 1;
            return true;
        }

        // Which part goes into this place: the same model from the storage, then anything in the storage that fits, then an order
        private Fix Choose(PcAssembly a, ShopProgress s, SlotInfo q, int old, bool broken, Dictionary<long, int> taken)
        {
            var f = new Fix { Slot = q.Id, Old = old, Broken = broken };
            PartDefinition same = old > 0 ? a.Catalog.GetOrNull(old) : null;
            if (s.FreeBuildActive && same != null) { f.Part = old; f.Have = true; return f; }
            if (same != null)
            {
                if (useUsed.Value && Take(a, s, old, PartCondition.Used, taken)) { f.Part = old; f.Cond = PartCondition.Used; f.Have = true; return f; }
                if (Take(a, s, old, PartCondition.New, taken)) { f.Part = old; f.Have = true; return f; }
            }
            // Another model: for a missing part always, for a broken one as chosen. "Equal" never puts in something worth less than what was there.
            bool other = same == null || swap.Value != "same";
            int least = same != null && swap.Value != "cheapest" ? s.WholesaleCents(same) : 0;
            if (other)
                foreach (PartCondition c in useUsed.Value ? new[] { PartCondition.Used, PartCondition.New } : new[] { PartCondition.New })
                {
                    PartDefinition best = null;
                    foreach (PartDefinition d in s.Parts.Parts)
                    {
                        if (d == null || d.Category != q.Category || d.partId == old || s.WholesaleCents(d) < least || InStock(a, s, d.partId, c, taken) <= 0) continue;
                        if (!FitRules.CheckFit(d, in q, a, out _)) continue;
                        if (best == null || s.WholesaleCents(d) < s.WholesaleCents(best)) best = d;
                    }
                    if (best != null && Take(a, s, best.partId, c, taken)) { f.Part = best.partId; f.Cond = c; f.Have = true; return f; }
                }
            // Nothing in the storage: the same model if the supplier has it, otherwise the cheapest one that fits
            if (same != null && s.WorkshopPartUnlocked(same)) { f.Part = old; return f; }
            if (other)
            {
                PartDefinition best = null;
                foreach (PartDefinition d in s.Parts.Parts)
                {
                    if (d == null || d.Category != q.Category || s.WholesaleCents(d) < least || !s.WorkshopPartUnlocked(d) || !FitRules.CheckFit(d, in q, a, out _)) continue;
                    if (best == null || s.WholesaleCents(d) < s.WholesaleCents(best)) best = d;
                }
                if (best != null) f.Part = best.partId;
            }
            return f;
        }

        // Everything this PC needs to be sold: a replacement for every broken part, what was taken out and has to go back, and a part for every kind that is missing altogether
        private List<Fix> Fixes(PcAssembly a, out string block)
        {
            block = "";
            var l = new List<Fix>();
            ShopProgress s = a.WorkshopLedger;
            var taken = new Dictionary<long, int>();
            var there = new HashSet<PartCategory>();
            var slots = new List<SlotInfo>(a.Slots);
            slots.Sort((x, y) => Order(x.Category) != Order(y.Category) ? Order(x.Category).CompareTo(Order(y.Category)) : x.Id.CompareTo(y.Id));
            before.TryGetValue(a.MachineId, out List<int[]> was);
            foreach (SlotInfo q in slots)
            {
                if (Order(q.Category) >= 99) continue;
                int id = a.GetInstalledPartId(q.Id);
                if (id > 0)
                {
                    there.Add(q.Category);
                    if (!a.IsPartWorking(q.Id)) l.Add(Choose(a, s, q, id, true, taken));
                    continue;
                }
                // Taken out earlier and still in the storage: it goes back where it was
                int[] w = was != null ? was.Find(x => x[0] == q.Id) : null;
                if (w == null) continue;
                if (s.FreeBuildActive || Take(a, s, w[1], (PartCondition)w[2], taken))
                {
                    l.Add(new Fix { Slot = q.Id, Part = w[1], Cond = (PartCondition)w[2], Have = true, Back = true });
                    there.Add(q.Category);
                }
                else was.Remove(w);
            }
            if (!there.Contains(PartCategory.Motherboard)) { block = T("Ohne Mainboard lässt sich dieser PC nicht aufbereiten. Bau ihn nach einer Vorlage um.", "Without a motherboard this PC cannot be refurbished. Rebuild it from a build plan."); return l; }
            foreach (PartCategory c in new[] { PartCategory.Cpu, PartCategory.CpuCooler, PartCategory.Ram, PartCategory.Psu, PartCategory.Storage, PartCategory.Gpu })
            {
                if (there.Contains(c)) continue;
                Fix best = null;
                var places = slots.FindAll(x => x.Category == c && a.GetInstalledPartId(x.Id) == 0);
                // A single memory module belongs into the second place
                if (c == PartCategory.Ram && places.Count == 4) { SlotInfo first = places[0]; places[0] = places[1]; places[1] = first; }
                foreach (SlotInfo q in places)
                {
                    Fix f = Choose(a, s, q, 0, false, new Dictionary<long, int>(taken));
                    if (f.Part > 0 && (best == null || (f.Have && !best.Have))) best = f;
                    if (best != null && best.Have) break;
                }
                if (best == null) { block = T("Kein passendes Teil zu bekommen: ", "No fitting part to be had: ") + Kind(c) + "."; return l; }
                if (best.Have) { long code = Seller.Code(best.Part, best.Cond); taken.TryGetValue(code, out int t); taken[code] = t + 1; }
                l.Add(best);
            }
            // A better cooler for an own PC, if the setting says so and there is one in the storage (no budget: it is your PC)
            if (OwnCooler)
                foreach (SlotInfo q in slots)
                {
                    int id = a.GetInstalledPartId(q.Id);
                    if (q.Category != PartCategory.CpuCooler || id <= 0 || !a.IsPartWorking(q.Id) || l.Exists(x => x.Slot == q.Id)) continue;
                    PartCondition cond = PartCondition.New;
                    PartDefinition d = BetterCooler(a, q, id, 0, part =>
                    {
                        foreach (PartCondition c in useUsed.Value ? new[] { PartCondition.Used, PartCondition.New } : new[] { PartCondition.New })
                            if (InStock(a, s, part, c, taken) > 0) { cond = c; return true; }
                        return false;
                    });
                    if (d == null || !Take(a, s, d.partId, cond, taken)) continue;
                    l.Add(new Fix { Slot = q.Id, Old = id, Part = d.partId, Cond = cond, Have = true, Better = true });
                }
            foreach (Fix f in l) if (f.Part <= 0) { block =T("Kein passender Ersatz zu bekommen: ", "No fitting replacement to be had: ") + a.Catalog.GetOrNull(f.Old).displayName + (swap.Value != "same" ? "." : T(". Mit „Gleichwertig“ ginge ein anderes Modell.", ". With \"Equal or better\" another model would do.")); break; }
            return l;
        }

        // Used parts that belong to this PC are not for sale and not for other PCs: what waits in the storage to go back in, and what is planned for it
        private void Keep(PcAssembly a, List<Fix> fixes, bool all)
        {
            var k = new Dictionary<long, int>();
            if (fixes != null) foreach (Fix f in fixes) if (f.Have && f.Cond == PartCondition.Used) Count(k, Seller.Code(f.Part, f.Cond));
            if (all && before.TryGetValue(a.MachineId, out List<int[]> was))
                foreach (int[] w in was) if ((PartCondition)w[2] == PartCondition.Used && !(fixes != null && fixes.Exists(x => x.Back && x.Slot == w[0]))) Count(k, Seller.Code(w[1], PartCondition.Used));
            if (k.Count > 0) Shared.Kept[a.MachineId] = k; else Shared.Kept.Remove(a.MachineId);
        }

        // Used parts that were taken out of another bought PC and go back into it. What is only planned for one that waits does not count: customers come first.
        private int KeptApart(int part, PcAssembly a)
        {
            int n = 0;
            long code = Seller.Code(part, PartCondition.Used);
            foreach (KeyValuePair<int, Dictionary<long, int>> k in Shared.Kept)
            {
                if ((a != null && k.Key == a.MachineId) || !k.Value.TryGetValue(code, out int m)) continue;
                bool apart = false;
                foreach (Dictionary<int, List<int[]>> b in Crew.Apart.Values) if (b.ContainsKey(k.Key)) apart = true;
                if (!apart) foreach (object o in Shared.Busy) if (o is PcAssembly w && w != null && w.IsDocumentReady && w.MachineId == k.Key) apart = true;
                if (apart) n += m;
            }
            return n;
        }

        private static void Count(Dictionary<long, int> k, long code) { k.TryGetValue(code, out int n); k[code] = n + 1; }

        // PCs that are gone or finished keep nothing back
        private void PruneKept()
        {
            if (Time.unscaledTime < keptNext) return;
            keptNext = Time.unscaledTime + 5f;
            var here = new HashSet<int>();
            foreach (PcMobility m in PcStore.SceneSet<PcMobility>.Active)
                if (m != null && m.Assembly != null && m.Assembly.IsDocumentReady && m.Assembly.TradeInId != 0 && !m.Assembly.ReadyForSale) here.Add(m.Assembly.MachineId);
            foreach (int id in new List<int>(Shared.Kept.Keys)) if (!here.Contains(id)) Shared.Kept.Remove(id);
            foreach (int id in new List<int>(before.Keys)) if (!here.Contains(id)) before.Remove(id);
            foreach (int id in new List<int>(stuck.Keys)) if (!here.Contains(id)) stuck.Remove(id);
        }

        private void LookRefurb(PcAssembly a)
        {
            PruneKept();
            ShopProgress s = a.WorkshopLedger;
            if (s == null || !s.IsReady) { planBlock = planReason = T("Werkstattlager ist noch nicht bereit.", "Workshop storage is not ready yet."); return; }
            if (PcAssembly.OriginCondition(a.CaseOrigin) == PartCondition.Broken) { planBlock = planReason = T("Das Gehäuse ist defekt, so wäre der PC unverkäuflich.", "The case is broken, so the PC could not be sold."); return; }
            if (a.ReadyForSale) return;
            if (stuck.TryGetValue(a.MachineId, out string why)) { planBlock = planReason = T("Aufbereitet, aber das Spiel gibt ihn nicht frei: ", "Refurbished, but the game does not clear it for sale: ") + why; return; }
            // Not looked into yet: nothing is known, the work starts with that
            if (!looked.Contains(a.MachineId) && !before.ContainsKey(a.MachineId)) return;
            List<Fix> fixes = Fixes(a, out string block);
            if (block.Length > 0) { planBlock = planReason = block; return; }
            string gaps = "";
            var seen = new HashSet<int>();
            foreach (Fix f in fixes) if (f.Cond == PartCondition.New) planParts.Add(f.Part);
            foreach (Fix f in fixes)
            {
                if (f.Cond != PartCondition.New || !seen.Add(f.Part)) continue;
                int open = 0, gap = 0;
                foreach (Fix g in fixes) if (g.Cond == PartCondition.New && g.Part == f.Part) { open++; if (!g.Have) gap++; }
                planOpen += open; planMissing += gap;
                LookOrder(a, s, f.Part, open, gap);
                if (gap > 0) gaps += (gaps.Length > 0 ? ", " : "") + (gap > 1 ? gap + "x " : "") + a.Catalog.GetOrNull(f.Part).displayName;
            }
            PriceOrder(s);
            Keep(a, fixes, true);
            if (planMissing > 0) planBlock = T("Fehlt neu im Werkstattlager: ", "Missing new in workshop storage: ") + gaps;
        }

        private void StartRefurb(PcAssembly a)
        {
            startedAt = Time.unscaledTime;
            rebuilds.RemoveAll(x => x.Done && x.A == a);
            var n = new Refurbish(this, a);
            n.Want.AddRange(planParts);   // promised from the first moment, a colleague may start the next PC while this one is being cleaned
            claims.Remove(a);
            rebuilds.Add(n); StartCoroutine(n.Run());
        }

        private string RefurbTile(PcAssembly a, Rebuild last, out bool can)
        {
            can = false;
            if (a.ReadyForSale) return last != null && last.Ok && Time.unscaledTime < last.ShowUntil ? T("Fertig", "Done") : T("Fertig aufbereitet", "Refurbished");
            if (stuck.ContainsKey(a.MachineId)) { can = true; return T("Aufbereiten", "Refurbish") + "\n" + T("noch einmal", "once more"); }
            if (planReason.Length > 0) return T("Aufbereiten", "Refurbish");
            if (planMissing > 0) { can = orderUnits > 0; return OrderTile(); }
            can = true;
            if (last is Refurbish && !last.Ok) return T("Aufbereitung fortsetzen", "Continue refurbishing");
            return T("Aufbereiten", "Refurbish");
        }

        private void PressRefurb(PcAssembly a)
        {
            stuck.Remove(a.MachineId);
            planNext = 0f; Look(a);
            if (a.ReadyForSale) { Tell(T("Der PC ist schon fertig und kann in den Verkauf.", "This PC is already finished and ready for sale.")); return; }
            if (planReason.Length > 0) { Tell(planReason); return; }
            if (planMissing > 0) { PressOrder(a); return; }
            StartRefurb(a);
            Tell(T("Aufbereiten läuft. Du kannst weggehen.", "Refurbishing started. You can walk away."));
        }

        private sealed class Refurbish : Rebuild
        {
            internal Refurbish(Plugin plugin, PcAssembly a) : base(plugin, a, T("Aufbereiten", "Refurbish"), new List<int>(), true) { }

            // Nothing that goes back in is sold. A broken part that was replaced is, if wanted.
            protected override bool Sells { get { return false; } }
            protected override string Head { get { return Ok ? T("Aufbereitung fertig", "Refurbishing finished") : T("Aufbereitung angehalten", "Refurbishing stopped"); } }

            private List<SlotInfo> Panels() { List<SlotInfo> l = Copy(); l.RemoveAll(s => s.Category != PartCategory.CasePanel); return l; }

            // Look inside with the panel off and the PC running, like by hand. Then it is known what is broken and what is missing.
            private IEnumerator LookInside()
            {
                foreach (SlotInfo s in Panels()) yield return TakeOut(s.Id);
                Say(T("Fehlersuche: PC wird offen eingeschaltet.", "Looking for faults: switching on with the panel off."));
                p.ownPower = true;
                try { A.RequestSetPower(true); } finally { p.ownPower = false; }
                yield return Pause(4f);
                yield return Power(false);
                string list = "";
                foreach (SlotInfo s in Copy())
                    if (Order(s.Category) < 99 && A.GetInstalledPartId(s.Id) > 0 && !A.IsPartWorking(s.Id)) list += (list.Length > 0 ? ", " : "") + Label(A, s);
                p.looked.Add(A.MachineId);
                Say(list.Length > 0 ? T("Defekt: ", "Broken: ") + list : T("Kein Teil ist defekt.", "No part is broken."));
                yield return Pause(1.5f);
                p.planNext = 0f;
            }

            // What is in and works, so it can go back after it had to come out
            private List<int[]> Remember()
            {
                if (!p.before.TryGetValue(A.MachineId, out List<int[]> was)) p.before[A.MachineId] = was = new List<int[]>();
                foreach (SlotInfo s in Copy())
                {
                    if (Order(s.Category) >= 99) continue;
                    int id = A.GetInstalledPartId(s.Id);
                    if (id <= 0) continue;
                    was.RemoveAll(x => x[0] == s.Id);
                    if (A.IsPartWorking(s.Id)) was.Add(new[] { s.Id, id, (int)PcAssembly.OriginCondition(A.InstalledOrigin(s.Id)) });
                }
                return was;
            }

            private bool OldPaste()
            {
                foreach (SlotInfo s in Copy()) if (s.Category == PartCategory.Cpu && A.GetInstalledPartId(s.Id) > 0 && A.IsPartWorking(s.Id) && !A.HasGoodPaste(s.Id)) return true;
                return false;
            }

            protected override IEnumerator Main()
            {
                int me = A.MachineId;
                p.stuck.Remove(me);
                yield return Power(false);
                yield return Clean();
                if (!p.looked.Contains(me)) yield return LookInside();

                List<Fix> fixes = p.Fixes(A, out string block);
                if (block.Length > 0) throw new Halt(block);
                Want.Clear();
                string gaps = "";
                foreach (Fix f in fixes)
                {
                    if (f.Cond == PartCondition.New) Want.Add(f.Part);
                    if (!f.Have) gaps += (gaps.Length > 0 ? ", " : "") + A.Catalog.GetOrNull(f.Part).displayName;
                }
                // Nothing is taken apart before the parts are here
                if (gaps.Length > 0) throw new Halt(T("Fehlt im Werkstattlager: ", "Missing in workshop storage: ") + gaps + "." + (p.KeyName.Length > 0 ? T(" Bestellen mit ", " Order with ") + p.KeyName + "." : ""));

                List<int[]> was = Remember();
                p.Keep(A, fixes, true);
                bool paste = OldPaste(), loose = false;
                foreach (SlotInfo s in Copy()) if (s.Category != PartCategory.CasePanel && A.GetInstalledPartId(s.Id) != 0 && ((s.PostFastenerCount > 0 && A.GetFastenerMask(s.Id) != s.FullPostFastenerMask) || (s.HasLatch && A.IsLatchOpen(s.Id)))) loose = true;
                if (fixes.Count > 0 || paste || A.HasDust || loose) foreach (SlotInfo s in Panels()) yield return TakeOut(s.Id);

                // 1. Broken parts out
                foreach (Fix f in fixes)
                {
                    if (!f.Broken) continue;
                    int part = A.GetInstalledPartId(f.Slot);
                    if (part <= 0) continue;
                    yield return TakeOut(f.Slot);
                    yield return SellNow(part, PartCondition.Broken);
                }
                // 1b. A working cooler that makes room for a better one (setting "Better cooler"): out into the storage as a used part
                foreach (Fix f in fixes)
                {
                    if (!f.Better || A.GetInstalledPartId(f.Slot) != f.Old) continue;
                    Say(T("Besserer Kühler kommt rein: ", "A better cooler goes in: ") + A.Catalog.GetOrNull(f.Part).displayName);
                    yield return TakeOut(f.Slot);
                }
                // 2. Old thermal paste: the cooler comes off and goes back on with fresh paste
                if (paste)
                    foreach (SlotInfo s in Copy())
                        if (s.Category == PartCategory.CpuCooler && A.GetInstalledPartId(s.Id) > 0 && !PasteGood(s)) yield return TakeOut(s.Id);

                // 3. Everything in: replacements, missing parts and what had to come out on the way
                yield return Settle();
                for (int round = 0; round < 60; round++)
                {
                    SlotInfo next = default(SlotInfo); int part = 0; PartCondition cond = PartCondition.New;
                    foreach (SlotInfo s in Copy())
                    {
                        if (Order(s.Category) >= 99 || A.GetInstalledPartId(s.Id) != 0) continue;
                        int id = 0; PartCondition c = PartCondition.New;
                        foreach (Fix f in fixes) if (f.Slot == s.Id) { id = f.Part; c = f.Cond; }
                        if (id <= 0) foreach (int[] w in was) if (w[0] == s.Id) { id = w[1]; c = (PartCondition)w[2]; }
                        if (id <= 0) continue;
                        if (part == 0 || Order(s.Category) < Order(next.Category)) { next = s; part = id; cond = c; }
                    }
                    if (part == 0) break;
                    if (round == 59) throw new Halt(T("Einbau hängt fest.", "Fitting is stuck."));
                    yield return InstallAt(next, part, cond);
                }
                yield return Settle();
                yield return CloseUp();
                yield return Software();

                p.before.Remove(me);
                Shared.Kept.Remove(me);
                Ok = A.ReadyForSale;
                if (Ok) Say(T("Aufbereitet, kann in den Verkauf.", "Refurbished, ready for sale."));
                else
                {
                    string why = Clear(A.SaleReadinessIssue);
                    p.stuck[me] = why;
                    Say(T("Aufbereitet, aber noch nicht verkaufsbereit: ", "Refurbished, but not ready for sale yet: ") + why);
                }
            }
        }
    }
}
