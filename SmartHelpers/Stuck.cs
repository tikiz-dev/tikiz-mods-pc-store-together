using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;

namespace Tikiz.SmartHelpers
{
    // A helper with the box trolley can get caught in a loop (game 1.6.0): the place he wants to push it to cannot be reached exactly,
    // he lets go a little beside it, a moment later he looks again, finds the same place and starts once more, about every two seconds.
    // When a push to the same place has not moved the trolley, he does the rest of the round by hand. The game ends the round itself then.
    public sealed partial class Plugin
    {
        private sealed class Push { public Vector3 spot, from; public int same; public float at; }
        private static readonly Dictionary<StoreCashier, Push> pushes = new Dictionary<StoreCashier, Push>();
        private static readonly FieldInfo RunTrolley = AccessTools.Field(typeof(StoreCashier), "runTrolley"), RunByHand = AccessTools.Field(typeof(StoreCashier), "runByHand");

        private void InitStuck(Harmony h)
        {
            MethodInfo to = AccessTools.Method(typeof(StoreCashier), "AssistantPushTo");
            // Since game 1.6.1 the helpers no longer repeat a trolley tour by themselves, there is nothing left to do here
            if (to == null || RunTrolley == null || RunByHand == null) { L.LogInfo("Trolley loop of the helpers: this game version takes care of it itself"); return; }
            try { h.Patch(to, prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePushTo))); }
            catch (Exception e) { L.LogWarning("Trolley loop of the helpers: " + e.Message); }
        }

        private static bool BeforePushTo(StoreCashier __instance, Vector3 spot, ref bool __result)
        {
            if (!On) return true;
            try
            {
                var t = RunTrolley.GetValue(__instance) as BoxTrolley;
                if (t == null) return true;
                Vector3 now = t.UncarriedPosition;
                if (!pushes.TryGetValue(__instance, out Push p)) pushes[__instance] = p = new Push();
                bool again = Time.time - p.at < 90f && Near(spot, p.spot) && Near(now, p.from);
                p.same = again ? p.same + 1 : 0;
                p.spot = spot; p.from = now; p.at = Time.time;
                if (p.same < 2) return true;
                p.same = 0;
                RunByHand.SetValue(__instance, true);
                L.LogInfo("A helper could not push the trolley to its place, he goes on by hand");
                __result = false;
                return false;
            }
            catch (Exception e) { if (trace.Value) L.LogInfo("push: " + e.Message); return true; }
        }

        private static bool Near(Vector3 a, Vector3 b) { a.y = b.y = 0f; return (a - b).sqrMagnitude < 0.09f; }
    }
}