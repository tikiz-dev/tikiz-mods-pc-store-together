using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.SmartHelpers
{
    // Rules for the stock helpers of the game (the assistants that refill shelves and put cartons away).
    // The game leaves opened cartons and cartons the player has touched on the floor. Here you choose what the helpers do with them,
    // whether they may start new bays, and whether an empty bay keeps its label.
    [BepInPlugin("tikiz.smarthelpers", "Tikiz Smart Helpers", "1.6.1.1")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<bool> opened, moved, loose, pack, labelled, fresh, free, trace, always;

        private static readonly MethodInfo GetOpen = AccessTools.PropertyGetter(typeof(StockBox), "Open");
        private static readonly MethodInfo GetDelivered = AccessTools.PropertyGetter(typeof(StockBoxMobility), "IsAsDelivered");
        private static readonly MethodInfo SetContains = AccessTools.Method(typeof(HashSet<int>), "Contains");
        private static readonly PropertyInfo Remembered = AccessTools.Property(typeof(ShelfUnit), "Remembered");
        private static readonly PropertyInfo Version = AccessTools.Property(typeof(ShelfUnit), "DocumentVersion");

        private void Awake()
        {
            L = Logger; I = this;
            opened = Config.Entry("Helpers", "OpenedCartons", true, "Offene Kartons mitnehmen", "Take opened cartons", help: "Auch geöffnete Kartons, die auf dem Boden liegen, werden zum Auffüllen genommen oder eingelagert. Aus: Sie bleiben liegen, wie im Spiel.|Opened cartons lying on the floor are used for refilling or put away as well. Off: they stay where they are, as in the game.");
            moved = Config.Entry("Helpers", "MovedCartons", true, "Angefasste Kartons einlagern", "Put away cartons you have moved", help: "Das Spiel lässt Kartons liegen, die du einmal in der Hand hattest. Mit diesem Schalter räumen die Helfer auch sie ins Lagerregal.|The game leaves cartons on the floor once you have carried them. With this switch the helpers put those on a storage rack too.");
            loose = Config.Entry("Helpers", "LooseItems", true, "Einzelne Artikel aufsammeln", "Collect single items", help: "Einzelne Artikel, die auf dem Boden liegen, kommen ins Verkaufsregal, wenn dort Platz fehlt, sonst in einen Karton desselben Produkts im Lagerregal. Sind alle Kartons davon voll, fängt der Helfer in einem freien Fach einen neuen an.|Single items lying on the floor go onto the sales shelf if it needs them, otherwise into a carton of the same product on a storage rack. If all of its cartons are full, the helper starts a new one in a free bay.");
            pack = Config.Entry("Helpers", "PackLoose", true, "Einzelteile in Karton packen", "Pack single items into a carton", help: "Der Helfer packt alle gleichen Einzelteile im Umkreis von 3 m in einen neuen Karton und räumt den danach wie eine Lieferung ein. Jeder neue Karton kostet den normalen Preis eines leeren Kartons. Reicht das Geld nicht, bleiben die Teile liegen. Ist kein Fach frei, legt er sie von Hand in einen angebrochenen Karton im Regal. Teile für die Werkstatt bringt er dorthin, wenn er das gelernt hat.|The helper packs all single items of the same product within 3 m into a new carton and then puts it away like a delivery. Every new carton costs the normal price of an empty carton. If the money is not there, the items stay where they are. If no bay is free, he puts them by hand into a carton on a rack that still has room. Parts for the workshop he takes there, once he has learnt that.", needs: "LooseItems");
            trace = Config.Hidden("Debug", "Trace", false, "Writes to the log what the helpers do because of these rules.");
            always = Config.Hidden("Debug", "NewCartonAlways", false, "For testing: a single item always starts a new carton, as if every carton of its product were full.");
            labelled = Config.Entry("Helpers", "LabelledOnly", false, "Nur in beschriftete Fächer", "Only into labelled bays", help: "Ein Karton kommt nur in ein Fach, das schon das Etikett dieses Produkts trägt. Die Helfer legen keine neuen Fächer an.|A carton only goes into a bay that already carries the label of its product. The helpers do not start new bays.");
            fresh = Config.Entry("Helpers", "NewProducts", false, "Neue Produkte einlagern", "Put away new products too", help: "Auch Produkte, die noch in keinem Lagerregal liegen, bekommen ein Fach. Aus: wie im Spiel nur Produkte, die schon einen Platz haben.|Products that are not on any storage rack yet get a bay as well. Off: as in the game, only products that already have a place.", needs: "!LabelledOnly");
            free = Config.Entry("Helpers", "FreeEmptyBays", false, "Leere Fächer freigeben", "Free empty bays", help: "Wird ein Fach leer, verliert es nach ein paar Sekunden sein Etikett und ist frei für anderes. Solange ein Helfer einen Karton dieses Produkts trägt, bleibt das Etikett.|When a bay becomes empty it loses its label after a few seconds and is free for something else. While a helper carries a carton of that product the label stays.", needs: "!LabelledOnly");
            var h = new Harmony("tikiz.smarthelpers");
            // "Fill shelves completely" (TopUp) is gone: since game 1.4.4 the helpers top up every shelf themselves (StoreCashier.AssistantLook).
            Swap(h, "AssistantScanCartons", nameof(Rules));
            Swap(h, "TickAssistantFetch", nameof(Rules));
            Swap(h, "AssistantPlanUncover", nameof(Rules));
            Swap(h, "AssistantLook", nameof(RulesLook));
            // Our own trolley tours are gone: since game 1.6.0 the helpers learn to use the box trolley themselves. Their run follows the rules here too.
            Swap(h, "RunLoose", nameof(RulesLook));
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreCashier), "RunLoose"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRunLoose)));
                h.Patch(AccessTools.Method(typeof(StoreCashier), "RunBay"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRunBay)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRunBay)));
            }
            catch (Exception e) { L.LogWarning("Trolley runs of the helpers: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(StoreCashier), "AssistantChooseBay"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterChooseBay))); }
            catch (Exception e) { L.LogWarning("Only labelled bays not possible: " + e.Message); }
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreCashier), "IsShopStock"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterShopStock)));
                h.Patch(AccessTools.Method(typeof(StockBoxMobility), "MasterStaffStore"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeStaffStore)));
                h.Patch(AccessTools.Method(typeof(ShelfUnit), "MasterStaffPlaceUnit"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePlaceUnit)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterPlaceUnit)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(EndPlaceUnit)));
                h.Patch(AccessTools.PropertyGetter(typeof(StockBox), "IsPackage"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterIsPackage)));
                h.Patch(AccessTools.Method(typeof(StockBoxMobility), "MasterStaffTake"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeStaffTake)));
            }
            catch (Exception e) { L.LogWarning("Collecting single items not possible: " + e.Message); }
            InitCartons(h);
            InitHands(h);
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Smart Helpers ready");
        }

        private static bool On { get { return I != null && I.enabled; } }

        private static void Swap(Harmony h, string method, string rules)
        {
            try
            {
                MethodInfo m = AccessTools.Method(typeof(StoreCashier), method);
                if (m == null || GetOpen == null || GetDelivered == null) { L.LogWarning("Helper rules: " + method + " not found"); return; }
                h.Patch(m, transpiler: new HarmonyMethod(typeof(Plugin), rules));
            }
            catch (Exception e) { L.LogWarning("Helper rules for " + method + " not possible: " + e.Message); }
        }

        // The questions the game asks about a carton go through the settings: is it open, is it as delivered
        private static IEnumerable<CodeInstruction> Rules(IEnumerable<CodeInstruction> code) { return Through(code, false); }

        // Where the helper decides what to put away there is a third one: has its product a place on a rack already
        private static IEnumerable<CodeInstruction> RulesLook(IEnumerable<CodeInstruction> code) { return Through(code, true); }

        private static IEnumerable<CodeInstruction> Through(IEnumerable<CodeInstruction> code, bool place)
        {
            MethodInfo open = AccessTools.Method(typeof(Plugin), nameof(IsOpen)), delivered = AccessTools.Method(typeof(Plugin), nameof(AsDelivered)), placed = AccessTools.Method(typeof(Plugin), nameof(HasPlace));
            foreach (CodeInstruction c in code)
            {
                if (c.Calls(GetOpen)) { c.opcode = OpCodes.Call; c.operand = open; }
                else if (c.Calls(GetDelivered)) { c.opcode = OpCodes.Call; c.operand = delivered; }
                else if (place && SetContains != null && c.Calls(SetContains)) { c.opcode = OpCodes.Call; c.operand = placed; }
                yield return c;
            }
        }

        private static bool IsOpen(StockBox box) { return box.Open && !(On && (box.IsPackage ? loose.Value : opened.Value)); }

        private static bool AsDelivered(StockBoxMobility carton) { return carton.IsAsDelivered || (On && moved.Value); }

        // Single items and opened cartons are carried by hand, the trolley only takes closed cartons and parcels
        private static bool BeforeRunLoose(StockBoxMobility carton) { return !On || carton == null || carton.Box == null || (!carton.Box.IsPackage && !carton.Box.Open); }

        // "Only into labelled bays": on a trolley run too, a carton is only taken along when a bay with its label is free
        private static readonly FieldInfo BaysKept = AccessTools.Field(typeof(StoreCashier), "runBaysKept");
        // Only looked at before the game (or the storage plan) takes the bay out of its list, and refused afterwards: two mods that both take it would use up the same bay twice
        private static void BeforeRunBay(StoreCashier __instance, int part, out bool __state)
        {
            __state = !On || !labelled.Value || BaysKept == null || !(BaysKept.GetValue(__instance) is HashSet<int> kept) || kept.Contains(part);
        }

        private static void AfterRunBay(bool __state, ref bool __result) { if (!__state) __result = false; }

        private static bool HasPlace(HashSet<int> set, int part) { return set.Contains(part) || (On && fresh.Value && !labelled.Value); }

        // No new bays: only a bay that already carries the label of this product counts.
        // And a single item gets no bay of its own: it is carried to a carton of its product that still has room.
        private static void AfterChooseBay(StockBox box, int part, ref ShelfUnit best, ref int bestBay, ref bool __result)
        {
            if (!On) return;
            try
            {
                if (box != null && box.IsPackage)
                {
                    __result = false; best = null; bestBay = -1;
                    if (!loose.Value) return;
                    StockBoxMobility into = always.Value ? null : Room(part);
                    if (into != null)
                    {
                        best = ShelfUnit.Find(into.StorageRackId); bestBay = into.StorageSlot;
                        __result = best != null;
                        return;
                    }
                    // Every carton of this product is full: a new carton is started in a free bay
                    __result = FreeBay(part, box, out best, out bestBay);
                    return;
                }
                if (__result && labelled.Value && best != null && best.RememberedPartId(bestBay) != part) { __result = false; best = null; bestBay = -1; }
            }
            catch (Exception e) { if (trace.Value) L.LogInfo("bay: " + e.Message); }
        }

        // The fullest carton of this product on a storage rack that can still take one more
        private static StockBoxMobility Room(int part)
        {
            StockBoxMobility pick = null;
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || !m.IsOnStorageRack || m.IsCarried || m.IsStaffCarried || m.Box == null || !m.Box.IsDocumentReady) continue;
                StockBox b = m.Box;
                if (b.IsPackage || b.IsFlatPack || b.IsComponentParcel || b.ContentsPartId != part || b.Definition == null || b.Contents == null) continue;
                if (b.Count >= b.Definition.CapacityFor(b.Contents)) continue;
                if (pick == null || b.Count > pick.Box.Count) pick = m;
            }
            return pick;
        }

        // Any carton of this product: a new one will be of the same kind
        private static StockBoxMobility Template(int part)
        {
            StockBoxMobility pick = null;
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || m.Box == null || !m.Box.IsDocumentReady) continue;
                StockBox b = m.Box;
                if (b.IsPackage || b.IsFlatPack || b.IsComponentParcel || b.ContentsPartId != part || b.Definition == null) continue;
                if (pick == null || (m.IsOnStorageRack && !pick.IsOnStorageRack)) pick = m;
            }
            return pick;
        }

        // A free bay for a new carton of this product: one with its label first, then one without a label, as near to its other cartons as possible.
        // Bays that carry the label of another product are left alone.
        private static bool FreeBay(int part, StockBox single, out ShelfUnit best, out int bestBay)
        {
            best = null; bestBay = -1;
            StockBoxMobility like = Template(part);
            // No carton of this product left in the shop: the single item itself says which kind of carton it belongs in
            var shape = like != null ? like.Box.Definition : single != null ? single.Definition : null;
            if (shape == null) return false;
            Vector3 home = like != null ? like.transform.position : single.transform.position;
            var kind = like != null ? like.Box.Contents : single.Contents;
            // "No other rack when the planned one is full" of the storage plan: the finished carton would not be put into a rack without a plan
            bool planned = kind != null && AppDomain.CurrentDomain.GetData("tikiz.storageplan.strict") is bool strict && strict && RackPlan.AnyFor(kind.Category);
            int rank = 9; float near = float.MaxValue;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.cartonStorage || !u.HasStateAuthority) continue;
                if (kind != null && !(planned ? RackPlan.Has(RackPlan.Of(u.InstanceId), kind.Category) : RackPlan.Allows(u.InstanceId, kind.Category))) continue;
                for (int i = 0; i < u.Definition.SlotCount && i < 32; i++)
                {
                    if (StockBoxMobility.OnStorageRack(u.InstanceId, i) != null || !StockBoxMobility.FitsStorageSlot(shape, u.Definition, i)) continue;
                    int label = u.RememberedPartId(i);
                    int r = label == part ? 0 : label == 0 && !labelled.Value ? 1 : 9;
                    if (r == 9) continue;
                    float d = (u.transform.TransformPoint(u.Definition.slots[i].localPosition) - home).sqrMagnitude;
                    if (r < rank || (r == rank && d < near)) { rank = r; near = d; best = u; bestBay = i; }
                }
            }
            return best != null;
        }

        private static readonly PropertyInfo NextBox = AccessTools.Property(typeof(StockBoxSpawner), "NextBoxId");

        // A new carton of the same kind in this bay, with one piece in it
        private static bool NewCarton(int part, StockBox single, int rackId, int bay, out StockBoxMobility carton)
        {
            carton = null;
            StockBoxMobility like = Template(part);
            ShelfUnit rack = ShelfUnit.Find(rackId);
            StockBoxSpawner spawner = SceneLookup.First<StockBoxSpawner>();
            var shape = like != null ? like.Box.Definition : single != null ? single.Definition : null;
            if (shape == null || rack == null || rack.Definition == null || spawner == null || NextBox == null || bay < 0 || bay >= rack.Definition.SlotCount) return false;
            Vector3 at = rack.transform.TransformPoint(rack.Definition.slots[bay].localPosition + Vector3.up * 0.1f);
            if (!spawner.MasterSpawnDelivered(shape.stockBoxId, part, 1, at, rack.transform.rotation)) return false;
            int id = Convert.ToInt32(NextBox.GetValue(spawner, null));
            foreach (StockBoxMobility m in UnityEngine.Object.FindObjectsByType<StockBoxMobility>(FindObjectsSortMode.None))
                if (m != null && m.Box != null && m.Box.BoxId == id) { carton = m; break; }
            if (carton != null && !carton.MasterRestoreRack(rackId, bay)) carton = null;
            return true;
        }

        // Single items the workshop is waiting for: a part an open repair still lacks, or one the branch manager needs for a PC.
        // Spare parts are delivered as single items. The helpers leave those where they lie, they are not stock for the shelves.
        private static readonly HashSet<int> reserved = new HashSet<int>();
        private static readonly List<RepairJob> jobsNow = new List<RepairJob>();
        private static float reservedAt = -100f;

        private static bool ForWorkshop(int part)
        {
            if (part == 0) return false;
            if (Time.unscaledTime - reservedAt > 2f)
            {
                reservedAt = Time.unscaledTime;
                reserved.Clear();
                try
                {
                    if (Time.unscaledTime - Shared.WantsAt < 600f) foreach (int id in Shared.Wants) reserved.Add(id);   // she writes it every few seconds, less often while she works at a bench
                    foreach (KeyValuePair<int, int[]> q in Shared.Needs) foreach (int id in q.Value) reserved.Add(id);
                    ShopProgress shop = SceneLookup.First<ShopProgress>();
                    if (shop != null && shop.IsReady)
                    {
                        shop.CopyRepairs(jobsNow);
                        // All jobs together: with one in the storage and three jobs that need it, two more are still missing
                        var sum = new Dictionary<int, int>();
                        foreach (RepairJob j in jobsNow)
                        {
                            if (!j.InHand) continue;
                            foreach (KeyValuePair<int, int> q in shop.RequiredJobParts(j))
                            {
                                int free = shop.AvailablePartCount(q.Key, PartCondition.New), own = shop.AvailablePartCount(q.Key, PartCondition.New, j.Id);
                                sum.TryGetValue(q.Key, out int before);
                                sum[q.Key] = before + Math.Max(0, shop.NeededWorkshopPart(j, q.Key) - Math.Max(0, own - free));
                            }
                        }
                        foreach (KeyValuePair<int, int> q in sum) if (q.Value > shop.AvailablePartCount(q.Key, PartCondition.New)) reserved.Add(q.Key);
                    }
                }
                catch (Exception e) { if (trace.Value) L.LogInfo("workshop parts: " + e.Message); }
            }
            return reserved.Contains(part);
        }

        // A helper who has learned to carry parts brings a single part, as it was delivered, to the workshop storage himself (since game 1.6.0).
        // The same questions as in StoreCashier.AssistantMayFetchParts. Such a part is no stock for the shelves.
        private static readonly MethodInfo RunsParts = AccessTools.PropertyGetter(typeof(StoreCashier), "RunsParts"), HelperWorks = AccessTools.PropertyGetter(typeof(StoreCashier), "AssistantWorking");
        private static bool runner;
        private static float runnerAt = -100f;

        private static IEnumerable<StoreCashier> Staff()
        {
            StoreCareer c = StoreCareer.Instance;
            if (c == null) yield break;
            if (c.Cashier != null) yield return c.Cashier;
            if (c.SecondStaff != null) yield return c.SecondStaff;
        }

        private static bool Runner()
        {
            if (Time.unscaledTime - runnerAt > 1f)
            {
                runnerAt = Time.unscaledTime;
                runner = false;
                try
                {
                    if (RunsParts != null && HelperWorks != null)
                        foreach (StoreCashier s in Staff()) if (s.IsReady && (bool)HelperWorks.Invoke(s, null) && (bool)RunsParts.Invoke(s, null)) { runner = true; break; }
                }
                catch (Exception e) { if (trace.Value) L.LogInfo("parts runner: " + (e.InnerException ?? e).Message); }
            }
            return runner;
        }

        private static bool ForRunner(StockBoxMobility m, StockBox box)
        {
            if (m == null || box.Count != 1 || !m.IsAsDelivered || !Runner()) return false;
            ShopProgress shop = SceneLookup.First<ShopProgress>();
            return shop != null && shop.CanDepositNewParts(box.ContentsPartId, 1, out _);
        }

        // Single items count as stock the helpers may handle
        private static void AfterShopStock(StockBox box, ref bool __result)
        {
            if (__result || !On || !loose.Value || box == null) return;
            try { __result = box.IsPackage && !box.IsFlatPack && !box.IsComponentParcel && box.StockCondition == PcStore.Shop.PartCondition.New && !ForWorkshop(box.ContentsPartId) && !Shared.IsTaken(box.BoxId) && !ForRunner(box.GetComponent<StockBoxMobility>(), box); }
            catch (Exception) { }
        }

        // The game lets a helper fill a sales shelf only out of a carton. While he fills it out of a single item, that item counts as one.
        private static bool placing;

        private static void BeforePlaceUnit(StockBox source)
        {
            try { placing = On && loose.Value && source != null && source.IsPackage; } catch (Exception) { placing = false; }
        }

        private static void AfterPlaceUnit(ShelfUnit __instance, int slotIndex, int partId, bool __result)
        {
            if (placing && trace.Value) L.LogInfo("single item " + partId + (__result ? " onto shelf " : " not onto shelf ") + __instance.InstanceId + " place " + slotIndex);
        }

        private static Exception EndPlaceUnit(Exception __exception) { placing = false; return __exception; }

        private static void AfterIsPackage(ref bool __result) { if (placing) __result = false; }

        // A single item is not put into a bay: its content goes into the carton that lies there.
        // The helper is then left with an empty wrapper, and the game itself throws that away.
        private static bool BeforeStaffStore(StockBoxMobility __instance, int rackId, int bay, ref bool __result)
        {
            try
            {
                StockBox box = __instance.Box;
                if (!On || box == null || !box.IsPackage) return true;
                __result = false;
                if (!__instance.HasStateAuthority || !__instance.IsStaffCarried) return false;
                StockBoxMobility into = StockBoxMobility.OnStorageRack(rackId, bay);
                int part = box.ContentsPartId, moved = 0;
                bool started = false;
                if (into == null && box.Count > 0 && NewCarton(part, box, rackId, bay, out into)) { box.MasterTakeOne(); moved++; started = true; }
                while (into != null && into.Box != null && box.Count > 0 && into.Box.MasterPutOne(part) && box.MasterTakeOne()) moved++;
                if (trace.Value) L.LogInfo("single item " + part + ": " + moved + (started ? " into a new carton in rack " : " into the carton in rack ") + rackId + " bay " + bay + (started && into == null ? " (carton not placed)" : ""));
                return false;
            }
            catch (Exception e) { if (trace.Value) L.LogInfo("store: " + e.Message); return true; }
        }

        // ---------------------------------------------------------------- Single items into a new carton
        // The helper reaches a single item and would take it in his hand. Instead he packs it, and every single item of the same product
        // lying around it, into a new carton of the product's own kind. The carton costs what an empty carton costs in the shop.
        // The packing happens one frame later, so the game can finish its own step with the item still there.
        private static readonly List<StockBox> packQueue = new List<StockBox>();

        private static bool BeforeStaffTake(StockBoxMobility __instance, ref bool __result)
        {
            try
            {
                if (!On || !loose.Value || !pack.Value) return true;
                StockBox b = __instance.Box;
                if (b == null || !b.IsDocumentReady || !b.IsPackage || b.IsFlatPack || b.IsComponentParcel || b.StockCondition != PcStore.Shop.PartCondition.New) return true;
                if (Shared.IsTaken(b.BoxId)) { __result = false; return false; }   // the branch manager has just taken it out of the stock or is walking to it
                if (ForRunner(__instance, b)) return true;   // he carries it to the workshop storage
                if (ForWorkshop(b.ContentsPartId)) { __result = false; return false; }   // a spare part the workshop waits for stays where it is
                // No free bay for a new carton, but room in one of its cartons on a rack: he carries it there, or onto the shelf, by hand
                if (!always.Value && Room(b.ContentsPartId) != null && !FreeBay(b.ContentsPartId, b, out _, out _)) return true;
                if (!packQueue.Contains(b)) packQueue.Add(b);
                __result = false;
                return false;
            }
            catch (Exception e) { if (trace.Value) L.LogInfo("pack: " + e.Message); return true; }
        }

        // What an empty carton costs in the shop. The game sells only some kinds empty (in build 27149238 only the large one, $2):
        // a kind without its own price costs what the dearest empty carton on sale costs
        private static long CartonPrice(PcStore.Parts.StockBoxDefinition kind, StockBox any)
        {
            if (kind.emptyBoxPriceCents > 0) return kind.emptyBoxPriceCents;
            long best = 0;
            try
            {
                var cat = any.BoxCatalog;
                if (cat != null)
                    for (int id = 1; id <= 32; id++)
                    {
                        var b = cat.GetOrNull(id);
                        if (b != null && !b.flatPackOnly && b.emptyBoxPriceCents > best) best = b.emptyBoxPriceCents;
                    }
            }
            catch (Exception) { }
            return best;
        }

        private static void Pack(StockBox first)
        {
            if (first == null || first.Object == null || !first.Object.IsValid || !first.HasStateAuthority || !first.IsDocumentReady) return;
            StockBoxMobility m0 = first.GetComponent<StockBoxMobility>();
            if (m0 == null || m0.IsCarried || m0.IsStaffCarried || m0.IsOnStorageRack) return;
            int part = first.ContentsPartId;
            var kind = first.Definition; var what = first.Contents;
            if (part == 0 || kind == null || what == null || ForWorkshop(part) || Shared.IsTaken(first.BoxId) || ForRunner(m0, first)) return;
            int cap = kind.CapacityFor(what);
            if (cap <= 0) return;
            Vector3 at = m0.transform.position;
            var take = new List<StockBoxMobility> { m0 };
            int count = Math.Max(1, first.Count);
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || m == m0 || m.Box == null || !m.Box.IsDocumentReady || !m.HasStateAuthority) continue;
                if (m.IsCarried || m.IsStaffCarried || m.IsFalling || m.IsRiding || m.IsOnStorageRack || m.IsPackedInRack) continue;
                StockBox b = m.Box;
                if (!b.IsPackage || b.IsFlatPack || b.IsComponentParcel || b.ContentsPartId != part || b.StockCondition != PcStore.Shop.PartCondition.New || b.Count <= 0) continue;
                if (StoreCareer.Instance != null && StoreCareer.Instance.Business != null && StoreCareer.Instance.Business.KeepsForCollection(m)) continue;
                if ((m.transform.position - at).sqrMagnitude > 9f || count + b.Count > cap || Shared.IsTaken(b.BoxId) || ForRunner(m, b)) continue;
                take.Add(m); count += b.Count;
            }
            ShopProgress shop = SceneLookup.First<ShopProgress>();
            StockBoxSpawner spawner = SceneLookup.First<StockBoxSpawner>();
            if (shop == null || spawner == null) return;
            long price = CartonPrice(kind, first);
            if (price > 0 && !shop.MasterDebit(price, "stock_and_delivery")) { if (trace.Value) L.LogInfo("single items " + part + ": no money for a carton"); return; }
            if (!spawner.MasterSpawnDelivered(kind.stockBoxId, part, count, at + Vector3.up * 0.05f, Quaternion.Euler(0f, m0.transform.eulerAngles.y, 0f)))
            {
                L.LogWarning("Could not make a carton for " + part + " (" + price / 100.0 + " paid)");
                return;
            }
            foreach (StockBoxMobility m in take) m.Runner.Despawn(m.Object);
            L.LogInfo(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} single items of {1} packed into a new carton for {2:0.00}", count, part, price / 100.0));
        }

        // ---------------------------------------------------------------- Empty bays lose their label
        private float sweepNext;
        private readonly Dictionary<long, float> emptySince = new Dictionary<long, float>();
        private readonly HashSet<int> carried = new HashSet<int>();

        private void Update()
        {
            if (packQueue.Count > 0)
            {
                var todo = packQueue.ToArray(); packQueue.Clear();
                foreach (StockBox b in todo) { try { Pack(b); } catch (Exception e) { L.LogWarning("Packing single items: " + e.Message); } }
            }
            if (Time.unscaledTime < sweepNext) return;
            sweepNext = Time.unscaledTime + 1f;
            try { MergeCartons(); } catch (Exception e) { L.LogWarning("Putting cartons together: " + e.Message); }
            if (!free.Value || labelled.Value || Remembered == null || Version == null) { emptySince.Clear(); return; }
            try
            {
                carried.Clear();
                foreach (CarriedObject o in CarriedObject.All())
                    if (o is StockBoxMobility m && m.Box != null && m.Box.IsDocumentReady && (m.IsStaffCarried || (m.IsRiding && m.RiddenTrolley != null && m.RiddenTrolley.IsStaffBox(m)))) carried.Add(m.Box.ContentsPartId);
                foreach (ShelfUnit u in ShelfUnit.All())
                {
                    if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.cartonStorage || !u.HasStateAuthority) continue;
                    for (int i = 0; i < u.Definition.SlotCount && i < 32; i++)
                    {
                        long key = (long)u.InstanceId * 64L + i;
                        int label = StockBoxMobility.OnStorageRack(u.InstanceId, i) == null ? u.RememberedPartId(i) : 0;
                        if (label == 0) { emptySince.Remove(key); continue; }
                        if (!emptySince.TryGetValue(key, out float since)) { emptySince[key] = Time.unscaledTime; continue; }
                        if (Time.unscaledTime - since < 4f || carried.Contains(label)) continue;
                        Forget(u, i);
                        if (trace.Value) L.LogInfo("bay freed: rack " + u.InstanceId + " bay " + i + " (was " + label + ")");
                        emptySince.Remove(key);
                    }
                }
            }
            catch (Exception e) { sweepNext = Time.unscaledTime + 30f; L.LogWarning("Freeing bays: " + e.Message); }
        }

        // The same as the game does when the player removes a label by hand
        private static void Forget(ShelfUnit u, int slot)
        {
            object labels = Remembered.GetValue(u, null);
            labels.GetType().GetMethod("Set", new[] { typeof(int), typeof(int) }).Invoke(labels, new object[] { slot, 0 });
            Version.SetValue(u, (int)Version.GetValue(u, null) + 1, null);
        }
    }
}
