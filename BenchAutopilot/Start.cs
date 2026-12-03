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

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private float startedAt, orderedAt;
        // Where the air jet comes from. Without one it is the view of the player.
        internal Transform hand;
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
            if (a.ReadyForSale && planOpen == 0) return "done";
            if (planReason.Length > 0) return "no";
            if (planMissing > 0) return "parts";
            if (!start) return "start";
            StartRebuild(a);
            return "run";
        }

        // How many of these the PCs in work still take from the storage
        internal int Taken(int part) { return Promised(part, null); }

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

        // New ones in the storage that nobody else is waiting for
        internal int FreeNew(int part)
        {
            ShopProgress s = SceneLookup.First<ShopProgress>();
            return s == null ? 0 : s.AvailablePartCount(part, PartCondition.New) - Promised(part, null) - Claimed(part, null);
        }

        // Bought PCs are refurbished with used parts from the storage
        internal bool WantsUsed { get { return refurb != null && refurb.Value && useUsed.Value; } }

        // The PC is on: what happens now happens on the monitor
        internal bool AtScreen(PcAssembly a) { return Running(a) != null && ((bool)a.IsPoweredOn || (bool)a.PowerSwitchOn); }

        internal string Doing(PcAssembly a) { Rebuild r = Running(a); return r != null ? r.Text : ""; }

        // a == null: everything
        internal void StopWork(PcAssembly a) { foreach (Rebuild r in rebuilds) if (!r.Done && (a == null || r.A == a)) r.Stop = true; }
    }
}