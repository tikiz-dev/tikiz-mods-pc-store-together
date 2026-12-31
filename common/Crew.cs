using System;
using System.Collections.Generic;
using PcStore.Bench;
using UnityEngine;

namespace Tikiz.Common
{
    // What the workshop workers (Tikiz Workshop Crew), the branch manager and the bench autopilot tell each other.
    // Only framework types in between, so every DLL can read it, and nothing happens when the others are not installed.
    internal static class Crew
    {
        private static T Box<T>(string key) where T : class, new()
        {
            var o = AppDomain.CurrentDomain.GetData(key) as T;
            if (o == null) { o = new T(); AppDomain.CurrentDomain.SetData(key, o); }
            return o;
        }

        private static float When(string key) { object o = AppDomain.CurrentDomain.GetData(key); return o is float ? (float)o : -1000f; }

        private static bool Fresh(float at, float seconds) { return Time.unscaledTime >= at && Time.unscaledTime - at < seconds; }

        // ---- Who is there
        // Workers on duty. The workers' mod says so again and again: if it stops, nobody is on duty any more.
        internal static void Beat(int workers) { AppDomain.CurrentDomain.SetData("tikiz.crew.count", workers); Stamp("tikiz.crew.at"); }

        internal static int Count { get { object o = AppDomain.CurrentDomain.GetData("tikiz.crew.count"); return o is int && Alive("tikiz.crew.at") ? (int)o : 0; } }

        // Time and picture: after the game has hung for some seconds, a sign from the picture before still counts
        private static void Stamp(string key) { AppDomain.CurrentDomain.SetData(key, Time.unscaledTime); AppDomain.CurrentDomain.SetData(key + ".frame", Time.frameCount); }

        private static bool Alive(string key)
        {
            object f = AppDomain.CurrentDomain.GetData(key + ".frame");
            return Fresh(When(key), 3f) || (When(key) >= 0f && f is int && Time.frameCount - (int)f <= 2);
        }

        internal static bool On { get { return Count > 0; } }

        // The mod with the workers is installed. Right after a save is loaded it needs a moment to say who is on duty.
        internal static bool Here { get { return AppDomain.CurrentDomain.GetData("tikiz.crew.count") != null; } }

        // ---- What belongs to whom
        // PC to worker, and bench to worker. Written by the workers only.
        internal static Dictionary<object, int> Owners { get { return Box<Dictionary<object, int>>("tikiz.crew.pcs"); } }
        internal static Dictionary<int, int> Benches { get { return Box<Dictionary<int, int>>("tikiz.crew.benches"); } }

        internal static bool Owned(PcAssembly a) { return (object)a != null && Owners.ContainsKey(a); }

        // The PC the branch manager has in her hands, or null
        internal static Func<object> Hands { get { return AppDomain.CurrentDomain.GetData("tikiz.manager.hands") as Func<object>; } set { AppDomain.CurrentDomain.SetData("tikiz.manager.hands", value); } }

        internal static bool InHerHands(object pc) { Func<object> f = Hands; return f != null && ReferenceEquals(f(), pc); }

        // ---- Parts
        // Every DLL with the bench steps offers two questions: how many of a part are promised to PCs in work, how many are set aside for waiting ones.
        // (part, PC that asks, only customer jobs) => number
        private static Dictionary<string, Func<int, object, bool, int>[]> Books { get { return Box<Dictionary<string, Func<int, object, bool, int>[]>>("tikiz.crew.books"); } }

        internal static void Open(string who, Func<int, object, bool, int> promised, Func<int, object, bool, int> claimed) { Books[who] = new[] { promised, claimed }; }

        // The workers ask everybody, the others ask only the workers. So without workers nothing changes for them.
        private static int Ask(int which, string who, int part, object pc, bool jobs)
        {
            int n = 0;
            foreach (KeyValuePair<string, Func<int, object, bool, int>[]> b in Books)
                if (b.Key != who && (who == "crew" || b.Key == "crew")) n += b.Value[which](part, pc, jobs);
            return n;
        }

