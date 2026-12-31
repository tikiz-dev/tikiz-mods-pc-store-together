// Customer PCs: does the job from the mail on the bench. Works on the same steps as the rebuild, the customer's own parts always go back in.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        // Hardware faults whose cause the autopilot has already looked for. Only then are the missing parts known.
        private HashSet<int> found = new HashSet<int>();

        private bool IsRepair(PcAssembly a) { return repair.Value && a != null && a.RepairJobId > 0; }

        private static bool Job(PcAssembly a, out RepairJob job)
        {
            job = default(RepairJob);
            return a.WorkshopLedger != null && a.WorkshopLedger.IsReady && a.WorkshopLedger.TryRepair(a.RepairJobId, out job);
        }

        // Software repairs (game 1.4.4) are VirusRemoval jobs with an issue (RepairJob.IsSoftwareJob)
        internal static string SoftwareText(SoftwareIssue issue)
        {
            switch (issue)
            {
                case SoftwareIssue.Password: return T("Passwort zurücksetzen", "Reset password");
                case SoftwareIssue.Drivers: return T("Treiber reparieren", "Fix drivers");
                case SoftwareIssue.UpdateFailure: return T("Fehlgeschlagenes Update", "Failed update");
                case SoftwareIssue.Updates: return T("Updates installieren", "Install updates");
                case SoftwareIssue.Ransomware: return T("Ransomware entfernen", "Remove ransomware");
                default: return T("Software reparieren", "Software repair");
            }
        }

        private static string JobText(RepairJob job)
        {
            if (job.IsSoftwareJob) return SoftwareText(job.Issue);
            switch (job.Kind)
            {
                case RepairKind.VirusRemoval: return T("Viren entfernen", "Remove viruses");
                case RepairKind.Upgrade: return T("Aufrüsten", "Upgrade");
                case RepairKind.HardwareFault: return T("Fehler beheben", "Fix the fault");
                case RepairKind.ExactPartsCommission: return job.IsPerformanceContract ? T("Wunsch-PC bauen", "Build custom PC") : T("PC nach Liste bauen", "Build from list");
                case RepairKind.ThermalPaste: return T("Wärmeleitpaste", "Thermal paste");
                case RepairKind.Cleaning: return T("Reinigen", "Cleaning");
                default: return T("Reparieren", "Repair");
            }
        }

        // ---- Better CPU cooler (wish on Nexus 18, December 2026). Set up only by the Bench Autopilot's own settings; in the Branch
        // Manager, which compiles this file too, the entries stay null and nothing changes.
        private ConfigEntry<string> cooler, coolerHeat, coolerBudget;
        private ConfigEntry<bool> ownCooler, coolerOrder;
        // Job -> better cooler that is to be ordered for it (setting "order if missing")
        private readonly Dictionary<int, int> coolerWant = new Dictionary<int, int>();
        private bool CoolerOrder { get { return coolerOrder != null && coolerOrder.Value; } }
        private static string[] CoolerModes() { return new[] { "same", "hot", "always" }; }
        private static string[] CoolerHeats() { return new[] { "70", "75", "80", "85", "90" }; }
        private static string[] CoolerBudgets() { return new[] { "25", "50", "100", "200", "0" }; }
        private string CoolerMode { get { return cooler != null ? cooler.Value : "same"; } }
        private int CoolerHeat { get { int n; return coolerHeat != null && int.TryParse(coolerHeat.Value, out n) ? n : 80; } }
        private int CoolerBudgetCents { get { int n; return coolerBudget != null && int.TryParse(coolerBudget.Value, out n) ? n * 100 : 0; } }
        private bool OwnCooler { get { return ownCooler != null && ownCooler.Value; } }

        private void InitCooler()
        {
            cooler = Config.Entry("Repair", "Cooler", "same", "CPU-Kühler", "CPU cooler", null, (Func<string[]>)CoolerModes, group: "2|Kunden-PCs|Customer PCs", help: "Der Kühler des Kunden bleibt drin, oder ein besserer aus dem Werkstattlager kommt rein: wenn die CPU im Stresstest heiß wird, oder immer. Besser heißt: gleicher Sockel und mehr Kühlleistung, das Spiel zählt den Auftrag dann trotzdem als erledigt. Der Kühler geht auf deine Kosten.|The customer's cooler stays in, or a better one from the workshop storage goes in: when the CPU gets hot in the stress test, or always. Better means: same socket and more cooling power, the game still counts the job as done. The cooler is at your cost.", needs: "CustomerPCs", names: "same=Der des Kunden/The customer's;hot=Besserer bei Hitze/Better when hot;always=Immer ein besserer/Always a better one");
            coolerHeat = Config.Entry("Repair", "CoolerHeat", "80", "Heiß ab", "Hot from", null, (Func<string[]>)CoolerHeats, group: "2|Kunden-PCs|Customer PCs", help: "Ab dieser Spitzentemperatur im Stresstest gilt die CPU als heiß.|From this peak temperature in the stress test the CPU counts as hot.", needs: "CustomerPCs", names: "*=# °C/# °C");
            coolerBudget = Config.Entry("Repair", "CoolerBudget", "100", "Kühler bis", "Cooler up to", null, (Func<string[]>)CoolerBudgets, group: "2|Kunden-PCs|Customer PCs", help: "Höchster Einkaufspreis für den besseren Kühler.|Highest purchase price for the better cooler.", needs: "CustomerPCs", names: "0=Egal/Any price;*=$#/$#");
            coolerOrder = Config.Entry("Repair", "CoolerOrder", false, "Fehlt im Lager: bestellen", "Missing in storage: order", group: "2|Kunden-PCs|Customer PCs", help: "Liegt kein passender besserer Kühler im Werkstattlager, hält der Autopilot an und die Kachel bestellt den stärksten passenden bis zum Höchstpreis. Aus: dann bleibt der Kühler des Kunden drin.|If there is no fitting better cooler in workshop storage, the autopilot stops and the tile orders the strongest fitting one up to the price limit. Off: the customer's cooler stays in.", needs: "CustomerPCs");
            ownCooler = Config.Entry("Rebuild", "BetterCooler", false, "Besserer Kühler", "Better cooler", group: "1|Umbauen|Rebuilding", help: "Beim Aufbereiten eines angekauften PCs kommt ein besserer Kühler aus dem Werkstattlager rein, wenn einer da ist (gleicher Sockel, mehr Kühlleistung, der stärkste).|When refurbishing a bought PC, a better cooler from the workshop storage goes in if there is one (same socket, more cooling power, the strongest).");
        }

        // The strongest cooler that the game accepts instead of this one (same socket, at least the same cooling power, ShopProgress.
        // AcceptableReplacement), that cools more, fits into this place and is at hand; within the budget if there is one
        private static PartDefinition BetterCooler(PcAssembly a, SlotInfo q, int current, int budgetCents, Func<int, bool> atHand)
        {
            ShopProgress s = a.WorkshopLedger;
            PartDefinition now = a.Catalog.GetOrNull(current);
            CoolerDefinition have = now as CoolerDefinition;
            if (have == null || s == null) return null;
            PartDefinition best = null;
            foreach (PartDefinition d in s.Parts.Parts)
            {
                CoolerDefinition c = d as CoolerDefinition;
                if (c == null || c.partId == current || c.coolingCapacityWatts <= have.coolingCapacityWatts || !ShopProgress.AcceptableReplacement(now, d)) continue;
                if (budgetCents > 0 && s.WholesaleCents(d) > budgetCents) continue;
                if (!FitRules.CheckFit(d, in q, a, out _) || !atHand(d.partId)) continue;
                CoolerDefinition b = best as CoolerDefinition;
                if (b == null || c.coolingCapacityWatts > b.coolingCapacityWatts || (c.coolingCapacityWatts == b.coolingCapacityWatts && s.WholesaleCents(d) < s.WholesaleCents(best))) best = d;
            }
            return best;
        }

        // The part the job asks for. With a budget the cheapest one that still meets the request.
        private static int Wanted(ShopProgress s, RepairJob job)
        {
            if (job.Contract != WorkshopContract.BudgetUpgrade || s.ReplacementMeetsRequest(job, s.Parts.GetOrNull(job.ReplacementPartId))) return job.ReplacementPartId;
            PartDefinition best = null;
            foreach (PartDefinition d in s.Parts.Parts)
                if (d != null && d.IsWorkshopProduct && s.ReplacementMeetsRequest(job, d) && (best == null || s.WholesaleCents(d) < s.WholesaleCents(best))) best = d;
            return best != null ? best.partId : job.ReplacementPartId;
        }

        private static Dictionary<int, int> Built(PcAssembly a, RepairJob job)
        {
            var l = new Dictionary<int, int>();
            PcBuildDefinition b = a.WorkshopLedger.Parts.GetBuildOrNull(job.BuildId);
            if (b != null) foreach (PcAssembly.InitialPart q in b.parts) if (q.partId > 0 && !a.WorkshopLedger.IsServiceTool(q.partId)) l[q.slotId] = q.partId;
            return l;
        }

        private static bool Swaps(RepairJob job) { return job.Kind == RepairKind.Upgrade || (job.Kind == RepairKind.HardwareFault && job.Style != FaultStyle.Nothing && job.Style != FaultStyle.Paste); }

        // The requested part is already in and good enough
        private static bool Fitted(PcAssembly a, RepairJob job)
        {
            PartDefinition d = a.GetInstalledIn(job.TargetSlot);
            if (d == null || !a.IsPartWorking(job.TargetSlot) || !a.WorkshopLedger.ReplacementMeetsRequest(job, d)) return false;
            if (job.Kind == RepairKind.Upgrade) return PcAssembly.OriginCondition(a.InstalledOrigin(job.TargetSlot)) == PartCondition.New;
            return true;
        }

        // In which condition a part is at hand for this PC: the customer's own first, then the workshop
        private bool AtHand(PcAssembly a, RepairJob job, int part, bool ownToo, out PartCondition c)
        {
            foreach (PartCondition k in new[] { PartCondition.New, PartCondition.Used })
            {
                c = k;
                if (ownToo && a.CustomerPartStock(part).Count(k) > 0) return true;
            }
            foreach (PartCondition k in new[] { PartCondition.New, PartCondition.Used })
            {
                c = k;
                if (a.WorkshopLedger.JobAllowsPartCondition(job.Id, part, k) && Left(a, job.Id, part, k) > 0) return true;
            }
            c = PartCondition.New;
            return false;
        }

        // How many this customer PC may take from the workshop: less what is promised to PCs others are working on
        private int Left(PcAssembly a, int job, int part, PartCondition k)
        {
            int n = a.WorkshopLedger.AvailablePartCount(part, k, job);
            if (k == PartCondition.Used) return n - KeptApart(part, a) - (Team ? OwnPromised(part, a, false) : 0);
            return Team ? FreeForJob(part, job, a) : n - Promised(part, a) - Crew.Claimed(BookName, part, a, false);
        }

        // What the job needs from the workshop, as far as it may already be known
        private List<int> Needs(PcAssembly a, RepairJob job)
        {
            var l = new List<int>();
            if (job.Kind == RepairKind.ExactPartsCommission)
            {
                foreach (KeyValuePair<int, int> q in a.WorkshopLedger.RequiredJobParts(job))
                    for (int i = 0; i < q.Value; i++) { PartDefinition d = a.Catalog.GetOrNull(q.Key); if (d != null && Order(d.Category) < 99) l.Add(q.Key); }
                return l;
            }
            if (job.Kind == RepairKind.HardwareFault && !job.Diagnosed && !found.Contains(job.Id)) return l;
            if (Swaps(job) && !Fitted(a, job)) l.Add(Wanted(a.WorkshopLedger, job));
            if (coolerWant.TryGetValue(job.Id, out int cool) && CoolerOrder) l.Add(cool);
            if (job.Kind == RepairKind.HardwareFault)
                foreach (SlotInfo s in a.Slots)
                {
                    int id = a.GetInstalledPartId(s.Id);
                    if (id > 0 && s.Id != job.TargetSlot && Order(s.Category) < 99 && !a.IsPartWorking(s.Id)) l.Add(id);
                }
            return l;
        }

        private void LookRepair(PcAssembly a)
        {
            ShopProgress s = a.WorkshopLedger;
            if (!Job(a, out RepairJob job)) { planBlock = planReason = T("Der Auftrag ist noch nicht geladen.", "The job is not loaded yet."); return; }
            planParts = Needs(a, job);
            string gaps = "";
            foreach (int id in new HashSet<int>(planParts))
            {
                int need = Times(planParts, id), inside = job.Kind == RepairKind.ExactPartsCommission ? Math.Min(need, Inside(a, id)) : 0, open = need - inside;
                int have = Math.Max(0, Left(a, job.Id, id, PartCondition.New)) + (job.Kind == RepairKind.HardwareFault ? Math.Max(0, Left(a, job.Id, id, PartCondition.Used)) : 0);
                if (s.FreeBuildActive) have = open;
                int gap = Math.Max(0, open - have);
                planOpen += open; planInside += inside; planMissing += gap;
                if (gap > 0)
                {
                    var d = s.GetComponent<DeliveryService>();
                    int road = d != null ? d.IncomingUnits(id) : 0, box = s.PhysicalUnitsForJob(id);
                    // What others were promised is taken from the storage first, only the rest of it from what is coming
                    int spare = s.AvailablePartCount(id, PartCondition.New, job.Id) - Promised(id, a) - Claimed(id, a);
                    int buy = Math.Max(0, gap - Math.Max(0, road + box + Math.Min(0, spare)));
                    if (buy > 0) { orderIds.Add(id); orderCounts.Add(buy); orderUnits += buy; }
                    comingUnits += gap - buy;
                    if (gap - buy > 0 && box < gap - buy) comingOnTheRoad = true;
                    gaps += (gaps.Length > 0 ? ", " : "") + (gap > 1 ? gap + "x " : "") + a.Catalog.GetOrNull(id).displayName;
                }
            }
            PriceOrder(s);
            if (job.Kind == RepairKind.GameCompatibility || job.Kind == RepairKind.Benchmark) planBlock = T("Diese Auftragsart gibt es im Spiel nicht mehr.", "The game no longer has this kind of job.");
            else if (!job.SoftwareServiceable) planBlock = T("An diesem PC ist gerade nichts zu tun.", "There is nothing to do on this PC right now.");
            else if (job.IsPerformanceContract) planBlock = Custom(a, job);
            else if (job.IsSoftwareJob && !software.Value) planBlock = T("Software-Reparaturen sind in den Einstellungen aus.", "Software repairs are off in the settings.");
            else if (job.Kind == RepairKind.VirusRemoval && !job.IsSoftwareJob && !viruses.Value) planBlock = T("Viren entfernen ist in den Einstellungen aus.", "Removing viruses is off in the settings.");
            planReason = planBlock;
            if (planBlock.Length == 0 && planMissing > 0) planBlock = T("Fehlt im Werkstattlager: ", "Missing in workshop storage: ") + gaps;
        }

        // Every custom PC has a build behind it that meets goal and budget, the game itself checks with it whether the job can be done.
        // What the player has chosen himself is never taken out again.
        private string Custom(PcAssembly a, RepairJob job)
        {
            if (Finished(a, job)) return "";
            var left = new List<int>(planParts);
            foreach (SlotInfo q in a.Slots)
            {
                int id = a.GetInstalledPartId(q.Id);
                if (id > 0 && Order(q.Category) < 99 && !left.Remove(id)) return T("Hier sind Teile drin, die du ausgesucht hast. Den Wunsch-PC baust du selbst fertig.", "There are parts in it that you have chosen. You finish this custom PC yourself.");
            }
            if (!a.WorkshopLedger.JobCompletableNow(job, out _)) return T("Für diesen Wunsch-PC gibt es gerade keine passende Teileliste.", "There is no matching parts list for this custom PC right now.");
            return "";
        }

        private static bool Finished(PcAssembly a, RepairJob job)
        {
            if (!a.RepairResultIsValid) return false;
            return job.Kind == RepairKind.VirusRemoval || (job.Kind == RepairKind.Cleaning && !job.CleaningPasteFound) || a.LoadTestAfterPassed
                || !RepairRules.NeedsLoadTest(a.WorkshopLedger, job);
        }

        private string RepairTile(PcAssembly a, Rebuild last, out bool can)
        {
            can = false;
            if (!Job(a, out RepairJob job)) return T("Reparieren", "Repair");
            if (planReason.Length > 0) return JobText(job);
            if (Finished(a, job))
            {
                can = job.Status == RepairStatus.InWorkshop;
                return T("Auftrag fertig", "Job done") + (can ? "\n" + T("Kunde benachrichtigen", "Notify customer") : "");
            }
            if (planMissing > 0) { can = orderUnits > 0; return OrderTile(); }
            can = true;
            if (last != null && !last.Ok) return T("Reparatur fortsetzen", "Continue repair") + "\n" + Cut(JobText(job), 22);
            return T("Reparieren", "Repair") + "\n" + Cut(JobText(job), 22);
        }

        private void PressRepair(PcAssembly a)
        {
            if (!Job(a, out RepairJob job)) { Tell(T("Der Auftrag ist noch nicht geladen.", "The job is not loaded yet.")); return; }
            if (planReason.Length > 0) { Tell(planReason); return; }
            if (Finished(a, job))
            {
                if (job.Status != RepairStatus.InWorkshop) { Tell(T("Der Kunde weiß Bescheid und holt den PC ab.", "The customer knows and collects the PC.")); return; }
                if (Notify(a, job.Id, out string no)) { planNext = 0f; tileNext = 0f; Tell(T("Kunde benachrichtigt.", "Customer notified.")); }
                else Tell(no.Length > 0 ? Why(no) : T("Im Werkstattlager ist kein Platz für die alten Teile des Kunden.", "Workshop storage has no room for the customer's old parts."));
                return;
            }
            if (planMissing > 0) { PressOrder(a); return; }
            StartRepair(a, job);
            Tell(JobText(job) + T(" läuft. Du kannst weggehen.", " started. You can walk away."));
        }

        private void StartRepair(PcAssembly a, RepairJob job)
        {
            startedAt = Time.unscaledTime;
            rebuilds.RemoveAll(x => x.Done && x.A == a);
            var n = new Repair(this, a, job, new List<int>(planParts));
            claims.Remove(a);
            rebuilds.Add(n); StartCoroutine(n.Run());
        }

        // The virus games are only drawn while somebody sits at the PC. While the autopilot works and the player stands next to it, the monitor shows them too.
        private static bool showing;

        private void InitViruses(Harmony h)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(CustomerPcInfections), "Present"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePresent)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(AfterPresent)));
                h.Patch(AccessTools.PropertyGetter(typeof(ShopTerminalScreen), "OsActive"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterOsActive)));
                h.Patch(AccessTools.Method(typeof(CustomerPcInfections), "LockTick"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeLockTick)));
            }
            catch (Exception e) { L.LogWarning("Viruses on the monitor not possible: " + e.Message); }
        }

        private static void BeforePresent(PcAssembly pc)
        {
            showing = false;
            if (I == null || pc == null) return;
            Rebuild r = I.Running(pc);
            showing = r is Repair && Workable(pc) && r.Near();
        }

        private static void AfterPresent() { showing = false; }

        private static void AfterOsActive(ref bool __result) { if (showing) __result = true; }

        // Number keys of the player must not type into the lock code
        private static bool BeforeLockTick() { return !showing; }

        private sealed class Repair : Rebuild
        {
            private readonly int jobId;
            private static readonly MethodInfo SetState = AccessTools.PropertySetter(typeof(PcAssembly), "VirusState");
            private static readonly MethodInfo SetProgress = AccessTools.PropertySetter(typeof(PcAssembly), "VirusProgress");

            internal Repair(Plugin plugin, PcAssembly a, RepairJob job, List<int> want) : base(plugin, a, JobText(job), want, true) { jobId = job.Id; }

            protected override bool Sells { get { return false; } }
            protected override bool Guard { get { return false; } }
            protected override bool Tested { get { return A.LoadTestAfterPassed; } }
            protected override bool NeedsTest { get { return !Job(A, out RepairJob j) || RepairRules.NeedsLoadTest(A.WorkshopLedger, j); } }
            protected override string Head { get { return Ok ? T("Reparatur fertig", "Repair finished") : T("Reparatur angehalten", "Repair stopped"); } }

            private RepairJob Now()
            {
                if (A.RepairJobId != jobId || !Job(A, out RepairJob j)) throw new Halt(T("Der Auftrag ist nicht mehr da.", "The job is gone."));
                if (!j.SoftwareServiceable) throw new Halt(T("Der Auftrag ist nicht mehr in Arbeit.", "The job is no longer being worked on."));
                return j;
            }

            protected override IEnumerator Main()
            {
                RepairJob job = Now();
                if (job.IsSoftwareJob) yield return SoftwareJob();
                else if (job.Kind == RepairKind.VirusRemoval) yield return Viruses();
                else if (job.Kind == RepairKind.ExactPartsCommission) { yield return Body(); yield return Wallpaper(); yield return Lighting(); }
                else yield return Hardware();
                yield return Pause(0.3f);
                if (A.RepairResultIsValid && A.CanReleaseCustomerParts) 
                {
                    Ok = true;
                    string why = "";
                    if (!p.notifyAuto.Value) p.told.Add(jobId);
                    if (Now().Status != RepairStatus.InWorkshop) Say(T("Auftrag fertig, der Kunde weiß Bescheid.", "Job done, the customer knows."));
                    else if (!p.notifyAuto.Value) Say(T("Auftrag fertig. Der Kunde ist noch nicht benachrichtigt.", "Job done. The customer has not been notified yet."));
                    else if (Notify(A, jobId, out why)) Say(T("Auftrag fertig, Kunde benachrichtigt.", "Job done, customer notified."));
                    else Say(T("Auftrag fertig, aber der Kunde ließ sich nicht benachrichtigen: ", "Job done, but the customer could not be notified: ") + Clear(why));
                }

                else if (A.RepairResultIsValid) Say(T("Fertig, aber im Werkstattlager ist kein Platz für die alten Teile des Kunden.", "Done, but workshop storage has no room for the customer's old parts."));
                else Say(T("Noch nicht fertig: ", "Not finished yet: ") + Clear(A.RepairIssue));
            }

            private List<SlotInfo> Panels() { List<SlotInfo> l = Copy(); l.RemoveAll(s => s.Category != PartCategory.CasePanel); return l; }

            private bool Loose()
            {
                // Loose screws on the panel are tightened at the end, nothing has to come off for them
                foreach (SlotInfo s in Copy()) if (s.Category != PartCategory.CasePanel && A.GetInstalledPartId(s.Id) != 0 && ((s.PostFastenerCount > 0 && A.GetFastenerMask(s.Id) != s.FullPostFastenerMask) || (s.HasLatch && A.IsLatchOpen(s.Id)))) return true;
                return false;
            }

            // Look inside with the panel off and the PC running, like by hand. Then the cause is named.
            private IEnumerator Diagnose(RepairJob job)
            {
                foreach (SlotInfo s in Panels()) yield return TakeOut(s.Id);
                Say(T("Fehlersuche: PC wird offen eingeschaltet.", "Looking for the fault: switching on with the panel off."));
                // A dead PC may switch itself off again at once, so nothing is expected here
                p.ownPower = true;
                try { A.RequestSetPower(true); } finally { p.ownPower = false; }
                yield return Pause(4f);
                yield return Power(false);
                string list = "";
                foreach (SlotInfo s in Copy())
                {
                    if (Order(s.Category) >= 99 || A.GetInstalledPartId(s.Id) <= 0) continue;
                    if (!A.IsPartWorking(s.Id)) list += (list.Length > 0 ? ", " : "") + Label(A, s);
                }
                p.found.Add(jobId);
                Say(list.Length > 0 ? T("Fehler gefunden: ", "Fault found: ") + list : T("Kein Teil ist defekt. Jetzt kommt der Stresstest.", "No part is broken. The stress test comes next."));
                yield return Pause(1.5f);
                p.planNext = 0f;
            }

            // What belongs into this slot when the job is done, 0 = nothing
            private int Target(RepairJob job, Dictionary<int, int> built, SlotInfo s, out bool replacement)
            {
                replacement = Swaps(job) && s.Id == job.TargetSlot;
                if (replacement) return Wanted(A.WorkshopLedger, job);
                return built.TryGetValue(s.Id, out int id) ? id : 0;
            }

            private IEnumerator Hardware()
            {
                yield return Power(false);
                RepairJob job = Now();
                Dictionary<int, int> built = Built(A, job);
                if (built.Count == 0) throw new Halt(T("Die Teileliste dieses PCs fehlt.", "The parts list of this PC is missing."));
                if (job.Kind == RepairKind.HardwareFault && !job.Diagnosed && !p.found.Contains(jobId)) yield return Diagnose(job);

                // The parts are promised to this PC from now on, also those the look inside has shown
                Want.Clear(); Want.AddRange(p.Needs(A, job));

                // Nothing is taken apart before the new part is here
                string gaps = "";
                foreach (int id in p.Needs(A, job))
                    if (!A.WorkshopLedger.FreeBuildActive && !p.AtHand(A, job, id, false, out _)) gaps += (gaps.Length > 0 ? ", " : "") + A.Catalog.GetOrNull(id).displayName;
                if (gaps.Length > 0) Shared.Needs[jobId] = p.Needs(A, job).ToArray(); else Shared.Needs.Remove(jobId);
                if (gaps.Length > 0) throw new Halt(T("Fehlt im Werkstattlager: ", "Missing in workshop storage: ") + gaps + "." + (p.KeyName.Length > 0 ? T(" Bestellen mit ", " Order with ") + p.KeyName + "." : ""));

                pasteLater = job.Kind != RepairKind.ThermalPaste && !(job.Kind == RepairKind.Cleaning && job.CleaningPasteFound);
                // A test that already failed counts, also one the player ran
                bool paste = !pasteLater || (A.LastLoadTest.Recorded && !A.LastLoadTest.Passes);
                if (paste) pasteLater = false;
                pasteFailed = false;
                if (p.CoolerMode != "same") Cooler(job, built, null, p.CoolerMode == "always");
                yield return Parts(built, paste || coolerSlot >= 0);
                if (pasteFailed) { pasteLater = pasteFailed = false; yield return Parts(built, true); }
                // Hot in the stress test: a better cooler, then the whole test once more
                if (p.CoolerMode == "hot" && coolerSlot < 0 && A.LastLoadTest.Recorded && A.LastLoadTest.PeakC >= p.CoolerHeat && Cooler(Now(), built, A.LastLoadTest.PeakC))
                    yield return Parts(built, true);

                job = Now();
                if (job.Kind == RepairKind.HardwareFault && job.Style == FaultStyle.Nothing && !job.Diagnosed)
                {
                    if (!A.ValidateCallNothing(out string why)) throw new Halt(T("Befund: ", "Finding: ") + Clear(why));
                    Say(T("Befund: Es ist nichts defekt.", "Finding: nothing is broken."));
                    A.RequestCallNothing();
                    yield return Until(() => Job(A, out RepairJob j) && j.Diagnosed, 3f, T("Der Befund wurde nicht übernommen.", "The finding was not accepted."));
                }
            }

            // The slot whose cooler is changed for a better one (-1: none). Parts() takes the customer's cooler out, Target() puts the new one in.
            private int coolerSlot = -1;

            private bool Cooler(RepairJob job, Dictionary<int, int> built, int? peak, bool change = true)
            {
                foreach (SlotInfo s in Copy())
                {
                    if (s.Category != PartCategory.CpuCooler || (Swaps(job) && s.Id == job.TargetSlot)) continue;
                    int id = A.GetInstalledPartId(s.Id);
                    if (id <= 0 || !A.IsPartWorking(s.Id)) continue;
                    // Already ours from an earlier run of this job (repair stopped and continued): it stays
                    if (PcAssembly.ShopOrigin(A.InstalledOrigin(s.Id)) && built.TryGetValue(s.Id, out int was) && was != id) { built[s.Id] = id; coolerSlot = s.Id; return false; }
                    if (!change) return false;
                    PartDefinition d = BetterCooler(A, s, id, p.CoolerBudgetCents, part => p.AtHand(A, job, part, false, out _));
                    if (d == null && p.CoolerOrder)
                    {
                        // Not in the storage: the strongest one the supplier has, then the tile orders it like any other missing part
                        PartDefinition buy = BetterCooler(A, s, id, p.CoolerBudgetCents, part => A.WorkshopLedger.WorkshopPartUnlocked(A.WorkshopLedger.Parts.GetOrNull(part)));
                        if (buy != null)
                        {
                            p.coolerWant[jobId] = buy.partId;
                            p.planNext = 0f;
                            throw new Halt((peak.HasValue ? T("CPU im Stresstest ", "CPU at ") + peak.Value + T(" Grad. ", " °C in the stress test. ") : "") + T("Besserer Kühler fehlt im Werkstattlager: ", "Better cooler missing in workshop storage: ") + buy.displayName + "." + (p.KeyName.Length > 0 ? T(" Bestellen mit ", " Order with ") + p.KeyName + "." : ""));
                        }
                    }
                    if (d == null)
                    {
                        if (!peak.HasValue && p.CoolerOrder) Say(T("Kein besserer Kühler zu bekommen, der des Kunden bleibt drin.", "No better cooler to be had, the customer's stays in."));
                        if (peak.HasValue) Say(T("CPU im Stresstest ", "CPU at ") + peak.Value + T(" Grad, aber kein besserer Kühler im Werkstattlager.", " °C in the stress test, but no better cooler in workshop storage."));
                        return false;
                    }
                    built[s.Id] = d.partId; coolerSlot = s.Id; p.coolerWant.Remove(jobId);
                    Say((peak.HasValue ? T("CPU im Stresstest ", "CPU at ") + peak.Value + T(" Grad. ", " °C in the stress test. ") : "") + T("Besserer Kühler kommt rein: ", "A better cooler goes in: ") + d.displayName);
                    return true;
                }
                return false;
            }

            // Out, in, closed up and tested
            private IEnumerator Parts(Dictionary<int, int> built, bool paste)
            {
                RepairJob job = Now();
                // 1. What has to come out
                var takeOut = new List<int>();
                bool gone = false;
                foreach (SlotInfo s in Copy())
                {
                    if (Order(s.Category) >= 99) continue;
                    int id = A.GetInstalledPartId(s.Id);
                    Target(job, built, s, out bool replacement);
                    if (id <= 0) { if (built.ContainsKey(s.Id) || replacement) gone = true; continue; }
                    if (replacement ? !Fitted(A, job) && job.OriginalPartId != 0 || !A.IsPartWorking(s.Id) : !A.IsPartWorking(s.Id)) takeOut.Add(s.Id);
                    // Our own part in a place that belongs to the customer's part
                    else if (!replacement && built.TryGetValue(s.Id, out int own) && own != id && PcAssembly.ShopOrigin(A.InstalledOrigin(s.Id)) && A.CustomerPartStock(own).Total > 0) takeOut.Add(s.Id);
                    else if (s.Id == coolerSlot && built.TryGetValue(s.Id, out int better) && better != id) takeOut.Add(s.Id);
                    else if (s.Category == PartCategory.CpuCooler && paste && PasteJob(job) && !PasteGood(s)) takeOut.Add(s.Id);
                }
                if (takeOut.Count > 0 || gone || A.HasDust || Loose()) foreach (SlotInfo s in Panels()) yield return TakeOut(s.Id);
                takeOut.Sort((x, y) => Rank(y).CompareTo(Rank(x)));
                foreach (int id in takeOut) if (A.GetInstalledPartId(id) > 0) yield return TakeOut(id);

                // 2. Everything back in, the new part in its place
                yield return Settle();
                for (int round = 0; round < 60; round++)
                {
                    job = Now();
                    SlotInfo next = default(SlotInfo); int part = 0; bool isNew = false;
                    foreach (SlotInfo s in Copy())
                    {
                        if (Order(s.Category) >= 99 || A.GetInstalledPartId(s.Id) != 0) continue;
                        int id = Target(job, built, s, out bool replacement);
                        if (id <= 0 || (!replacement && Elsewhere(job, built, s.Id, id))) continue;
                        if (part == 0 || Order(s.Category) < Order(next.Category)) { next = s; part = id; isNew = replacement; }
                    }
                    if (part == 0) break;
                    if (round == 59) throw new Halt(T("Einbau hängt fest.", "Fitting is stuck."));
                    PartCondition c;
                    if (!p.AtHand(A, job, part, !isNew, out c) && !A.WorkshopLedger.FreeBuildActive) throw new Halt(A.Catalog.GetOrNull(part).displayName + T(" fehlt im Werkstattlager.", " is missing in workshop storage."));
                    bool theirs = !isNew && A.CustomerPartStock(part).Count(c) > 0;
                    yield return InstallAt(next, part, c);
                    // A used one from the storage did it: the new one that was promised is free for others. The customer's own part going back in changes nothing.
                    if (c == PartCondition.Used && !theirs) Want.Remove(part);
                }
                yield return Settle();
                yield return CloseUp();

                // 3. System and stress test
                job = Now();
                if (job.Kind != RepairKind.Cleaning || job.CleaningPasteFound) yield return Software();
            }

            private static bool PasteJob(RepairJob job) { return job.Kind != RepairKind.Cleaning || job.CleaningPasteFound; }

            private int Rank(int slot) { return A.TryGetSlot(slot, out SlotInfo s) ? Order(s.Category) : 0; }

            // The customer's part may sit in another slot of the same kind, the game accepts that
            private bool Elsewhere(RepairJob job, Dictionary<int, int> built, int slot, int part)
            {
                int want = 0, have = 0;
                foreach (KeyValuePair<int, int> b in built) if (b.Value == part && !(Swaps(job) && b.Key == job.TargetSlot)) want++;
                foreach (SlotInfo s in Copy()) if (!(Swaps(job) && s.Id == job.TargetSlot) && A.GetInstalledPartId(s.Id) == part) have++;
                return have >= want;
            }

            // ---- Viruses
            private IEnumerator Stick()
            {
                int slot = -1;
                foreach (SlotInfo s in Copy()) if (s.Category == PartCategory.Usb) { slot = s.Id; if (A.GetInstalledPartId(s.Id) > 0) yield break; }
                if (slot < 0) throw new Halt(T("Kein USB-Anschluss gefunden.", "No USB port found."));
                int stick = 0;
                foreach (PartDefinition d in A.WorkshopLedger.Parts.Parts) if (d is UsbDefinition) { stick = d.partId; break; }
                Say(T("Werkstattstick rein.", "Plugging in the workshop stick."));
                if (!p.CanInstall(A, slot, stick, out string why)) throw new Halt(T("Stick: ", "Stick: ") + Clear(why));
                yield return Hold();
                p.DoInstall(A, slot, stick);
                yield return Until(() => A.GetInstalledPartId(slot) == stick, 3f, T("Der Stick ging nicht rein.", "The stick did not go in."));
                yield return Pause(PartGap);
            }

            private IEnumerator StickOut()
            {
                foreach (SlotInfo s in Copy())
                {
                    if (s.Category != PartCategory.Usb || A.GetInstalledPartId(s.Id) <= 0) continue;
                    Say(T("Werkstattstick ab.", "Removing the workshop stick."));
                    int id = s.Id;
                    if (!A.ValidateRemove(id, Me, out string why)) throw new Halt(T("Stick abziehen: ", "Remove stick: ") + Clear(why));
                    yield return Hold();
                    A.RequestRemove(id);
                    yield return Until(() => A.GetInstalledPartId(id) == 0, 3f, T("Der Stick ging nicht ab.", "The stick did not come out."));
                    yield return Pause(PartGap);
                }
            }

            private static int NextStep(int state, int progress)
            {
                int type = VirusRules.Active(state);
                switch ((Infection)type)
                {
                    case Infection.Hog: return VirusRules.HogId(state, progress);
                    case Infection.Lock: return VirusRules.LockCode(state);
                    case Infection.Wizard: return VirusRules.WizardAnswer(VirusRules.WizardPage(state, progress));
                    case Infection.Junk:
                        for (int i = 0; i < VirusRules.JunkIcons(state); i++) if (VirusRules.IsJunk(state, i) && (progress & (1 << i)) == 0) return i;
                        return -1;
                    default:
                        for (int i = 0; i < VirusRules.Goal(state, Infection.Ads); i++) if ((progress & (1 << i)) == 0) return i;
                        return -1;
                }
            }

            private IEnumerator Operation(PcSoftwareOperation op, Func<bool> done, float seconds, string text)
            {
                if (done()) yield break;
                Say(text);
                if (!A.ValidateSoftware(op, out string why)) throw new Halt(text + " " + Clear(why));
                StayNear();
                if (Near()) { if (op == PcSoftwareOperation.Scanning) A.RequestVirusScan(); else A.RequestInstallVirusRemover(); }
                else { StartTimer.Invoke(A, new object[] { op, seconds }); Bump(SetDocument, A, A.DocumentVersion); }
                yield return Until(() => A.SoftwareOperation == op || done(), 3f, text + " " + T("Startet nicht.", "Does not start."));
                yield return Until(done, 60f, text + " " + T("Wurde nicht fertig.", "Did not finish."));
                yield return Pause(PartGap);
            }

            private IEnumerator Viruses()
            {
                RepairJob job = Now();
                if (A.TryGetMissingOriginal(out _, out int lost)) throw new Halt(T("Es fehlt ein Teil des Kunden: ", "A part of the customer is missing: ") + A.Catalog.GetOrNull(lost).displayName);
                bool openCase = Loose();
                foreach (SlotInfo s in Panels()) if (A.GetInstalledPartId(s.Id) == 0 || A.GetFastenerMask(s.Id) != s.FullPostFastenerMask) openCase = true;
                if (openCase) { yield return Power(false); foreach (SlotInfo s in Panels()) if (Loose()) yield return TakeOut(s.Id); yield return Settle(); yield return CloseUp(); }
                if (!(bool)A.VirusesRemoved)
                {
                    if (!A.DesktopReady)
                    {
                        Say(T("PC startet.", "PC is starting."));
                        yield return StickOut();
                        yield return Power(true);
                        yield return Until(() => A.DesktopReady, 15f, null);
                        if (!A.DesktopReady) throw new Halt(T("Der PC startet nicht: ", "The PC does not start: ") + Symptom(A.LastBootSymptom));
                    }
                    int last = -1;
                    for (int i = 0; i < 80 && A.InfectionOnScreen; i++)
                    {
                        int type = A.ActiveInfection, state = A.VirusState, progress = A.VirusProgress, step = NextStep(state, progress);
                        if (type != last) { last = type; Say(T("Virus ", "Virus ") + (VirusRules.Bits(VirusRules.Beaten(state)) + 1) + T(" von ", " of ") + VirusRules.Count(state) + T(" wird entfernt.", " is being removed.")); yield return Pause(1f); }
                        if (!VirusRules.TryStep(state, progress, (Infection)type, step, out int after, out bool beaten)) throw new Halt(T("Der Virus ließ sich nicht entfernen.", "The virus could not be removed."));
                        StayNear();
                        if (Near()) { if (!A.RequestVirusStep(type, step)) throw new Halt(T("Der Virus ließ sich nicht entfernen.", "The virus could not be removed.")); }
                        else
                        {
                            SetProgress.Invoke(A, new object[] { beaten ? 0 : after });
                            if (beaten) SetState.Invoke(A, new object[] { VirusRules.Beat(state, (Infection)type) });
                            Bump(SetDocument, A, A.DocumentVersion);
                        }
                        yield return Until(() => A.VirusState != state || A.VirusProgress != progress, 3f, T("Der Virus reagiert nicht.", "The virus does not react."));
                        yield return Pause(0.6f);
                    }
                    if (A.InfectionOnScreen) throw new Halt(T("Es ist noch ein Virus da.", "There is still a virus."));
                    if (!(bool)A.VirusRemoverInstalled)
                    {
                        // The "all clear" of the game covers the desktop for about three seconds
                        yield return Pause(3.4f);
                        yield return Stick();
                        view = 1;
                        yield return Pause(2f);
                        view = 3;
                        yield return Pause(0.6f);
                        yield return Operation(PcSoftwareOperation.Installing, () => (bool)A.VirusRemoverInstalled, A.UsbInstallSeconds(1.5f), T("Virus Remover wird installiert.", "Installing Virus Remover."));
                        yield return Pause(1.5f);
                    }
                    view = 0;
                    yield return Pause(0.6f);
                    yield return StickOut();
                    view = 4;
                    yield return Pause(1.5f);
                    yield return Operation(PcSoftwareOperation.Scanning, () => (bool)A.VirusesRemoved, 4f, T("Virenscan läuft.", "Virus scan running."));
                    yield return Pause(2.5f);
                }
                yield return StickOut();
                if (!p.leaveOn.Value) yield return Power(false);
            }

            // ---- Software repairs (game 1.4.4): the steps of SoftwareJobRules, through the same calls as the customer PC's apps
            // (CustomerPcSoftware.Try and Restart). The game only takes them from a player within 5 m; from farther away the host
            // sets the step the way RPC_RequestSoftwareFix does, as with the virus steps above. A restart counts on every power on
            // (PcAssembly.MasterSwitchOn -> MasterSoftwareRestarted), so it is done as off and on again.
            // Named SoftwareJob, not Software: Rebuild.Software() is the system and stress test, which Parts() calls. A method of the
            // same name here hid it in 1.4.4.0, so hardware repairs never ran the load test ("finder.nothing.need", Nexus bug 12.12.).
            private static readonly MethodInfo SetFix = AccessTools.PropertySetter(typeof(PcAssembly), "SoftwareFix");

            private IEnumerator SoftwareJob()
            {
                if (A.TryGetMissingOriginal(out _, out int lost)) throw new Halt(T("Es fehlt ein Teil des Kunden: ", "A part of the customer is missing: ") + A.Catalog.GetOrNull(lost).displayName);
                bool openCase = Loose();
                foreach (SlotInfo s in Panels()) if (A.GetInstalledPartId(s.Id) == 0 || A.GetFastenerMask(s.Id) != s.FullPostFastenerMask) openCase = true;
                if (openCase) { yield return Power(false); foreach (SlotInfo s in Panels()) if (Loose()) yield return TakeOut(s.Id); yield return Settle(); yield return CloseUp(); }
                Say(SoftwareText(A.SoftwareIssueNow) + ".");
                for (int round = 0; round < 40 && !A.SoftwareFixed; round++)
                {
                    if (!A.DesktopReady) yield return Boot();
                    int fault = A.SoftwareFault, fix = A.SoftwareFix;
                    if (A.SoftwareOperation != PcSoftwareOperation.None || SoftwareJobRules.Running(fix) >= 0)
                    {
                        yield return Until(() => A.SoftwareOperation == PcSoftwareOperation.None && SoftwareJobRules.Running(A.SoftwareFix) < 0, 90f, T("Ein Software-Schritt wurde nicht fertig.", "A software step did not finish."));
                        continue;
                    }
                    // The first step the job still needs whose conditions are met
                    int step = -1, need = SoftwareJobRules.Required(fault);
                    for (int i = 0; i < SoftwareJobRules.StepCount(fault) && step < 0; i++)
                        if ((need & (1 << i)) != 0 && !SoftwareJobRules.IsDone(fix, i) && SoftwareJobRules.NeedsMet(fault, fix, i)) step = i;
                    if (step < 0) break;
                    SoftwareJobRules.Step st = SoftwareJobRules.StepOf(fault, step);
                    if (st.Kind == SoftwareStepKind.Restart)
                    {
                        Say(T("Neustart.", "Restarting."));
                        yield return Power(false);
                        yield return Pause(0.6f);
                        yield return Boot();
                        int done = step;
                        yield return Until(() => SoftwareJobRules.IsDone(A.SoftwareFix, done), 5f, T("Der Neustart wurde nicht angerechnet.", "The restart did not count."));
                        continue;
                    }
                    if (st.Usb && !A.UsbConnected) yield return Stick();
                    int choice = 0;
                    if (st.Choice)
                    {
                        choice = -1;
                        for (int c = 0; c < 32 && choice < 0; c++) if (SoftwareJobRules.Correct(fault, step, c)) choice = c;
                        if (choice < 0) throw new Halt(T("Keine passende Auswahl für diesen Software-Schritt.", "No fitting choice for this software step."));
                    }
                    if (!A.ValidateSoftwareFix(step, choice, out string why)) throw new Halt(T("Software: ", "Software: ") + SoftwareJobText.Reason(why, fault, fix));
                    yield return Pause(0.8f);
                    StayNear();
                    if (Near()) { if (!A.RequestSoftwareFix(step, choice, out why)) throw new Halt(T("Software: ", "Software: ") + SoftwareJobText.Reason(why, fault, fix)); }
                    else if (Host(A))
                    {
                        if (st.Kind == SoftwareStepKind.Instant) SetFix.Invoke(A, new object[] { fix | (1 << step) });
                        else
                        {
                            SetFix.Invoke(A, new object[] { SoftwareJobRules.StartRunning(fix, step, choice) });
                            StartTimer.Invoke(A, new object[] { PcSoftwareOperation.Repairing, SoftwareJobRules.UsbInstall(fault, step) ? A.UsbInstallSeconds(st.Seconds) : st.Seconds });
                        }
                        Bump(SetDocument, A, A.DocumentVersion);
                    }
                    else throw new Halt(T("Stell dich an den PC, dann geht der Schritt.", "Stand at the PC, then the step goes through."));
                    yield return Until(() => A.SoftwareFix != fix || A.SoftwareOperation != PcSoftwareOperation.None, 3f, T("Der Software-Schritt startet nicht.", "The software step does not start."));
                }
                if (!A.SoftwareFixed) throw new Halt(T("Die Software-Reparatur ist nicht fertig: ", "The software repair is not finished: ") + SoftwareJobText.Unfinished(A.SoftwareFault, A.SoftwareFix));
                yield return StickOut();
                if (!p.leaveOn.Value) yield return Power(false);
            }

            // Game update of 17.12.2026: every third premium custom PC asks for a wallpaper (RepairJob.WallpaperWish). The job only
            // counts as done when PcAssembly.WallpaperSeed is -wish (BuildAsks.WallpaperMet, checked in PerformanceContractValid).
            // Near: the game's own button on the customer desktop (PcAssembly.RPC_RequestWallpaper, 5 m, desktop ready).
            // Far on the host: the same two writes as that RPC.
            private static readonly MethodInfo SetWallpaper = AccessTools.PropertySetter(typeof(PcAssembly), "WallpaperSeed");

            private IEnumerator Wallpaper()
            {
                RepairJob job = Now();
                if (job.WallpaperWish == 0 || BuildAsks.WallpaperMet(job, A)) yield break;
                bool wasOff = !A.DesktopReady;
                if (wasOff) yield return Boot();
                Say(T("Hintergrundbild nach Kundenwunsch wird eingestellt.", "Setting the wallpaper the customer asked for."));
                yield return Pause(0.8f);
                StayNear();
                job = Now();
                if (Near()) A.RPC_RequestWallpaper(job.Id);
                else if (Host(A) && SetWallpaper != null) { SetWallpaper.Invoke(A, new object[] { -job.WallpaperWish }); Bump(SetDocument, A, A.DocumentVersion); }
                else throw new Halt(T("Stell dich an den PC, dann geht der Schritt.", "Stand at the PC, then the step goes through."));
                yield return Until(() => BuildAsks.WallpaperMet(Now(), A), 3f, T("Das gewünschte Hintergrundbild ließ sich nicht einstellen.", "The requested wallpaper could not be set."));
                // The PC stays on: switched off again here, the game's check then stopped the job with "Switch the PC on and wait
                // for the desktop" and the second try had to start it once more (test 17.12.2026, Branch Manager, slot 2).
                yield return Until(() => A.DesktopReady, 10f, null);
            }

            // Game update 1.6.0: some custom PCs ask for a colour of the lighting (RepairJob.LightingWish). The job only counts as done
            // when the lighting app shows that colour without a running effect (BuildAsks.LightingMet, checked in PerformanceContractValid).
            // Near: the game's own request of the lighting app (5 m, desktop ready). Far on the host: the same two writes as that request.
            private static readonly MethodInfo SetLighting = AccessTools.PropertySetter(typeof(PcAssembly), "Lighting");

            private IEnumerator Lighting()
            {
                RepairJob job = Now();
                if (job.LightingWish == 0 || BuildAsks.LightingMet(job, A)) yield break;
                if (!A.DesktopReady) yield return Boot();
                Say(T("Beleuchtung nach Kundenwunsch wird eingestellt.", "Setting the lighting the customer asked for."));
                yield return Pause(0.8f);
                StayNear();
                int value = PcLighting.Pack(Now().LightingWish, PcLighting.Effect.Steady);
                if (Near()) A.RequestLighting(value);
                else if (Host(A) && SetLighting != null) { SetLighting.Invoke(A, new object[] { value }); Bump(SetDocument, A, A.DocumentVersion); }
                else throw new Halt(T("Stell dich an den PC, dann geht der Schritt.", "Stand at the PC, then the step goes through."));
                yield return Until(() => BuildAsks.LightingMet(Now(), A), 3f, T("Die gewünschte Beleuchtung ließ sich nicht einstellen.", "The requested lighting could not be set."));
                yield return Until(() => A.DesktopReady, 10f, null);
            }

            // The workshop stick comes out first: the PC would start from it instead of its own drive (as for the viruses)
            private IEnumerator Boot()
            {
                Say(T("PC startet.", "PC is starting."));
                yield return StickOut();
                yield return Power(true);
                yield return Until(() => A.DesktopReady, 15f, null);
                if (!A.DesktopReady) throw new Halt(T("Der PC startet nicht: ", "The PC does not start: ") + Symptom(A.LastBootSymptom));
            }
        }
    }
}
