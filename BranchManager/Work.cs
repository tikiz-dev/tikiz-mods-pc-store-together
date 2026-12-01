using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Bench;
using PcStore.Economy;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.AI;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // What the figure does, most urgent first: customers at the service desk, finished parts of a job, parcels, benches, then the office.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> takeIn, handOver, parcels, benches, ownPcs, makeRoom;
        private ConfigEntry<string> keepFree;
        private static readonly MethodInfo Staff = AccessTools.PropertySetter(typeof(CheckoutRegister), "StaffServing");
        private readonly Stack<IEnumerator> task = new Stack<IEnumerator>();
        private readonly Dictionary<int, float> later = new Dictionary<int, float>();
        private readonly List<RepairJob> jobsNow = new List<RepairJob>();
        private float wait, pickNext, taskEnd;
        private string doing = "";
        private PcAssembly handing;
        private bool atDesk;

        private void InitWork(Harmony h)
        {
            takeIn = Config.Entry("Workshop", "TakeIn", true, "Kunden-PCs am Technikservice annehmen", "Take in customer PCs at the service desk");
            handOver = Config.Entry("Workshop", "HandOver", true, "Fertige PCs herausgeben und kassieren", "Hand over finished PCs and take the money");
            parcels = Config.Entry("Workshop", "Parcels", true, "Bauteilpakete ins Werkstattlager bringen", "Carry component parcels to the workshop storage");
            benches = Config.Entry("Workshop", "Benches", true, "Kunden-PCs an der Werkbank reparieren", "Repair customer PCs at the workbench");
            ownPcs = Config.Entry("Workshop", "OwnPcs", false, "Angekaufte PCs nach Vorlage umbauen", "Rebuild trade-in PCs from the plan");
            makeRoom = Config.Entry("Workshop", "MakeRoom", true, "Fertige PCs von der Werkbank ins PC-Regal stellen", "Move finished PCs from the bench to the PC storage shelf");
            keepFree = Choice("Workshop", "KeepFree", "1", "Werkbänke, die für dich frei bleiben", "Workbenches that stay free for you", List("0", "1", "2"));
            try { h.Patch(AccessTools.Method(typeof(ShopProgress), "HandOverReady"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHandOverReady))); }
            catch (Exception e) { L.LogWarning("Handing over not possible: " + e.Message); }
            try
            {
                engine = gameObject.AddComponent<BenchAutopilot.Plugin>();
                engine.Told = (head, line, good) => { if (!good) L.LogInfo(head + ": " + line); };
                engine.Away = NotThere;
                engine.Init(h, L);
            }
            catch (Exception e) { engine = null; L.LogWarning("Work at the bench not possible: " + e); }
            try { h.Patch(AccessTools.Method(typeof(MachineSpawner), "MasterHandOver"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeSellerHandOver))); }
            catch (Exception e) { L.LogWarning("Sellers: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(MachineSpawner), "NearSeller"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterNearSeller))); }
            catch (Exception e) { L.LogWarning("Sellers at the desk not possible: " + e.Message); }
        }

        // The game asks for a player with the PC in his hands at the desk. Here it is the figure, everything else is still checked.
        private static void AfterHandOverReady(ShopProgress __instance, PcAssembly pc, ref bool __result)
        {
            if (__result || I == null || I.handing == null || I.handing != pc) return;
            if (!__instance.TryRepair(pc.RepairJobId, out RepairJob job) || job.Status != RepairStatus.CollectionWaiting || !__instance.CollectionReady(job.Id)) return;
            Customer c = Customer.RepairVisitor(job.Id);
            __result = c != null && (bool)c.RepairAtDesk;
        }

        // ---------------------------------------------------------------- Loop
        private void Stop()
        {
            if (engine != null) engine.StopWork(null);
            task.Clear(); wait = 0f; handing = null; doing = ""; atDesk = false; handsOn = false; attending = null;
            PutDown();
            if (agent != null && agent.enabled && agent.isOnNavMesh) agent.ResetPath();
        }

        private void Begin(IEnumerator t, string what)
        {
            handsOn = false;
            task.Push(t); wait = 0f; taskEnd = Time.time + 180f; atDesk = false;
            if (doing != what) { doing = what; version++; }
        }

        private void Step()
        {
            if (task.Count == 0) return;
            if (Time.time > taskEnd) { L.LogInfo("Took too long: " + doing); Stop(); return; }
            if (wait > 0f) { wait -= Time.deltaTime; return; }
            for (int i = 0; i < 8 && task.Count > 0; i++)
            {
                bool more;
                object next = null;
                try { more = task.Peek().MoveNext(); if (more) next = task.Peek().Current; }
                catch (Exception e) { L.LogWarning("Task (" + doing + "): " + e); Stop(); return; }
                if (!more) { task.Pop(); if (task.Count == 0) { PutDown(); handing = null; pickNext = Time.time + 0.6f; doing = ""; version++; return; } continue; }
                if (next is IEnumerator child) { task.Push(child); continue; }
                if (next is float s) wait = s;
                return;
            }
        }

        private bool Later(int id) { return later.TryGetValue(id, out float t) && Time.time < t; }

        private void NotNow(int id, float seconds) { later[id] = Time.time + seconds; }

        private static int Key(Component c) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c); }

        private BenchAutopilot.Plugin engine;

        // run, busy, done, start, parts, no
        private static string Bench(PcAssembly a, bool start)
        {
            return I.engine == null ? "off" : I.engine.Bridge(a, start);
        }

        private bool Started(IEnumerator t, string what) { Begin(t, what); return true; }

        // Somebody waits at the service desk. begin: go there
        private bool AtTheDesk(ShopProgress s, CheckoutStation desk, CheckoutRegister till, bool player, bool begin)
        {
            if (desk != null && till != null && !player)
            {
                if (handOver.Value && till.Phase == CheckoutPhase.AwaitingPayment && !Later(-1)) { return !begin || Started(Cash(desk, till), T("kassiert", "takes the money")); }
                foreach (RepairJob j in jobsNow)
                {
                    if (Later(j.Id)) continue;
                    if (takeIn.Value && j.Status == RepairStatus.DropOffWaiting && !j.WalkIn)
                    {
                        Customer c = Customer.RepairVisitor(j.Id);
                        if (c != null && (bool)c.RepairAtDesk) { return !begin || Started(Receive(desk, c, j), T("nimmt einen PC an", "takes in a PC")); }
                    }
                    if (handOver.Value && canCarry && j.Status == RepairStatus.CollectionWaiting && s.CollectionReady(j.Id) && till.Phase == CheckoutPhase.Idle)
                    {
                        Customer c = Customer.RepairVisitor(j.Id);
                        PcMobility pc = Machine(j.Id);
                        if (c != null && (bool)c.RepairAtDesk && pc != null && (j.QuotedCents == 0 || till.CanBeginRepairPayment(c))) { return !begin || Started(Give(desk, till, j, pc), T("gibt einen PC heraus", "hands over a PC")); }
                    }
                }
            }
            if (desk != null && !player && SellerWaits(out TradeOffer sale)) { return !begin || Started(Haggle(desk, sale), T("spricht mit einem Verkäufer", "talks to a seller")); }
            return false;
        }

        private bool Called()
        {
            ShopProgress s = Shop;
            CheckoutStation desk = s.RepairDesk;
            CheckoutRegister till = desk != null ? desk.GetComponent<CheckoutRegister>() : null;
            s.CopyRepairs(jobsNow);
            return AtTheDesk(s, desk, till, till != null && till.HasPlayerAttendant(), false);
        }

        private bool Pick()
        {
            ShopProgress s = Shop;
            if (!Figure()) { Recover(); return false; }
            CheckoutStation desk = s.RepairDesk;
            CheckoutRegister till = desk != null ? desk.GetComponent<CheckoutRegister>() : null;
            s.CopyRepairs(jobsNow);
            bool player = till != null && till.HasPlayerAttendant();
            if (AtTheDesk(s, desk, till, player, true)) return true;
            if (Resume()) return true;
            if (benches.Value || ownPcs.Value)
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (!Mine(pc) || !pc.IsBenched || Later(Key(pc)) || Bench(pc.Assembly, false) != "start") continue;
                    BenchStation b = BenchStation.Find(pc.CurrentBenchId);
                    if (b != null) { Begin(AtBench(pc, b), T("fängt an der Werkbank an", "starts at the workbench")); return true; }
                }
            if (parcels.Value && canCarry)
            {
                WorkshopRack rack = Rack();
                if (rack != null)
                    foreach (StockBoxMobility m in SceneBoxes())
                    {
                        StockBox box = m.GetComponent<StockBox>();
                        if (box == null || m.IsCarried || m.IsFalling || m.IsRiding || m.IsOnStorageRack || m.IsPackedInRack || m.IsStaffCarried || Later(Key(m)) || !ForWorkshop(box, s)) continue;
                        Begin(Fetch(m, box, rack), T("holt ein Paket", "fetches a parcel"));
                        return true;
                    }
            }
            if ((benches.Value || ownPcs.Value) && canCarry)
            {
                BenchStation free = null;
                int count = 0, open = 0;
                foreach (BenchStation b in SceneSet<BenchStation>.Active)
                {
                    if (!b.Available) continue;
                    count++;
                    if (PcMobility.OnBench(b.benchId) != null) continue;
                    open++; if (free == null) free = b;
                }
                int keep = Math.Min(Number(keepFree.Value), Math.Max(0, count - 1));
                PcMobility next = null;
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (!Mine(pc) || pc.IsBenched || Later(Key(pc)) || Bench(pc.Assembly, false) != "start") continue;
                    next = pc; break;
                }
                if (next != null && free != null && open > keep) { Begin(ToBench(next, free), T("bringt einen PC zur Werkbank", "carries a PC to the workbench")); return true; }
                if (makeRoom.Value && (next != null || open <= keep))
                    foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                    {
                        if (!Mine(pc) || !pc.IsBenched || Later(Key(pc)) || Bench(pc.Assembly, false) != "done" || !Store(out ShelfUnit shelf, out int slot)) continue;
                        Begin(Away(pc, shelf, slot), T("stellt einen fertigen PC ins Regal", "puts a finished PC on the shelf"));
                        return true;
                    }
            }
            return false;
        }

        // ---------------------------------------------------------------- Looking around

        private static List<StockBoxMobility> SceneBoxes()
        {
            var l = new List<StockBoxMobility>();
            foreach (CarriedObject o in CarriedObject.All()) if (o is StockBoxMobility m && m != null && m.Object != null && m.Object.IsValid) l.Add(m);
            return l;
        }

        // A parcel with components anywhere, a single component only where deliveries arrive. What the player has put down in the shop stays there.
        private static DeliveryPoint[] points;

        private static bool ForWorkshop(StockBox box, ShopProgress s)
        {
            if (!box.IsDocumentReady || !box.HasStateAuthority) return false;
            if (box.IsComponentParcel) return box.ParcelUnitCount > 0 && box.CanDepositParcel(s, out _);
            if (!box.IsPackage || box.StockCondition != PartCondition.New || box.Contents == null || !box.Contents.IsInstallable || !box.Contents.IsWorkshopProduct || box.Count <= 0) return false;
            if (points == null || points.Length == 0 || points[0] == null) points = FindObjectsByType<DeliveryPoint>(FindObjectsInactive.Exclude);
            foreach (DeliveryPoint d in points)
                if (d != null && (d.transform.position - box.transform.position).sqrMagnitude < 49f) return s.CanDepositNewParts(box.ContentsPartId, box.Count, out _);
            return false;
        }

        private static WorkshopRack Rack()
        {
            foreach (WorkshopRack r in SceneSet<WorkshopRack>.Active)
                if (!r.TryGetComponent(out MovableFurniture f) || !f.IsCarried) return r;
            return null;
        }

        private static PcMobility Machine(int job)
        {
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                if (pc != null && pc.Assembly != null && pc.Assembly.IsDocumentReady && pc.Assembly.RepairJobId == job && Free1(pc)) return pc;
            return null;
        }

        private static bool Free1(PcMobility pc) { return pc.Object != null && pc.Object.IsValid && pc.HasStateAuthority && !pc.IsCarried && !pc.IsFalling && !pc.IsCustomerCarried && !pc.IsPackedOnDisplay && pc.SaleCustomerId == 0 && !pc.Assembly.HasAnyActiveClaim(); }

        // A PC the figure may work with, nobody is at it
        private bool Mine(PcMobility pc)
        {
            if (pc == null || pc.Assembly == null || !pc.Assembly.IsDocumentReady || !Free1(pc) || pc.IsAtShopDesk || pc.Assembly.IsTheShopPc || Current() == pc.Assembly) return false;
            int job = pc.Assembly.RepairJobId;
            if (job == 0) return ownPcs.Value && pc.Assembly.TradeInId != 0;
            if (!benches.Value || !Shop.TryRepair(job, out RepairJob j)) return false;
            return j.Status == RepairStatus.InWorkshop || j.Status == RepairStatus.CollectionScheduled;
        }

        private bool Store(out ShelfUnit shelf, out int slot)
        {
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || !u.Definition.pcStorage) continue;
                for (int i = 0; i < 32; i++)
                    if (u.Definition.TryGetSlot(i, out _) && PcMobility.OnDisplay(u.InstanceId, i) == null) { shelf = u; slot = i; return true; }
            }
            shelf = null; slot = 0;
            return false;
        }

        private static Transform Holder(PcMobility pc)
        {
            if (pc.IsBenched) { BenchStation b = BenchStation.Find(pc.CurrentBenchId); if (b != null) return b.transform; }
            if (pc.IsOnDisplay) { ShelfUnit u = ShelfUnit.Find(pc.DisplayShelfId); if (u != null) return u.transform; }
            CheckoutStation d = Shop.RepairDesk;
            return d != null && (d.transform.position - pc.transform.position).sqrMagnitude < 4f ? d.transform : pc.transform;
        }

        // ---------------------------------------------------------------- Service desk
        private IEnumerator ToDesk(CheckoutStation desk)
        {
            Vector3 mid = desk.transform.TransformPoint(desk.Definition.colliderCenter);
            Vector3 stand = desk.transform.TransformPoint(desk.Definition.cashierAnchor.localPosition);
            arrived = false;
            if (desk.Definition.cashierAnchor.IsPlaced && NavMesh.SamplePosition(stand, out NavMeshHit hit, 0.8f, -1)) yield return Walk(hit.position, mid);
            if (!arrived) yield return WalkTo(mid, desk.transform);
        }

        private IEnumerator Receive(CheckoutStation desk, Customer c, RepairJob j)
        {
            NotNow(j.Id, 8f);
            yield return ToDesk(desk);
            if (!arrived) { NotNow(j.Id, 40f); yield break; }
            yield return 1.2f;
            if (c == null || Customer.RepairVisitor(j.Id) != c || !Shop.MasterLeaveRepairAtDesk(c)) yield break;
            Did(T("PC angenommen von ", "Took in the PC of ") + RepairRules.CustomerName(j.AppearanceSeed));
        }

        private IEnumerator Give(CheckoutStation desk, CheckoutRegister till, RepairJob j, PcMobility pc)
        {
            NotNow(j.Id, 10f);
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Free1(pc)) { NotNow(j.Id, 30f); yield break; }
            pc.Assembly.MasterStopRepairWork();
            if (!PickUp(pc)) yield break;
            yield return ToDesk(desk);
            if (!arrived) { NotNow(j.Id, 30f); yield break; }
            PutDown();
            handing = pc.Assembly;
            try { Shop.RequestPlaceRepair(j.Id); } finally { handing = null; }
            yield return 0.5f;
            if (!Shop.TryRepair(j.Id, out RepairJob now) || now.Status == RepairStatus.CollectionWaiting) { L.LogInfo("Hand over refused, job " + j.Id); NotNow(j.Id, 30f); yield break; }
            yield return Pay(till);
            Did(T("PC herausgegeben an ", "Handed over the PC of ") + RepairRules.CustomerName(j.AppearanceSeed) + (j.QuotedCents > 0 ? ", " + Money(j.QuotedCents) : ""));
        }

        private IEnumerator Cash(CheckoutStation desk, CheckoutRegister till)
        {
            NotNow(-1, 10f);
            yield return ToDesk(desk);
            if (arrived) yield return Pay(till);
        }

        // The same steps the cashiers of the game use
        private IEnumerator Pay(CheckoutRegister till)
        {
            float end = Time.time + 60f;
            while (till != null && till.IsReady && till.Phase != CheckoutPhase.Idle && Time.time < end)
            {
                if (till.Cashier != Fusion.PlayerRef.None || till.HasPlayerAttendant()) yield break;
                if (!(bool)till.StaffServing) { Staff.Invoke(till, new object[] { (Fusion.NetworkBool)true }); yield return 0.8f; }
                if (!till.MasterStaffStep()) yield return 0.5f; else yield return 1.1f;
            }
        }

        // ---------------------------------------------------------------- Parcels
        private IEnumerator Fetch(StockBoxMobility m, StockBox box, WorkshopRack rack)
        {
            NotNow(Key(m), 45f);
            yield return WalkTo(m.transform.position, m.transform);
            if (!arrived || m == null || m.IsCarried || m.IsRiding) { L.LogInfo("Parcel not reached"); yield break; }
            if (!PickUp(m)) yield break;
            yield return WalkTo(rack.transform.position, rack.transform);
            if (!arrived || m == null || load != m) yield break;
            int units = 0;
            string why = "";
            bool ok;
            if (box.IsPackage)
            {
                units = box.Count;
                ok = ForWorkshopNow(box);
            }
            else ok = box.MasterDepositParcel(Shop, out units, out why);
            if (ok) Did(T("Paket eingelagert: ", "Parcel stored: ") + units + (units == 1 ? T(" Teil", " part") : T(" Teile", " parts")));
            else L.LogInfo("Parcel refused: " + why);
        }

        private static bool ForWorkshopNow(StockBox box)
        {
            if (!Shop.CanDepositNewParts(box.ContentsPartId, box.Count, out _) || !Shop.MasterDepositNewParts(box.ContentsPartId, box.Count)) return false;
            Shop.Runner.Despawn(box.Object);
            return true;
        }

        // ---------------------------------------------------------------- Benches
        private PcAssembly attending;

        private bool NotThere(PcAssembly a) { return attending != a && !a.LoadTestRunning; }

        private IEnumerator AtBench(PcMobility pc, BenchStation b)
        {
            NotNow(Key(pc), 60f);
            yield return WalkTo(b.PlacePosition, b.transform);
            if (!arrived || pc == null || !pc.IsBenched) yield break;
            yield return Work(pc, b);
        }

        // Stands at the PC while there is something to do. Leaves for customers and while the stress test runs, the PC waits for her.
        private IEnumerator Work(PcMobility pc, BenchStation b)
        {
            PcAssembly a = pc.Assembly;
            string title = Title(pc);
            if (!engine.Works(a))
            {
                string r = Bench(a, true);
                if (r != "run") { L.LogInfo("Bench: " + r + " for " + title); yield break; }
                Did(T("An der Werkbank: ", "At the workbench: ") + title);
            }
            else L.LogInfo("Back at the workbench: " + title);
            doing = title; version++;
            attending = a;
            face = b.PlacePosition; facing = true;
            handsOn = true;
            float test = 0f;
            while (engine.Works(a))
            {
                taskEnd = Time.time + 120f;
                test = a.LoadTestRunning ? test + 0.5f : 0f;
                if (test >= 1.5f) { L.LogInfo("Stress test runs, time for something else: " + title); break; }
                if (Called()) { L.LogInfo("Leaves for the desk: " + title); break; }
                yield return 0.5f;
            }
            handsOn = false; attending = null;
            if (engine.Works(a)) { NotNow(Key(pc), 0.5f); yield break; }
            string end = Bench(a, false);
            if (end == "done") { NotNow(Key(pc), 2f); Did(T("Fertig: ", "Finished: ") + title); }
            else if (end == "parts") Did(T("Wartet auf Teile: ", "Waits for parts: ") + title);
        }

        // A PC she has started and that waits for her
        private bool Resume()
        {
            if (engine == null) return false;
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (pc == null || pc.Assembly == null || !pc.IsBenched || !engine.Works(pc.Assembly) || pc.Assembly.LoadTestRunning || Later(Key(pc))) continue;
                BenchStation b = BenchStation.Find(pc.CurrentBenchId);
                if (b == null) continue;
                Begin(AtBench(pc, b), T("geht zur Werkbank", "goes to the workbench"));
                return true;
            }
            return false;
        }

        private bool AnyWork()
        {
            if (engine == null) return false;
            foreach (PcMobility pc in SceneSet<PcMobility>.Active) if (pc != null && pc.Assembly != null && engine.Works(pc.Assembly)) return true;
            return false;
        }

        private string Title(PcMobility pc)
        {
            int id = pc.Assembly.RepairJobId;
            return id != 0 && Shop.TryRepair(id, out RepairJob j) ? KindText(j) + T(" für ", " for ") + RepairRules.CustomerName(j.AppearanceSeed) : pc.Assembly.DisplayBuildName;
        }

        private IEnumerator ToBench(PcMobility pc, BenchStation b)
        {
            NotNow(Key(pc), 60f);
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Mine(pc) || pc.IsBenched || !PickUp(pc)) yield break;
            yield return WalkTo(b.PlacePosition, b.transform);
            if (!arrived || load != pc || !b.Available || PcMobility.OnBench(b.benchId) != null) yield break;
            pc.MasterPlaceOnBench(b.benchId);
            PutDown();
            yield return 1f;
            if (pc.IsBenched) yield return Work(pc, b);
        }

        private IEnumerator Away(PcMobility pc, ShelfUnit shelf, int slot)
        {
            NotNow(Key(pc), 60f);
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Mine(pc) || !pc.IsBenched || Bench(pc.Assembly, false) != "done") yield break;
            pc.Assembly.MasterStopRepairWork();
            if (!PickUp(pc)) yield break;
            yield return WalkTo(shelf.transform.position, shelf.transform);
            if (!arrived || load != pc || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            string t = Title(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, 0);
            PutDown();
            Did(T("Fertiger PC im Regal: ", "Finished PC on the shelf: ") + t);
        }

        // ---------------------------------------------------------------- Office
        private static ShopTerminal Desk()
        {
            ShopTerminal best = null;
            foreach (ShopTerminal t in ShopTerminal.All()) if (t != null && t.IsReady && (best == null || t.TerminalId < best.TerminalId)) best = t;
            return best;
        }

        private IEnumerator ToOffice()
        {
            ShopTerminal t = Desk();
            if (t == null) { atDesk = true; yield break; }
            Vector3 look = t.transform.position, stand = t.ViewAnchor != null ? t.ViewAnchor.position : look;
            stand.y = body.transform.position.y;
            Vector3 back = stand - new Vector3(look.x, stand.y, look.z);
            if (back.sqrMagnitude > 0.01f && back.magnitude < 0.75f) stand = new Vector3(look.x, stand.y, look.z) + back.normalized * 0.75f;
            arrived = false;
            if (NavMesh.SamplePosition(stand, out NavMeshHit hit, 0.7f, -1)) yield return Walk(hit.position, look);
            if (!arrived) yield return WalkTo(look, t.transform.root == t.transform ? t.transform : t.transform.parent);
            if (!arrived) L.LogInfo("The computer cannot be reached, the office work is done from here.");
            atDesk = true;
        }
    }
}
