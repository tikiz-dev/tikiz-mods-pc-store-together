using System;
using System.Collections.Generic;
using Fusion;
using HarmonyLib;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.RackSigns
{
    public sealed partial class Plugin
    {
        // Picking a built shelf up with the interact key packs it into a flat-pack carton (ShelfSpawner.RPC_RequestRevert),
        // putting it down builds a new shelf with a new number (RPC_RequestPlace). Sign and purpose belong to the number,
        // so they travel with the carton and go over to the new number.
        private static readonly Dictionary<StockBox, int> packed = new Dictionary<StockBox, int>();   // carton -> number of the shelf it was
        private static readonly System.Reflection.PropertyInfo NextId = AccessTools.Property(typeof(ShelfSpawner), "NextShelfInstanceId");
        private static CarriedObject carriedBefore;
        private static StockBox placeBox; private static int placeNext;

        private void InitMove()
        {
            var h = new Harmony("tikiz.racksigns.move");
            try
            {
                h.Patch(AccessTools.Method(typeof(ShelfSpawner), "RPC_RequestRevert"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePack)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterPack)));
                h.Patch(AccessTools.Method(typeof(ShelfSpawner), "RPC_RequestPlace"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeBuild)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBuild)));
            }
            catch (Exception e) { L.LogWarning("Signs cannot follow a moved shelf: " + e.Message); }
        }

        // Who asks: the sender of the request, or the host himself (his own call reaches the method without a sender yet)
        private static PlayerRef Who(ShelfSpawner s, RpcInfo info) { return info.Source != PlayerRef.None ? info.Source : s.Runner.LocalPlayer; }

        private static StockBox Carton(CarriedObject c) { return c != null ? c.GetComponent<StockBox>() : null; }

        private static void BeforePack(ShelfSpawner __instance, RpcInfo info)
        {
            carriedBefore = null;
            try { if (__instance.HasStateAuthority) carriedBefore = CarriedObject.CarriedByPlayer(Who(__instance, info)); } catch (Exception) { }
        }

        private static void AfterPack(ShelfSpawner __instance, int shelfInstanceId, RpcInfo info)
        {
            try
            {
                if (I == null || !__instance.HasStateAuthority) return;
                if (!I.signs.ContainsKey(shelfInstanceId) && !RackUse.All.ContainsKey(shelfInstanceId)) return;
                CarriedObject now = CarriedObject.CarriedByPlayer(Who(__instance, info));
                StockBox box = now != carriedBefore ? Carton(now) : null;
                if (box == null) return;                                   // refused: the shelf still stands
                packed[box] = shelfInstanceId;
                L.LogInfo("Shelf " + shelfInstanceId + " picked up, its sign goes along");
            }
            catch (Exception e) { L.LogWarning("Picked-up shelf: " + e.Message); }
        }

        private static void BeforeBuild(ShelfSpawner __instance, RpcInfo info)
        {
            placeBox = null; placeNext = 0;
            try
            {
                if (!__instance.HasStateAuthority || packed.Count == 0) return;
                StockBox box = Carton(CarriedObject.CarriedByPlayer(Who(__instance, info)));
                if (box == null || !packed.ContainsKey(box)) return;
                placeBox = box;
                placeNext = (int)NextId.GetValue(__instance, null);
            }
            catch (Exception) { placeBox = null; }
        }

        private static void AfterBuild(ShelfSpawner __instance)
        {
            try
            {
                if (placeBox == null || I == null) return;
                int now = (int)NextId.GetValue(__instance, null);
                if (now == placeNext) return;                              // refused: still in the hands
                int old = packed[placeBox];
                packed.Remove(placeBox);
                I.Moved(old, now);
            }
            catch (Exception e) { L.LogWarning("Put-down shelf: " + e.Message); }
            finally { placeBox = null; }
        }

        private void Moved(int old, int now)
        {
            if (slot < 0) return;
            if (signs.TryGetValue(old, out string text)) { signs.Remove(old); signs[now] = text; }
            if (RackUse.All.TryGetValue(old, out int use)) { RackUse.All.Remove(old); RackUse.All[now] = use; }
            Save();
            next = 0f;
            L.LogInfo("Shelf " + old + " put down again as " + now + ", sign and purpose moved along");
        }
    }
}