        internal static int Promised(string who, int part, object pc, bool jobs) { return Ask(0, who, part, pc, jobs); }
        internal static int Claimed(string who, int part, object pc, bool jobs) { return Ask(1, who, part, pc, jobs); }

        // What the branch manager knows about PCs that were looked into, for the workers: the same lists, not copies
        internal static object[] Known { get { return AppDomain.CurrentDomain.GetData("tikiz.manager.known") as object[]; } set { AppDomain.CurrentDomain.SetData("tikiz.manager.known", value); } }

        // The first mod that sees another save clears what the others left behind about the old one, also when one of them was switched off meanwhile.
        // Machine numbers start again in every save.
        internal static void NewSave(object shop)
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData("tikiz.save.of"), shop)) return;
            AppDomain.CurrentDomain.SetData("tikiz.save.of", shop);
            Shared.Kept.Clear(); Shared.Needs.Clear(); Held.Clear(); Built.Clear(); Did.Clear(); Withdraw();
            AppDomain.CurrentDomain.SetData("tikiz.crew.needs", null);
            foreach (Dictionary<int, List<int[]>> b in Apart.Values) b.Clear();
            object[] k = Known;
            if (k == null) return;
            ((HashSet<int>)k[0]).Clear(); ((Dictionary<int, List<int[]>>)k[1]).Clear(); ((Dictionary<int, string>)k[2]).Clear(); ((HashSet<int>)k[3]).Clear(); ((Dictionary<int, string>)k[4]).Clear();
        }

        // One of the three mods that work on PCs was switched off. The last one lets go of the used parts kept for bought PCs, nobody cares for those now.
        // What a customer PC still needs stays noted: without it nobody would order that part when they are switched on again.
        internal static void LastOne()
        {
            foreach (string id in new[] { "tikiz.benchautopilot", "tikiz.branchmanager", "tikiz.workshopcrew" })
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(id, out BepInEx.PluginInfo i) && i.Instance != null && i.Instance.enabled
                    && (id != "tikiz.workshopcrew" || Lines.Length > 0) && (id != "tikiz.branchmanager" || Manager == null || Manager())) return;   // without anybody hired these two do nothing
            Shared.Kept.Clear();
        }

        // Whether the branch manager is hired
        internal static Func<bool> Manager { get { return AppDomain.CurrentDomain.GetData("tikiz.manager.hired") as Func<bool>; } set { AppDomain.CurrentDomain.SetData("tikiz.manager.hired", value); } }

        // Machines the workers have worked on: finished ones are carried out also after the end of their shift
        internal static HashSet<int> Did { get { return Box<HashSet<int>>("tikiz.crew.did"); } }

        // Somebody is hired in the workshop who gets bought PCs ready, also while they are off duty
        internal static bool Refurbishes { get { return Lines.Length > 0 && (Leaves & 1) == 0; } }

        // By mod: what was in PCs that are taken apart right now
        internal static Dictionary<string, Dictionary<int, List<int[]>>> Apart { get { return Box<Dictionary<string, Dictionary<int, List<int[]>>>>("tikiz.crew.apart"); } }

        // What open customer jobs still need and nobody has set aside. Bought PCs leave these parts alone. Written by the branch manager, without her by the workers.
        internal static void Needs(string who, Dictionary<int, int> all) { AppDomain.CurrentDomain.SetData("tikiz.crew.needs", new object[] { all, Time.unscaledTime, who }); }

        internal static int JobNeed(int part)
        {
            var o = AppDomain.CurrentDomain.GetData("tikiz.crew.needs") as object[];
            return o != null && Fresh((float)o[1], 8f) && ((Dictionary<int, int>)o[0]).TryGetValue(part, out int n) ? n : 0;
        }

        // The branch manager writes them right now
        internal static bool NeedsBy(string who) { var o = AppDomain.CurrentDomain.GetData("tikiz.crew.needs") as object[]; return o != null && Fresh((float)o[1], 8f) && (string)o[2] == who; }

        // PCs the branch manager has set parts aside for. The autopilot of the player may have noted the same PC, it counts once.
        internal static HashSet<object> Held { get { return Box<HashSet<object>>("tikiz.manager.held"); } }

        // What the workers leave alone although they are on duty: 1 bought PCs, 2 new PCs for sale, 4 customer PCs
        internal static int Leaves { get { object o = AppDomain.CurrentDomain.GetData("tikiz.crew.leaves"); return o is int ? (int)o : 0; } set { AppDomain.CurrentDomain.SetData("tikiz.crew.leaves", value); } }

        // ---- New PCs for sale
        // The branch manager says which PC may be built next: plan, case, parts. One at a time.
        internal static void Offer(string plan, int caseId, int[] parts) { AppDomain.CurrentDomain.SetData("tikiz.crew.build", new object[] { plan, caseId, parts, Time.unscaledTime }); }

        internal static void Withdraw() { AppDomain.CurrentDomain.SetData("tikiz.crew.build", null); }

        internal static bool Offered(out string plan, out int caseId, out int[] parts)
        {
            plan = ""; caseId = 0; parts = null;
            var o = AppDomain.CurrentDomain.GetData("tikiz.crew.build") as object[];
            if (o == null || !Fresh((float)o[3], 8f)) return false;
            plan = (string)o[0]; caseId = (int)o[1]; parts = (int[])o[2];
            return true;
        }

        // A worker is on the way to start it. Said again and again, so a worker who is sent home blocks nothing.
        internal static bool Building { get { return Alive("tikiz.crew.building"); } set { if (value) Stamp("tikiz.crew.building"); else AppDomain.CurrentDomain.SetData("tikiz.crew.building", -1000f); } }

        // Machines the branch manager has built for sale. The same list as hers.
        internal static HashSet<int> Hers { get { return AppDomain.CurrentDomain.GetData("tikiz.manager.own") as HashSet<int>; } set { AppDomain.CurrentDomain.SetData("tikiz.manager.own", value); } }

        // Machine and plan of new PCs she has not written down yet
        internal static Queue<KeyValuePair<int, string>> Built { get { return Box<Queue<KeyValuePair<int, string>>>("tikiz.crew.built"); } }

        // ---- Display: one line per worker, shown in the plan of the branch manager. Seen: she shows them right now.
        // The wages of the workers on duty for the next seven days in cents, what is paid today already left out
        internal static long WageWeek { get { object o = AppDomain.CurrentDomain.GetData("tikiz.crew.wages"); return o is long && Lines.Length > 0 ? Math.Max(0L, (long)o) : 0L; } set { AppDomain.CurrentDomain.SetData("tikiz.crew.wages", value); } }

        internal static string[] Lines { get { return AppDomain.CurrentDomain.GetData("tikiz.crew.lines") as string[] ?? new string[0]; } set { AppDomain.CurrentDomain.SetData("tikiz.crew.lines", value); } }

        internal static bool Seen { get { return Fresh(When("tikiz.crew.seen"), 2f); } set { AppDomain.CurrentDomain.SetData("tikiz.crew.seen", value ? Time.unscaledTime : -1000f); } }
    }

    // Working clothes for our own figures
    internal static class Outfit
    {
        // top: another colour than the eight of the game. The game dyes only the clothes of this one figure (materials of its own) and does it
        // at once, so its table is changed for that moment and put back.
        internal static void Dress(PcStore.World.CustomerAppearance figure, PcStore.Player.WardrobeLook look, Color? top, BepInEx.Logging.ManualLogSource log)
        {
            Color[] all = PcStore.Player.WardrobeVisual.TopColours;
            int i = Mathf.Clamp(look.TopColour, 0, all.Length - 1);
            Color was = all[i];
            try { if (top.HasValue) all[i] = top.Value; figure.ApplyStaff(look); }
            catch (Exception e) { log.LogWarning("Clothes: " + e.Message); }
            finally { all[i] = was; }
        }
    }
}
