using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.BranchManager
{
    // Parts from the shop's own stock. Before a missing part is ordered she looks whether it lies in a carton in the storage
    // or on a sales shelf, and takes it from there: one unit comes out as a single item, the way the game hands one to a player,
    // and she carries it to the workshop storage like any delivered part.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> fromStock;
        private float pullNext;
        private string pullTold = "";
        private static readonly MethodInfo SetShelfSlot = AccessTools.Method(typeof(ShelfUnit), "SetSlot");
        private static readonly PropertyInfo ShelfVersion = AccessTools.Property(typeof(ShelfUnit), "DocumentVersion");

        private void InitFromStock()
        {
            fromStock = Config.Entry("Orders", "FromStock", true, "Teile zuerst aus dem eigenen Bestand", "Parts from your own stock first", group: "4|Teile und Ware bestellen|Ordering parts and stock",
                help: "Fehlt der Werkstatt ein Teil, das im Lager oder im Verkaufsregal liegt, holt sie es von dort, statt es zu bestellen. Erst was dann noch fehlt, wird bestellt.|If the workshop lacks a part that lies in the storage or on a sales shelf, she fetches it from there instead of ordering it. Only what is still missing after that is ordered.");
        }

        private static bool StockCarton(StockBoxMobility m, int part)
        {
            if (m == null || m.Box == null || m.Object == null || !m.Object.IsValid || !m.HasStateAuthority) return false;
            StockBox b = m.Box;
            if (!b.IsDocumentReady || b.IsPackage || b.IsFlatPack || b.IsComponentParcel || b.StockCondition != PartCondition.New || b.ContentsPartId != part || b.Count <= 0) return false;
            return !m.IsCarried && !m.IsStaffCarried && !m.IsFalling && !m.IsRiding && !Stock.ForCollection(m);
        }

        private static bool SalesShelf(ShelfUnit shelf)
        {
            return shelf != null && shelf.Object != null && shelf.Object.IsValid && shelf.HasStateAuthority && shelf.IsDocumentReady && shelf.Definition != null
                && !shelf.Definition.customPcDisplay && !shelf.Definition.cartonStorage && shelf.Definition.slots != null;
        }

        // How many units of a part the shop has as stock: in cartons and on the sales shelves. Counted every two seconds at most.
        private readonly Dictionary<int, int> stockSeen = new Dictionary<int, int>();
        private float stockSeenAt = -100f;

        private int InStock(int part)
        {
            if (Time.unscaledTime - stockSeenAt > 2f) { stockSeen.Clear(); stockSeenAt = Time.unscaledTime; }
            if (stockSeen.TryGetValue(part, out int seen)) return seen;
            int n = 0;
            // cartons an accepted business order needs are not taken for the workshop
            if (!BizKeeps(part)) foreach (StockBoxMobility m in SceneBoxes()) if (StockCarton(m, part)) n += m.Box.Count;
            foreach (ShelfUnit shelf in SceneSet<ShelfUnit>.Active)
            {
                if (!SalesShelf(shelf)) continue;
                for (int i = 0; i < shelf.Definition.slots.Length; i++) if (shelf.SlotPartId(i) == part) n += shelf.SlotCount(i);
            }
            stockSeen[part] = n;
            return n;
        }

        // What an order would ask for, less what the shop's own stock covers. Those units she fetches herself.
        private Dictionary<int, int> NotInStock(Dictionary<int, int> what)
        {
            if (fromStock == null || !fromStock.Value || !parcels.Value || what.Count == 0) return what;
            var rest = new Dictionary<int, int>();
            foreach (KeyValuePair<int, int> q in what)
            {
                int n = q.Value - InStock(q.Key);
                if (n > 0) rest[q.Key] = n;
            }
            return rest;
        }

        // Everything the workshop lacks right now and nobody has ordered: for the jobs, for the bought PCs and for PCs built for sale
        private Dictionary<int, int> Lacking()
        {
            var all = new Dictionary<int, int>();
            if (orderParts.Value) foreach (KeyValuePair<int, int> q in MissingRaw()) Add(all, q.Key, q.Value);
            if (engine != null && orderPlan.Value && (ownPcs.Value || buildOwn.Value))
            {
                Wanted();
                List<Dictionary<int, int>> sets = wantedRaw;
                if (sets.Count > 0) foreach (KeyValuePair<int, int> q in sets[sets.Count - 1]) Add(all, q.Key, q.Value);
            }
            if (engine != null && buildOwn.Value) foreach (KeyValuePair<int, int> q in OwnNeeds()) Add(all, q.Key, q.Value);
            return all;
        }

        // A part the workshop lacks lies in the shop's stock: she goes and takes it. Looked at every few seconds, not at every step.
        private bool PullFromStock(ShopProgress s)
        {
            if (fromStock == null || !fromStock.Value || !parcels.Value || !canCarry || Time.time < pullNext) return false;
            pullNext = Time.time + 6f;
            if (Rack() == null) return false;
            Dictionary<int, int> lacking = Lacking();
            if (lacking.Count > 0)
            {
                string line = "";
                foreach (KeyValuePair<int, int> q in lacking) line += (line.Length > 0 ? ", " : "") + q.Value + "x " + q.Key + " (in stock " + InStock(q.Key) + ")";
                if (line != pullTold) { pullTold = line; L.LogInfo("From stock: the workshop lacks " + (line.Length > 300 ? line.Substring(0, 300) : line)); }   // once per change, for reports
            }
            foreach (KeyValuePair<int, int> q in lacking)
            {
                if (Later(-50000 - q.Key)) continue;
                PartDefinition p = s.Parts.GetOrNull(q.Key);
                if (p == null || !s.CanDepositNewParts(q.Key, 1, out _)) continue;
                if (!Source(q.Key, out StockBoxMobility carton, out ShelfUnit shelf, out int slot)) { if (InStock(q.Key) > 0) L.LogInfo("From stock: no way to the stock of part " + q.Key); continue; }
                NotNow(-50000 - q.Key, 30f);
                Begin(TakeFromStock(q.Key, q.Value, p.displayName), T("holt ein Teil aus dem Bestand", "fetches a part from the stock"));
                return true;
            }
            return false;
        }

        // Where a unit of the part lies: a carton first (the storage), then a sales shelf. The nearest she can walk to.
        private bool Source(int part, out StockBoxMobility carton, out ShelfUnit shelf, out int slot)
        {
            carton = null; shelf = null; slot = -1;
            float near = float.MaxValue;
            foreach (StockBoxMobility m in SceneBoxes())
            {
                if (BizKeeps(part)) break;
                if (!StockCarton(m, part)) continue;
                float d = (m.transform.position - body.transform.position).sqrMagnitude;
                if (d < near && Spot(m.transform.position, m.transform, out _)) { near = d; carton = m; }
            }
            if (carton != null) return true;
            foreach (ShelfUnit u in SceneSet<ShelfUnit>.Active)
            {
                if (!SalesShelf(u)) continue;
                for (int i = 0; i < u.Definition.slots.Length; i++)
                {
                    if (u.SlotPartId(i) != part || u.SlotCount(i) <= 0) continue;
                    float d = (u.transform.position - body.transform.position).sqrMagnitude;
                    if (d < near && Spot(u.transform.position, u.transform, out _)) { near = d; shelf = u; slot = i; }
                    break;
                }
            }
            return shelf != null;
        }

        private IEnumerator TakeFromStock(int part, int want, string name)
        {
            Steps(T("geht zum Bestand", "walks to the stock"), T("nimmt das Teil heraus", "takes the part out"));
            if (!Source(part, out StockBoxMobility carton, out ShelfUnit shelf, out int slot)) yield break;
            Transform at = carton != null ? carton.transform : shelf.transform;
            yield return WalkTo(at.position, at);
            if (!arrived) yield break;
            stepAt = 1;
            yield return 0.8f;
            StockBoxSpawner spawner = SceneLookup.First<StockBoxSpawner>();
            if (spawner == null || body == null) yield break;
            int got = 0;
            StockBoxMobility first = null;
            for (int i = 0; i < Math.Min(want, 8); i++)
            {
                // the source again each time: the carton may be empty by now, somebody may have bought the last one
                bool fromCarton = carton != null && StockCarton(carton, part);
                bool fromShelf = !fromCarton && shelf != null && SalesShelf(shelf) && shelf.SlotPartId(slot) == part && shelf.SlotCount(slot) > 0;
                if (!fromCarton && !fromShelf) break;
                // the single item first, then the unit leaves the stock: if the item cannot be made, the stock is unchanged
                // laid down where she stands, a little behind her: in front of her is the shelf or the carton, and there she could not pick them up again
                Vector3 put = body.transform.position - body.transform.forward * 0.3f + body.transform.right * (0.18f * (i % 3 - 1)) + Vector3.up * (0.03f + 0.14f * (i / 3));
                if (!spawner.MasterSpawnPlacedPackage(part, put, body.transform.rotation, out StockBox item) || item == null) { L.LogInfo("From stock: no single item for part " + part); break; }
                bool taken = false;
                try
                {
                    if (fromCarton) taken = carton.Box.MasterTakeOne();
                    else
                    {
                        SetShelfSlot.Invoke(shelf, new object[] { slot, part, shelf.SlotCount(slot) - 1 });
                        ShelfVersion.SetValue(shelf, Convert.ToInt32(ShelfVersion.GetValue(shelf, null)) + 1, null);
                        taken = true;
                    }
                }
                catch (Exception e) { L.LogInfo("From stock: " + (e.InnerException ?? e).Message); }
                if (!taken) { item.Runner.Despawn(item.Object); break; }
                StockBoxMobility mob = item.GetComponent<StockBoxMobility>();
                if (mob != null) { mine.Add(Key(mob)); if (first == null) first = mob; }   // hers: fetched to the workshop wherever it lies
                // and told to the stock helpers, who would pack it back into a carton if she is called away before she has carried it off
                try { if (Shared.Taken.Count > 200) Shared.Taken.Clear(); Shared.Taken[item.BoxId] = Time.unscaledTime; } catch (Exception) { }
                got++;
            }
            if (got == 0) yield break;
            neededNext = 0f; stockSeenAt = -100f;
            Did(T("Aus dem Bestand genommen: ", "Taken from the stock: ") + (got > 1 ? got + "x " : "") + name + (carton != null ? T(" (Lager)", " (storage)") : T(" (Verkaufsregal)", " (sales shelf)")));
            // and straight on to the workshop storage with it, together with the other items she has just taken out
            WorkshopRack rack = Rack();
            yield return 0.4f;
            if (rack != null && first != null && first.Box != null && !first.IsCarried) yield return Fetch(first, first.Box, rack);
        }

    }
}
