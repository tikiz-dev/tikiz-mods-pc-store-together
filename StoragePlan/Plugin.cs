using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;

namespace Tikiz.StoragePlan
{
    // A plan for the storage room: every carton rack can be given one or more product groups. The stock helpers of the game then
    // put cartons only where they belong, and carry cartons that stand in the wrong rack over when they have nothing else to do.
    // Nothing goes into the save file, the plan is a text file per slot in BepInEx\config.
    [BepInPlugin("tikiz.storageplan", "Tikiz Storage Plan", "1.6.1.0")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<Key> key;
        private static ConfigEntry<bool> move, strict, boards, light, shelves, trace;

        private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly Type Bay = typeof(StoreCashier).GetNestedType("AssistantBay", BindingFlags.NonPublic);
        private static readonly FieldInfo Bays = AccessTools.Field(typeof(StoreCashier), "assistantRackBays"), Floor = AccessTools.Field(typeof(StoreCashier), "assistantFloor"), Placed = AccessTools.Field(typeof(StoreCashier), "assistantPlaced"),
            Plans = AccessTools.Field(typeof(StoreCashier), "assistantPlans"), Paths = AccessTools.Field(typeof(StoreCashier), "assistantPaths"), OutOfPaths = AccessTools.Field(typeof(StoreCashier), "assistantOutOfPaths");
        private static readonly FieldInfo BayRack = Bay?.GetField("rack", Any), BayNumber = Bay?.GetField("bay", Any), BayHeld = Bay?.GetField("held", Any), BayTaken = Bay?.GetField("taken", Any), BayAlike = Bay?.GetField("alike", Any);
        private static readonly MethodInfo Choose = AccessTools.Method(typeof(StoreCashier), "AssistantChooseBay"), AddPlan = AccessTools.Method(typeof(StoreCashier), "AddAssistantPlan"), Try = AccessTools.Method(typeof(StoreCashier), "TryAssistantPlans");
        private static readonly PropertyInfo Remembered = AccessTools.Property(typeof(ShelfUnit), "Remembered"), Version = AccessTools.Property(typeof(ShelfUnit), "DocumentVersion");

        private int slot = -1;
        private float next, tidy;

        private void Awake()
        {
            L = Logger; I = this;
            key = Config.Entry("Plan", "Key", Key.L, "Regal planen", "Plan the rack", help: "Ein Kartonregal im Lager ansehen und drücken.|Look at a carton rack in the storage and press it.");
            move = Config.Entry("Plan", "MoveWrong", true, "Falsch stehende Kartons umräumen", "Move cartons that stand in the wrong rack", help: "Die Helfer tragen Kartons aus dem falschen Regal in das passende: bei jedem vierten Weg, und immer wenn sonst nichts zu tun ist. Steht in einem geplanten Regal etwas Fremdes, bei jedem zweiten Weg.|The helpers carry cartons from the wrong rack to the right one: on every fourth trip, and whenever there is nothing else to do. On every second trip while a planned rack still holds something else.");
            strict = Config.Entry("Plan", "OnlyPlanned", false, "Kein Ausweichen, wenn das Regal voll ist", "No other rack when the planned one is full", help: "Aus: Ist das geplante Regal voll, kommt der Karton in ein Regal ohne Plan. An: Er bleibt stehen, bis wieder Platz ist.|Off: when the planned rack is full, the carton goes into a rack without a plan. On: it waits until there is room again.");
            // Told to the smart helpers, who look for a free bay themselves before they pack single items into a new carton
            AppDomain.CurrentDomain.SetData("tikiz.storageplan.strict", strict.Value);
            strict.SettingChanged += delegate { AppDomain.CurrentDomain.SetData("tikiz.storageplan.strict", strict.Value); };
            boards = Config.Entry("Plan", "Signs", true, "Schild über geplanten Regalen", "Sign above planned racks", help: "Zeigt über dem Regal, welche Warengruppen hierher gehören.|Shows above the rack which product groups belong there.");
            light = Config.Entry("Plan", "Light", true, "Passende Plätze leuchten", "Light up the right places", help: "Mit einem Karton in den Händen bekommen passende freie Plätze einen Rahmen. Grün: gehört hierher. Gelb: hier ist nur frei.|With a carton in your hands the free places that fit get a frame. Green: it belongs here. Yellow: only a free place.");
            shelves = Config.Entry("Plan", "LightShop", true, "Auch Verkaufsregale", "Shop shelves too", help: "Regale im Laden mit demselben Produkt und freiem Platz leuchten ebenfalls.|Shelves in the shop with the same product and free space light up as well.");
            trace = Config.Hidden("Debug", "Trace", false, "Writes to the log what the helpers do because of the plan.");
            var h = new Harmony("tikiz.storageplan");
            InitHint(h);
            if (Bays == null || BayRack == null || BayNumber == null || BayHeld == null || BayTaken == null || BayAlike == null || Choose == null) L.LogWarning("The helpers of this game version work differently, they do not follow the plan.");
            else
            {
                Patch(h, "AssistantChooseBay", nameof(BeforeChoose), nameof(AfterChoose));
                Patch(h, "AssistantReadBays", null, nameof(AfterReadBays));
                Patch(h, "AssistantScanCartons", null, nameof(AfterScan));
                if (AddPlan != null && Try != null && Plans != null && Paths != null && OutOfPaths != null) { Patch(h, "AssistantLook", null, nameof(AfterLook)); Patch(h, "AssistantRun", nameof(BeforeRun), null); }
                else L.LogWarning("Moving cartons to the right rack is not possible in this game version.");
                Patch(h, "RunBay", nameof(BeforeRunBay), null);
                Patch(h, "RunLoose", nameof(BeforeRunLoose), null);
            }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Storage Plan ready");
        }

        private static void Patch(Harmony h, string method, string before, string after)
        {
            try { h.Patch(AccessTools.Method(typeof(StoreCashier), method), before == null ? null : new HarmonyMethod(typeof(Plugin), before), after == null ? null : new HarmonyMethod(typeof(Plugin), after)); }
            catch (Exception e) { L.LogWarning("Plan for " + method + " not possible: " + e.Message); }
        }

        private static bool On { get { return I != null && I.enabled && I.slot >= 0 && RackPlan.All.Count > 0; } }

        private static PartDefinition Part(int part) { ShopProgress s = Stock.Shop; return part != 0 && s != null && s.Parts != null ? s.Parts.GetOrNull(part) : null; }

        // ---------------------------------------------------------------- The helpers choose a bay
        private static StockBox choosing;
        private static bool narrowed, second;

        private static void BeforeChoose(StockBox box) { choosing = box; narrowed = false; }

        // The planned racks first. When they are full: a rack without a plan. Never a rack that is planned for something else.
        private static void AfterReadBays(StoreCashier __instance, int part, ref bool ofProduct, ref bool ofKind)
        {
            if (!On) return;
            try
            {
                var list = (IList)Bays.GetValue(__instance);
                if (!home && !inHand) LeaveAimed(__instance, list);
                if (part == 0) CountFree(list);
                if (home)
                {
                    int rackId = (int)FromRack.GetValue(__instance), bay = (int)FromBay.GetValue(__instance);
                    for (int i = list.Count - 1; i >= 0; i--) if (((ShelfUnit)BayRack.GetValue(list[i])).InstanceId != rackId || (int)BayNumber.GetValue(list[i]) != bay) list.RemoveAt(i);
                    return;
                }
                PartDefinition p = Part(part);
                if (p == null) return;
                bool planned = RackPlan.AnyFor(p.Category), room = false;
                // With moving switched off the player keeps an order of his own, every label counts then
                var waiting = move.Value ? Waiting?.GetValue(__instance) as HashSet<int> : null;
                Dictionary<int, bool> elsewhere = null;
                var fits = new List<object>(); var free = new List<object>();
                foreach (object b in list)
                {
                    var rack = (ShelfUnit)BayRack.GetValue(b);
                    long plan = RackPlan.Of(rack.InstanceId);
                    if (plan == 0)
                    {
                        // An empty bay that still carries the label of a planned product: the game keeps it for a carton that waits somewhere, but that carton goes to its planned rack now
                        int held = (int)BayHeld.GetValue(b);
                        if (held != 0 && held != part && waiting != null && waiting.Contains(held) && !(bool)BayTaken.GetValue(b) && !ComesBack(__instance, rack, (int)BayNumber.GetValue(b)))
                        {
                            if (elsewhere == null) elsewhere = new Dictionary<int, bool>();
                            if (!elsewhere.TryGetValue(held, out bool gone)) elsewhere[held] = gone = Elsewhere(list, held, waiting);
                            // Like any other old label: bays without one still go first
                            if (gone) BayHeld.SetValue(b, -1);
                        }
                        free.Add(b); continue;
                    }
                    if (!RackPlan.Has(plan, p.Category)) continue;
                    fits.Add(b);
                    if (!room && !(bool)BayTaken.GetValue(b) && (choosing == null || StockBoxMobility.FitsStorageSlot(choosing.Definition, rack.Definition, (int)BayNumber.GetValue(b)))) room = true;
                }
                bool narrow = planned && (strict.Value || (room && !second));
                narrowed = narrow && !strict.Value;
                list.Clear();
                foreach (object b in fits) list.Add(b);
                if (!narrow) foreach (object b in free) list.Add(b);
                ofProduct = ofKind = false;
                foreach (object b in list)
                {
                    if ((int)BayHeld.GetValue(b) == part) ofProduct = true;
                    else if ((bool)BayAlike.GetValue(b)) ofKind = true;
                }
            }
            catch (Exception e) { Quiet("bays", e); }
        }

        private static readonly FieldInfo Waiting = AccessTools.Field(typeof(StoreCashier), "assistantWaiting");

        // Is there room in the planned racks for the waiting cartons of this product? Every carton of the group that is on its way right now needs a place there first
        private static bool Elsewhere(IList list, int held, HashSet<int> waiting)
        {
            PartDefinition p = Part(held);
            if (p == null || !RackPlan.AnyFor(p.Category)) return false;
            StockBox box = null;
            int coming = 0, room = 0;
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || m.IsOnStorageRack || m.Box == null || !m.Box.IsDocumentReady || m.Box.IsEmpty) continue;
                PartDefinition q = Part(m.Box.ContentsPartId);
                if (q == null || q.Category != p.Category) continue;
                // A single item waits as well when the smart helpers put it away, it goes into a carton of its kind first
                if (q.partId == held && (box == null || (box.IsPackage && !m.Box.IsPackage))) box = m.Box;
                if (m.Box.IsPackage) continue;
                if (m.IsStaffCarried || (m.IsRiding && m.RiddenTrolley != null && m.RiddenTrolley.IsStaffBox(m))) coming++;
            }
            if (box == null) return false;
            foreach (object b in list)
            {
                if ((bool)BayTaken.GetValue(b)) continue;
                var rack = (ShelfUnit)BayRack.GetValue(b);
                if (!RackPlan.Has(RackPlan.Of(rack.InstanceId), p.Category)) continue;
                int label = (int)BayHeld.GetValue(b);
                if (label != 0 && label != held && waiting.Contains(label)) continue;
                if (StockBoxMobility.FitsStorageSlot(box.Definition, rack.Definition, (int)BayNumber.GetValue(b))) room++;
            }
            return room > coming;
        }

        // The other helper has a carton out of exactly this bay in his hands and may have to bring it back
        private static readonly PropertyInfo Colleague = AccessTools.Property(typeof(StoreCashier), "Other");
        private static bool ComesBack(StoreCashier chooser, ShelfUnit rack, int bay)
        {
            if (Colleague == null || FromRack == null || FromBay == null || Holding == null) return false;
            return Took(Colleague.GetValue(chooser, null) as StoreCashier, rack, bay);
        }
        private static bool Took(StoreCashier s, ShelfUnit rack, int bay)
        {
            if (s == null || FromRack == null || FromBay == null || Holding == null) return false;
            return Holding.GetValue(s) is StockBoxMobility m && m != null && m.IsStaffCarried && (int)FromRack.GetValue(s) == rack.InstanceId && (int)FromBay.GetValue(s) == bay;
        }

        // ---------------------------------------------------------------- The bay a helper is fetching a carton for belongs to him. The game only tells the other helper once the carton is in his hands
        private sealed class Aim { public StockBoxMobility Carton; public int Rack, Bay; public double At; }
        private static readonly Dictionary<StoreCashier, Aim> aims = new Dictionary<StoreCashier, Aim>();

        // It ends by itself: when he has picked the carton up, gives up, is dismissed, or the carton is gone. The game gives him 45 seconds for the way
        private static bool Aiming(StoreCashier s, Aim a)
        {
            if (s == null || a.Carton == null || a.Carton.IsStaffCarried || a.Carton.IsCarried || !a.Carton.IsOnStorageRack) return false;
            return Holding != null && Holding.GetValue(s) as StockBoxMobility == a.Carton && Time.timeAsDouble >= a.At && Time.timeAsDouble - a.At < 50.0;
        }

        private static void LeaveAimed(StoreCashier chooser, IList list)
        {
            if (aims.Count == 0) return;
            List<StoreCashier> over = null;
            foreach (KeyValuePair<StoreCashier, Aim> e in aims)
            {
                if (!Aiming(e.Key, e.Value)) { if (over == null) over = new List<StoreCashier>(); over.Add(e.Key); continue; }
                if (e.Key == chooser) continue;
                for (int i = list.Count - 1; i >= 0; i--) if ((int)BayNumber.GetValue(list[i]) == e.Value.Bay && ((ShelfUnit)BayRack.GetValue(list[i])).InstanceId == e.Value.Rack) list.RemoveAt(i);
            }
            if (over != null) foreach (StoreCashier s in over) aims.Remove(s);
        }

        // No way to any free bay of the planned racks: once more, this time with the racks without a plan
        private static void AfterChoose(StoreCashier __instance, StockBox box, int part, ref ShelfUnit best, ref int bestBay, ref bool __result)
        {
            if (__result || second || !On) return;
            second = true;
            try
            {
                if (narrowed) Again(__instance, box, part, ref best, ref bestBay, ref __result);
                // No room anywhere: a carton he took out of a rack to refill a shelf goes back to its own bay, not onto the floor
                if (!__result && Returning(__instance, box)) 
                {
                    home = true;
                    Again(__instance, box, part, ref best, ref bestBay, ref __result);
                    if (trace.Value) L.LogInfo("no free bay left, box " + box.BoxId + (__result ? " goes back to rack " + best.InstanceId + " bay " + bestBay : " has lost its own bay as well"));
                }
                // Who has his carton in his hands already goes before the one who is still on the way to his
                if (!__result && aims.Count > 0 && Holding != null && box != null && Holding.GetValue(__instance) is StockBoxMobility mine && mine != null && mine.IsStaffCarried && mine.Box == box) { home = false; inHand = true; Again(__instance, box, part, ref best, ref bestBay, ref __result); }
            }
            catch (Exception e) { Quiet("second choice", e); }
            finally { second = home = inHand = false; narrowed = false; }
        }

        private static bool home, inHand;
        private static readonly FieldInfo FromRack = AccessTools.Field(typeof(StoreCashier), "assistantFromRack"), FromBay = AccessTools.Field(typeof(StoreCashier), "assistantFromBay"), Holding = AccessTools.Field(typeof(StoreCashier), "assistantCarton");

        private static void Again(StoreCashier s, StockBox box, int part, ref ShelfUnit best, ref int bestBay, ref bool found)
        {
            var a = new object[] { box, part, null, -1 };
            found = (bool)Choose.Invoke(s, a);
            best = (ShelfUnit)a[2]; bestBay = (int)a[3];
        }

        private static bool Returning(StoreCashier s, StockBox box)
        {
            return FromRack != null && FromBay != null && Holding != null && box != null && (int)FromRack.GetValue(s) != 0 && Holding.GetValue(s) is StockBoxMobility m && m != null && m.IsStaffCarried && m.Box == box;
        }

        // ---------------------------------------------------------------- Trolley runs: the game counts all free bays, here they count per plan
        private static readonly FieldInfo RunKept = AccessTools.Field(typeof(StoreCashier), "runBaysKept"), RunKnown = AccessTools.Field(typeof(StoreCashier), "runBayKnown");
        private static readonly Dictionary<long, int> runFree = new Dictionary<long, int>();
        private static readonly HashSet<int> keptOk = new HashSet<int>();
        private static PartCategory runGroup;

        private static void CountFree(IList list)
        {
            runFree.Clear(); keptOk.Clear();
            foreach (object b in list)
            {
                if ((bool)BayTaken.GetValue(b)) continue;
                long plan = RackPlan.Of(((ShelfUnit)BayRack.GetValue(b)).InstanceId);
                int held = (int)BayHeld.GetValue(b);
                if (held != 0)
                {
                    // An empty bay with the label of a product: it only counts where the plan lets the product in
                    PartDefinition p = Part(held);
                    if (p == null || (plan != 0 ? RackPlan.Has(plan, p.Category) : !strict.Value || !RackPlan.AnyFor(p.Category))) keptOk.Add(held);
                    continue;
                }
                runFree.TryGetValue(plan, out int n); runFree[plan] = n + 1;
            }
        }

        // Only as many cartons onto the trolley as the racks planned for them can take
        private static bool BeforeRunBay(StoreCashier __instance, int part, ref bool __result)
        {
            if (!On || RunKept == null) return true;
            try
            {
                PartDefinition p = Part(part);
                if (p == null) return true;
                var kept = (HashSet<int>)RunKept.GetValue(__instance);
                if (kept.Contains(part)) { if (keptOk.Contains(part)) return true; kept.Remove(part); }
                foreach (KeyValuePair<long, int> f in runFree) if (f.Key != 0 && f.Value > 0 && RackPlan.Has(f.Key, p.Category)) { runFree[f.Key] = f.Value - 1; return true; }
                if ((!RackPlan.AnyFor(p.Category) || !strict.Value) && runFree.TryGetValue(0, out int n) && n > 0) { runFree[0] = n - 1; return true; }
                __result = false;
                return false;
            }
            catch (Exception e) { Quiet("trolley", e); return true; }
        }

        // The game asks for a bay once per run and takes the answer for every carton. With a plan the answer differs from group to group.
        private static void BeforeRunLoose(StoreCashier __instance, StockBoxMobility carton)
        {
            if (!On || RunKnown == null || carton == null || carton.Box == null) return;
            PartDefinition p = Part(carton.Box.ContentsPartId);
            if (p == null || p.Category == runGroup) return;
            runGroup = p.Category; RunKnown.SetValue(__instance, false);
        }

        // The game only puts away products that have a place in a rack already. A planned group is a place too.
        private static readonly FieldInfo Buried = AccessTools.Field(typeof(StoreCashier), "assistantBuried");
        private static void AfterScan(StoreCashier __instance, bool look)
        {
            if (!On || !look || Floor == null || Placed == null) return;
            try
            {
                var placed = (HashSet<int>)Placed.GetValue(__instance);
                foreach (FieldInfo f in new[] { Floor, Buried })
                {
                    if (!(f?.GetValue(__instance) is IEnumerable lying)) continue;
                    foreach (object o in lying)
                    {
                        var m = o as StockBoxMobility;
                        if (m == null || m.Box == null || m.Box.IsPackage) continue;
                        PartDefinition p = Part(m.Box.ContentsPartId);
                        if (p != null && RackPlan.AnyFor(p.Category)) placed.Add(p.partId);
                    }
                }
            }
            catch (Exception e) { Quiet("floor", e); }
        }

        // ---------------------------------------------------------------- Nothing else to do: carry a carton to its rack
        private static readonly Dictionary<int, float> tried = new Dictionary<int, float>();

        // In a busy shop there is always something to refill, so every fourth trip of a helper is for the plan, and every second one while a planned rack holds foreign cartons
        private const int Trips = 3, BlockedTrips = 1;
        private static readonly Dictionary<StoreCashier, int> trips = new Dictionary<StoreCashier, int>();
        private static bool started;

        private static bool BeforeRun(StoreCashier __instance, double now, ref bool __result)
        {
            started = false;
            if (!On || !move.Value || !trips.TryGetValue(__instance, out int n) || n < BlockedTrips || Busy(__instance)) return true;
            bool due = n >= Trips;
            if (due) trips[__instance] = Trips - 1;
            object paths = Paths.GetValue(__instance), was = OutOfPaths.GetValue(__instance);
            OutOfPaths.SetValue(__instance, false);
            if (!(due ? Move(__instance, now) : Move(__instance, now, true)))
            {
                // Nothing to carry: the usual work gets its full share of path searches back
                Paths.SetValue(__instance, paths); OutOfPaths.SetValue(__instance, was);
                return true;
            }
            __result = started = true;
            return false;
        }

        // A loaded trolley is unloaded first, one that only has to be put away can wait for one carton. Boxes for a business order that is due today go out before anything is sorted
        private static readonly FieldInfo RunTrolley = AccessTools.Field(typeof(StoreCashier), "runTrolley"), RunLoading = AccessTools.Field(typeof(StoreCashier), "runLoading"),
            OrderDue = AccessTools.Field(typeof(StoreCashier), "orderDue"), OrderReady = AccessTools.Field(typeof(StoreCashier), "orderReady"), OrderBoxes = AccessTools.Field(typeof(StoreCashier), "orderBoxes");

        private static bool Busy(StoreCashier s)
        {
            try
            {
                if (OrderDue != null && (bool)OrderDue.GetValue(s) && OrderReady?.GetValue(s) is ICollection ready && ready.Count > 0) return true;
                if (!(RunTrolley?.GetValue(s) is BoxTrolley t) || t == null || !t.Ready) return false;
                return (RunLoading != null && (bool)RunLoading.GetValue(s)) || t.RiderCount > 0;
            }
            catch (Exception e) { Quiet("tour", e); return false; }
        }

        private static void AfterLook(StoreCashier __instance, double now, ref bool __result)
        {
            if (!On || !move.Value) return;
            if (__result) { if (!started) aims.Remove(__instance); trips.TryGetValue(__instance, out int n); trips[__instance] = started ? 0 : n + 1; started = false; return; }
            if (!(bool)OutOfPaths.GetValue(__instance)) __result = Move(__instance, now);
        }

        // Cartons that take up places in a rack planned for something else go first. In a full storage they would wait behind all others otherwise.
        private static bool Move(StoreCashier __instance, double now) { return Move(__instance, now, true) || (!(bool)OutOfPaths.GetValue(__instance) && Move(__instance, now, false)); }

        private static bool Move(StoreCashier __instance, double now, bool blocking)
        {
            try
            {
                var wrong = new List<StockBoxMobility>();
                var order = OrderBoxes?.GetValue(__instance) as ICollection<StockBoxMobility>;
                foreach (CarriedObject o in CarriedObject.All())
                {
                    if (!(o is StockBoxMobility c) || !Wrong(c, out _) || RackPlan.Of(c.StorageRackId) != 0 != blocking || (order != null && order.Contains(c))) continue;
                    if (tried.TryGetValue(c.Box.BoxId, out float at) && Time.unscaledTime - at < 30f && Time.unscaledTime >= at) continue;
                    wrong.Add(c);
                }
                // The carton that has waited longest goes first. Always in the same order, many cartons without a free place kept the others from ever getting their turn.
                wrong.Sort((x, y) => { int by = Tried(x).CompareTo(Tried(y)); return by != 0 ? by : x.Box.BoxId.CompareTo(y.Box.BoxId); });
                int looked = 0;
                var noRoom = new HashSet<int>();
                foreach (StockBoxMobility m in wrong)
                {
                    PartDefinition p = Part(m.Box.ContentsPartId);
                    // No free place for this product just now: that goes for all its cartons
                    if (noRoom.Contains(p.partId)) { tried[m.Box.BoxId] = Time.unscaledTime; continue; }
                    if (++looked > 3) break;
                    tried[m.Box.BoxId] = Time.unscaledTime;
                    var a = new object[] { m.Box, p.partId, null, -1 };
                    if (!(bool)Choose.Invoke(__instance, a)) { noRoom.Add(p.partId); continue; }
                    var to = (ShelfUnit)a[2]; int bay = (int)a[3];
                    if (to == null) continue;
                    // Only a rack without a plan has room, often its own: the planned racks are full, that goes for all cartons of this product
                    if (RackPlan.Of(m.StorageRackId) == 0 && !RackPlan.Has(RackPlan.Of(to.InstanceId), p.Category)) { noRoom.Add(p.partId); continue; }
                    if (to.InstanceId == m.StorageRackId) continue;
                    if (!to.StaffReach(bay, out Vector3 stand)) continue;
                    ((IList)Plans.GetValue(__instance)).Clear();
                    Paths.SetValue(__instance, 4);
                    AddPlan.Invoke(__instance, new object[] { m, 2, to, bay, stand, 0f });
                    var t = new object[] { now, false };
                    if (!(bool)Try.Invoke(__instance, t)) continue;
                    aims[__instance] = new Aim { Carton = m, Rack = to.InstanceId, Bay = bay, At = Time.timeAsDouble };
                    if (trace.Value) L.LogInfo("moving " + p.Category + " " + p.partId + " (box " + m.Box.BoxId + ") from rack " + m.StorageRackId + " to rack " + to.InstanceId + " bay " + bay);
                    return true;
                }
            }
            catch (Exception e) { Quiet("moving", e); }
            return false;
        }

        private static float Tried(StockBoxMobility m) { return tried.TryGetValue(m.Box.BoxId, out float at) ? at : -1f; }

        // In a rack planned for something else, or in a rack without a plan although its group has one
        private static bool Wrong(StockBoxMobility m, out PartDefinition p)
        {
            p = null;
            if (m == null || !m.IsOnStorageRack || m.IsCarried || m.IsStaffCarried || m.Box == null || !m.Box.IsDocumentReady || m.Box.IsPackage || m.Box.IsComponentParcel) return false;
            p = Part(m.Box.ContentsPartId);
            if (p == null) return false;
            long plan = RackPlan.Of(m.StorageRackId);
            return plan != 0 ? !RackPlan.Has(plan, p.Category) : RackPlan.AnyFor(p.Category);
        }

        private static float quiet;
        private static void Quiet(string what, Exception e)
        {
            if (Time.unscaledTime < quiet) return;
            quiet = Time.unscaledTime + 60f;
            L.LogWarning("Plan, " + what + ": " + (e.InnerException ?? e).Message);
        }

        // ---------------------------------------------------------------- File and upkeep
        private static string PlanFile(int s) { return Path.Combine(Paths_, "tikiz.storageplan.slot" + s + ".txt"); }

        private static string Paths_ { get { return BepInEx.Paths.ConfigPath; } }

        // Only the host of a room has helpers to direct, his plan counts
        private static bool Host { get { ShopProgress s = Stock.Shop; return s != null && s.Object != null && s.Object.IsValid && s.HasStateAuthority; } }

        private static int Slot
        {
            get
            {
                StoreCareer c = StoreCareer.Instance;
                return c != null && c.Shop != null && c.Shop.Object != null && c.Shop.Object.IsValid && c.Shop.IsReady && (bool)c.Shop.Seeded && Host ? c.ActiveSlot : -1;
            }
        }

        private void Update()
        {
            try
            {
                int now = Slot;
                if (now != slot) { slot = now; Close(); tried.Clear(); trips.Clear(); aims.Clear(); Load(); Clear(); next = 0f; }
                Light();
                if (slot < 0) return;
                if (Open) { Window(); return; }
                Keyboard k = Keyboard.current;
                if (k != null && k[key.Value].wasPressedThisFrame && Usable() && !Typing()) { ShelfUnit u = Aimed(); if (u != null) { Show(u); return; } }
                if (Time.unscaledTime < next) return;
                next = Time.unscaledTime + 0.5f;
                Draw();
                if (Time.unscaledTime < tidy) return;
                tidy = Time.unscaledTime + 3f;
                Labels();
            }
            catch (Exception e) { next = Time.unscaledTime + 5f; L.LogWarning("Plan: " + e.Message); }
        }

        private void Load()
        {
            RackPlan.All.Clear();
            if (slot < 0) return;
            foreach (string line in SlotFile.Read(PlanFile(slot), L))
            {
                string[] f = line.Split(' ');
                if (f.Length < 2 || !int.TryParse(f[0], out int rack)) continue;
                long plan = 0;
                for (int i = 1; i < f.Length; i++) if (Enum.TryParse(f[i], out PartCategory c)) plan |= RackPlan.Bit(c);
                if (plan != 0) RackPlan.All[rack] = plan;
            }
        }

        private void Save()
        {
            var b = new StringBuilder();
            foreach (KeyValuePair<int, long> r in RackPlan.All)
            {
                b.Append(r.Key);
                foreach (PartCategory c in Enum.GetValues(typeof(PartCategory))) if (RackPlan.Has(r.Value, c)) b.Append(' ').Append(c);
                b.AppendLine();
            }
            SlotFile.Write(PlanFile(slot), b.ToString());
        }

        private void OnSwitch(bool on) { Close(); Clear(); Dark(); if (!on) RackPlan.All.Clear(); slot = -2; next = 0f; }

        // An empty bay of a planned rack that still carries the label of a foreign product: the label goes, as if the player had removed it
        private static void Labels()
        {
            if (RackPlan.All.Count == 0 || Remembered == null || Version == null) return;
            StoreCashier[] staff = null;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.cartonStorage || !u.HasStateAuthority) continue;
                long plan = RackPlan.Of(u.InstanceId);
                if (plan == 0) continue;
                for (int i = 0; i < u.Definition.SlotCount && i < 32; i++)
                {
                    PartDefinition p = Part(u.RememberedPartId(i));
                    if (p == null || RackPlan.Has(plan, p.Category) || StockBoxMobility.OnStorageRack(u.InstanceId, i) != null) continue;
                    // A helper has the carton of this bay in his hands right now and may have to bring it back. The label can go after that
                    if (staff == null) staff = UnityEngine.Object.FindObjectsOfType<StoreCashier>();
                    bool comes = false;
                    foreach (StoreCashier s in staff) if (Took(s, u, i)) { comes = true; break; }
                    if (comes) continue;
                    object labels = Remembered.GetValue(u, null);
                    labels.GetType().GetMethod("Set", new[] { typeof(int), typeof(int) }).Invoke(labels, new object[] { i, 0 });
                    Version.SetValue(u, (int)Version.GetValue(u, null) + 1, null);
                    if (trace.Value) L.LogInfo("label removed: rack " + u.InstanceId + " bay " + i);
                }
            }
        }
    }
}