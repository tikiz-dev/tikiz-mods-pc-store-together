using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Shop;
using PcStore.World;
using Tikiz.Common;
using UnityEngine;

namespace Tikiz.BranchManager
{
    // Since 1.6.0 a stock assistant can learn to carry delivered PC parts to the workshop storage. He and the branch manager knew nothing of
    // each other: both could walk to the same parcel, and he could take it while she carried it. Now she leaves the delivered parts to him.
    // She only takes one herself when a customer waits for it, or when it has been lying there for a while.
    public sealed partial class Plugin
    {
        private const float HelperPatience = 120f;
        private static readonly MethodInfo HelperFetches = AccessTools.Method(typeof(StoreCashier), "AssistantMayFetchParts");
        private static readonly MethodInfo HelperWorks = AccessTools.PropertyGetter(typeof(StoreCashier), "AssistantWorking");
        private ConfigEntry<bool> leaveParts;
        private readonly Dictionary<int, float> lying = new Dictionary<int, float>();
        private StoreCashier[] staff;
        private float staffAt = -100f, helperNext;
        private bool helperOn, helperTold;

        private void SetupHelpers(Harmony h)
        {
            leaveParts = Config.Entry("Workshop", "LeaveParts", true, "Lagerist bringt Bauteile", "Stock assistant carries parts", group: "6|Werkstatt|Workshop", help: "Hat ein Lagerist die Fähigkeit dafür gelernt, überlässt sie ihm gelieferte Bauteile. Selbst holt sie nur, worauf ein Kunde wartet oder was zwei Minuten liegen bleibt.|If a stock assistant has learned the skill for it, she leaves delivered parts to him. She only fetches what a customer waits for or what has been lying there for two minutes.", needs: "Parcels");
            if (HelperFetches == null || HelperWorks == null) { L.LogWarning("Stock assistant not found, parts are carried as before"); return; }
            h.Patch(HelperFetches, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHelperMayFetch)));
        }

        // What she has taken or is walking to is not his any more
        private static void AfterHelperMayFetch(StockBox box, ref bool __result)
        {
            try { if (__result && box != null && Shared.IsTaken(box.BoxId)) __result = false; }
            catch (Exception) { }
        }

        private static void Claim(StockBox box)
        {
            try
            {
                if (box == null || box.BoxId == 0) return;
                if (Shared.Taken.Count > 200) Shared.Taken.Clear();
                Shared.Taken[box.BoxId] = Time.unscaledTime;
            }
            catch (Exception) { }
        }

        // Is an assistant at work who will fetch this one?
        private bool Helped(StockBoxMobility m, StockBox box)
        {
            if (leaveParts == null || !leaveParts.Value || HelperFetches == null || HelperWorks == null || m == null || box == null) return false;
            try
            {
                int id = box.BoxId;
                if (id == 0 || Shared.IsTaken(id) || Waits(box)) return false;
                if (staff == null || Time.time - staffAt > 5f) { staffAt = Time.time; staff = FindObjectsByType<StoreCashier>(FindObjectsInactive.Exclude); }
                bool his = false;
                foreach (StoreCashier c in staff)
                    if (c != null && c.IsReady && (bool)HelperWorks.Invoke(c, null) && (bool)HelperFetches.Invoke(c, new object[] { m, box })) { his = true; break; }
                if (!his) { lying.Remove(id); return false; }
                if (lying.Count > 200) lying.Clear();
                if (!lying.TryGetValue(id, out float since)) lying[id] = since = Time.time;
                if (Time.time - since > HelperPatience) return false;
                if (!helperTold) { helperTold = true; L.LogInfo("A stock assistant carries the delivered parts, she leaves them to him"); }
                return true;
            }
            catch (Exception e) { L.LogInfo("Stock assistant: " + (e.InnerException ?? e).Message); leaveParts = null; return false; }
        }
    }
}
