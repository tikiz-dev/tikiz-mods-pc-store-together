using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Bench;
using PcStore.Economy;
using PcStore.Parts;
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
        private ConfigEntry<bool> takeIn, handOver, parcels, benches, ownPcs, makeRoom, tidy, trash;
        private ConfigEntry<string> keepFree, shelveDone;
        private static readonly MethodInfo Staff = AccessTools.PropertySetter(typeof(CheckoutRegister), "StaffServing");
        private static readonly MethodInfo TillVersion = AccessTools.PropertySetter(typeof(CheckoutRegister), "Version");
        // The till she is working. If she has to leave before the sale is done, it is given back, otherwise no player could finish it.
        private CheckoutRegister serving;
        private readonly Stack<IEnumerator> task = new Stack<IEnumerator>();
        private readonly Dictionary<int, float> later = new Dictionary<int, float>();
        private readonly List<RepairJob> jobsNow = new List<RepairJob>();
        private float wait, pickNext, taskEnd;
        private string doing = "";
        private PcAssembly handing;
        private bool atDesk, visit;
        private float officeNext, urgentNext, taskOver;

        private void InitWork(Harmony h)
        {
            takeIn = Config.Entry("Workshop", "TakeIn", true, "Kunden-PCs annehmen", "Take in customer PCs", group: "6|Werkstatt|Workshop", help: "Nimmt am Technikservice PCs von Kunden entgegen.|Takes customer PCs at the service desk.");
            handOver = Config.Entry("Workshop", "HandOver", true, "Fertige PCs herausgeben", "Hand over finished PCs", group: "6|Werkstatt|Workshop", help: "Gibt dem Kunden seinen fertigen PC und kassiert.|Gives customers their finished PC and takes the money.");
            parcels = Config.Entry("Workshop", "Parcels", true, "Bauteilpakete einlagern", "Store component parcels", group: "6|Werkstatt|Workshop", help: "Bringt gelieferte Bauteile ins Werkstattlager.|Carries delivered components to the workshop storage.");
            trash = Config.Entry("Workshop", "EmptyCartons", true, "Leere Kartons", "Empty cartons", group: "6|Werkstatt|Workshop", help: "Nach dem Einlagern.|After storing the parts.", needs: "Parcels", names: "True=Zum Müll bringen/Take to the bin;False=Verschwinden/Disappear");
            benches = Config.Entry("Workshop", "Benches", true, "Kunden-PCs reparieren", "Repair customer PCs", group: "6|Werkstatt|Workshop", help: "Arbeitet die Aufträge an der Werkbank ab.|Works through the jobs at the workbench.");
            ownPcs = Config.Entry("Workshop", "OwnPcs", true, "Angekaufte PCs bearbeiten", "Work on bought PCs", group: "7|Angekaufte PCs|Bought PCs", help: "Bereitet angekaufte PCs auf oder baut sie nach deiner Vorlage um, bis sie in den Verkauf können.|Refurbishes bought PCs or rebuilds them from your build plan until they can go on sale.");
            tidy = Config.Entry("Workshop", "TidyDesk", true, "Tresen frei räumen", "Clear the service desk", group: "6|Werkstatt|Workshop", help: "Stellt PCs vom Tresen und aus der Anlieferung ins PC-Regal, wenn sie nicht gleich auf eine Werkbank können.|Puts PCs from the desk and the arrivals on the PC storage shelf when they cannot go to a bench right away.");
            makeRoom = Config.Entry("Workshop", "MakeRoom", true, "Werkbank frei räumen", "Clear the workbench", group: "6|Werkstatt|Workshop", help: "Stellt fertige und wartende PCs ins PC-Regal, wenn die Werkbank gebraucht wird.|Puts finished and waiting PCs on the PC storage shelf when the bench is needed.");
            shelveDone = Choice("Workshop", "ShelveDone", "needed", "Fertige PCs ins Regal", "Finished PCs to the shelf", List("needed", "now"), group: "6|Werkstatt|Workshop", help: "Wann ein fertiger Kunden-PC von der Werkbank ins PC-Regal kommt. Hat ein Regal den Zweck dafür, kommt er immer sofort dorthin.|When a finished customer PC goes from the bench to the PC storage shelf. If a shelf is meant for finished PCs, it always goes there at once.", needs: "MakeRoom", names: "needed=Wenn die Werkbank gebraucht wird/When the bench is needed;now=Sofort/At once");
            orderPlan = Config.Entry("Workshop", "PlanParts", true, "Teile dafür bestellen", "Order the parts for it", group: "7|Angekaufte PCs|Bought PCs", help: "Bestellt, was den angekauften PCs noch fehlt.|Orders what the bought PCs still need.", needs: "OwnPcs");
            keepFree = Choice("Workshop", "KeepFree", "0", "Werkbänke nur für dich", "Workbenches only for you", List("0", "1", "2"), group: "6|Werkstatt|Workshop", help: "Diese Werkbänke bleiben für dich. Eine benutzt sie immer.|These benches stay yours. One is always used.", names: "0=Keine/None");
            try { h.Patch(AccessTools.Method(typeof(ShopProgress), "HandOverReady"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHandOverReady))); }
            catch (Exception e) { L.LogWarning("Handing over not possible: " + e.Message); }
            try
            {
                engine = gameObject.AddComponent<BenchAutopilot.Plugin>();
                engine.Told = (head, line, good) => { if (!good) L.LogInfo(head + ": " + line); };
                engine.Away = NotThere;
                engine.Init(h, L);
                Crew.Hands = () => load; Crew.Manager = () => hired; Crew.Hers = ownBuilt;
            }
            catch (Exception e) { engine = null; L.LogWarning("Work at the bench not possible: " + e); }
            try { h.Patch(AccessTools.Method(typeof(MachineSpawner), "MasterHandOver"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeSellerHandOver))); }
            catch (Exception e) { L.LogWarning("Sellers: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(MachineSpawner), "ValidateSpawn"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterValidateSpawn))); canStart = true; }
            catch (Exception e) { L.LogWarning("Starting a new PC not possible: " + e.Message); }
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
            FreeTill();
            task.Clear(); wait = 0f; handing = null; bizGoing = null; doing = ""; atDesk = visit = resting = false; handsOn = false; attending = null;
            LetGo();
            // An empty carton on the way to the bin does not come back to the door
            if (load is StockBoxMobility carton && carton.Object != null && carton.Object.IsValid && !carton.IsCarried && carton.TryGetComponent(out StockBox box) && box.IsDocumentReady && !box.IsComponentParcel && !box.IsPackage && !box.IsFlatPack && box.Count <= 0)
            {
                load = null;
                if (poser != null) poser.StaffPose = null;
                carton.Runner.Despawn(carton.Object);
            }
            PutDown();
            if (agent != null && agent.enabled && agent.isOnNavMesh) agent.ResetPath();
        }

        private void Begin(IEnumerator t, string what)
        {
            handsOn = false;
            steps = new string[0]; stepAt = 0;
            counter = toOffice = false; untouched = true;
            if (what.Length > 0) L.LogInfo("Does: " + what); else L.LogInfo("Walks to the office");
            task.Push(t); wait = 0f; taskEnd = Time.time + 180f; atDesk = resting = false;
            if (doing != what) { doing = what; version++; }
        }

        // With nothing to do she waits next to the service desk, ready for the next customer, and leaves the computer free
        private bool resting;

        private bool RestSpot(out Vector3 at, out Vector3 look)
        {
            at = look = Vector3.zero;
            CheckoutStation desk = Shop.RepairDesk;
            if (desk == null || desk.Definition == null || !desk.Definition.cashierAnchor.IsPlaced || body == null) return false;
            Vector3 mid = desk.transform.TransformPoint(desk.Definition.colliderCenter);
            Vector3 till = desk.transform.TransformPoint(desk.Definition.cashierAnchor.localPosition);
            Vector3 out1 = mid - till; out1.y = 0f;
            if (out1.sqrMagnitude < 0.01f) out1 = desk.transform.forward;
            out1.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, out1);
            // Beside the till, so the player can still stand at it, or a little behind it
            foreach (float back in new[] { 0f, 0.6f, 1.1f })
                foreach (float d in new[] { 1.3f, -1.3f, 1.8f, -1.8f, 0.9f, -0.9f })
                {
                    Vector3 p = till + side * d - out1 * back;
                    p.y = body.transform.position.y;
                    if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.5f, -1) || (hit.position - till).sqrMagnitude < 0.5f || !Route(hit.position, out _)) continue;
                    at = hit.position; look = hit.position + out1 * 3f;
                    return true;
                }
            return false;
        }

        private IEnumerator ToRest()
        {
            Steps(T("geht zum Tresen", "walks to the desk"), T("wartet auf Arbeit", "waits for work"));
            arrived = false;
            if (RestSpot(out Vector3 at, out Vector3 look)) yield return Walk(at, look);
            else L.LogInfo("No free spot beside the till, waits near the desk");
            // Anywhere at the desk is still better than at the computer
            CheckoutStation desk = Shop.RepairDesk;
            if (!arrived && desk != null && desk.Definition != null) yield return WalkTo(desk.transform.TransformPoint(desk.Definition.colliderCenter), desk.transform);
            if (!arrived) L.LogInfo("The desk cannot be reached, waits where she is");
            stepAt = 1;
            resting = true;
        }

        private void Step()
        {
            if (task.Count == 0) return;
            if (Time.time > taskEnd) { L.LogInfo("Took too long: " + doing); Stop(); return; }
            if (Interrupted()) return;
            if (wait > 0f) { wait -= Time.deltaTime; return; }
            for (int i = 0; i < 8 && task.Count > 0; i++)
            {
                bool more;
                object next = null;
                try { more = task.Peek().MoveNext(); if (more) next = task.Peek().Current; }
                catch (Exception e) { L.LogWarning("Task (" + doing + "): " + e); Stop(); return; }
                untouched = false;
                if (!more) { task.Pop(); if (task.Count == 0) { PutDown(); LetGo(); handing = null; bizGoing = null; taskOver = Time.time; pickNext = Time.time + 0.4f; doing = ""; version++; return; } continue; }
                if (next is IEnumerator child) { task.Push(child); continue; }
                if (next is float s) wait = s;
                return;
            }
        }

        // Customers at the desk and new jobs come before everything. A PC in the hands is still brought where it belongs, that is only a few steps.
        private bool counter, toOffice, untouched;
        private float askNext;
        private readonly HashSet<int> mine = new HashSet<int>(), empties = new HashSet<int>();

        private bool Interrupted()
        {
            // A trolley tour is finished first, the trolley must never stand in the way.
            // Whatever is in her hands is brought where it belongs first, a carton as much as a PC: that takes only a few steps,
            // and set down on the way it was left lying on the floor.
            if (pushing != null || untouched || counter || handsOn || attending != null || Time.time < askNext || load != null || stack.Count > 0) return false;
            askNext = Time.time + 0.5f;
            bool desk = Called();
            if (!desk && (toOffice || load != null || pushing != null || !Pressing())) return false;
            L.LogInfo("Interrupted for " + (desk ? "the desk: " : "the office: ") + doing);
            if (load is StockBoxMobility box) SetDown(box); else DropStack(true);
            if (pushing != null) later.Remove(Key(pushing));
            LetGo();
            // The box she was on her way to is free again, for the helpers and for her
            if (bizGoing != null) { later.Remove(Key(bizGoing)); bizGoing = null; }
            task.Clear(); wait = 0f; doing = ""; steps = new string[0]; stepAt = 0; handing = null; facing = false;
            if (agent != null && agent.enabled && agent.isOnNavMesh) agent.ResetPath();
            taskOver = Time.time; pickNext = 0f; version++;
            return true;
        }

        private bool Pressing() { return Time.time >= urgentNext && !(onlyOpen.Value && Career.Clock.Phase != ShopPhase.Open) && Urgent(out _); }

        // Right where she stands, she comes back for it
        private void SetDown(StockBoxMobility m)
        {
            DropStack(true);
            load = null;
            if (poser != null) poser.StaffPose = null;
            if (m == null || m.Object == null || !m.Object.IsValid || m.IsCarried) return;
            later.Remove(Key(m));
            StockBox box = m.GetComponent<StockBox>();
            // (a decoration or furniture kit has Count 0 too, but is no empty carton: never to the bin, 18.12.2026)
            if (box != null && box.IsDocumentReady && !box.IsPackage && !box.IsComponentParcel && !box.IsFlatPack && box.Count <= 0) empties.Add(Key(m)); else mine.Add(Key(m));
            Vector3 at = body.transform.position + body.transform.forward * 0.45f + Vector3.up * 0.05f;
            if (NavMesh.SamplePosition(at, out NavMeshHit hit, 0.4f, -1)) at = new Vector3(hit.position.x, hit.position.y + 0.05f, hit.position.z);
            try { Colliders.Invoke(m, new object[] { true }); m.MasterResumeOnFloor(at, Quaternion.Euler(0f, body.transform.eulerAngles.y, 0f)); } catch (Exception e) { L.LogWarning("Set down: " + e.Message); }
        }

        // An empty carton she had to put down
        private IEnumerator Empty(StockBoxMobility m)
        {
            NotNow(Key(m), 45f);
            Steps(T("geht zum Karton", "walks to the carton"), T("nimmt ihn", "takes it"), "", T("bringt ihn zum Müll", "takes it to the bin"));
            yield return WalkTo(m.transform.position, m.transform);
            if (!arrived || m == null || !PickUp(m)) yield break;
            yield return ToBin(m);
            empties.Remove(Key(m));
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

        // The steps of what she is doing, for the plan at the edge
        private string[] steps = { };
        private int stepAt;

        private void Steps(params string[] s) { steps = s; stepAt = 0; }

        private bool Started(IEnumerator t, string what) { Begin(t, what); return true; }

        // Somebody waits at the service desk. begin: go there
        private bool AtTheDesk(ShopProgress s, CheckoutStation desk, CheckoutRegister till, bool player, bool begin)
        {
            // With the player behind the desk she only comes if he does nothing
            if (desk != null && till != null)
            {
                if (handOver.Value && till.Phase != CheckoutPhase.Idle && till.Cashier == Fusion.PlayerRef.None && !Later(-1) && (!player || Waited(-1))) { return !begin || Started(Cash(desk, till), T("kassiert", "takes the money")); }
                foreach (RepairJob j in jobsNow)
                {
                    if (Later(j.Id)) continue;
                    if (takeIn.Value && j.Status == RepairStatus.DropOffWaiting && !j.WalkIn)
                    {
                        Customer c = Customer.RepairVisitor(j.Id);
                        if (c != null && (bool)c.RepairAtDesk && (!player || Waited(j.Id))) { return !begin || Started(Receive(desk, c, j), T("nimmt einen PC an", "takes in a PC")); }
                    }
                    if (handOver.Value && canCarry && j.Status == RepairStatus.CollectionWaiting && s.CollectionReady(j.Id) && till.Phase == CheckoutPhase.Idle)
                    {
                        Customer c = Customer.RepairVisitor(j.Id);
                        PcMobility pc = Machine(j.Id);
                        if (c != null && (bool)c.RepairAtDesk && pc != null && (!player || Waited(-50000 - j.Id)) && (j.QuotedCents == 0 || till.CanBeginRepairPayment(c))) { return !begin || Started(Give(desk, till, j, pc), T("gibt einen PC heraus", "hands over a PC")); }
                    }
                }
            }
            if (desk != null && PaidWaits(out TradeOffer paid) && (!player || Waited(-100 - paid.Id))) { return !begin || Started(TakePaid(desk, paid), T("nimmt einen gekauften PC an", "takes a bought PC")); }
            if (desk != null && SellerWaits(out TradeOffer sale) && (!player || Waited(-100 - sale.Id))) { return !begin || Started(Haggle(desk, sale), T("spricht mit einem Verkäufer", "talks to a seller")); }
            return false;
        }

        // Seconds somebody has been standing at the desk with the player behind it
        private readonly Dictionary<int, float> since8 = new Dictionary<int, float>();

        private bool Waited(int id)
        {
            if (!since8.TryGetValue(id, out float t)) { since8[id] = Time.time; return false; }
            return Time.time - t > 8f;
        }

        private bool figureReady { get { return agent != null && agent.enabled && agent.isOnNavMesh; } }

        private bool Served()
        {
            ShopProgress s = Shop;
            CheckoutStation desk = s.RepairDesk;
            CheckoutRegister till = desk != null ? desk.GetComponent<CheckoutRegister>() : null;
            s.CopyRepairs(jobsNow);
            return AtTheDesk(s, desk, till, till != null && till.HasPlayerAttendant(), true);
        }

        // Parts are only worth the way if one of them can be ordered and the money kept back for them has come in. Otherwise she would
        // leave the workbench for nothing every 20 seconds, just when the shop needs the PCs finished. Her usual round looks again anyway.
        // If something else is missing than the last time, she looks once: that may be cheap enough.
        private bool PartsToOrder()
        {
            if (Kept("jobs") > Shop.AvailableCashCents - Cents(buffer.Value) - Ahead("jobs") && NeedKey() == jobsShort) return false;
            foreach (int part in Missing().Keys)
            {
                PartDefinition p = Shop.Parts.GetOrNull(part);
                if (p != null && Shop.WorkshopPartUnlocked(p)) return true;
            }
            return false;
        }

        // Work at the computer that customers wait for
        private bool Urgent(out string why)
        {
            ShopProgress s = Shop;
            why = "";
            if (orderParts.Value && !Throttled("jobs") && Delivery != null && Delivery.IsReady && Delivery.OrdersInFlight < Delivery.MaxOrdersInFlight && PartsToOrder()) { why = T("Teile bestellen", "order parts"); return true; }
            if (!takeJobs.Value) return false;
            int hand = 0;
            foreach (RepairJob j in jobsNow) if (j.InHand) hand++;
            if (hand >= JobLimit) return false;
            foreach (RepairJob j in jobsNow)
                if (j.Status == RepairStatus.Offered && !j.WalkIn && Wants(j) && s.ValidateRepairAction(j.Id, 0, s.Runner.LocalPlayer, out _)) { why = T("Auftrag annehmen", "accept a job"); return true; }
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
            CheckWay();
            CheckoutStation desk = s.RepairDesk;
            CheckoutRegister till = desk != null ? desk.GetComponent<CheckoutRegister>() : null;
            s.CopyRepairs(jobsNow);
            ReadNeeded(s);
            bool player = till != null && till.HasPlayerAttendant();
            // A sale she once began and that nobody may finish: with handing over switched off she will not come back for it
            if (till != null && serving == null && !handOver.Value && till.IsReady && till.Phase != CheckoutPhase.Idle && (bool)till.StaffServing) { serving = till; FreeTill(); }
            if (TrolleyAway(out BoxTrolley away, out WorkshopRack awayRack)) { Begin(Haul(away, awayRack), T("bringt den Wagen zurück", "brings the trolley back")); return true; }
            if (AtTheDesk(s, desk, till, player, true)) return true;
            // The computer: at once for new jobs and missing parts, otherwise every one and a half minutes
            if (Time.time >= urgentNext && Urgent(out string why))
            {
                if (atDesk) { visit = true; return false; }
                Begin(ToOffice(), T("geht ins Büro: ", "goes to the office: ") + why);
                return true;
            }
            // A part the workshop lacks lies in the shop's own stock: she takes it out and carries it to the workshop storage.
            // As pressing as an order: a customer may be waiting for it.
            if (PullFromStock(s)) return true;
            // The last day of a business order: its boxes go before the workbench
            if (Accepted(out BusinessOrderRow lastDay) && lastDay.DueDay <= Career.Clock.Day && ToCollections()) return true;
            if (Resume()) return true;
            // A delivered part a job waits for, a case for a custom build too: fetched before new bench work, so the job taken on first is not held up by younger ones
            if (parcels.Value && canCarry && WaitedParcel(out StockBoxMobility waited, out WorkshopRack waitedRack)) { Begin(Fetch(waited, waited.GetComponent<StockBox>(), waitedRack), T("holt ein Paket, auf das ein Auftrag wartet", "fetches a parcel a job waits for")); return true; }
            if (!atDesk && Time.time >= officeNext && figureReady && !(onlyOpen.Value && Career.Clock.Phase != ShopPhase.Open)) { Begin(ToOffice(), T("geht ins Büro", "goes to the office")); return true; }
            // With Tikiz Mail-in Repairs finished PCs leave by post: she carries them to the collection pallet outside.
            // Before any new bench work: it frees the bench and brings the money in.
            // The boxes of a business order take turns with them: in a busy workshop there is always another finished PC, and the boxes would lie there for hours.
            if (postLast && ToCollections()) { postLast = false; return true; }
            if (canCarry && PostOut()) { postLast = true; return true; }
            // Boxes for a business order: two days at most, and the van pays as soon as all of them stand outside
            if (ToCollections()) return true;
            // With workers of Tikiz Workshop Crew on duty the bench is theirs: she starts nothing there and only finishes what she has begun (Resume)
            bool crew = Crew.On;
            // Jobs in the order they were accepted: the one taken on first is finished first, whatever kind it is
            if (!crew && (benches.Value || ownPcs.Value))
            {
                PcMobility first = null; BenchStation firstAt = null; long firstRank = long.MaxValue;
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (!Mine(pc) || !pc.IsBenched || pc.Assembly.RepairJobId == 0 || Later(Key(pc)) || Bench(pc.Assembly, false) != "start") continue;
                    BenchStation b = BenchStation.Find(pc.CurrentBenchId);
                    long r = Turn(pc.Assembly.RepairJobId);
                    if (b != null && (first == null || r < firstRank)) { first = pc; firstAt = b; firstRank = r; }
                }
                if (first != null) { Begin(AtBench(first, firstAt), T("fängt an der Werkbank an", "starts at the workbench")); return true; }
            }
            BenchStation free = null;
            PcMobility own = null;
            int count = 0, open = 0, keep = 0;
            if ((benches.Value || ownPcs.Value || buildOwn.Value || Crew.On) && canCarry)
            {
                foreach (BenchStation b in SceneSet<BenchStation>.Active)
                {
                    if (!b.Available) continue;
                    count++;
                    if (PcMobility.OnBench(b.benchId) != null || Crew.Benches.ContainsKey(b.benchId)) continue;
                    open++; if (free == null) free = b;
                }
                keep = Math.Min(Number(keepFree.Value), Math.Max(0, count - 1));
                // Customers come first: repairs and custom builds in the order they were accepted
                PcMobility next = null;
                long nextRank = long.MaxValue;
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (crew || !Mine(pc) || pc.IsBenched || Later(Key(pc)) || Bench(pc.Assembly, false) != "start") continue;
                    if (pc.Assembly.RepairJobId != 0)
                    {
                        long r = Turn(pc.Assembly.RepairJobId);
                        if (next == null || r < nextRank) { next = pc; nextRank = r; }
                        continue;
                    }
                    if (own == null) own = pc;
                }
                RepairJob order = default(RepairJob); int caseId = 0;
                bool fresh = !crew && NewPc(s, out order, out caseId);
                bool buildFirst = fresh && (next == null || Turn(order) < nextRank);
                // Nearly full outside: others go in first. A repair alone makes one place, and the post fills it again at once
                PcMobility toBench = !buildFirst && free != null && open > keep ? next : null; bool building = buildFirst && free != null && open > keep;
                if (tidy.Value && Crowded() && FetchIn(crew, false, toBench, null, building)) { L.LogInfo("The arrivals are nearly full, one PC goes in first"); return true; }
                if (tidy.Value && LongOutside(crew, toBench, next != null || fresh, building)) { L.LogInfo("A PC has waited outside for a while, it goes in first"); return true; }
                if (!buildFirst && next != null && free != null && open > keep) { Begin(ToBench(next, free), T("bringt einen PC zur Werkbank", "carries a PC to the workbench")); return true; }
                if (buildFirst && free != null && open > keep) { Begin(StartPc(order, caseId, free), T("holt ein Gehäuse für einen neuen PC", "fetches a case for a new PC")); return true; }
                bool customer = next != null || fresh;
                if (Offer(true)) return true;
                // Finished ones: at once if a shelf is meant for them, otherwise when the bench is needed
                if (makeRoom.Value)
                    foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                    {
                        bool needed = customer || own != null || open <= keep || shelveDone.Value == "now";
                        if (!Mine(pc) || !pc.IsBenched || Later(Key(pc)) || PostJob(pc) || Bench(pc.Assembly, false) != "done" || !Store(pc, "done", !needed, out ShelfUnit shelf, out int slot)) continue;
                        Begin(Away(pc, shelf, slot, "done"), T("stellt einen fertigen PC ins Regal", "puts a finished PC on the shelf"));
                        return true;
                    }
                // The workers take PCs only from the PC storage shelf or a bench. What stands anywhere else she brings there.
                if (crew)
                    foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                    {
                        if (!Mine(pc) || pc.IsBenched || pc.IsInPcStorage || Later(Key(pc)) || Bench(pc.Assembly, false) != "start") continue;
                        if (!(tidy.Value && StoreNew(pc, "start", out _, out _)) && (CrewLeaves(pc.Assembly) || FreeBench() == null)) continue;
                        Begin(ToCrew(pc), T("bringt der Werkstatt einen PC", "brings a PC to the workshop crew"));
                        return true;
                    }
                // What only waits for parts must not block the bench, and a bought PC nobody works on makes room for a customer. Bought ones go first.
                if (makeRoom.Value && (customer || own != null) && open <= keep)
                    for (int round = 0; round < 2; round++)
                        foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                        {
                            if (!Mine(pc) || !pc.IsBenched || (pc.Assembly.RepairJobId != 0) != (round == 1) || Later(Key(pc))) continue;
                            string state = Bench(pc.Assembly, false);
                            if (state != "parts" && !(state == "start" && round == 0 && customer) && !(state == "no" && round == 0 && engine != null && engine.TooWeak(pc.Assembly))) continue;
                            if (!Store(pc, "parts", out ShelfUnit shelf, out int slot)) continue;
                            Begin(Away(pc, shelf, slot, state), T("stellt einen wartenden PC ins Regal", "puts a waiting PC on the shelf"));
                            return true;
                        }
            }
            // What customers have left at the desk, then the parcels, those with parts customers wait for first and then the nearest
            if (tidy.Value && canCarry && desk != null)
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (!Left(pc, desk) || Later(Key(pc)) || !StoreNew(pc, Bench(pc.Assembly, false), out ShelfUnit shelf, out int slot)) continue;
                    Begin(ToShelf(pc, desk, shelf, slot), T("stellt einen PC vom Tresen ins Regal", "puts a PC from the desk on the shelf"));
                    return true;
                }
            // What came by post and cannot go on a bench now: its place out there is needed for the next one, and for the cartons
            if (tidy.Value && canCarry && FetchIn(crew, free != null && open > keep)) return true;
            if (Offer(false)) return true;
            if (parcels.Value && canCarry)
            {
                WorkshopRack rack = Rack();
                ReadNeeded(s);
                StockBoxMobility best = null, trashed = null;
                float bestAt = float.MaxValue;
                if (rack != null)
                    foreach (StockBoxMobility m in SceneBoxes())
                    {
                        StockBox box = m.GetComponent<StockBox>();
                        if (box == null || m.IsCarried || m.IsFalling || m.IsRiding || m.IsOnStorageRack || m.IsPackedInRack || m.IsStaffCarried || Later(Key(m))) continue;
                        if (empties.Contains(Key(m))) { trashed = m; continue; }
                        if (!ForWorkshop(box, s) || Helped(m, box)) continue;
                        float at = (m.transform.position - body.transform.position).magnitude - (Waits(box) ? 1000f : 0f);
                        if (at < bestAt) { bestAt = at; best = m; }
                    }
                // Small parts a customer waits for are quicker by hand, everything else with the trolley if there are cartons
                if (rack != null && (best == null || !Small(best.GetComponent<StockBox>()) || !Waits(best.GetComponent<StockBox>())) && Tour(s, out BoxTrolley trolley)) { Begin(Haul(trolley, rack), T("fährt mit dem Wagen", "drives the trolley")); return true; }
                if (best != null) { Begin(Fetch(best, best.GetComponent<StockBox>(), rack), T("holt ein Paket", "fetches a parcel")); return true; }
                if (trashed != null) { Begin(Empty(trashed), T("räumt einen leeren Karton weg", "clears away an empty carton")); return true; }
            }
            // Bought PCs last, then the ones she builds herself
            if (!crew && (ownPcs.Value || buildOwn.Value))
            {
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (!Mine(pc) || !pc.IsBenched || pc.Assembly.RepairJobId != 0 || Later(Key(pc)) || Bench(pc.Assembly, false) != "start") continue;
                    BenchStation b = BenchStation.Find(pc.CurrentBenchId);
                    if (b != null) { Begin(AtBench(pc, b), T("fängt an der Werkbank an", "starts at the workbench")); return true; }
                }
                if (own != null && free != null && open > keep) { Begin(ToBench(own, free), T("bringt einen PC zur Werkbank", "carries a PC to the workbench")); return true; }
            }
            if (!crew && OwnDue(s, free, open, keep, out int ownCase)) { Begin(StartOwn(ownCase, free), T("holt ein Gehäuse für einen neuen PC", "fetches a case for a new PC")); return true; }
            return false;
        }

        // A PC somebody has left at the service desk. What the player has put down elsewhere stays there.
        private static bool Left(PcMobility pc, CheckoutStation desk)
        {
            if (pc == null || pc.Assembly == null || !pc.Assembly.IsDocumentReady || !Free1(pc) || pc.IsBenched || pc.IsOnDisplay || pc.IsAtShopDesk || pc.Assembly.IsTheShopPc || Current() == pc.Assembly) return false;
            if ((pc.transform.position - desk.transform.position).sqrMagnitude > 16f) return false;
            int job = pc.Assembly.RepairJobId;
            if (job == 0) return pc.Assembly.TradeInId != 0;
            return Shop.TryRepair(job, out RepairJob j) && (j.Status == RepairStatus.InWorkshop || j.Status == RepairStatus.CollectionScheduled);
        }

        private IEnumerator ToShelf(PcMobility pc, CheckoutStation desk, ShelfUnit shelf, int slot)
        {
            NotNow(Key(pc), 60f);
            Steps(T("geht zum Tresen", "walks to the desk"), T("trägt den PC ins Regal", "carries the PC to the shelf"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Left(pc, desk) || !PickUp(pc)) yield break;
            stepAt = 1;
            yield return WalkTo(shelf.transform.position, shelf.transform);
            if (!arrived || !Holds(pc) || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            string t = Title(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, 0);
            PutDown();
            NotNow(Key(pc), 2f);
            Did(T("Vom Tresen ins Regal: ", "From the desk to the shelf: ") + t);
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

        // Parts a job or a rebuild waits for. Those are fetched from wherever they lie.
        private readonly HashSet<int> needed = new HashSet<int>(), wanted = new HashSet<int>();
        private float neededNext;

        private void ReadNeeded(ShopProgress s)
        {
            if (Time.time < neededNext) return;
            neededNext = Time.time + 5f;
            needed.Clear(); wanted.Clear();
            foreach (RepairJob j in jobsNow)
            {
                if (!j.InHand || j.Status != RepairStatus.InWorkshop || (j.IsPerformanceContract && !ForList(s, j))) continue;
                foreach (KeyValuePair<int, int> q in s.RequiredJobParts(j))
                    if (s.NeededWorkshopPart(j, q.Key) > s.AvailablePartCount(q.Key, PartCondition.New, j.Id)) { needed.Add(q.Key); wanted.Add(q.Key); }
            }
            // All jobs together: with one in the storage and three jobs that need it, two more are still missing
            foreach (KeyValuePair<int, int> q in JobNeeds()) if (q.Value > s.AvailablePartCount(q.Key, PartCondition.New)) { needed.Add(q.Key); wanted.Add(q.Key); }
            foreach (KeyValuePair<int, int[]> q in Shared.Needs) foreach (int id in q.Value) wanted.Add(id);
            if (engine != null)
            {
                if (ownPcs.Value || Crew.Refurbishes)
                    foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                        if (Mine(pc) && pc.Assembly.RepairJobId == 0 && Bench(pc.Assembly, false) == "parts") engine.Short(pc.Assembly, needed);
                OwnShort(needed);
            }
            // told to the stock helpers (Tikiz Smart Helpers): single items of these are spare parts, not stock for the shelves
            HashSet<int> wants = Shared.Wants;
            wants.Clear();
            foreach (int id in needed) wants.Add(id);
            foreach (int id in wanted) wants.Add(id);
            Shared.WantsAt = Time.unscaledTime;
        }

        // The nearest delivered parcel or part that a job waits for
        private bool WaitedParcel(out StockBoxMobility best, out WorkshopRack rack)
        {
            best = null;
            rack = Rack();
            if (rack == null || wanted.Count == 0) return false;
            ShopProgress s = Shop;
            float near = float.MaxValue;
            foreach (StockBoxMobility m in SceneBoxes())
            {
                StockBox box = m.GetComponent<StockBox>();
                if (box == null || m.IsCarried || m.IsFalling || m.IsRiding || m.IsOnStorageRack || m.IsPackedInRack || m.IsStaffCarried || Later(Key(m)) || empties.Contains(Key(m))) continue;
                if (!ForWorkshop(box, s) || !Waits(box)) continue;
                float d = (m.transform.position - body.transform.position).sqrMagnitude;
                if (d < near) { near = d; best = m; }
            }
            return best != null;
        }

        // A customer waits for something in it
        private bool Waits(StockBox box)
        {
            if (!box.IsComponentParcel) return wanted.Contains(box.ContentsPartId);
            foreach (int id in wanted) if (box.ParcelUnits(id) > 0) return true;
            return false;
        }

        private bool ForWorkshop(StockBox box, ShopProgress s)
        {
            if (!box.IsDocumentReady || !box.HasStateAuthority || (box.TryGetComponent(out StockBoxMobility onPallet) && Stock.ForCollection(onPallet))) return false;
            if (box.IsComponentParcel) return box.ParcelUnitCount > 0 && box.CanDepositParcel(s, out _);
            if (!box.IsPackage || box.StockCondition != PartCondition.New || box.Contents == null || !box.Contents.IsInstallable || !box.Contents.IsWorkshopProduct || box.Count <= 0) return false;
            if (needed.Contains(box.ContentsPartId) || wanted.Contains(box.ContentsPartId) || (box.TryGetComponent(out StockBoxMobility own) && mine.Contains(Key(own)))) return s.CanDepositNewParts(box.ContentsPartId, box.Count, out _);
            if (points == null || points.Length == 0 || points[0] == null) points = FindObjectsByType<DeliveryPoint>(FindObjectsInactive.Exclude);
            foreach (DeliveryPoint d in points)
                if (d != null && (d.transform.position - box.transform.position).sqrMagnitude < 49f) return s.CanDepositNewParts(box.ContentsPartId, box.Count, out _);
            return false;
        }

        // Furniture in a doorway can cut the workshop storage off (the second shop PC desk is wide). Without this check she picked up
        // a parcel, found no way and put it down again, over and over, and nobody knew why.
        private bool cutOff, cutOffTold;
        private float wayNext;
        private int wayFails;

        private void CheckWay()
        {
            if (Time.time < wayNext || agent == null || !agent.enabled || !agent.isOnNavMesh || pushing != null) return;
            wayNext = Time.time + (cutOff ? 5f : 10f);
            WorkshopRack r = AnyRack();
            bool free = r == null || Spot(r.transform.position, r.transform, out _);
            wayFails = free ? 0 : wayFails + 1;   // twice in a row: a trolley or a customer passing by does not count
            if (free) { if (cutOff) L.LogInfo("Workshop storage can be reached again"); cutOff = cutOffTold = false; return; }
            if (wayFails == 1) wayNext = Time.time + 3f;
            if (wayFails < 2) return;
            cutOff = true;
            if (cutOffTold) return;
            cutOffTold = true;
            L.LogInfo("Workshop storage cut off, something stands in the way");
            try { if (StoreCareerHud.Instance != null && HudAnnounce != null) HudAnnounce.Invoke(StoreCareerHud.Instance, new object[] { T("Filialleitung", "Branch manager"), WayText, new Color(0.95f, 0.7f, 0.4f) }); }
            catch (Exception e) { L.LogWarning("Notice: " + e.Message); }
        }

        private static string WayText { get { return T("Kein Weg zum Werkstattlager. Rück das Möbelstück weg, das den Durchgang versperrt.", "No way to the workshop storage. Move the furniture that blocks the passage."); } }

        private static WorkshopRack Rack() { return I != null && I.cutOff ? null : AnyRack(); }

        private static WorkshopRack AnyRack()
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

        private static bool Free1(PcMobility pc) { return pc.Object != null && pc.Object.IsValid && pc.HasStateAuthority && !pc.IsCarried && !pc.IsFalling && !pc.IsCustomerCarried && !pc.IsPackedOnDisplay && pc.SaleCustomerId == 0 && !pc.Assembly.HasAnyActiveClaim() && !Crew.Owned(pc.Assembly); }

        // A PC the figure may work with, nobody is at it
        private bool Mine(PcMobility pc)
        {
            if (pc == null || pc.Assembly == null || !pc.Assembly.IsDocumentReady || !Free1(pc) || pc.IsAtShopDesk || pc.Assembly.IsTheShopPc || Current() == pc.Assembly) return false;
            // A PC on a rack the player marked "only for you" (Rack Signs) stays his, jobs too (report RKHH2 on 15.12.2026:
            // she took accepted jobs from that rack and started working on them; only selling looked at the sign)
            if (pc.IsOnDisplay)
            {
                ShelfUnit on = ShelfUnit.Find(pc.DisplayShelfId);
                if (on != null && RackUse.Has(RackUse.Of(on.InstanceId), RackUse.Mine)) return false;
            }
            int job = pc.Assembly.RepairJobId;
            if (job == 0) return pc.Assembly.TradeInId != 0 ? ownPcs.Value || CrewTakes(pc.Assembly) : buildOwn.Value && Hers(pc.Assembly);
            // What the crew has finished goes out also after their shift or with customer jobs switched off meanwhile
            if (!(benches.Value || CrewTakes(pc.Assembly) || (Crew.Did.Contains(pc.Assembly.MachineId) && Bench(pc.Assembly, false) == "done")) || !Shop.TryRepair(job, out RepairJob j)) return false;
            if (j.IsPerformanceContract && custom.Value != "build" && j.Status == RepairStatus.InWorkshop && (engine == null || !engine.Works(pc.Assembly))) return false;
            return j.Status == RepairStatus.InWorkshop || j.Status == RepairStatus.CollectionScheduled;
        }

        // A free place on a shelf that is meant for this PC, otherwise on one without a purpose
        private static bool Store(PcMobility pc, string state, out ShelfUnit shelf, out int slot) { return Store(pc, state, false, out shelf, out slot); }

        private static bool Store(PcMobility pc, string state, bool own, out ShelfUnit shelf, out int slot)
        {
            bool job = pc.Assembly.RepairJobId != 0;
            // PCs built new (from a build plan, no trade-in) have their own shelves, apart from bought ones
            int kind = job ? (state == "done" ? RackUse.DoneJobs : RackUse.NewJobs) : pc.Assembly.TradeInId == 0 ? RackUse.Built : state == "done" ? RackUse.Rebuilt : RackUse.Bought;
            int[] order = own ? new[] { kind } : state == "parts" ? new[] { RackUse.Parts, kind, RackUse.Any } : new[] { kind, RackUse.Any };
            foreach (int want in order)
                foreach (ShelfUnit u in ShelfUnit.All())
                {
                    if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || !u.Definition.pcStorage) continue;
                    if (!RackUse.Fits(RackUse.Of(u.InstanceId), want)) continue;
                    for (int i = 0; i < 32; i++)
                        if (u.Definition.TryGetSlot(i, out _) && PcMobility.OnDisplay(u.InstanceId, i) == null) { shelf = u; slot = i; return true; }
                }
            shelf = null; slot = 0;
            return false;
        }

        // A place for a PC that comes in. The last one on the shelves without a purpose stays free while PCs stand on the benches:
        // otherwise a finished one cannot leave its bench, and with all benches taken nobody gets on.
        private bool StoreNew(PcMobility pc, string state, out ShelfUnit shelf, out int slot, bool keepOne = false)
        {
            if (!Store(pc, state, out shelf, out slot)) return false;
            if (RackUse.Of(shelf.InstanceId) != RackUse.Any || pc.IsBenched) return true;
            bool taken = keepOne;
            if (!taken && (makeRoom.Value || Crew.On))
                foreach (BenchStation b in SceneSet<BenchStation>.Active)
                {
                    // Only PCs somebody would put on the shelf: not one the player keeps on a bench for himself
                    PcMobility on = b != null && b.Available ? PcMobility.OnBench(b.benchId) : null;
                    if (on != null && on.Assembly != null && (Crew.Owned(on.Assembly) || Shared.Busy.Contains(on.Assembly) || Shelved(on))) taken = true;
                }
            if (!taken) return true;
            int free = 0, all = 0;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || !u.Definition.pcStorage || RackUse.Of(u.InstanceId) != RackUse.Any) continue;
                for (int i = 0; i < 32; i++) if (u.Definition.TryGetSlot(i, out _)) { all++; if (PcMobility.OnDisplay(u.InstanceId, i) == null) free++; }
            }
            if (free > 1 || all < 2) return true;
            shelf = null; slot = 0;
            return false;
        }

        // This PC on a bench goes to the shelf sooner or later, by her or by the crew
        private bool Shelved(PcMobility on)
        {
            PcAssembly a = on.Assembly;
            bool leaves = CrewLeaves(a);
            if (a.RepairJobId == 0 && leaves) return makeRoom.Value && Free1(on) && (a.TradeInId != 0 || Hers(a));
            if (!Mine(on)) return false;
            string state = Bench(a, false);
            if (leaves) return state == "done";
            return state != "no" || (a.RepairJobId == 0 && engine != null && engine.TooWeak(a));
        }

        private static Transform Holder(PcMobility pc)
        {
            if (pc.IsBenched) { BenchStation b = BenchStation.Find(pc.CurrentBenchId); if (b != null) return b.transform; }
            if (pc.IsOnDisplay) { ShelfUnit u = ShelfUnit.Find(pc.DisplayShelfId); if (u != null) return u.transform; }
            CheckoutStation d = Shop.RepairDesk;
            return d != null && (d.transform.position - pc.transform.position).sqrMagnitude < 4f ? d.transform : pc.transform;
        }

        // ---------------------------------------------------------------- Service desk
        private bool deskTold;

        private IEnumerator ToDesk(CheckoutStation desk)
        {
            Vector3 mid = desk.transform.TransformPoint(desk.Definition.colliderCenter);
            Vector3 stand = desk.transform.TransformPoint(desk.Definition.cashierAnchor.localPosition);
            if (!deskTold) { deskTold = true; L.LogInfo("Service desk: place behind the till " + stand.ToString("F2") + ", middle " + mid.ToString("F2")); }
            arrived = false;
            if (desk.Definition.cashierAnchor.IsPlaced && NavMesh.SamplePosition(stand, out NavMeshHit hit, 0.8f, -1)) yield return Walk(hit.position, mid);
            if (!arrived) yield return WalkTo(mid, desk.transform);
        }

        private IEnumerator Receive(CheckoutStation desk, Customer c, RepairJob j)
        {
            counter = true;
            NotNow(j.Id, 8f);
            Steps(T("geht zum Tresen", "walks to the desk"), T("nimmt den PC entgegen", "takes the PC"));
            yield return ToDesk(desk);
            if (!arrived) { NotNow(j.Id, 40f); yield break; }
            stepAt = 1;
            yield return 1.2f;
            if (c == null || Customer.RepairVisitor(j.Id) != c) yield break;
            Vector3 at = c.transform.position, right = c.transform.right;
            Quaternion turn = c.transform.rotation;
            if (!Shop.MasterLeaveRepairAtDesk(c)) yield break;
            PcMobility pc = Machine(j.Id);
            bool took = pc != null && Take(pc, at, right, turn);
            Did(T("PC angenommen von ", "Took in the PC of ") + RepairRules.CustomerName(j.AppearanceSeed));
            counter = false;
            if (took) yield return Bring(pc);
        }

        // Straight from the customer into the hands. For the game it lies next to the customer until it arrives, on a spot of its own.
        private bool Take(PcMobility pc, Vector3 at, Vector3 right, Quaternion turn)
        {
            if (!canCarry || !Free1(pc)) return false;
            Vector3 spot = at + right * 0.55f;
            for (int k = 0; k < 6; k++)
            {
                Vector3 p = at + right * (0.55f + 0.5f * k);
                bool taken = false;
                foreach (PcMobility o in SceneSet<PcMobility>.Active)
                {
                    if (o == null || o == pc || o.IsBenched || o.IsOnDisplay) continue;
                    Vector3 d = o.transform.position - p; d.y = 0f;
                    if (d.sqrMagnitude < 0.2f) { taken = true; break; }
                }
                if (!taken) { spot = p; break; }
            }
            if (pc.TryGetComponent(out PcAssemblyView view) && view.TryGetMachineLocalBounds(out Bounds b)) spot -= turn * new Vector3(b.center.x, b.min.y, b.center.z);
            pc.MasterRepairRest(spot, turn, 0);
            return PickUp(pc);
        }

        private BenchStation FreeBench()
        {
            BenchStation free = null;
            int count = 0, open = 0;
            foreach (BenchStation b in SceneSet<BenchStation>.Active)
            {
                if (!b.Available) continue;
                count++;
                if (PcMobility.OnBench(b.benchId) != null || Crew.Benches.ContainsKey(b.benchId)) continue;
                open++; if (free == null) free = b;
            }
            return open > Math.Min(Number(keepFree.Value), Math.Max(0, count - 1)) ? free : null;
        }

        private IEnumerator ToCrew(PcMobility pc)
        {
            NotNow(Key(pc), 60f);
            Steps(T("geht zum PC", "walks to the PC"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Mine(pc) || pc.IsBenched || pc.IsInPcStorage || !PickUp(pc)) yield break;
            yield return Bring(pc);
        }

        // To a free bench if there is something to do on it, otherwise to the shelf
        private IEnumerator Bring(PcMobility pc)
        {
            NotNow(Key(pc), 5f);
            BenchStation b = CrewLeaves(pc.Assembly) ? null : FreeBench();
            string state = Bench(pc.Assembly, false);
            // The workshop crew takes it from the shelf. Without room there it goes straight to a free bench, where they find it as well.
            bool crew = Crew.On;
            if (b != null && state == "start" && Mine(pc) && (!crew || !tidy.Value || !StoreNew(pc, state, out _, out _)))
            {
                Steps(T("nimmt den PC entgegen", "takes the PC"), T("trägt ihn zur Werkbank", "carries it to the bench"), T("arbeitet am PC", "works on the PC"));
                stepAt = 1;
                taskEnd = Time.time + 180f;
                yield return ToFront(b);
                if (!arrived || !Holds(pc) || !b.Available || PcMobility.OnBench(b.benchId) != null || Crew.Benches.ContainsKey(b.benchId)) yield break;
                pc.MasterPlaceOnBench(b.benchId);
                PutDown();
                if (crew) { Did(T("Auf die Werkbank gestellt: ", "Put on the workbench: ") + Title(pc)); yield break; }
                yield return 1f;
                if (pc.IsBenched) yield return Work(pc, b);
                yield break;
            }
            if (!tidy.Value || !StoreNew(pc, state, out ShelfUnit shelf, out int slot)) { PutDown(); L.LogInfo("No room for " + Title(pc) + ", it stays at the desk"); yield break; }
            Steps(T("nimmt den PC entgegen", "takes the PC"), T("trägt ihn ins Regal", "carries it to the shelf"));
            stepAt = 1;
            taskEnd = Time.time + 180f;
            yield return WalkTo(shelf.transform.position, shelf.transform);
            if (!arrived || !Holds(pc) || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            string t = Title(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, 0);
            PutDown();
            Did(T("Direkt ins Regal: ", "Straight to the shelf: ") + t);
        }

        private IEnumerator Give(CheckoutStation desk, CheckoutRegister till, RepairJob j, PcMobility pc)
        {
            counter = true;
            NotNow(j.Id, 10f);
            Steps(T("geht zum PC", "walks to the PC"), T("trägt ihn zum Tresen", "carries it to the desk"), T("kassiert", "takes the money"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Free1(pc)) { NotNow(j.Id, 30f); yield break; }
            pc.Assembly.MasterStopRepairWork();
            if (!PickUp(pc)) yield break;
            stepAt = 1;
            yield return ToDesk(desk);
            if (!arrived) { NotNow(j.Id, 30f); yield break; }
            PutDown();
            handing = pc.Assembly;
            try { Shop.RequestPlaceRepair(j.Id); } finally { handing = null; }
            yield return 0.5f;
            if (!Shop.TryRepair(j.Id, out RepairJob now) || now.Status == RepairStatus.CollectionWaiting) { L.LogInfo("Hand over refused, job " + j.Id); NotNow(j.Id, 30f); yield break; }
            stepAt = 2;
            yield return Pay(till);
            since8.Remove(-1); since8.Remove(-50000 - j.Id);
            if (till != null && till.IsReady && till.Phase != CheckoutPhase.Idle) { L.LogInfo("Handed over, but the payment is still open, job " + j.Id); yield break; }
            Did(T("PC herausgegeben an ", "Handed over the PC of ") + RepairRules.CustomerName(j.AppearanceSeed) + (j.QuotedCents > 0 ? ", " + Money(j.QuotedCents) : ""));
        }

        private IEnumerator Cash(CheckoutStation desk, CheckoutRegister till)
        {
            counter = true;
            NotNow(-1, 10f);
            yield return ToDesk(desk);
            if (arrived) yield return Pay(till);
        }

        // The same steps the cashiers of the game use
        private IEnumerator Pay(CheckoutRegister till)
        {
            float end = Time.time + 60f;
            // The time limit of the walk before it must not cut the sale short
            taskEnd = Math.Max(taskEnd, end + 10f);
            if (till != null && till.IsReady && till.Phase != CheckoutPhase.Idle) L.LogInfo("Takes the money (" + till.Phase + ")" + (till.HasPlayerAttendant() ? ", a player stands at the till" : ""));
            while (till != null && till.IsReady && till.Phase != CheckoutPhase.Idle && Time.time < end)
            {
                // A player who only stands there does not matter, one who works the till does
                if (till.Cashier != Fusion.PlayerRef.None) break;
                if (!(bool)till.StaffServing) { Staff.Invoke(till, new object[] { (Fusion.NetworkBool)true }); serving = till; yield return 0.8f; }
                serving = till;
                if (!till.MasterStaffStep()) yield return 0.5f; else yield return 1.1f;
            }
            // Not finished: the till goes back to the player, and she does not take it again right away
            if (FreeTill()) NotNow(-1, 45f);
        }

        // Ends her part of a sale that is not done, so a player can work the till. A finished sale has reset the till by itself.
        private bool FreeTill()
        {
            CheckoutRegister till = serving;
            serving = null;
            try
            {
                if (till == null || !till.IsReady || !till.HasStateAuthority || till.Phase == CheckoutPhase.Idle || !(bool)till.StaffServing) return false;
                Staff.Invoke(till, new object[] { (Fusion.NetworkBool)false });
                if (TillVersion != null) TillVersion.Invoke(till, new object[] { till.Version + 1 });
                L.LogInfo("Left the till before the sale was done (" + till.Phase + "), it is free for the player");
                return true;
            }
            catch (Exception e) { L.LogWarning("Till: " + e.Message); return false; }
        }

        // ---------------------------------------------------------------- Parcels
        private IEnumerator Fetch(StockBoxMobility m, StockBox box, WorkshopRack rack)
        {
            NotNow(Key(m), 45f);
            Claim(box);
            if (!box.IsPackage && trash.Value) Steps(T("geht zum Paket", "walks to the parcel"), T("trägt es ins Werkstattlager", "carries it to the workshop storage"), T("räumt ein", "stores it"), T("bringt den Karton zum Müll", "takes the carton to the bin"));
            else Steps(T("geht zum Paket", "walks to the parcel"), T("trägt es ins Werkstattlager", "carries it to the workshop storage"), T("räumt ein", "stores it"));
            yield return WalkTo(m.transform.position, m.transform);
            if (!arrived || m == null || m.IsCarried || m.IsRiding || m.IsStaffCarried) { L.LogInfo("Parcel not reached"); yield break; }
            if (!PickUp(m)) yield break;
            // Like a player: eight single parts and one carton or case. Only single parts: ten of them in the crate.
            int most = Mathf.Min(MostParts, Small(box) ? 9 : 8);
                foreach (StockBoxMobility o in SceneBoxes())
                {
                    if (stack.Count >= most) break;
                    StockBox more = o.GetComponent<StockBox>();
                    if (o == m || more == null || !Small(more) || o.IsCarried || o.IsFalling || o.IsRiding || o.IsOnStorageRack || o.IsPackedInRack || o.IsStaffCarried || Later(Key(o)) || !ForWorkshop(more, Shop) || Helped(o, more)) continue;
                    if ((o.transform.position - m.transform.position).sqrMagnitude > 16f) continue;
                    NotNow(Key(o), 45f);
                    Claim(more);
                    stack.Add(o);
                    try { Colliders.Invoke(o, new object[] { false }); } catch (Exception) { }
                    Hide(o, true);
                }
            if (stack.Count > 0 && Small(box)) { crating = true; Hide(m, true); }
            if (stack.Count > 0) L.LogInfo("Takes " + (stack.Count + 1) + " parts at once");
            stepAt = 1;
            yield return WalkTo(rack.transform.position, rack.transform);
            if (!arrived || m == null || load != m) yield break;
            stepAt = 2;
            int units = 0;
            string why = "";
            bool ok, parcel = !box.IsPackage;
            if (!parcel)
            {
                units = box.Count;
                ok = ForWorkshopNow(box);
            }
            else
            {
                // Like by hand: open, empty, and the carton is still in the hands
                handsOn = false;
                yield return 0.7f;
                if (m == null || load != m) yield break;
                ok = box.MasterDepositParcel(Shop, out units, out why);
                if (ok && trash.Value) box.MasterKeepAsCarton();
            }
            // The first part is gone by now, the others follow
            foreach (StockBoxMobility o in stack.ToArray())
            {
                yield return 0.25f;
                StockBox more = o != null ? o.GetComponent<StockBox>() : null;
                if (more == null || o.IsCarried || !more.IsDocumentReady) continue;
                int n = more.Count;
                if (ForWorkshopNow(more)) { units += n; stack.Remove(o); ok = true; }
            }
            if (stack.Count == 0) crating = false;
            if (ok) Did(T("Paket eingelagert: ", "Parcel stored: ") + units + (units == 1 ? T(" Teil", " part") : T(" Teile", " parts")));
            else L.LogInfo("Parcel refused: " + why);
            // Only a parcel leaves a carton. A single part is gone with its package.
            if (ok && parcel && trash.Value && m != null && load == m) yield return ToBin(m);
        }

        // Fits into the hands together with others
        private static bool Small(StockBox box) { return box.IsDocumentReady && box.IsPackage && box.Contents != null && !(box.Contents is CaseDefinition); }

        private IEnumerator ToBin(StockBoxMobility m)
        {
            stepAt = 3; version++;
            yield return 1f;
            Bin best = null;
            float near = float.MaxValue;
            foreach (Bin b in SceneSet<Bin>.Active)
            {
                if (b == null) continue;
                float d = (b.transform.position - body.transform.position).sqrMagnitude;
                if (d < near && Spot(b.transform.position, b.transform, out _)) { near = d; best = b; }
            }
            if (best != null)
            {
                taskEnd = Time.time + 180f;
                yield return WalkTo(best.transform.position, best.transform);
                if (arrived) { yield return 0.4f; best.PlayConsumed(); L.LogInfo("Empty carton put into the bin"); }
                else L.LogInfo("Bin not reached, the empty carton disappears");
            }
            else L.LogInfo("No way to a bin, the empty carton disappears");
            if (m == null || m.Object == null || !m.Object.IsValid || m.IsCarried) yield break;
            StockBox box = m.GetComponent<StockBox>();
            if (box == null || box.IsComponentParcel || box.Count > 0) yield break;
            L.LogInfo("Carton gone");
            if (load == m) load = null;
            if (poser != null) poser.StaffPose = null;
            Shop.Runner.Despawn(m.Object);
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
            Steps(T("geht zur Werkbank", "walks to the bench"), T("arbeitet am PC", "works on the PC"));
            yield return ToFront(b);
            if (!arrived || pc == null || !pc.IsBenched) yield break;
            yield return Work(pc, b);
        }

        // Where she stands at a bench: straight in front of the PC, or in front of the monitor while she works on the screen.
        // The side the monitor faces is the front of the bench.
        private bool Stand(BenchStation b, bool screen, out Vector3 at, out Vector3 look)
        {
            at = look = b.PlacePosition;
            CustomerPcMonitor m = CustomerPcMonitor.ForBench(b.benchId);
            ShopTerminal t = m != null ? m.GetComponent<ShopTerminal>() : null;
            if (t == null || t.ViewAnchor == null || body == null) return false;
            Vector3 front = t.ViewAnchor.position - m.transform.position;
            front.y = 0f;
            if (front.sqrMagnitude < 0.01f) return false;
            front.Normalize();
            // Straight along the bench, not along a monitor that is turned a little
            Quaternion q = Quaternion.Euler(0f, b.PlaceYaw, 0f);
            Vector3 dir = Vector3.zero;
            float best = 0.5f;
            foreach (Vector3 axis in new[] { q * Vector3.forward, q * Vector3.back, q * Vector3.right, q * Vector3.left })
            {
                float d = Vector3.Dot(axis, front);
                if (d > best) { best = d; dir = axis; }
            }
            if (dir == Vector3.zero) return false;
            if (screen) look = m.transform.position;
            float floor = body.transform.position.y;
            foreach (float r in new[] { 0.7f, 0.85f, 1f, 1.15f, 1.3f, 1.5f, 1.7f })
            {
                var p = new Vector3(look.x + dir.x * r, floor, look.z + dir.z * r);
                if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.25f, -1) || !Route(hit.position, out _)) continue;
                at = hit.position;
                return true;
            }
            return false;
        }

        private readonly HashSet<int> noFront = new HashSet<int>();

        private IEnumerator ToFront(BenchStation b)
        {
            arrived = false;
            if (Stand(b, false, out Vector3 at, out Vector3 look)) yield return Walk(at, look);
            else if (noFront.Add(b.benchId)) L.LogInfo("No spot straight in front of bench " + b.benchId);
            if (!arrived) yield return WalkTo(b.PlacePosition, b.transform);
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
                Did(T("An der Werkbank: ", "At the workbench: ") + title, 0);
            }
            else L.LogInfo("Back at the workbench: " + title);
            doing = title; version++;
            stepAt = Math.Max(0, steps.Length - 1);
            attending = a;
            face = b.PlacePosition; facing = true;
            handsOn = true;
            float test = 0f;
            bool screen = false;
            while (engine.Works(a))
            {
                taskEnd = Time.time + 120f;
                test = a.LoadTestRunning ? test + 0.5f : 0f;
                if (test >= 1.5f) { L.LogInfo("Stress test runs, time for something else: " + title); break; }
                if (Called()) { L.LogInfo("Leaves for the desk: " + title); break; }
                if (Pressing()) { L.LogInfo("Leaves for the office: " + title); break; }
                // In front of the monitor while the PC is on, in front of the PC otherwise
                bool on = engine.AtScreen(a) && !a.LoadTestRunning;
                if (on != screen)
                {
                    screen = on;
                    if (Stand(b, screen, out Vector3 at, out Vector3 look)) { yield return Walk(at, look); facing = true; }
                }
                yield return 0.5f;
            }
            handsOn = false; attending = null;
            if (engine.Works(a)) { NotNow(Key(pc), 0.5f); yield break; }
            string end = Bench(a, false);
            if (end == "done") { NotNow(Key(pc), 0.3f); Did(T("Fertig: ", "Finished: ") + title, 12); }
            else if (end == "parts") Did(T("Wartet auf Teile: ", "Waits for parts: ") + title, 0);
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
            Steps(T("geht zum PC", "walks to the PC"), T("trägt ihn zur Werkbank", "carries it to the bench"), T("arbeitet am PC", "works on the PC"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Mine(pc) || pc.IsBenched || !PickUp(pc)) yield break;
            stepAt = 1;
            yield return ToFront(b);
            if (!arrived || !Holds(pc) || !b.Available || PcMobility.OnBench(b.benchId) != null || Crew.Benches.ContainsKey(b.benchId)) yield break;
            pc.MasterPlaceOnBench(b.benchId);
            PutDown();
            yield return 1f;
            if (pc.IsBenched) yield return Work(pc, b);
        }

        // ---------------------------------------------------------------- A new PC for a customer: from a list or a custom one
        private static readonly MethodInfo Spawn = AccessTools.Method(typeof(MachineSpawner), "SpawnMachine");
        private bool canStart, spawning;

        // The game asks for a player at the bench. Here it is the figure, everything else has been checked before.
        private static void AfterValidateSpawn(ref bool __result, ref string reason)
        {
            if (__result || I == null || !I.spawning) return;
            __result = true; reason = null;
        }

        // The oldest order that has no PC yet, only with every part at hand
        private bool NewPc(ShopProgress s, out RepairJob order, out int caseId)
        {
            order = default(RepairJob); caseId = 0;
            if (!canStart || Spawn == null || !benches.Value || engine == null) return false;
            foreach (RepairJob j in jobsNow)
            {
                if (j.Kind != RepairKind.ExactPartsCommission || j.Status != RepairStatus.InWorkshop || Later(j.Id) || s.RepairMachine(j.Id) != null) continue;
                if (j.IsPerformanceContract && (custom.Value != "build" || !s.JobCompletableNow(j, out _))) continue;
                PcBuildDefinition b = s.Parts.GetBuildOrNull(j.BuildId);
                if (b == null || b.pcCase == null || !s.CanConsumePart(b.pcCase.partId, PartCondition.New, j.Id)) continue;
                bool all = true;
                foreach (KeyValuePair<int, int> q in s.RequiredJobParts(j)) if (s.AvailablePartCount(q.Key, PartCondition.New, j.Id) - engine.Taken(q.Key) < q.Value) { all = false; break; }
                if (!all || (caseId != 0 && Turn(j) > Turn(order))) continue;
                order = j; caseId = b.pcCase.partId;
            }
            return caseId != 0;
        }

        // When a job was accepted. Walk-in jobs count from when the PC was handed over, the id breaks ties.
        private static long Turn(RepairJob j)
        {
            long at = j.AcceptedAt != 0 ? j.AcceptedAt : j.ReceivedAt != 0 ? j.ReceivedAt : j.OfferedAt;
            return at * 1000000000L + j.Id;
        }

        private long Turn(int jobId)
        {
            foreach (RepairJob j in jobsNow) if (j.Id == jobId) return Turn(j);
            return long.MaxValue;
        }

        private IEnumerator StartPc(RepairJob order, int caseId, BenchStation b)
        {
            NotNow(order.Id, 60f);
            WorkshopRack rack = Rack();
            Steps(T("holt das Gehäuse", "fetches the case"), T("trägt es zur Werkbank", "carries it to the bench"), T("baut den PC", "builds the PC"));
            if (rack != null) { yield return WalkTo(rack.transform.position, rack.transform); if (arrived) yield return 1.2f; }
            stepAt = 1;
            yield return ToFront(b);
            if (!arrived || !b.Available || PcMobility.OnBench(b.benchId) != null || Crew.Benches.ContainsKey(b.benchId)) yield break;
            yield return 0.8f;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            Fusion.PlayerRef me = Shop.Runner.LocalPlayer;
            if (book == null || !book.ValidateSpawn(caseId, me, out string why, order.Id) && why != "Put down your box or PC first. The large slot holds one item.") { L.LogInfo("New PC refused, job " + order.Id); yield break; }
            spawning = true;
            try { Spawn.Invoke(book, new object[] { caseId, me, order.Id, b.benchId, false }); } finally { spawning = false; }
            yield return 1f;
            PcMobility pc = PcMobility.OnBench(b.benchId);
            if (pc == null || pc.Assembly == null || pc.Assembly.RepairJobId != order.Id) { L.LogInfo("No new PC on the bench, job " + order.Id); yield break; }
            Did(T("Neuer PC begonnen: ", "New PC started: ") + Title(pc));
            yield return Work(pc, b);
        }

        // ---------------------------------------------------------------- Finished PCs by post (Tikiz Mail-in Repairs)
        private float postLook; private Transform postPallet;

        // The collection pallet of Tikiz Mail-in Repairs, if that mod runs with "finished PCs leave by post"
        private Transform PostPallet()
        {
            if (Time.unscaledTime < postLook) return postPallet;
            postLook = Time.unscaledTime + 3f; postPallet = null;
            try
            {
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("tikiz.mailinrepairs", out BepInEx.PluginInfo info) || info.Instance == null || !info.Instance.enabled) return null;
                if (!info.Instance.Config.TryGetEntry("Post", "Out", out BepInEx.Configuration.ConfigEntry<bool> on) || !on.Value) return null;
                GameObject o = GameObject.Find("Tikiz collection pallet");
                postPallet = o != null ? o.transform : null;
            }
            catch (Exception) { postPallet = null; }
            return postPallet;
        }

        // A normal repair with a customer's PC: those travel by post (the same rule as in Tikiz Mail-in Repairs)
        private bool PostJob(PcMobility pc)
        {
            Transform pallet = PostPallet();
            if (pc == null || pc.Assembly == null || pc.Assembly.RepairJobId == 0 || pallet == null) return false;
            // custom builds leave by post too, if the Mail-in Repairs that runs is new enough to take them (it marks the pallet)
            return Shop.TryRepair(pc.Assembly.RepairJobId, out RepairJob j) && !j.WalkIn && j.Beginner == 0 && (j.Kind != RepairKind.ExactPartsCommission || pallet.Find("takes custom builds") != null)
                && (j.Status == RepairStatus.InWorkshop || j.Status == RepairStatus.CollectionScheduled);
        }

        private bool postLast;

        private bool PostOut()
        {
            Transform pallet = PostPallet();
            if (pallet == null || !PostRoom(pallet)) return false;
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (!Mine(pc) || Later(Key(pc)) || !PostJob(pc) || Bench(pc.Assembly, false) != "done") continue;
                bool loose = !pc.IsBenched && !pc.IsOnDisplay;
                if (loose && OnPallet(pallet, pc)) continue;                                       // on the pallet already, waits for the van
                // Lying loose somewhere else: dropped on the way, the game ended while she carried it, or put down by hand.
                // Nobody else would ever take it out: the van only collects from the pallet and no customer comes for it.
                if (loose) L.LogInfo("Finished PC lying loose, job " + pc.Assembly.RepairJobId + ": taken to the collection pallet");
                Begin(ToPost(pc, pallet), T("bringt einen fertigen PC zur Abholpalette", "takes a finished PC to the collection pallet"));
                return true;
            }
            return false;
        }

        // A free place on it. With the game's collections pallet a carton can stand on one, that place is switched off then.
        private static bool PostRoom(Transform pallet)
        {
            bool marked = false;
            foreach (Transform s in pallet)
            {
                if (s.name != "slot") continue;
                marked = true;
                if (!s.gameObject.activeSelf) continue;
                bool taken = false;
                foreach (PcMobility o in SceneSet<PcMobility>.Active)
                {
                    if (o == null || o.IsCarried) continue;
                    Vector3 d = Middle(o) - s.position;
                    if (d.x * d.x + d.z * d.z < 0.04f) { taken = true; break; }
                }
                if (!taken) return true;
            }
            return !marked;
        }

        private IEnumerator ToPost(PcMobility pc, Transform pallet)
        {
            NotNow(Key(pc), 60f);
            Steps(T("holt den fertigen PC", "fetches the finished PC"), T("trägt ihn zur Abholpalette", "carries it to the collection pallet"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || pallet == null || !Mine(pc) || Bench(pc.Assembly, false) != "done") yield break;
            if (pc.IsBenched) pc.Assembly.MasterStopRepairWork();
            if (!PickUp(pc)) yield break;
            stepAt = 1;
            yield return WalkTo(pallet.position, pallet);
            if (!arrived || pallet == null || !Holds(pc)) yield break;   // the pallet goes when sending by post is switched off
            string t = Title(pc);
            // the first free of the places Tikiz Mail-in Repairs has marked on the pallet
            Vector3 spot = pallet.position + Vector3.up * 0.3f;
            Quaternion turn = pallet.rotation;
            bool marked = false;
            foreach (Transform s in pallet)
            {
                if (s.name != "slot") continue;
                marked = true;
                if (!s.gameObject.activeSelf) continue;
                bool taken = false;
                foreach (PcMobility o in SceneSet<PcMobility>.Active)
                {
                    if (o == null || o == pc || o.IsCarried) continue;
                    Vector3 d = Middle(o) - s.position;
                    if (d.x * d.x + d.z * d.z < 0.04f) { taken = true; break; }
                }
                if (!taken) { Stand(pc, s, out spot, out turn); break; }
            }
            if (!marked)
            {
                // an older Tikiz Mail-in Repairs: beside what already stands there, three in a row
                int n = 0;
                foreach (PcMobility o in SceneSet<PcMobility>.Active) if (o != null && o != pc && !o.IsCarried && (o.transform.position - pallet.position).sqrMagnitude < 1.2f) n++;
                spot = pallet.position + Vector3.up * 0.18f + pallet.right * (-0.35f + 0.35f * (n % 3)) + pallet.forward * (-0.2f + 0.4f * ((n / 3) % 2));
            }
            pc.MasterRepairRest(spot, turn, 0);
            PutDown();
            Did(T("Fertiger PC auf der Abholpalette: ", "Finished PC on the collection pallet: ") + t);
            // Outside anyway: one of the PCs that arrived by post goes in with her. With a free bench it is fetched for the bench anyway.
            bool free = false;
            foreach (BenchStation b in SceneSet<BenchStation>.Active) if (b.Available && PcMobility.OnBench(b.benchId) == null) free = true;
            PcMobility inn = free && !Crew.On ? null : Arrived(pallet);
            if (inn != null && StoreNew(inn, Bench(inn.Assembly, false), out ShelfUnit shelf, out int slot) && Spot(shelf.transform.position, shelf.transform, out _)) yield return TakeIn(inn, shelf, slot);
        }

        // Where a PC stands: the middle of its case. The point a PC is moved by lies somewhere else, not the same for every case.
        private static Vector3 Middle(PcMobility m)
        {
            PcAssemblyView view = m.GetComponent<PcAssemblyView>();
            if (view != null && view.TryGetMachineLocalBounds(out Bounds b)) return m.transform.TransformPoint(new Vector3(b.center.x, 0f, b.center.z));
            return m.transform.TransformPoint(new Vector3(0.23f, 0f, 0.1f));   // the usual case: moved by a bottom corner, long along its own x
        }

        // The pose that puts the middle of a PC's case on a place, standing on it, its long side along the place's z
        private static void Stand(PcMobility pc, Transform slot, out Vector3 pos, out Quaternion rot)
        {
            // a case is long along its own x; if the game cannot tell its size, that is taken for granted
            rot = slot.rotation * Quaternion.Euler(0f, -90f, 0f);   // the front of the case looks the way the place does
            pos = slot.position - rot * new Vector3(0.23f, 0f, 0.1f);
            PcAssemblyView view = pc.GetComponent<PcAssemblyView>();
            if (view == null || !view.TryGetMachineLocalBounds(out Bounds b)) return;
            if (b.size.x < b.size.z) rot = slot.rotation;
            pos = slot.position - rot * new Vector3(b.center.x, b.min.y, b.center.z);
        }

        // A PC that came by post and still stands outside, near the collection pallet but not on it
        // Whether a PC stands on the collection pallet: within the places marked on it
        private static bool OnPallet(Transform pallet, PcMobility o)
        {
            float reachX = 0.6f, reachZ = 0.75f;
            foreach (Transform s in pallet)
                if (s.name == "slot") { reachX = Mathf.Max(reachX, Mathf.Abs(s.localPosition.x) + 0.3f); reachZ = Mathf.Max(reachZ, Mathf.Abs(s.localPosition.z) + 0.4f); }
            Vector3 local = pallet.InverseTransformPoint(Middle(o));
            return Mathf.Abs(local.x) < reachX && Mathf.Abs(local.z) < reachZ;
        }

        private static float arrivalsLook; private static readonly List<Transform> arrivals = new List<Transform>(); private static DeliveryPoint arrivalsBay;

        // A PC that came by post and still stands where Tikiz Mail-in Repairs has put it: on the delivery pallet, or on its own pallet for arrivals
        private static bool OnArrivals(PcMobility pc)
        {
            if (Time.unscaledTime >= arrivalsLook)
            {
                arrivalsLook = Time.unscaledTime + 3f; arrivals.Clear();
                GameObject all = GameObject.Find("Tikiz post pallets");
                if (all != null) foreach (Transform t in all.transform) if (t.name.StartsWith("Tikiz arrival", StringComparison.Ordinal)) arrivals.Add(t);
                arrivalsBay = all != null && arrivals.Count == 0 ? SceneLookup.First<DeliveryPoint>() : null;   // no room for a pallet of their own: they stand on the delivery pallet
            }
            if (arrivals.Count == 0 && arrivalsBay == null || pc == null || handled.Contains(pc) || pc.Assembly == null || !pc.Assembly.IsDocumentReady || !Free1(pc) || pc.IsBenched || pc.IsOnDisplay || pc.IsAtShopDesk || pc.Assembly.IsTheShopPc || Current() == pc.Assembly) return false;
            int job = pc.Assembly.RepairJobId;
            if (job == 0 ? pc.Assembly.TradeInId == 0 : !Shop.TryRepair(job, out RepairJob j) || j.Status != RepairStatus.InWorkshop) return false;
            foreach (Transform t in arrivals) if (t != null && Mathf.Abs(pc.transform.position.y - t.position.y) < 1f && OnPallet(t, pc)) return true;
            return arrivalsBay != null && arrivalsBay.OnPallet(pc.transform.position);
        }

        // It goes to the shelf, unless it goes straight on to a bench. What is not hers to work on never takes the last place without a purpose.
        private bool FromArrivals(PcMobility pc, bool crew, bool bench, out ShelfUnit shelf, out int slot, bool keepOne = false)
        {
            shelf = null; slot = 0;
            if (!OnArrivals(pc)) return false;
            string state = Bench(pc.Assembly, false); bool mine = Mine(pc);
            return state != "done" && !(state == "start" && !crew && bench && mine) && StoreNew(pc, state, out shelf, out slot, keepOne || !mine);
        }

        // PCs the player has carried, or that have stood on a bench or a shelf already: put down on the pallet they stay there, somebody wants them so
        private static readonly HashSet<PcMobility> handled = new HashSet<PcMobility>(); private static float handledLook;
        private static void Handled()
        {
            if (Time.unscaledTime < handledLook) return;
            handledLook = Time.unscaledTime + 0.5f;
            handled.RemoveWhere(x => x == null);
            foreach (PcMobility pc in SceneSet<PcMobility>.Active) if (pc != null && (pc.IsCarried || pc.IsBenched || pc.IsOnDisplay)) handled.Add(pc);
        }

        private PcMobility Arrived(Transform pallet)
        {
            foreach (PcMobility o in SceneSet<PcMobility>.Active)
            {
                if (!Mine(o) || o.IsBenched || o.IsOnDisplay || Later(Key(o))) continue;
                Vector3 d = o.transform.position - pallet.position; d.y = 0f;
                if (d.sqrMagnitude > 25f) continue;
                if (OnPallet(pallet, o)) continue;        // waits there for the van
                int job = o.Assembly.RepairJobId;
                if (job != 0 && (!Shop.TryRepair(job, out RepairJob j) || j.Status != RepairStatus.InWorkshop || Bench(o.Assembly, false) == "done")) continue;
                return o;
            }
            return null;
        }

        // One PC from the arrivals to the shelf
        private bool FetchIn(bool crew, bool bench, PcMobility not = null, PcMobility only = null, bool building = false)
        {
            bool blocked = false;
            bool keepOne = building || (not != null && !not.IsOnDisplay);   // the bench is taken in a moment: one place stays free for what stands on it then
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (pc == not || (only != null && pc != only) || Later(Key(pc)) || !FromArrivals(pc, crew, bench, out ShelfUnit shelf, out int slot, keepOne)) continue;
                if (noWay.TryGetValue(shelf.InstanceId, out float until) && Time.time < until) { blocked = true; continue; }   // another PC may belong on a shelf she can reach
                if (!Spot(shelf.transform.position, shelf.transform, out _)) { noWay[shelf.InstanceId] = Time.time + 30f; blocked = true; L.LogInfo("No way to the PC storage shelf"); continue; }
                shelfWait = 0f;
                Begin(TakeIn(pc, shelf, slot), T("holt einen PC von der Anlieferung", "fetches a PC from the arrivals"));
                return true;
            }
            if (blocked) shelfWait = Time.time + 5f;
            return false;
        }

        // Repairs come first, but in a busy workshop there is always another one. After three minutes outside a PC that cannot go
        // to a bench has its turn, the one that has waited longest. Then repairs again, for a minute and a half at least.
        private readonly Dictionary<PcMobility, float> outside = new Dictionary<PcMobility, float>(); private float outsideNext;
        private bool LongOutside(bool crew, PcMobility not, bool customer, bool building)
        {
            foreach (PcMobility x in new List<PcMobility>(outside.Keys)) if (x == null || !OnArrivals(x)) outside.Remove(x);
            foreach (PcMobility pc in SceneSet<PcMobility>.Active) if (pc != null && !outside.ContainsKey(pc) && OnArrivals(pc)) outside[pc] = Time.time;
            if (Time.time < outsideNext) return false;
            var late = new List<PcMobility>();
            foreach (KeyValuePair<PcMobility, float> x in outside) if (Time.time - x.Value >= 180f) late.Add(x.Key);
            late.Sort((a, b) => outside[a].CompareTo(outside[b]));
            foreach (PcMobility pc in late)
            {
                // A bought PC gets a bench only when no customer waits for one, so it goes in as well
                if (!FetchIn(crew, !(customer && pc.Assembly.RepairJobId == 0), not, pc, building)) continue;
                outsideNext = Time.time + 90f;
                outside[pc] = Time.time - 90f;   // if she does not get there, the others have their turn before she tries it again
                return true;
            }
            return false;
        }

        // Two places or fewer left on the pallets for arrivals: in a busy workshop there is always another repair, and with a full pallet the post stands still
        private static bool Crowded()
        {
            OnArrivals(null);   // reads the pallets again when it is time
            int places = 0, taken = 0;
            foreach (Transform t in arrivals)
            {
                if (t == null) continue;
                foreach (Transform s in t) if (s.name == "slot" && s.gameObject.activeSelf && !(t.name == "Tikiz arrival places" && UnderCarton(s))) places++;
                foreach (PcMobility pc in SceneSet<PcMobility>.Active) if (pc != null && !pc.IsCarried && !pc.IsBenched && !pc.IsOnDisplay && Mathf.Abs(pc.transform.position.y - t.position.y) < 1f && OnPallet(t, pc)) taken++;
            }
            return taken > 0 && places - taken <= 2;
        }

        // On the delivery pallet of the game cartons stand between the PCs
        private static readonly Collider[] onPlace = new Collider[32];
        private static bool UnderCarton(Transform place)
        {
            int n = Physics.OverlapBoxNonAlloc(place.position + Vector3.up * 0.3f, new Vector3(0.13f, 0.27f, 0.25f), onPlace, place.rotation, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                CarriedObject o = onPlace[i] != null ? onPlace[i].GetComponentInParent<CarriedObject>() : null;
                if (o != null && !o.IsCarried && !(o is PcMobility)) return true;
            }
            return false;
        }

        private readonly Dictionary<int, float> noWay = new Dictionary<int, float>();   // shelves she cannot reach, until when she does not look again

        private float shelfWait;   // until then the plan says that there is no way to the shelf

        private IEnumerator TakeIn(PcMobility pc, ShelfUnit shelf, int slot)
        {
            Vector3 stood = pc.transform.position;   // somebody else may take it while she walks
            NotNow(Key(pc), 60f);
            Steps(T("nimmt einen PC von der Anlieferung mit", "takes a PC from the arrivals along"), T("trägt ihn ins Regal", "carries it to the shelf"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || pc == null || (pc.transform.position - stood).sqrMagnitude > 0.04f || !(Mine(pc) || OnArrivals(pc)) || pc.IsBenched || pc.IsOnDisplay || !PickUp(pc)) yield break;
            stepAt = 1;
            yield return WalkTo(shelf.transform.position, shelf.transform);
            if (!arrived || !Holds(pc) || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            string t = Title(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, 0);
            PutDown();
            NotNow(Key(pc), 2f);
            Did(T("Von der Anlieferung ins Regal: ", "From the arrivals to the shelf: ") + t);
        }

        private IEnumerator Away(PcMobility pc, ShelfUnit shelf, int slot, string state)
        {
            NotNow(Key(pc), 60f);
            Steps(T("geht zur Werkbank", "walks to the bench"), T("trägt den PC ins Regal", "carries the PC to the shelf"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !Mine(pc) || !pc.IsBenched || Bench(pc.Assembly, false) != state) yield break;
            pc.Assembly.MasterStopRepairWork();
            if (!PickUp(pc)) yield break;
            stepAt = 1;
            yield return WalkTo(shelf.transform.position, shelf.transform);
            if (!arrived || !Holds(pc) || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            string t = Title(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, 0);
            PutDown();
            Did((state == "done" ? T("Fertiger PC im Regal: ", "Finished PC on the shelf: ") : T("Wartet im Regal auf Teile: ", "Waits on the shelf for parts: ")) + t);
        }

        // ---------------------------------------------------------------- Office
        // The shop computer she works at. Since the game update of 16.12.2026 a second shop PC desk can be bought (ShopTerminal
        // terminalId 2): when somebody sits at the first one she takes the free one instead of standing behind them.
        private static ShopTerminal Desk()
        {
            ShopTerminal best = null; bool bestFree = false;
            foreach (ShopTerminal t in ShopTerminal.All())
            {
                if (t == null || !t.IsReady) continue;
                // only the shop PC desks, as the game allows them (ShopTerminal.ValidateUse): desk 2 once bought and not being
                // carried, never the monitor of a workbench
                if (t.TerminalId > 2 || t.GetComponent<CustomerPcMonitor>() != null) continue;
                if (t.TerminalId == 2 && (ShopPcRules.Ledger == null || !ShopPcRules.Ledger.OwnsSecondDesk)) continue;
                MovableFurniture mf = MovableFurniture.ForAttachment(t.transform);
                if (mf != null && mf.IsCarried) continue;
                bool free = !Taken(t);
                if (best == null || (free && !bestFree) || (free == bestFree && t.TerminalId < best.TerminalId)) { best = t; bestFree = free; }
            }
            return best;
        }

        // the desk she walked to last (the monitor shows her work there, also when the first desk becomes free meanwhile)
        private ShopTerminal myDesk;

        // The seat only: desk 2 is a second seat at the same computer (its OsTerminal is desk 1, seen 17.12.2026), so with
        // somebody at desk 1 the seat at desk 2 is free. Her work on the monitor waits while anybody uses that computer (Screen.cs).
        private static bool Taken(ShopTerminal t) { return t.IsInUse; }

        private IEnumerator ToOffice()
        {
            toOffice = true;
            ShopTerminal t = Desk();
            myDesk = t;
            if (t == null) { atDesk = visit = true; yield break; }
            Vector3 look = t.transform.position, stand = t.ViewAnchor != null ? t.ViewAnchor.position : look;
            stand.y = body.transform.position.y;
            Vector3 back = stand - new Vector3(look.x, stand.y, look.z);
            if (back.sqrMagnitude > 0.01f && back.magnitude < 0.75f) stand = new Vector3(look.x, stand.y, look.z) + back.normalized * 0.75f;
            arrived = false;
            // On the seat side only: the nearest walkable point to the seat can lie behind the desk (17.12.2026, the bought second
            // desk: she worked from behind its monitor). Points further out in front of the seat first, the old way after that.
            Vector3 front = back; front.y = 0f;
            if (front.sqrMagnitude > 0.0001f)
            {
                front.Normalize();
                Vector3 centre = new Vector3(look.x, stand.y, look.z);
                foreach (float d in new[] { 0.75f, 1.0f, 1.3f, 1.6f })
                {
                    if (!NavMesh.SamplePosition(centre + front * d, out NavMeshHit h2, 0.45f, -1)) continue;
                    if (Vector3.Dot(h2.position - centre, front) < 0.4f) continue;
                    // (reachable at all: in the test shop the bought desk stood in the office door, its seat side closed off)
                    if (agent == null || !agent.enabled || !agent.isOnNavMesh || !Route(h2.position, out float _)) continue;
                    yield return Walk(h2.position, look);
                    break;
                }
            }
            if (!arrived && NavMesh.SamplePosition(stand, out NavMeshHit hit, 0.7f, -1)) yield return Walk(hit.position, look);
            if (!arrived) yield return WalkTo(look, t.transform.root == t.transform ? t.transform : t.transform.parent);
            if (!arrived) L.LogInfo("The computer cannot be reached, the office work is done from here.");
            atDesk = visit = true;
            since = 0f;
        }
    }
}
