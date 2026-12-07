using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.AutoDay
{
    // "End the day automatically" can wait for the workshop: the day ends only once every job that can be finished tonight
    // is reported ready for collection. After closing the clock stands still at 21:00, so waiting costs no time and no deadline runs.
    // Jobs that lack a part, and PCs that are not in the shop yet, do not hold the day: those could not be finished anyway.
    public sealed partial class Plugin
    {
        private static ConfigEntry<bool> waitJobs;
        private static int waiting = -1;
        private static readonly List<RepairJob> jobs = new List<RepairJob>();
        private float jobsNext;

        private void InitJobs()
        {
            waitJobs = Config.Entry("Day", "WaitForJobs", false, "Erst wenn alle Aufträge fertig sind", "Only once all jobs are finished", help: "Der Tag endet erst, wenn jeder Auftrag, der heute fertig werden kann, auf \"Abholung vereinbart\" steht. Nach Ladenschluss steht die Uhr still, Warten kostet also keine Zeit. Aufträge, denen ein Teil fehlt, und PCs, die noch nicht im Laden sind, halten den Tag nicht auf. Oben neben der Uhrzeit steht, auf wie viele Aufträge noch gewartet wird.|The day only ends once every job that can be finished today is reported ready for collection. After closing the clock stands still, so waiting costs no time. Jobs that lack a part and PCs that are not in the shop yet do not hold the day. Next to the time at the top you see how many jobs it still waits for.", needs: "AutoEnd");
        }

        // How many jobs still keep the day open, 0 if none. Counted at most every second.
        private int OpenJobs(ShopProgress s)
        {
            if (Time.unscaledTime < jobsNext && waiting >= 0) return waiting;
            jobsNext = Time.unscaledTime + 1f;
            int n = 0;
            s.CopyRepairs(jobs);
            foreach (RepairJob j in jobs)
            {
                if (j.Status != RepairStatus.InWorkshop) continue;
                bool build = j.Kind == RepairKind.ExactPartsCommission;
                if (s.RepairMachine(j.Id) == null)
                {
                    // a custom build without a PC yet: only if its case is there, otherwise nobody can start it tonight
                    if (!build) continue;
                    PcBuildDefinition b = s.Parts.GetBuildOrNull(j.BuildId);
                    if (b == null || b.pcCase == null || !s.CanConsumePart(b.pcCase.partId, PartCondition.New, j.Id) && s.PhysicalUnitsForJob(b.pcCase.partId) <= 0) continue;
                }
                if (Lacks(s, j)) continue;
                n++;
            }
            return n;
        }

        // A part it still needs is neither in the workshop storage nor lying in the shop
        private static bool Lacks(ShopProgress s, RepairJob j)
        {
            try
            {
                foreach (KeyValuePair<int, int> q in s.RequiredJobParts(j))
                {
                    int have = s.AvailablePartCount(q.Key, PartCondition.New, j.Id) + s.PhysicalUnitsForJob(q.Key);
                    if (j.Kind == RepairKind.HardwareFault) have += s.AvailablePartCount(q.Key, PartCondition.Used, j.Id);
                    if (s.NeededWorkshopPart(j, q.Key) > have) return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        // The number on the status line changes: the line is drawn again
        private static void ShowWaiting(int n)
        {
            if (n == waiting) return;
            waiting = n;
            try
            {
                StoreCareerHud hud = UnityEngine.Object.FindAnyObjectByType<StoreCareerHud>();
                if (hud != null) AccessTools.Method(typeof(StoreCareerHud), "RefreshStatus").Invoke(hud, null);
            }
            catch (Exception) { }
        }

        private static string WaitingText()
        {
            if (waiting <= 0) return "";
            return "  " + T("Feierabend wartet auf ", "Closing waits for ") + waiting + (waiting == 1 ? T(" Auftrag", " job") : T(" Aufträge", " jobs"));
        }
    }
}
