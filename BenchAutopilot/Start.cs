// Starting a rebuild or a repair. Used by the tile of the bench autopilot and, in its own DLL, by the branch manager.
using System.Collections.Generic;
using PcStore.Bench;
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
            var n = new Rebuild(this, a, planName.Value, new List<int>(planParts), planTest.Value);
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
            if (a.RepairJobId != 0 || planNames.Count == 0) return "no";
            if (a.ReadyForSale && planOpen == 0) return "done";
            if (planReason.Length > 0) return "no";
            if (planMissing > 0) return "parts";
            if (!start) return "start";
            StartRebuild(a);
            return "run";
        }

        internal bool Works(PcAssembly a) { return Running(a) != null; }

        internal string Doing(PcAssembly a) { Rebuild r = Running(a); return r != null ? r.Text : ""; }

        // a == null: everything
        internal void StopWork(PcAssembly a) { foreach (Rebuild r in rebuilds) if (!r.Done && (a == null || r.A == a)) r.Stop = true; }
    }
}