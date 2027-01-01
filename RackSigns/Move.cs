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
        // Number of the carton -> number of the shelf it was. The game keeps both numbers in the save, so this goes into the sign file.
        private static readonly Dictionary<int, int> packed = new Dictionary<int, int>();
        private static readonly System.Reflection.PropertyInfo NextId = AccessTools.Property(typeof(ShelfSpawner), "NextShelfInstanceId");
        private static CarriedObject carriedBefore;
        private static int placeBox, placeNext;

        private void InitMove()
        {
            // An id of its own on purpose: these stay in when the mod is switched off, or a shelf moved meanwhile would lose its sign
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
                CarriedObject now = CarriedObject.CarriedByPlayer(Who(__instance, info));
                StockBox box = now != carriedBefore ? Carton(now) : null;
                if (box == null) return;                                   // refused: the shelf still stands
                int id = box.BoxId;
                I.OnFile(() => I.Packed(id, shelfInstanceId));
            }
            catch (Exception e) { L.LogWarning("Picked-up shelf: " + e.Message); }
        }

        private static void BeforeBuild(ShelfSpawner __instance, RpcInfo info)
        {
            placeBox = placeNext = 0;
            try
            {
                if (!__instance.HasStateAuthority) return;
                StockBox box = Carton(CarriedObject.CarriedByPlayer(Who(__instance, info)));
                if (box == null) return;
                placeNext = (int)NextId.GetValue(__instance, null);
                placeBox = box.BoxId;
            }
            catch (Exception) { placeBox = 0; }
        }

        private static void AfterBuild(ShelfSpawner __instance)
        {
            try
            {
                if (placeBox == 0 || I == null) return;
                int now = (int)NextId.GetValue(__instance, null);
                if (now == placeNext) return;                              // refused: still in the hands
                int box = placeBox;
                I.OnFile(() => I.Moved(box, now));
            }
            catch (Exception e) { L.LogWarning("Put-down shelf: " + e.Message); }
            finally { placeBox = 0; }
        }

        // While the mod is switched off its lists are not loaded: read for the move, saved, and the shared purposes are empty again
        private void OnFile(Action change)
        {
            bool off = slot < 0;
            try
            {
                if (off) { slot = Slot; Load(); if (slot < 0) return; }
                change();
            }
            finally { if (off) { RackUse.All.Clear(); slot = -2; } }
        }

        private void Packed(int box, int old)
        {
            // Left over from a save that was not kept: this carton, or another one for the same shelf
            bool changed = packed.Remove(box);
            foreach (int b in new List<int>(packed.Keys)) if (packed[b] == old) changed |= packed.Remove(b);
            if (signs.ContainsKey(old) || RackUse.All.ContainsKey(old))
            {
                packed[box] = old; changed = true;
                L.LogInfo("Shelf " + old + " picked up, its sign goes along");
            }
            if (changed) Save();
        }

        private void Moved(int box, int now)
        {
            if (!packed.TryGetValue(box, out int old)) return;
            packed.Remove(box);
            // The shelf still stands: an older save was loaded, and this carton is another one
            if (ShelfUnit.Find(old) != null) { Save(); return; }
            if (signs.TryGetValue(old, out string text)) { signs.Remove(old); signs[now] = text; }
            if (RackUse.All.TryGetValue(old, out int use)) { RackUse.All.Remove(old); RackUse.All[now] = use; }
            Save();
            next = 0f;
            L.LogInfo("Shelf " + old + " put down again as " + now + ", sign and purpose moved along");
        }
    }
}
