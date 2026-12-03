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
            buildCount = Choice("Own", "Count", "1", "So viele gleichzeitig", "This many at a time", List("1", "2", "3", "4", "5", "6", "8", "10"), group: g, help: "So viele ihrer selbst gebauten PCs sollen da sein, in Arbeit oder im Verkauf. Ist einer verkauft, baut sie den nächsten.|This many of the PCs she has built should be there, in work or on sale. When one is sold she builds the next.", needs: "Build");
        }

        private string OwnFile { get { return System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "tikiz.branchmanager.own.slot" + Career.ActiveSlot + ".txt"); } }

        private void LoadOwn()
        {
            string f = OwnFile;
            if (ownOf == f) return;
            ownOf = f;
            ownBuilt.Clear();
            try
            {
                if (!System.IO.File.Exists(f)) return;
                foreach (string line in System.IO.File.ReadAllLines(f)) if (int.TryParse(line.Trim(), out int id)) ownBuilt.Add(id);
            }
            catch (Exception e) { L.LogWarning("Own builds: " + e.Message); }
        }

        private void SaveOwn()
        {
            var b = new System.Text.StringBuilder();
            foreach (int id in ownBuilt) b.Append(id).Append('\n');
            try { System.IO.File.WriteAllText(OwnFile, b.ToString()); } catch (Exception e) { L.LogWarning("Own builds: " + e.Message); }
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

        private bool OwnPlan(out string name, out int caseId, out List<int> parts)
        {
            name = ""; caseId = 0; parts = null;
            if (engine == null || !engine.PlanOf(buildPlan.Value, out name, out caseId, out parts)) return false;
            // The menu shows the plan that is really used
            if (buildPlan.Value != name && name.Length > 0) buildPlan.Value = name;
            return caseId != 0;
        }

        private bool OwnOpen { get { return buildOwn.Value && canStart && Spawn != null && engine != null && canCarry && Shop.CustomBuildingUnlocked; } }

        // What one more PC of the plan still needs from the supplier, with everything in the storage, in boxes and on the way taken off
        private Dictionary<int, int> OwnNeeds()
        {
            var need = new Dictionary<int, int>();
            ownWhy = "";
            if (!OwnOpen) return need;
            if (OwnCount() >= Number(buildCount.Value)) { ownWhy = T("genug da", "enough of them"); return need; }
            if (!OwnPlan(out _, out int caseId, out List<int> parts)) { ownWhy = T("keine Vorlage mit Gehäuse gespeichert", "no build plan with a case saved"); return need; }
            ShopProgress s = Shop;
            DeliveryService d = Delivery;
            var all = new Dictionary<int, int>();
            Add(all, caseId, 1);
            foreach (int id in parts) Add(all, id, 1);
            foreach (KeyValuePair<int, int> q in all)
            {
                int n = q.Value - Math.Max(0, engine.FreeNew(q.Key)) - OwnBoxes(q.Key) - (d != null ? d.IncomingUnits(q.Key) : 0);
                if (n > 0) need[q.Key] = n;
            }
            return need;
        }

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
            if (!OwnOpen || OwnCount() >= Number(buildCount.Value) || !OwnPlan(out _, out int caseId, out List<int> parts)) return;
            var all = new Dictionary<int, int>();
            Add(all, caseId, 1);
            foreach (int id in parts) Add(all, id, 1);
            foreach (KeyValuePair<int, int> q in all) if (engine.FreeNew(q.Key) < q.Value) into.Add(q.Key);
        }

        // Everything for one more PC lies in the storage and a bench is free
        private bool OwnDue(ShopProgress s, BenchStation free, int open, int keep, out int caseId)
        {
            caseId = 0;
            if (!OwnOpen || Later(-7)) return false;
            if (OwnCount() >= Number(buildCount.Value)) return OwnWait("");
            if (!OwnPlan(out _, out caseId, out List<int> parts)) return OwnWait(T("keine Vorlage mit Gehäuse gespeichert", "no build plan with a case saved"));
            var all = new Dictionary<int, int>();
            foreach (int id in parts) Add(all, id, 1);
            if (!s.CanConsumePart(caseId, PartCondition.New, 0)) return OwnWait(T("das Gehäuse ist noch nicht im Lager", "the case is not in the storage yet"), "case " + caseId);
            foreach (KeyValuePair<int, int> q in all) if (engine.FreeNew(q.Key) < q.Value) return OwnWait(T("die Teile sind noch nicht alle im Lager", "not all parts are in the storage yet"), "part " + q.Key + ": " + engine.FreeNew(q.Key) + " of " + q.Value + " free, in storage " + s.AvailablePartCount(q.Key, PartCondition.New) + ", in boxes " + OwnBoxes(q.Key) + " of " + s.PhysicalUnitsForJob(q.Key) + ", on the way " + (Delivery != null ? Delivery.IncomingUnits(q.Key) : 0));
            if (free == null || open <= keep) return OwnWait(T("keine Werkbank frei", "no bench free"), "open " + open + ", keep " + keep);
            OwnWait(""); return true;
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
            if (!arrived || !b.Available || PcMobility.OnBench(b.benchId) != null) yield break;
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
            SaveOwn();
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
            int have = OwnCount(), want = Number(buildCount.Value);
            if (!OwnOpen) { hold.Add(area + T("geht hier noch nicht", "not possible here yet")); return; }
            if (have >= want) return;
            Dictionary<int, int> need = OwnNeeds();
            int n = 0;
            foreach (int q in need.Values) n += q;
            if (ownWhy.Length > 0 && n == 0) { hold.Add(area + T("neuer PC: ", "new PC: ") + ownWhy); return; }
            if (n > 0 && Kept("own") > 0L) hold.Add(area + T("neuer PC: ", "new PC: ") + Saving);
            else if (n > 0) hold.Add(area + T("neuer PC: bestellt noch ", "new PC: still orders ") + n + (n == 1 ? T(" Teil", " part") : T(" Teile", " parts")));
            else if (ownHold.Length > 0) hold.Add(area + T("neuer PC: ", "new PC: ") + ownHold);
            else todo.Add(area + T("baut einen neuen PC (", "builds a new PC (") + (have + 1) + T(" von ", " of ") + want + ")");
        }
    }
}
