using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace Tikiz.Common
{
    // Turns a whole mod on or off while playing. Off means: no Update, no window, and its patches are taken out of the game.
    // A mod can answer with OnSwitch(bool), refuse with SwitchBlock(), and keep its patches with KeepPatches.
    internal static class Switch
    {
        private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static ConfigEntry<bool> Entry(BaseUnityPlugin p) { return p.Config.Bind("Mod", "On", true, new ConfigDescription("Whole mod on or off.", null, "hidden")); }

        internal static bool IsOn(BaseUnityPlugin p) { return Entry(p).Value; }

        internal static string Block(BaseUnityPlugin p)
        {
            MethodInfo m = p.GetType().GetMethod("SwitchBlock", All);
            return m != null ? m.Invoke(p, null) as string : null;
        }

        // Shared by all mods, only framework types: what was taken out and how it goes back in
        private static Dictionary<string, List<object[]>> Removed
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.removed") as Dictionary<string, List<object[]>>;
                if (d == null) { d = new Dictionary<string, List<object[]>>(); AppDomain.CurrentDomain.SetData("tikiz.removed", d); }
                return d;
            }
        }

        internal static void Set(BaseUnityPlugin p, bool on)
        {
            Entry(p).Value = on;
            string id = p.Info.Metadata.GUID;
            if (p.GetType().GetField("KeepPatches", All) == null) { if (on) PutBack(id); else TakeOut(id); }
            p.enabled = on;
            MethodInfo m = p.GetType().GetMethod("OnSwitch", All);
            if (m != null) m.Invoke(p, new object[] { on });
        }

        private static void TakeOut(string id)
        {
            if (Removed.ContainsKey(id)) return;
            var l = new List<object[]>();
            foreach (MethodBase o in new List<MethodBase>(Harmony.GetAllPatchedMethods()))
            {
                Patches all = Harmony.GetPatchInfo(o);
                if (all == null) continue;
                foreach (Patch q in all.Prefixes) if (q.owner == id) l.Add(new object[] { o, q.PatchMethod, true, q.priority });
                foreach (Patch q in all.Postfixes) if (q.owner == id) l.Add(new object[] { o, q.PatchMethod, false, q.priority });
            }
            var h = new Harmony(id);
            foreach (object[] r in l) h.Unpatch((MethodBase)r[0], (MethodInfo)r[1]);
            Removed[id] = l;
        }

        private static void PutBack(string id)
        {
            if (!Removed.TryGetValue(id, out List<object[]> l)) return;
            Removed.Remove(id);
            var h = new Harmony(id);
            foreach (object[] r in l)
            {
                var m = new HarmonyMethod((MethodInfo)r[1]) { priority = (int)r[3] };
                // One that no longer fits the game must not keep the others from coming back
                try { if ((bool)r[2]) h.Patch((MethodBase)r[0], prefix: m); else h.Patch((MethodBase)r[0], postfix: m); }
                catch (Exception e) { UnityEngine.Debug.LogWarning(id + ": " + ((MethodBase)r[0]).Name + " could not be switched on again: " + e.Message); }
            }
        }
    }
}