// "Ready" to the customer, the same step as the button in the mail. Two switches: after the autopilot, and for PCs repaired by hand.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using PcStore.Bench;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> notifyAuto, notifyHand;
        private readonly Dictionary<int, float> validSince = new Dictionary<int, float>();
        private readonly HashSet<int> told = new HashSet<int>();
        private float notifyNext;

        private void InitNotify()
        {
            notifyAuto = Config.Entry("Repair", "NotifyAfterAutopilot", true, "Kunden benachrichtigen", "Notify the customer", group: "2|Kunden-PCs|Customer PCs", help: "Sagt dem Kunden Bescheid, sobald der Autopilot fertig ist.|Tells the customer as soon as the autopilot is done.", needs: "CustomerPCs");
            notifyHand = Config.Entry("Repair", "NotifyAfterHand", false, "Auch nach Handarbeit", "After work by hand too", group: "2|Kunden-PCs|Customer PCs", help: "Sagt auch Bescheid, wenn du den PC selbst repariert hast.|Also when you repaired the PC yourself.");
        }

        // 2 = "ready", the customer answers and comes after about half a minute
        private static bool Notify(PcAssembly a, int id, out string why)
        {
            why = "";
            ShopProgress s = a.WorkshopLedger;
            if (!a.CanReleaseCustomerParts || !s.ValidateRepairAction(id, 2, a.Runner.LocalPlayer, out why)) return false;
            s.RequestRepairAction(id, 2);
            L.LogInfo("Customer notified, job " + id);
            return true;
        }

        // A repair that is done but the customer was never told, for example because the game was closed during the stress test
        internal bool NotifyIfDone(PcAssembly a, out string who)
        {
            who = "";
            if (!notifyAuto.Value || !Workable(a) || a.RepairJobId <= 0 || Running(a) != null || Crew.Owned(a)) return false;
            if (!Job(a, out RepairJob job) || job.Status != RepairStatus.InWorkshop || !Finished(a, job)) return false;
            if (!Notify(a, job.Id, out _)) return false;
            who = RepairRules.CustomerName(job.AppearanceSeed);
            return true;
        }

        private void LookNotify()
        {
            if (!notifyHand.Value || Time.unscaledTime < notifyNext) return;
            notifyNext = Time.unscaledTime + 2f;
            try
            {
                StoreCareer c = StoreCareer.Instance;
                if (c == null || !c.Initialized || c.LocalPlayer == null) { validSince.Clear(); told.Clear(); return; }
                // Nobody is hurried while he still works on it
                if (c.LocalPlayer.InBenchMode || c.LocalPlayer.InTerminalMode) return;
                foreach (PcAssembly a in FindObjectsByType<PcAssembly>(FindObjectsInactive.Exclude))
                {
                    if (!Host(a) || a.RepairJobId <= 0 || Running(a) != null) continue;
                    int id = a.RepairJobId;
                    if (told.Contains(id)) continue;
                    if (!Job(a, out RepairJob job) || job.Status != RepairStatus.InWorkshop || !a.RepairResultIsValid) { validSince.Remove(id); continue; }
                    if (!validSince.TryGetValue(id, out float since)) { validSince[id] = Time.unscaledTime; continue; }
                    if (Time.unscaledTime - since < 3f || !Notify(a, id, out _)) continue;
                    told.Add(id);
                    Announce(T("Kunde benachrichtigt", "Customer notified"), RepairRules.CustomerName(job.AppearanceSeed) + T(" holt den PC ab.", " collects the PC."), true);
                }
            }
            catch (Exception e) { notifyNext = Time.unscaledTime + 10f; L.LogWarning("Notify: " + e.Message); }
        }
    }
}
