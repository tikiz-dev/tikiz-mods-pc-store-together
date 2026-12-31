// Starting a rebuild or a repair. Used by the tile of the bench autopilot and, in its own DLL, by the branch manager.
using System.Collections.Generic;
using PcStore;
using PcStore.Bench;
using PcStore.World;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Game;
using static Tikiz.Common.Lang;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private float startedAt, orderedAt;
        // Where the air jet comes from. Without one it is the view of the player.
        internal Transform hand;
        // With several figures: the hand of the one that works on this PC
        internal System.Func<PcAssembly, Transform> HandOf { get; set; }
        internal System.Func<PcAssembly, bool> Away;

        private void StartRebuild(PcAssembly a)
        {
            startedAt = Time.unscaledTime;
            rebuilds.RemoveAll(x => x.Done && x.A == a);
            var n = new Rebuild(this, a, planUsed, new List<int>(planParts), planTest.Value);
            claims.Remove(a);
            rebuilds.Add(n); StartCoroutine(n.Run());
        }

        // How it stands with a PC, and start it if possible. run, busy, done, start, parts, no
        internal string Bridge(PcAssembly a, bool start)
        {
            if (!Host(a) || a.IsTheShopPc) return "no";
            if (Running(a) != null) return "run";
            if (Shared.Busy.Contains(a)) return "busy";
            planNext = 0f; Look(a);
            if (IsRepair(a))
            {
                if (!Job(a, out RepairJob job) || planReason.Length > 0) return "no";
                if (Finished(a, job)) return "done";
                if (planMissing > 0) return "parts";
                if (!start) return "start";
                if (job.Status != RepairStatus.InWorkshop) return "no";
                StartRepair(a, job);
                return "run";
            }
            if (IsRefurb(a))
            {
                if (a.ReadyForSale) return "done";
                if (planReason.Length > 0) return "no";
                if (planMissing > 0) return "parts";
                if (!start) return "start";
                StartRefurb(a);
                return "run";
            }
            if (a.RepairJobId != 0 || planNames.Count == 0) return "no";
            // Finished and built by the shop itself, or on sale already: it stays as it is, also when the build plan was changed afterwards
            if (a.ReadyForSale && (planOpen == 0 || a.TradeInId == 0 || OnSale(a))) return "done";
            if (planReason.Length > 0) return "no";
            if (planMissing > 0) return "parts";
            if (!start) return "start";
            StartRebuild(a);
            return "run";
        }

        private static bool OnSale(PcAssembly a)
        {
            PcMobility pc = a.GetComponent<PcMobility>();
            ShelfUnit on = pc != null && pc.IsOnDisplay ? ShelfUnit.Find(pc.DisplayShelfId) : null;
            return on != null && on.Definition != null && on.Definition.customPcDisplay && !on.Definition.pcStorage;
        }

        // How many of these the PCs in work still take from the storage
        internal int Taken(int part) { return Promised(part, null); }

        // For the plan on screen: with what is set aside for a customer PC somebody else has just begun
        internal int TakenForJobs(int part) { return Promised(part, null) + Crew.Claimed(BookName, part, null, true); }

        // What would have to be ordered for this PC, with everything on the way taken off
        internal Dictionary<int, int> Gaps(PcAssembly a)
        {
            var l = new Dictionary<int, int>();
            planNext = 0f; Look(a);
            if (planReason.Length == 0) for (int i = 0; i < orderIds.Count; i++) { l.TryGetValue(orderIds[i], out int n); l[orderIds[i]] = n + orderCounts[i]; }
            return l;
        }

        // Parts this PC waits for that are not in the storage yet, no matter whether they lie somewhere or are on the way
        internal void Short(PcAssembly a, HashSet<int> into)
        {
            planNext = 0f; Look(a);
            if (planReason.Length > 0 || planMissing == 0) return;
            foreach (int id in planParts)
                if (Times(planParts, id) - Inside(a, id) > a.WorkshopLedger.AvailablePartCount(id, PartCondition.New, a.RepairJobId)) into.Add(id);
        }

        // Parts that are already in, of how many
        internal string Progress(PcAssembly a)
        {
            Rebuild r = Running(a);
            if (r == null || r.Want.Count == 0 || a.LoadTestRunning) return "";
            int n = 0;
            foreach (int id in new HashSet<int>(r.Want)) n += System.Math.Min(Times(r.Want, id), Inside(a, id));
            return n + "/" + r.Want.Count;
        }

        internal bool Works(PcAssembly a) { return Running(a) != null; }

        internal bool SellsBroken { get { return sellBroken.Value; } }

        internal static string[] AllPlans() { return PlanNames(); }

        // This PC is built from this plan, whatever the settings say
        internal void Pin(PcAssembly a, string plan)
        {
            if (planOf.TryGetValue(a.MachineId, out string old) && old == plan) return;
            planOf[a.MachineId] = plan; planNext = 0f;
        }

        // The case and the parts of a build plan. An empty name is the first plan.
        internal bool PlanOf(string plan, out string name, out int caseId, out List<int> parts)
        {
            name = ""; caseId = 0; parts = new List<int>();
            StoreCareer c = StoreCareer.Instance;
            ShopProgress s = SceneLookup.First<ShopProgress>();
            if (c == null || c.BuildLibrary == null || !c.BuildLibrary.IsReady || s == null) return false;
            bool found = false;
            for (int round = 0; round < 2 && !found; round++)
                foreach (KeyValuePair<int, BuildPlan> p in c.BuildLibrary.All)
                {
                    if (round == 0 && p.Value.Name.ToString() != plan) continue;
                    name = p.Value.Name.ToString();
                    foreach (int id in p.Value.PartIds)
                    {
                        PartDefinition d = id > 0 ? s.Parts.GetOrNull(id) : null;
                        if (d is CaseDefinition) caseId = id;
                        else if (d != null && Order(d.Category) < 99) parts.Add(id);
                    }
                    found = true;
                    break;
                }
            return found && parts.Count > 0;
        }

        // A plan whose PC would fail every stress test, or "": the game's own rule, 50 W for the rest of the PC
        internal static string Weak(PartCatalog all, List<int> parts)
        {
            CpuDefinition cpu = null; GpuDefinition gpu = null; PsuDefinition psu = null; CoolerDefinition cooler = null;
            foreach (int id in parts)
            {
                PartDefinition d = all != null ? all.GetOrNull(id) : null;
                if (d is CpuDefinition) cpu = (CpuDefinition)d; else if (d is GpuDefinition) gpu = (GpuDefinition)d; else if (d is PsuDefinition) psu = (PsuDefinition)d; else if (d is CoolerDefinition) cooler = (CoolerDefinition)d;
            }
            string so = T("So läuft die Vorlage nicht. ", "This build plan would not run. ");
            int watts = 50 + (cpu != null ? cpu.powerDrawWatts : 0) + (gpu != null ? gpu.powerDrawWatts : 0);
            if (psu != null && watts > psu.wattage) return so + T("Netzteil zu schwach: ", "Power supply too weak: ") + watts + " W / " + psu.wattage + " W";
            if (cpu != null && cooler != null && cpu.powerDrawWatts > cooler.coolingCapacityWatts) return so + T("Kühler zu schwach: ", "Cooler too weak: ") + cpu.powerDrawWatts + " W / " + cooler.coolingCapacityWatts + " W";
            return "";
        }

        // New ones in the storage that nobody else is waiting for
        internal int FreeNew(int part)
        {
            ShopProgress s = SceneLookup.First<ShopProgress>();
            return s == null ? 0 : s.AvailablePartCount(part, PartCondition.New) - Promised(part, null) - Claimed(part, null);
        }

        // The same, less what customer jobs still need and nobody has set aside yet. Below zero: the jobs still wait for some.
        internal int FreeNew(int part, int jobs)
        {
            return FreeNew(part) - System.Math.Max(0, jobs - Promised(part, null, true) - Claimed(part, null, true));
        }

        // Bought PCs are refurbished with used parts from the storage
        internal bool WantsUsed { get { return refurb != null && refurb.Value && useUsed.Value; } }

        // The PC is on: what happens now happens on the monitor
        internal bool AtScreen(PcAssembly a) { return Running(a) != null && ((bool)a.IsPoweredOn || (bool)a.PowerSwitchOn); }

        internal string Doing(PcAssembly a) { Rebuild r = Running(a); return r != null ? r.Text : ""; }

        // Workers only: what the last work on this PC ended with
        internal string Ended(PcAssembly a) { for (int i = rebuilds.Count - 1; i >= 0; i--) if (rebuilds[i].Done && rebuilds[i].A == a) return rebuilds[i].Text; return ""; }

        // Workers only: why nothing can be done on this PC right now
        // It waits for a better build plan. Until then it must not keep a bench.
        internal bool TooWeak(PcAssembly a) { planNext = 0f; Look(a); return planWeak; }

        internal string Blocked(PcAssembly a) { planNext = 0f; Look(a); return planBlock; }

        // Workers only: new parts for a customer job. The game takes off what other jobs have reserved, here goes what their PCs in work, those they
        // are on the way with and those they have set aside still take.
        internal int FreeForJob(int part, int job, PcAssembly a = null)
        {
            ShopProgress s = SceneLookup.First<ShopProgress>();
            return s == null ? 0 : s.AvailablePartCount(part, PartCondition.New, job) - Promised(part, a) - OwnClaimed(part, a, false);
        }

        // The plan this PC is built from is known
        internal bool Pinned(PcAssembly a) { return planOf.ContainsKey(a.MachineId); }

        // The branch manager lends what she has learned about PCs, so nobody looks into one twice and she knows what to order
        internal void Lend() { Crew.Known = new object[] { looked, before, stuck, found, planOf }; }

        internal void Borrow()
        {
            object[] k = Crew.Known;
            if (k == null) return;
            looked = (HashSet<int>)k[0]; before = (Dictionary<int, List<int[]>>)k[1]; stuck = (Dictionary<int, string>)k[2]; found = (HashSet<int>)k[3]; planOf = (Dictionary<int, string>)k[4];
            Crew.Apart[BookName] = before;
        }

        // a == null: everything
        internal void StopWork(PcAssembly a) { foreach (Rebuild r in rebuilds) if (!r.Done && (a == null || r.A == a)) r.Stop = true; }
    }
}