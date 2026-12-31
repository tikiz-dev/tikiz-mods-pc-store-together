using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;

namespace Tikiz.SmartHelpers
{
    // Single items and opened cartons only go by hand, so they are left out of the trolley tours. The game puts a new tour before everything
    // that is done by hand, and in a busy shop there is always another tour: they would lie there for as long as goods keep coming.
    // So after two tours in a row a helper takes one of them first, if there is one he can reach. Then the game goes on as usual.
    public sealed partial class Plugin
    {
        private const int ToursInARow = 2, BaysAtOnce = 12, PathsAtOnce = 20;
        private const float Later = 300f;
        private static readonly Dictionary<StoreCashier, int> tours = new Dictionary<StoreCashier, int>(), startAt = new Dictionary<StoreCashier, int>();
        private static readonly Dictionary<int, float> noWay = new Dictionary<int, float>();   // box -> when nobody could get to it or to its place
        private static FieldInfo hTrolley, hLoading, hFloor, hBody, hNeeds, hNeedOf, hPlans, hPlaced, hPaths, hOut, hDue, hReady, nShelf, nSlot, nStand, nCount;
        private static MethodInfo hAdd, hTry, hBay, hSkipped, hSkip, hBayKey;

        private static void InitHands(Harmony h)
        {
            try
            {
                Type t = typeof(StoreCashier), need = AccessTools.Inner(t, "AssistantNeed");
                hTrolley = AccessTools.Field(t, "runTrolley"); hLoading = AccessTools.Field(t, "runLoading"); hFloor = AccessTools.Field(t, "assistantFloor"); hBody = AccessTools.Field(t, "assistantBody");
                hNeeds = AccessTools.Field(t, "assistantNeeds"); hNeedOf = AccessTools.Field(t, "assistantNeedByPart"); hPlans = AccessTools.Field(t, "assistantPlans"); hPlaced = AccessTools.Field(t, "assistantPlaced");
                hPaths = AccessTools.Field(t, "assistantPaths"); hOut = AccessTools.Field(t, "assistantOutOfPaths"); hDue = AccessTools.Field(t, "orderDue"); hReady = AccessTools.Field(t, "orderReady");
                nShelf = AccessTools.Field(need, "shelf"); nSlot = AccessTools.Field(need, "slot"); nStand = AccessTools.Field(need, "stand"); nCount = AccessTools.Field(need, "count");
                hAdd = AccessTools.Method(t, "AddAssistantPlan"); hTry = AccessTools.Method(t, "TryAssistantPlans"); hBay = AccessTools.Method(t, "AssistantChooseBay");
                hSkipped = AccessTools.Method(t, "Skipped"); hSkip = AccessTools.Method(t, "AssistantSkip"); hBayKey = AccessTools.Method(t, "BayKey");
                MethodInfo begin = AccessTools.Method(t, "AssistantBeginRun"), run = AccessTools.Method(t, "AssistantRun");
                foreach (object o in new object[] { hTrolley, hLoading, hFloor, hBody, hNeeds, hNeedOf, hPlans, hPlaced, hPaths, hOut, hDue, hReady, nShelf, nSlot, nStand, nCount, hAdd, hTry, hBay, hSkipped, hSkip, hBayKey, begin, run })
                    if (o == null) { L.LogWarning("Hand work between trolley tours: this game version does it differently"); return; }
                h.Patch(begin, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBeginRun)));
                // After the storage plan, which moves a carton at the same moment now and then
                h.Patch(run, prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRun)) { priority = Priority.Low });
            }
            catch (Exception e) { L.LogWarning("Hand work between trolley tours: " + e.Message); }
        }

        private static void AfterBeginRun(StoreCashier __instance, int __result)
        {
            if (__result <= 0) return;
            tours.TryGetValue(__instance, out int n); tours[__instance] = n + 1;
        }

        private static bool BeforeRun(StoreCashier __instance, double now, bool __runOriginal, ref bool __result)
        {
            // The helper has just been given something else to do. All prefixes run, also after one that has taken over.
            if (!__runOriginal) return false;
            if (!On || (!loose.Value && !opened.Value) || !tours.TryGetValue(__instance, out int n) || n < ToursInARow) return true;
            try
            {
                // Never in the middle of a tour, and never before the boxes of a business order that is due today
                var trolley = (BoxTrolley)hTrolley.GetValue(__instance);
                if (trolley != null && ((bool)hLoading.GetValue(__instance) || !trolley.Ready || trolley.RiderCount > 0)) return true;
                if ((bool)hDue.GetValue(__instance) && ((ICollection)hReady.GetValue(__instance)).Count > 0) return true;
                tours[__instance] = 0;
                if (!ByHand(__instance, now)) return true;
                __result = true;
                return false;
            }
            catch (Exception e) { tours[__instance] = 0; if (trace.Value) L.LogInfo("by hand: " + (e.InnerException ?? e).Message); return true; }
        }

        // The same choice as in StoreCashier.AssistantLook for goods on the floor, only for what goes by hand:
        // first what a sold-out place waits for, then the nearest, and last what nobody could get to a while ago
        private static bool ByHand(StoreCashier s, double now)
        {
            var body = (GameObject)hBody.GetValue(s);
            var floor = (List<StockBoxMobility>)hFloor.GetValue(s);
            var plans = (IList)hPlans.GetValue(s);
            var needs = (IList)hNeeds.GetValue(s);
            var needOf = (Dictionary<int, int>)hNeedOf.GetValue(s);
            var placed = (HashSet<int>)hPlaced.GetValue(s);
            Vector3 at = body.transform.position;
            plans.Clear();
            // The list always has the same order, and only so many bays are looked for at once: the next time it goes on behind those
            startAt.TryGetValue(s, out int start);
            int bays = 0, next = 0;
            var order = new List<KeyValuePair<float, int>>();
            for (int i = 0; i < floor.Count; i++)
            {
                int k = (start + i) % floor.Count;
                StockBoxMobility m = floor[k];
                if (m == null || m.Box == null || (!m.Box.IsPackage && !m.Box.Open)) continue;
                int part = m.Box.ContentsPartId;
                float cost = Vector3.Distance(at, m.UncarriedPosition);
                bool late = noWay.TryGetValue(m.Box.BoxId, out float when) && Time.unscaledTime - when < Later;
                if (late) cost += 500f;
                if (needOf.TryGetValue(part, out int q) && q < needs.Count)
                {
                    object need = needs[q];
                    if (!late && (int)nCount.GetValue(need) <= 0) cost -= 1000f;
                    hAdd.Invoke(s, new object[] { m, 1, nShelf.GetValue(need), nSlot.GetValue(need), nStand.GetValue(need), cost });
                    order.Add(new KeyValuePair<float, int>(cost, m.Box.BoxId));
                    continue;
                }
                if (!AsDelivered(m) || !HasPlace(placed, part)) continue;
                object key = hBayKey.Invoke(null, new object[] { m.Box.BoxId });
                if ((bool)hSkipped.Invoke(s, new object[] { key, now })) continue;
                if (bays == BaysAtOnce) { next = k; bays++; }
                if (bays > BaysAtOnce) continue;
                bays++;
                var bay = new object[] { m.Box, part, null, -1 };
                if ((bool)hBay.Invoke(s, bay) && bay[2] is ShelfUnit rack && rack.StaffReach((int)bay[3], out Vector3 stand))
                {
                    hAdd.Invoke(s, new object[] { m, 2, rack, (int)bay[3], stand, cost });
                    order.Add(new KeyValuePair<float, int>(cost, m.Box.BoxId));
                }
                else hSkip.Invoke(s, new object[] { key, now });
            }
            startAt[s] = next;
            if (order.Count == 0) return false;
            object was = hOut.GetValue(s);
            hPaths.SetValue(s, PathsAtOnce); hOut.SetValue(s, false);
            bool took = (bool)hTry.Invoke(s, new object[] { now, false });
            if (!took)
            {
                // Two searches for each: these have had their turn, the next time the others come first
                order.Sort((x, y) => x.Key.CompareTo(y.Key));
                if (noWay.Count > 500) noWay.Clear();
                for (int i = 0; i < order.Count && i < PathsAtOnce / 2; i++) noWay[order[i].Value] = Time.unscaledTime;
                hOut.SetValue(s, was);
            }
            plans.Clear();
            if (took && trace.Value) L.LogInfo("by hand, before the next trolley tour");
            return took;
        }
    }
}