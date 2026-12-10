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
        private ConfigEntry<bool> takeJobs, takeVirus, takeSoftware, takeUpgrade, takeFault, takePaste, takeClean, takeList, deleteDone;
        private ConfigEntry<string> maxJobs, custom;
        private readonly List<RepairJob> all = new List<RepairJob>();
        private readonly Dictionary<int, float> refused = new Dictionary<int, float>();

        private void InitJobs()
        {
            takeJobs = Config.Entry("Jobs", "Accept", true, "Aufträge annehmen", "Accept jobs", group: "3|Aufträge annehmen|Accepting jobs", help: "Nimmt Reparaturaufträge aus den E-Mails an.|Accepts repair jobs from the mail.");
            maxJobs = Choice("Jobs", "Limit", "storage", "Aufträge gleichzeitig", "Jobs at a time", List("storage", "game", "2", "4", "6", "8", "12", "16", "20"), group: "3|Aufträge annehmen|Accepting jobs", help: "Das Spiel erlaubt nur Werkbänke plus Spieler. Mit Platz zählt, was in die PC-Regale passt.|The game only allows benches plus players. With storage it is what fits on the PC storage shelves.", needs: "Accept", names: "storage=So viele wie Platz ist/As many as fit;game=Wie im Spiel/Like the game");
            takeVirus = Config.Entry("Jobs", "Virus", true, "Viren entfernen", "Remove viruses", group: "3|Aufträge annehmen|Accepting jobs", needs: "Accept");
            takeSoftware = Config.Entry("Jobs", "Software", true, "Software-Reparaturen", "Software repairs", group: "3|Aufträge annehmen|Accepting jobs", help: "Passwort, Treiber, Updates, Ransomware (Spielversion 1.4.4).|Password, drivers, updates, ransomware (game version 1.4.4).", needs: "Accept");
            takeUpgrade = Config.Entry("Jobs", "Upgrade", true, "Aufrüsten", "Upgrade", group: "3|Aufträge annehmen|Accepting jobs", needs: "Accept");
            takeFault = Config.Entry("Jobs", "Fault", true, "Fehler beheben", "Fix a fault", group: "3|Aufträge annehmen|Accepting jobs", needs: "Accept");
            takePaste = Config.Entry("Jobs", "Paste", true, "Wärmeleitpaste erneuern", "Renew thermal paste", group: "3|Aufträge annehmen|Accepting jobs", needs: "Accept");
            takeClean = Config.Entry("Jobs", "Clean", true, "Reinigen", "Cleaning", group: "3|Aufträge annehmen|Accepting jobs", needs: "Accept");
            takeList = Config.Entry("Jobs", "List", true, "PC nach Liste bauen", "Build from list", group: "3|Aufträge annehmen|Accepting jobs", help: "Neuer PC, der Kunde gibt jedes Teil vor.|A new PC, the customer names every part.", needs: "Accept");
            deleteDone = Config.Entry("Jobs", "DeleteDone", true, "Erledigte E-Mails löschen", "Delete finished mail", group: "3|Aufträge annehmen|Accepting jobs", help: "Löscht die E-Mails von abgeschlossenen, abgelehnten und erstatteten Aufträgen, so bleibt der Posteingang übersichtlich.|Deletes the mail of closed, declined and refunded jobs, so the inbox stays tidy.");
            custom = Choice("Jobs", "CustomPc", "build", "Wunsch-PC", "Custom PC", List("build", "self", "no"), group: "3|Aufträge annehmen|Accepting jobs", help: "Der Kunde nennt nur ein Ziel und ein Budget, zum Beispiel ein Spiel.|The customer only names a goal and a budget, a game for example.", needs: "Accept", names: "build=Annehmen und bauen/Accept and build;self=Annehmen, du baust/Accept, you build;no=Nicht annehmen/Do not accept");
        }

        // Hard limit of the save file is 32 jobs, finished ones of the day included
        private const int MostJobs = 24;
        private float limitNext;
        private int limit, limitOf = -1;

        // What she may take on. Everything the game itself checks apart from the number still applies.
        private int JobLimit { get { int n = Number(maxJobs.Value); return n > 0 ? Math.Min(n, Shop.WorkshopCapacity) : Shop.WorkshopCapacity; } }

        private static void AfterCapacity(ShopProgress __instance, ref int __result)
        {
            if (__result <= 0 || I == null || !I.enabled || !I.hired || !I.shift || !I.takeJobs.Value || __instance != Shop) return;
            try { __result = I.Raised(__result); } catch (Exception) { }
        }

        private int Raised(int game)
        {
            if (maxJobs.Value == "game") return game;
            if (limitOf == game && UnityEngine.Time.unscaledTime < limitNext) return limit;
            limitOf = game; limitNext = UnityEngine.Time.unscaledTime + 1f;
            int n = Number(maxJobs.Value);
            if (n > 0) return limit = Math.Max(game, Math.Min(MostJobs, n));
            // Free places on the PC storage shelves, less those for PCs that are still to come
            int free = 0, hand = 0, coming = 0;
            foreach (PcStore.World.ShelfUnit u in PcStore.World.ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || !u.Definition.pcStorage) continue;
                int use = RackUse.Of(u.InstanceId);
                if (RackUse.Has(use, RackUse.Mine) || (use != 0 && !RackUse.Has(use, RackUse.NewJobs) && !RackUse.Has(use, RackUse.DoneJobs) && !RackUse.Has(use, RackUse.Parts))) continue;
                for (int i = 0; i < 32; i++) if (u.Definition.TryGetSlot(i, out _) && PcStore.Bench.PcMobility.OnDisplay(u.InstanceId, i) == null) free++;
            }
            // A PC can also stand on a bench that nobody uses
            int benchesFree = 0;
            foreach (PcStore.Bench.BenchStation b in PcStore.SceneSet<PcStore.Bench.BenchStation>.Active) if (b != null && b.Available && PcStore.Bench.PcMobility.OnBench(b.benchId) == null) benchesFree++;
            free += Math.Max(0, benchesFree - Number(keepFree.Value));
            var l = new List<RepairJob>();
            Shop.CopyRepairs(l);
            foreach (RepairJob j in l)
            {
                if (!j.InHand) continue;
                hand++;
                if (j.Status != RepairStatus.InWorkshop || Shop.RepairMachine(j.Id) == null) coming++;
            }
            return limit = Math.Max(game, Math.Min(MostJobs, hand + Math.Max(0, free - coming)));
        }

        private bool Wants(RepairJob j)
        {
            // Software repairs (game 1.4.4) are VirusRemoval jobs with an issue
            if (j.IsSoftwareJob) return takeSoftware.Value;
            switch (j.Kind)
            {
                case RepairKind.VirusRemoval: return takeVirus.Value;
                case RepairKind.Upgrade: return takeUpgrade.Value;
                case RepairKind.HardwareFault: return takeFault.Value;
                case RepairKind.ThermalPaste: return takePaste.Value;
                case RepairKind.Cleaning: return takeClean.Value;
                case RepairKind.ExactPartsCommission: return j.IsPerformanceContract ? custom.Value != "no" : takeList.Value;
                default: return false;
            }
        }

        private static string KindText(RepairJob j)
        {
            if (j.IsSoftwareJob) return Tikiz.BenchAutopilot.Plugin.SoftwareText(j.Issue);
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

        // Mail she has dealt with counts as read. Offers that are still open stay unread, they are waiting for somebody.
        // Mail of jobs that are over is deleted, if wanted.
        private bool ReadMail()
        {
            ShopProgress s = Shop;
            s.CopyRepairs(all);
            int n = 0, gone = 0;
            foreach (RepairJob j in all)
            {
                if (Deletable(j) && s.ValidateRepairAction(j.Id, 5, s.Runner.LocalPlayer, out _)) { s.RequestRepairAction(j.Id, 5); gone++; continue; }
                if (!j.MailUnread || j.Status == RepairStatus.Offered) continue;
                if (!s.ValidateRepairAction(j.Id, 3, s.Runner.LocalPlayer, out _)) continue;
                s.RequestRepairAction(j.Id, 3);
                n++;
            }
            if (n > 0) L.LogInfo(T("E-Mails gelesen: ", "Mail read: ") + n);
            if (gone > 0) L.LogInfo(T("Erledigte E-Mails gelöscht: ", "Finished mail deleted: ") + gone);
            return n + gone > 0;
        }

        private bool Deletable(RepairJob j) { return deleteDone.Value && j.Terminal && !j.MailDeletedFlag; }

        private int ToDelete()
        {
            int n = 0;
            foreach (RepairJob j in seen) if (Deletable(j)) n++;
            return n;
        }

        private bool DoJob()
        {
            if (!takeJobs.Value) return false;
            ShopProgress s = Shop;
            s.CopyRepairs(all);
            int inHand = 0;
            foreach (RepairJob j in all) if (j.InHand) inHand++;
            if (inHand >= JobLimit) return false;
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