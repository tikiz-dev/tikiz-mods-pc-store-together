using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.SmartHelpers
{
    // Part-full cartons first.
    // The game takes the carton with the least in it from a storage rack, but a delivery carton on the floor always comes first.
    // So a full delivery carton is opened while a half one waits on the rack, and the rest goes back as a second half carton.
    // Here a helper takes the smallest carton of a product, wherever it is, and part-full cartons of the same product on the racks
    // are put together: the oldest one is filled up out of the newest ones, an emptied carton is thrown away as the game does.
    public sealed partial class Plugin
    {
        private static ConfigEntry<bool> merge;
        private static readonly AccessTools.FieldRef<StoreCashier, Dictionary<int, StockBoxMobility>> RackByPart = Field("assistantRackByPart");
        private readonly Dictionary<int, List<StockBox>> partFull = new Dictionary<int, List<StockBox>>();

        private static AccessTools.FieldRef<StoreCashier, Dictionary<int, StockBoxMobility>> Field(string name)
        {
            try { return AccessTools.FieldRefAccess<StoreCashier, Dictionary<int, StockBoxMobility>>(name); } catch (Exception) { return null; }
        }

        private void InitCartons(Harmony h)
        {
            merge = Config.Entry("Helpers", "PartFullFirst", true, "Angebrochene Kartons zuerst", "Part-full cartons first", help: "Zum Auffüllen nehmen die Helfer zuerst den angebrochenen Karton, auch wenn ein voller Lieferkarton auf dem Boden steht. Liegen im Lagerregal mehrere angebrochene Kartons desselben Produkts, wird der älteste aus den anderen aufgefüllt, ein leerer Karton kommt weg. So gibt es von jedem Produkt höchstens einen angebrochenen Karton.|For refilling the helpers take the part-full carton first, even if a full delivery carton stands on the floor. If a storage rack holds several part-full cartons of the same product, the oldest one is filled up out of the others and an empty carton is thrown away. So there is at most one part-full carton of each product.");
            try
            {
                if (RackByPart == null) { L.LogWarning("Part-full cartons first: rack list not found"); return; }
                h.Patch(AccessTools.Method(typeof(StoreCashier), "AddAssistantPlan"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeAddPlan)));
            }
            catch (Exception e) { L.LogWarning("Part-full cartons first not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(StoreCashier), "AddRunPick"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeAddRunPick))); }
            catch (Exception e) { L.LogWarning("Part-full cartons first on trolley runs not possible: " + e.Message); }
        }

        // A refill out of a carton on the floor: if a carton of the same product on a storage rack holds less, that one is taken
        private static void BeforeAddPlan(StoreCashier __instance, ref StockBoxMobility carton, int job)
        {
            if (job == 1) PartFullFirst(__instance, ref carton);
        }

        // The same on a trolley run: the part-full carton comes along for the refill, as the game does it when none stands on the floor.
        // A carton that already belongs to the run stays with it.
        private static readonly MethodInfo InRun = AccessTools.Method(typeof(StoreCashier), "RunOwns"), FreeForRun = AccessTools.Method(typeof(StoreCashier), "RunFree");
        private static void BeforeAddRunPick(StoreCashier __instance, ref StockBoxMobility carton, int kind, ref bool covered)
        {
            if (kind != 1 || InRun == null || FreeForRun == null || carton == null || carton.IsOnStorageRack) return;
            try
            {
                if ((bool)InRun.Invoke(__instance, new object[] { carton })) return;
                StockBoxMobility small = carton;
                if (!PartFullFirst(__instance, ref small) || !(bool)FreeForRun.Invoke(__instance, new object[] { small, Time.timeAsDouble })) return;
                carton = small; covered = false;
            }
            catch (Exception e) { if (trace.Value) L.LogInfo("trolley run: " + (e.InnerException ?? e).Message); }
        }

        private static bool PartFullFirst(StoreCashier __instance, ref StockBoxMobility carton)
        {
            if (!On || !merge.Value || carton == null || carton.IsOnStorageRack) return false;
            try
            {
                StockBox box = carton.Box;
                if (box == null || box.IsPackage || box.ContentsPartId == 0) return false;
                Dictionary<int, StockBoxMobility> racks = RackByPart(__instance);
                if (racks == null || !racks.TryGetValue(box.ContentsPartId, out StockBoxMobility small) || small == null || small == carton || small.Box == null) return false;
                // An untouched delivery carton waits as long as a carton on the rack is part-full, even if that one holds more
                // (delivery cartons are often smaller). Otherwise the one with less in it comes first.
                bool untouched = carton.IsAsDelivered && !box.Open;
                bool partFull = small.Box.Definition != null && small.Box.Contents != null && small.Box.Count < small.Box.Definition.CapacityFor(small.Box.Contents);
                if (untouched ? !partFull : small.Box.Count >= box.Count) return false;
                if (trace.Value) L.LogInfo("refill out of the rack carton with " + small.Box.Count + " instead of the floor carton with " + box.Count + (untouched ? " (untouched delivery)" : "") + " (" + box.ContentsPartId + ")");
                carton = small;
                return true;
            }
            catch (Exception e) { if (trace.Value) L.LogInfo("part-full first: " + e.Message); return false; }
        }

        // Every second: part-full cartons of one product on the racks are put together, the oldest (lowest box number) is filled first
        private void MergeCartons()
        {
            if (!merge.Value) return;
            foreach (List<StockBox> l in partFull.Values) l.Clear();
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || m.Object == null || !m.Object.IsValid || !m.HasStateAuthority || !m.IsOnStorageRack) continue;
                if (m.IsCarried || m.IsStaffCarried || m.IsFalling || m.IsRiding || m.IsPackedInRack) continue;
                StockBox b = m.Box;
                if (b == null || !b.IsDocumentReady || b.Open || b.IsPackage || b.IsFlatPack || b.IsComponentParcel || b.IsReturnedStock) continue;
                if (b.StockCondition != PartCondition.New || b.ContentsPartId == 0 || b.Count <= 0 || b.Definition == null || b.Contents == null) continue;
                if (b.Count >= b.Definition.CapacityFor(b.Contents) || Shared.IsTaken(b.BoxId)) continue;
                if (!partFull.TryGetValue(b.ContentsPartId, out List<StockBox> list)) partFull[b.ContentsPartId] = list = new List<StockBox>();
                list.Add(b);
            }
            foreach (KeyValuePair<int, List<StockBox>> q in partFull)
            {
                List<StockBox> l = q.Value;
                if (l.Count < 2) continue;
                l.Sort((x, y) => x.BoxId.CompareTo(y.BoxId));
                int into = 0, from = l.Count - 1, moved = 0, emptied = 0;
                while (into < from)
                {
                    StockBox a = l[into], b = l[from];
                    int cap = a.Definition.CapacityFor(a.Contents);
                    while (a.Count < cap && b.Count > 0)
                    {
                        if (!a.MasterPutOne(q.Key)) break;
                        if (!b.MasterTakeOne()) { a.MasterTakeOne(); break; }
                        moved++;
                    }
                    if (b.Count <= 0)
                    {
                        StockBoxMobility gone = b.GetComponent<StockBoxMobility>();
                        if (gone != null && gone.Object != null && gone.Object.IsValid) { gone.Runner.Despawn(gone.Object); emptied++; }
                        from--;
                    }
                    else if (a.Count >= cap) into++;
                    else break;   // the game refused a piece, leave the rest as it is
                }
                if (moved > 0) L.LogInfo("Part-full cartons of " + q.Key + " put together: " + moved + " moved, " + emptied + " empty carton(s) away");
            }
        }
    }
}
