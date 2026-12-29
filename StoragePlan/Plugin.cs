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
    [BepInPlugin("tikiz.storageplan", "Tikiz Storage Plan", "1.6.0.0")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<Key> key;
        private static ConfigEntry<bool> move, strict, boards, trace;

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
            move = Config.Entry("Plan", "MoveWrong", true, "Falsch stehende Kartons umräumen", "Move cartons that stand in the wrong rack", help: "Die Helfer tragen Kartons aus dem falschen Regal in das passende: bei jedem vierten Weg, und immer wenn sonst nichts zu tun ist.|The helpers carry cartons from the wrong rack to the right one: on every fourth trip, and whenever there is nothing else to do.");
            strict = Config.Entry("Plan", "OnlyPlanned", false, "Kein Ausweichen, wenn das Regal voll ist", "No other rack when the planned one is full", help: "Aus: Ist das geplante Regal voll, kommt der Karton in ein Regal ohne Plan. An: Er bleibt stehen, bis wieder Platz ist.|Off: when the planned rack is full, the carton goes into a rack without a plan. On: it waits until there is room again.");
            boards = Config.Entry("Plan", "Signs", true, "Schild über geplanten Regalen", "Sign above planned racks", help: "Zeigt über dem Regal, welche Warengruppen hierher gehören.|Shows above the rack which product groups belong there.");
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
                PartDefinition p = Part(part);
                if (p == null) return;
                var list = (IList)Bays.GetValue(__instance);
                bool planned = RackPlan.AnyFor(p.Category), room = false;
                var fits = new List<object>(); var free = new List<object>();
                foreach (object b in list)
                {
                    var rack = (ShelfUnit)BayRack.GetValue(b);
                    long plan = RackPlan.Of(rack.InstanceId);
                    if (plan == 0) { free.Add(b); continue; }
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

        // No way to any free bay of the planned racks: once more, this time with the racks without a plan
        private static void AfterChoose(StoreCashier __instance, StockBox box, int part, ref ShelfUnit best, ref int bestBay, ref bool __result)
        {
            if (__result || !narrowed || second || !On) return;
            second = true;
            try
            {
                var a = new object[] { box, part, null, -1 };
                __result = (bool)Choose.Invoke(__instance, a);
                best = (ShelfUnit)a[2]; bestBay = (int)a[3];
            }
            catch (Exception e) { Quiet("second choice", e); }
            finally { second = false; narrowed = false; }
        }

        // The game only puts away products that have a place in a rack already. A planned group is a place too.
        private static void AfterScan(StoreCashier __instance)
        {
            if (!On || Floor == null || Placed == null) return;
            try
            {
                var placed = (HashSet<int>)Placed.GetValue(__instance);
                foreach (object o in (IEnumerable)Floor.GetValue(__instance))
                {
                    var m = o as StockBoxMobility;
                    if (m == null || m.Box == null || m.Box.IsPackage) continue;
                    PartDefinition p = Part(m.Box.ContentsPartId);
                    if (p != null && RackPlan.AnyFor(p.Category)) placed.Add(p.partId);
                }
            }
            catch (Exception e) { Quiet("floor", e); }
        }

        // ---------------------------------------------------------------- Nothing else to do: carry a carton to its rack
        private static readonly Dictionary<int, float> tried = new Dictionary<int, float>();

        // In a busy shop there is always something to refill, so every fourth trip of a helper is for the plan
        private const int Trips = 3;
        private static readonly Dictionary<StoreCashier, int> trips = new Dictionary<StoreCashier, int>();
        private static bool started;

        private static bool BeforeRun(StoreCashier __instance, double now, ref bool __result)
        {
            started = false;
            if (!On || !move.Value || !trips.TryGetValue(__instance, out int n) || n < Trips) return true;
            trips[__instance] = Trips - 1;
            if (!Move(__instance, now)) return true;
            __result = started = true;
            return false;
        }

        private static void AfterLook(StoreCashier __instance, double now, ref bool __result)
        {
            if (!On || !move.Value) return;
            if (__result) { trips.TryGetValue(__instance, out int n); trips[__instance] = started ? 0 : n + 1; started = false; return; }
            if (!(bool)OutOfPaths.GetValue(__instance)) __result = Move(__instance, now);
        }

        private static bool Move(StoreCashier __instance, double now)
        {
            try
            {
                int looked = 0;
                foreach (CarriedObject o in CarriedObject.All())
                {
                    if (!(o is StockBoxMobility m) || !Wrong(m, out PartDefinition p)) continue;
                    if (tried.TryGetValue(m.Box.BoxId, out float at) && Time.unscaledTime - at < 30f && Time.unscaledTime >= at) continue;
                    if (++looked > 3) break;
                    tried[m.Box.BoxId] = Time.unscaledTime;
                    var a = new object[] { m.Box, p.partId, null, -1 };
                    if (!(bool)Choose.Invoke(__instance, a)) continue;
                    var to = (ShelfUnit)a[2]; int bay = (int)a[3];
                    if (to == null || to.InstanceId == m.StorageRackId || (RackPlan.Of(m.StorageRackId) == 0 && !RackPlan.Has(RackPlan.Of(to.InstanceId), p.Category))) continue;
                    if (!to.StaffReach(bay, out Vector3 stand)) continue;
                    ((IList)Plans.GetValue(__instance)).Clear();
                    Paths.SetValue(__instance, 4);
                    AddPlan.Invoke(__instance, new object[] { m, 2, to, bay, stand, 0f });
                    var t = new object[] { now, false };
                    if (!(bool)Try.Invoke(__instance, t)) continue;
                    if (trace.Value) L.LogInfo("moving " + p.Category + " " + p.partId + " (box " + m.Box.BoxId + ") from rack " + m.StorageRackId + " to rack " + to.InstanceId + " bay " + bay);
                    return true;
                }
            }
            catch (Exception e) { Quiet("moving", e); }
            return false;
        }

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
        private static string SlotFile(int s) { return Path.Combine(Paths_, "tikiz.storageplan.slot" + s + ".txt"); }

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
                if (now != slot) { slot = now; Close(); tried.Clear(); trips.Clear(); Load(); Clear(); next = 0f; }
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
            if (slot < 0 || !File.Exists(SlotFile(slot))) return;
            foreach (string line in File.ReadAllLines(SlotFile(slot)))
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
            File.WriteAllText(SlotFile(slot), b.ToString());
        }

        private void OnSwitch(bool on) { Close(); Clear(); if (!on) RackPlan.All.Clear(); slot = -2; next = 0f; }

        // An empty bay of a planned rack that still carries the label of a foreign product: the label goes, as if the player had removed it
        private static void Labels()
        {
            if (RackPlan.All.Count == 0 || Remembered == null || Version == null) return;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.cartonStorage || !u.HasStateAuthority) continue;
                long plan = RackPlan.Of(u.InstanceId);
                if (plan == 0) continue;
                for (int i = 0; i < u.Definition.SlotCount && i < 32; i++)
                {
                    PartDefinition p = Part(u.RememberedPartId(i));
                    if (p == null || RackPlan.Has(plan, p.Category) || StockBoxMobility.OnStorageRack(u.InstanceId, i) != null) continue;
                    object labels = Remembered.GetValue(u, null);
                    labels.GetType().GetMethod("Set", new[] { typeof(int), typeof(int) }).Invoke(labels, new object[] { i, 0 });
                    Version.SetValue(u, (int)Version.GetValue(u, null) + 1, null);
                    if (trace.Value) L.LogInfo("label removed: rack " + u.InstanceId + " bay " + i);
                }
            }
        }
    }
}