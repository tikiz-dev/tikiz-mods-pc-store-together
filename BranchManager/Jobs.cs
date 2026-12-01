using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using PcStore.Shop;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.BranchManager
{
    // Repair jobs from the mail. What the game itself would refuse (capacity, skills, licences) is never tried.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> takeJobs, takeVirus, takeUpgrade, takeFault, takePaste, takeClean, takeList, takeCustom;
        private ConfigEntry<string> maxJobs;
        private readonly List<RepairJob> all = new List<RepairJob>();
        private readonly Dictionary<int, float> refused = new Dictionary<int, float>();

        private void InitJobs()
        {
            takeJobs = Config.Entry("Jobs", "Accept", true, "Aufträge annehmen", "Accept jobs");
            maxJobs = Choice("Jobs", "Most", "8", "Höchstens Aufträge gleichzeitig", "Most jobs at a time", List("1", "2", "3", "4", "5", "6", "7", "8"));
            takeVirus = Config.Entry("Jobs", "Virus", true, "Aufträge: Viren entfernen", "Jobs: remove viruses");
            takeUpgrade = Config.Entry("Jobs", "Upgrade", true, "Aufträge: Aufrüsten", "Jobs: upgrade");
            takeFault = Config.Entry("Jobs", "Fault", true, "Aufträge: Fehler beheben", "Jobs: fix a fault");
            takePaste = Config.Entry("Jobs", "Paste", true, "Aufträge: Wärmeleitpaste", "Jobs: thermal paste");
            takeClean = Config.Entry("Jobs", "Clean", true, "Aufträge: Reinigen", "Jobs: cleaning");
            takeList = Config.Entry("Jobs", "List", true, "Aufträge: PC nach Liste bauen", "Jobs: build from list");
            takeCustom = Config.Entry("Jobs", "Custom", false, "Aufträge: Wunsch-PC (Teile wählst du)", "Jobs: custom PC (you choose the parts)");
        }

        private bool Wants(RepairJob j)
        {
            switch (j.Kind)
            {
                case RepairKind.VirusRemoval: return takeVirus.Value;
                case RepairKind.Upgrade: return takeUpgrade.Value;
                case RepairKind.HardwareFault: return takeFault.Value;
                case RepairKind.ThermalPaste: return takePaste.Value;
                case RepairKind.Cleaning: return takeClean.Value;
                case RepairKind.ExactPartsCommission: return j.IsPerformanceContract ? takeCustom.Value : takeList.Value;
                default: return false;
            }
        }

        private static string KindText(RepairJob j)
        {
            switch (j.Kind)
            {
                case RepairKind.VirusRemoval: return T("Viren entfernen", "remove viruses");
                case RepairKind.Upgrade: return T("Aufrüsten", "upgrade");
                case RepairKind.HardwareFault: return T("Fehler beheben", "fix a fault");
                case RepairKind.ThermalPaste: return T("Wärmeleitpaste", "thermal paste");
                case RepairKind.Cleaning: return T("Reinigen", "cleaning");
                case RepairKind.ExactPartsCommission: return j.IsPerformanceContract ? T("Wunsch-PC", "custom PC") : T("PC nach Liste", "build from list");
                default: return j.Kind.ToString();
            }
        }

        private bool DoJob()
        {
            if (!takeJobs.Value) return false;
            ShopProgress s = Shop;
            s.CopyRepairs(all);
            int inHand = 0;
            foreach (RepairJob j in all) if (j.InHand) inHand++;
            if (inHand >= Number(maxJobs.Value)) return false;
            // The oldest first
            for (int i = all.Count - 1; i >= 0; i--)
            {
                RepairJob j = all[i];
                if (j.Status != RepairStatus.Offered || j.WalkIn || !Wants(j) || !s.ValidateRepairAction(j.Id, 0, s.Runner.LocalPlayer, out _)) continue;
                s.RequestRepairAction(j.Id, 0);
                if (!s.TryRepair(j.Id, out RepairJob now) || now.Status == RepairStatus.Offered) continue;
                jobs++;
                Did(T("Auftrag angenommen: ", "Job accepted: ") + KindText(j) + T(" für ", " for ") + RepairRules.CustomerName(j.AppearanceSeed));
                return true;
            }
            return false;
        }
    }
}