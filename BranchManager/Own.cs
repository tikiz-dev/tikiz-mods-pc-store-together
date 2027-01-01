using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using PcStore;
using PcStore.Bench;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // PCs for sale, built from scratch: she orders the case and the parts of a build plan, builds the PC on a free bench and puts it on a sales display.
    // Which PCs are hers is kept in a small file per save slot, nothing is added to the save.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> buildOwn;
        private ConfigEntry<string> buildPlan, buildCount;
        private readonly HashSet<int> ownBuilt = new HashSet<int>();
        private string ownOf;
        private string ownWhy = "", ownHold = "", ownSaid = "";

        private void InitOwn()
        {
            const string g = "9|PCs selbst bauen|Building PCs";
            buildOwn = Config.Entry("Own", "Build", false, "Neue PCs bauen", "Build new PCs", group: g, help: "Baut PCs von null auf: bestellt Gehäuse und Teile einer Vorlage, baut den PC an einer freien Werkbank und stellt ihn in den Verkauf. Kommt nach allem anderen dran. Das Spiel rechnet selbst gebaute PCs anders als angekaufte, im Protokoll steht bei jedem Bau, was er kostet und was er bringt.|Builds PCs from scratch: orders the case and the parts of a build plan, builds the PC on a free bench and puts it on sale. Comes after everything else. The game values PCs you build yourself differently from bought ones, the log says for every build what it costs and what it brings.");
            buildPlan = Config.Entry("Own", "Plan", "", "Vorlage", "Build plan", null, (Func<string[]>)BenchAutopilot.Plugin.AllPlans, group: g, help: "Nach dieser Vorlage wird gebaut, samt ihrem Gehäuse. Vorlagen speicherst du im Spiel an der Werkbank.|The PCs are built from this plan, with its case. You save build plans in the game at the workbench.", needs: "Build");
            buildCount = Choice("Own", "Count", "1", "So viele gleichzeitig", "This many at a time", List("1", "2", "3", "4", "5", "6", "8", "10", "full"), group: g, help: "So viele ihrer selbst gebauten PCs sollen da sein, in Arbeit oder im Verkauf. Ist einer verkauft, baut sie den nächsten. Mit \"Bis der Verkauf voll ist\" baut sie, solange Verkaufsplätze frei sind. Angekaufte PCs, die schon im Laden sind, haben ihren Platz sicher. Solange der Laden offen ist, gilt das auch für die, die noch gebracht werden. Alle fehlenden PCs bestellt sie zusammen.|This many of the PCs she has built should be there, in work or on sale. When one is sold she builds the next. With \"Until the displays are full\" she builds as long as there are free places on the sales displays. Bought PCs that are in the shop already have their place. While the shop is open this also counts for those still to be brought. She orders all missing PCs together.", needs: "Build", names: "full=Bis der Verkauf voll ist/Until the displays are full");
        }

        private string OwnFile { get { return System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "tikiz.branchmanager.own.slot" + Career.ActiveSlot + ".txt"); } }

        private void LoadOwn()
        {
            string f = OwnFile;
            if (ownOf == f && (ownRead || Time.unscaledTime < ownNext)) return;
            bool again = ownOf == f;   // the file was locked, what has been added since then stays
            ownOf = f;
            if (!again) ownBuilt.Clear();
            try
            {
                ownRead = false;
                foreach (string line in SlotFile.Read(f, L)) if (int.TryParse(line.Trim(), out int id)) ownBuilt.Add(id);
                ownRead = true;
            }
            catch (Exception e)
            {
                ownNext = Time.unscaledTime + 2f;
                if (!again) L.LogWarning("Own builds, trying again: " + e.Message);
                return;
            }
            // After loading the game goes on counting from the highest number that is still there, so the number of a PC that was sold
            // can go to one the player builds. Only those stay that are in the shop now.
            if (ownBuilt.Count == 0) return;
            var here = new HashSet<int>();
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (pc == null || pc.Assembly == null) continue;
                // A PC that is not set up yet has no number to compare: forget none then, the next loading sorts it out
                if (!pc.Assembly.IsDocumentReady) { L.LogInfo("Own builds: a PC is not ready yet, all " + ownBuilt.Count + " numbers are kept"); return; }
                if (pc.Assembly.TradeInId == 0 && pc.Assembly.RepairJobId == 0) here.Add(pc.Assembly.MachineId);
            }
            int noted = ownBuilt.Count;
            ownBuilt.IntersectWith(here);
            if (ownBuilt.Count < noted) L.LogInfo("Own builds: " + ownBuilt.Count + " of " + noted + " are still in the shop");
        }

        private bool ownRead;
        private float ownNext;

        // Together with the save, so the numbers always belong to the PCs in it. Sold ones stay until the next loading: an older save may still have them.
        private void SaveOwn()
        {
            if (ownOf == null || ownOf != OwnFile || (ownBuilt.Count == 0 && (!ownRead || !System.IO.File.Exists(ownOf)))) return;
            var b = new System.Text.StringBuilder();
            foreach (int id in ownBuilt) b.Append(id).Append('\n');
            try { WriteChanged(ownOf, b.ToString()); } catch (Exception e) { L.LogWarning("Own builds: " + e.Message); }
        }

        // A PC she has started herself
        private bool Hers(PcAssembly a)
        {
            if (a == null || a.TradeInId != 0 || a.RepairJobId != 0) return false;
            LoadOwn();
            return ownBuilt.Contains(a.MachineId);
        }

        // Her PCs that are still there, in work or on sale. Each one stays with the plan it is being built from.
        private int OwnCount()
        {
            int n = 0;
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (pc == null || pc.Assembly == null || !pc.Assembly.IsDocumentReady || !Hers(pc.Assembly)) continue;
                n++;
                if (engine != null && !pc.Assembly.ReadyForSale && OwnPlan(out string plan, out _, out _)) engine.Pin(pc.Assembly, plan);
            }
            return n;
        }

        // How many more PCs she should build
        private int OwnMissing()
        {
            int have = OwnCount();
            if (CrewLeavesNew) return 0;
            int miss = buildCount.Value == "full" ? SaleRoom() : Number(buildCount.Value) - have;
            // One that a worker is about to start is on its way, it is not ordered and offered again
            return Math.Max(0, miss - (Crew.Building ? 1 : 0));
        }

        // The workshop crew is on duty and has been told not to build new PCs, so nobody does
        private static bool CrewLeavesNew { get { return Crew.On && (Crew.Leaves & 2) != 0; } }

        // The crew is on duty and this kind of PC is not for it
        private static bool CrewLeaves(PcAssembly a) { return Crew.On && (Crew.Leaves & (a.RepairJobId != 0 ? 4 : a.TradeInId != 0 ? 1 : 2)) != 0; }

        // The crew is on duty and this kind of PC is for it: carrying those stays her job, also with her own work at the bench switched off
        private static bool CrewTakes(PcAssembly a) { return Crew.On && !CrewLeaves(a); }

        private static readonly HashSet<PcAssembly> nobody = new HashSet<PcAssembly>();

        // Bought PCs that stand in the shop and still take work
        private int BoughtHere()
        {
            int n = 0;
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                if (pc != null && pc.Assembly != null && pc.Assembly.IsDocumentReady && pc.Assembly.TradeInId != 0 && !OnSale(pc)) n++;
            return n;
        }

        // Free places on the sales displays that nobody is on the way to: her own PCs in work and the bought ones that are not on sale yet are taken off.
        // While the shop is closed nobody brings a bought PC, so only those that are here already count. They come after the opening and then
        // wait on a rack for the next free place, before one more new PC is built.
        private int placesOpen, placesKept;

        private int SaleRoom()
        {
            int bought = 0, any = 0, built = 0, work = 0;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || u.Definition.pcStorage) continue;
                int use = RackUse.Of(u.InstanceId);
                bool free = RackUse.Fits(use, RackUse.Any), own = RackUse.Fits(use, RackUse.Built), theirs = RackUse.Fits(use, RackUse.Bought);
                if (!free && !own && !theirs) continue;
                for (int i = 0; i < 32; i++)
                {
                    if (!u.Definition.TryGetSlot(i, out _) || PcMobility.OnDisplay(u.InstanceId, i) != null) continue;
                    if (free || (own && theirs)) any++; else if (own) built++; else bought++;
                }
            }
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                if (pc != null && pc.Assembly != null && pc.Assembly.IsDocumentReady && Hers(pc.Assembly) && !OnSale(pc)) work++;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            int wait = 0;
            if (book != null && (ownPcs.Value || Crew.Refurbishes)) wait = Career.Clock != null && Career.Clock.Phase == ShopPhase.Open ? Backlog(book) : BoughtHere();
            placesKept = Math.Min(any, Math.Max(0, wait - bought));
            placesOpen = built + any;
            return placesOpen - placesKept - work;
        }

        private bool OwnPlan(out string name, out int caseId, out List<int> parts)
        {
            name = ""; caseId = 0; parts = null;
            if (engine == null || !engine.PlanOf(buildPlan.Value, out name, out caseId, out parts)) return false;
            // The menu shows the plan that is really used
            if (buildPlan.Value != name && name.Length > 0) buildPlan.Value = name;
            return caseId != 0;
        }

        private bool OwnOpen { get { return buildOwn.Value && ownRead && canStart && Spawn != null && engine != null && canCarry && Shop.CustomBuildingUnlocked; } }

        // New ones in the storage for a PC of her own: customer jobs come first
        private int OwnFree(int part) { return engine.FreeNew(part, JobNeed(part)); }

        // How many new PCs are ordered together: all that are missing, but only one at a time while a bought PC still waits for its place
        private int OwnSets()
        {
            int n = OwnMissing();
            if (n > 1 && BoughtHere() > 0) n = 1;
            return n > 0 && OwnPlan(out _, out int caseId, out List<int> parts) ? Licensed(caseId, parts, n, out _) : n;
        }

        // How many of these PCs she can get everything for: a part without a licence cannot be ordered, so there only counts what the shop has already
        private int Licensed(int caseId, List<int> parts, int sets, out string lacks)
        {
            lacks = "";
            DeliveryService d = Delivery;
            var all = new Dictionary<int, int>();
            Add(all, caseId, 1);
            foreach (int id in parts) Add(all, id, 1);
            foreach (KeyValuePair<int, int> q in all)
            {
                PartDefinition p = Shop.Parts.GetOrNull(q.Key);
                if (p == null || Shop.WorkshopPartUnlocked(p)) continue;
                int have = OwnFree(q.Key) + OwnBoxes(q.Key) + (d != null ? d.IncomingUnits(q.Key) : 0) + (Pulls ? InStock(q.Key) : 0);
                if (have / q.Value >= sets) continue;
                sets = Math.Max(0, have / q.Value);
                lacks = T("Noch nicht freigeschaltet", "Not unlocked yet") + ": " + p.displayName;
            }
            return sets;
        }

        // What the next PCs of the plan still need from the supplier, with everything in the storage, in boxes and on the way taken off
        private Dictionary<int, int> OwnNeeds(int sets = 0)
        {
            var need = new Dictionary<int, int>();
            ownWhy = "";
            if (!OwnOpen) return need;
            if (OwnMissing() == 0) { ownWhy = T("genug da", "enough of them"); return need; }
            if (!OwnPlan(out _, out int caseId, out List<int> parts)) { ownWhy = T("keine Vorlage mit Gehäuse gespeichert", "no build plan with a case saved"); return need; }
            if ((ownWhy = BenchAutopilot.Plugin.Weak(Shop.Parts, parts)).Length > 0) return need;
            if (Licensed(caseId, parts, 1, out string locked) == 0) { ownWhy = locked; return need; }
            if (sets <= 0) sets = OwnSets();
            DeliveryService d = Delivery;
            var all = new Dictionary<int, int>();
            Add(all, caseId, sets);
            foreach (int id in parts) Add(all, id, sets);
            foreach (KeyValuePair<int, int> q in all)
            {
                int n = q.Value - OwnFree(q.Key) - OwnBoxes(q.Key) - (d != null ? d.IncomingUnits(q.Key) : 0);
                if (!orderParts.Value && n > 0 && engine.JobsShort(q.Key, JobNeed(q.Key))) { ownWhy = CustomersFirst; return new Dictionary<int, int>(); }
                if (n > 0) need[q.Key] = Math.Min(n, q.Value);
            }
            return need;
        }

        private static string CustomersFirst { get { return T("Kunden warten noch auf solche Teile, die bestellst du selbst", "customers still wait for such parts, you order those yourself"); } }

        // New units in parcels and loose cartons, which she carries to the workshop storage. Cartons kept on a storage rack are shop stock and stay there.
        private int OwnBoxes(int id)
        {
            int n = 0;
            foreach (StockBoxMobility m in SceneBoxes())
            {
                StockBox box = m != null ? m.GetComponent<StockBox>() : null;
                if (box == null || !box.IsDocumentReady || box.StockCondition != PartCondition.New) continue;
                if (box.IsComponentParcel) n += box.ParcelUnits(id);
                else if (box.IsPackage && box.ContentsPartId == id && !m.IsOnStorageRack && !m.IsPackedInRack) n += box.Count;
            }
            return n;
        }

        // What the next PC still lacks in the storage: cartons with it are carried to the workshop like those for a customer
        private void OwnShort(HashSet<int> into)
        {
            if (!OwnOpen || OwnMissing() == 0 || !OwnPlan(out _, out int caseId, out List<int> parts) || BenchAutopilot.Plugin.Weak(Shop.Parts, parts).Length > 0) return;
            var all = new Dictionary<int, int>();
            int sets = OwnSets();
            if (sets <= 0) return;
            Add(all, caseId, sets);
            foreach (int id in parts) Add(all, id, sets);
            foreach (KeyValuePair<int, int> q in all) if (OwnFree(q.Key) < q.Value) into.Add(q.Key);
        }

        // Everything for one more PC lies in the storage and a bench is free
        private bool OwnDue(ShopProgress s, BenchStation free, int open, int keep, out int caseId, bool crew = false)
        {
            caseId = 0;
            if (!OwnOpen || Later(-7)) return false;
            if (OwnMissing() == 0) return OwnWait("");
            if (!OwnPlan(out _, out caseId, out List<int> parts)) return OwnWait(T("keine Vorlage mit Gehäuse gespeichert", "no build plan with a case saved"));
            string weak = BenchAutopilot.Plugin.Weak(Shop.Parts, parts);
            if (weak.Length > 0) return OwnWait(weak);
            if (Licensed(caseId, parts, 1, out string locked) == 0) return OwnWait(locked);
            var all = new Dictionary<int, int>();
            foreach (int id in parts) Add(all, id, 1);
            if (!s.CanConsumePart(caseId, PartCondition.New, 0) || OwnFree(caseId) < 1) return OwnWait(T("das Gehäuse ist noch nicht im Lager", "the case is not in the storage yet"), "case " + caseId);
            foreach (KeyValuePair<int, int> q in all) if (OwnFree(q.Key) < q.Value) return OwnWait(T("die Teile sind noch nicht alle im Lager", "not all parts are in the storage yet"), "part " + q.Key + ": " + OwnFree(q.Key) + " of " + q.Value + " free, in storage " + s.AvailablePartCount(q.Key, PartCondition.New) + ", in boxes " + OwnBoxes(q.Key) + " of " + s.PhysicalUnitsForJob(q.Key) + ", on the way " + (Delivery != null ? Delivery.IncomingUnits(q.Key) : 0));
            // The workers look for a bench themselves
            if (crew) { OwnWait(T("wartet auf die Werkstatt", "waits for the workshop crew")); return true; }
            if (free == null || open <= keep) return OwnWait(T("keine Werkbank frei", "no bench free"), "open " + open + ", keep " + keep);
            OwnWait(""); return true;
        }

        // With workers on duty she does not build: she tells them which PC may be built next and writes down the ones they have started
        private float crewNext;

        private void ForCrew(bool work)
        {
            while (Crew.Built.Count > 0)
            {
                KeyValuePair<int, string> b = Crew.Built.Dequeue();
                LoadOwn();
                ownBuilt.Add(b.Key);
                L.LogInfo("New PC for sale started by the workshop crew: machine " + b.Key + ", " + b.Value);
            }
            if (Time.unscaledTime < crewNext) return;
            crewNext = Time.unscaledTime + 2f;
            Crew.Needs("manager", JobNeeds());
            // Both switched off: what was set aside for these PCs is free again
            if (engine != null && !(orderPlan.Value && (ownPcs.Value || buildOwn.Value))) engine.Release(nobody);
            if (!Crew.On) { Crew.Withdraw(); return; }
            OwnCount();   // so the workers know the plan of every PC that has been started, also right after loading
            if (!work || Crew.Building || !OwnDue(Shop, null, 0, 0, out int caseId, true) || !OwnPlan(out string plan, out int now, out List<int> parts) || now != caseId) { Crew.Withdraw(); return; }
            Crew.Offer(plan, caseId, parts.ToArray());
        }

        // Why the next PC is not started yet, for the plan at the edge and once in the log
        private bool OwnWait(string why, string detail = "")
        {
            if (why.Length > 0 && why + detail != ownSaid) L.LogInfo("New PC for sale waits: " + why + (detail.Length > 0 ? " (" + detail + ")" : ""));
            ownSaid = why + detail;
            ownHold = why;
            return false;
        }

        // What the parts cost and what the game will recommend as a price: a PC built by the shop counts its parts at 65 %
        private void OwnWorth(int caseId, List<int> parts, out long cost, out long worth)
        {
            cost = worth = 0;
            ShopProgress s = Shop;
            var all = new List<int>(parts) { caseId };
            foreach (int id in all)
            {
                PartDefinition d = s.Parts.GetOrNull(id);
                if (d == null) continue;
                cost += s.WholesaleCents(d);
                long list = d.basePrice > 0 ? d.basePrice : ((long)d.workshopPriceCents * 125L + 50) / 100;
                worth += (list * 65L + 50) / 100;
            }
            int premium = 7500;
            try { if (s.CareerRules != null) premium = s.CareerRules.assemblyTestingPremiumCents; } catch (Exception) { }
            worth += premium;
        }

        private IEnumerator StartOwn(int caseId, BenchStation b)
        {
            NotNow(-7, 40f);
            WorkshopRack rack = Rack();
            Steps(T("holt das Gehäuse", "fetches the case"), T("trägt es zur Werkbank", "carries it to the bench"), T("baut den PC", "builds the PC"));
            if (rack != null) { yield return WalkTo(rack.transform.position, rack.transform); if (arrived) yield return 1.2f; }
            stepAt = 1;
            yield return ToFront(b);
            if (!arrived || !b.Available || PcMobility.OnBench(b.benchId) != null || Crew.Benches.ContainsKey(b.benchId)) yield break;
            yield return 0.8f;
            if (!OwnPlan(out string plan, out int now, out List<int> parts) || now != caseId) yield break;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            Fusion.PlayerRef me = Shop.Runner.LocalPlayer;
            string why = "";
            if (book == null || !book.ValidateSpawn(caseId, me, out why, 0) && why != "Put down your box or PC first. The large slot holds one item.") { L.LogInfo("New PC for sale refused: " + why); NotNow(-7, 120f); yield break; }
            spawning = true;
            try { Spawn.Invoke(book, new object[] { caseId, me, 0, b.benchId, false }); } finally { spawning = false; }
            yield return 1f;
            PcMobility pc = PcMobility.OnBench(b.benchId);
            if (pc == null || pc.Assembly == null || pc.Assembly.RepairJobId != 0 || pc.Assembly.TradeInId != 0) { L.LogInfo("No new PC on the bench"); NotNow(-7, 120f); yield break; }
            LoadOwn();
            ownBuilt.Add(pc.Assembly.MachineId);
            engine.Pin(pc.Assembly, plan);
            OwnWorth(caseId, parts, out long cost, out long worth);
            Did(T("Neuer PC für den Verkauf begonnen: ", "New PC for sale started: ") + plan + T(", Teile ", ", parts ") + Money(cost) + T(", empfohlener Preis etwa ", ", recommended price about ") + Money(worth));
            if (worth < cost) L.LogInfo("This build costs more than the game recommends as its price. A markup under Selling PCs, or another plan, would change that.");
            yield return Work(pc, b);
        }

        // For the plan at the edge
        private void OwnLines()
        {
            if (!buildOwn.Value) return;
            Area("Eigenbau", "Own builds");
            if (!OwnOpen) { hold.Add(area + T("geht hier noch nicht", "not possible here yet")); return; }
            if (CrewLeavesNew) { hold.Add(area + T("in der Werkstatt ausgeschaltet", "switched off for the workshop crew")); return; }
            int more = OwnMissing();
            if (more == 0)
            {
                if (buildCount.Value == "full" && placesOpen > 0 && placesKept > 0) hold.Add(area + placesKept + (placesKept == 1 ? T(" freier Verkaufsplatz ist für einen angekauften PC reserviert", " free sales place is kept for a bought PC") : T(" freie Verkaufsplätze sind für angekaufte PCs reserviert", " free sales places are kept for bought PCs")));
                return;
            }
            Dictionary<int, int> need = OwnNeeds();
            int n = 0;
            foreach (int q in need.Values) n += q;
            if (ownWhy.Length > 0 && n == 0) { hold.Add(area + T("neuer PC: ", "new PC: ") + ownWhy); return; }
            if (n > 0 && LastKept(true)) hold.Add(area + T("neuer PC: ", "new PC: ") + Reserved);
            else if (n > 0 && Kept("own") > 0L) hold.Add(area + T("neuer PC: ", "new PC: ") + Saving);
            else if (n > 0) hold.Add(area + T("neuer PC: bestellt noch ", "new PC: still orders ") + n + (n == 1 ? T(" Teil", " part") : T(" Teile", " parts")));
            else if (ownHold.Length > 0) hold.Add(area + T("neuer PC: ", "new PC: ") + ownHold);
            else todo.Add(area + T("baut einen neuen PC, es fehlen noch ", "builds a new PC, still missing: ") + more);
        }
    }
}
