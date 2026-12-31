using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Interaction;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;

namespace Tikiz.Common
{
    internal static class Lang
    {
        // German if the game runs in German, Spanish (table in Es.cs) or French (table in Fr.cs) if it runs in one of those,
        // English for every other language and for texts a table does not have.
        internal static string T(string german, string english)
        {
            string code = Loc.CurrentCode;
            if (code != null && code.StartsWith("de", StringComparison.OrdinalIgnoreCase)) return german;
            if (code != null && english != null && code.StartsWith("es", StringComparison.OrdinalIgnoreCase) && Es.Map.TryGetValue(english, out string es)) return es;
            if (code != null && english != null && code.StartsWith("fr", StringComparison.OrdinalIgnoreCase) && Fr.Map.TryGetValue(english, out string fr)) return fr;
            return english;
        }

        // Config entry with a German and an English label for the settings tab.
        // group "1|German|English" (the number sorts), help "German|English", needs: only shown while this switch is on (!: off),
        // names "value=German/English;...", * any other value, # the value itself
        internal static ConfigEntry<V> Entry<V>(this ConfigFile file, string section, string key, V value, string de, string en, AcceptableValueBase range = null, object extra = null, string group = null, string help = null, string needs = null, string names = null)
        {
            var tags = new List<object> { "de:" + de, "en:" + en };
            if (extra != null) tags.Add(extra);
            if (group != null) tags.Add("group:" + group);
            if (help != null) tags.Add("help:" + help);
            if (needs != null) tags.Add("needs:" + needs);
            if (names != null) tags.Add("names:" + names);
            return file.Bind(section, key, value, new ConfigDescription(help == null ? en : en + ". " + help.Substring(help.IndexOf('|') + 1), range, tags.ToArray()));
        }

        internal static ConfigEntry<V> Hidden<V>(this ConfigFile file, string section, string key, V value, string text)
        {
            return file.Bind(section, key, value, new ConfigDescription(text, null, "hidden"));
        }
    }

    // State shared between the separate mods. Only framework types, so every DLL can read it.
    internal static class Shared
    {
        // Parts an unfinished repair is waiting for, by job. Written by the bench autopilot, read by the office clerk.
        internal static Dictionary<int, int[]> Needs
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.needs") as Dictionary<int, int[]>;
                if (d == null) { d = new Dictionary<int, int[]>(); AppDomain.CurrentDomain.SetData("tikiz.needs", d); }
                return d;
            }
        }

        // Parts the workshop is waiting for beyond the open repairs: for bought PCs and PCs built for sale.
        // Written by the branch manager, read by the stock helpers, who leave single items of these alone.
        internal static HashSet<int> Wants
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.wants") as HashSet<int>;
                if (d == null) { d = new HashSet<int>(); AppDomain.CurrentDomain.SetData("tikiz.wants", d); }
                return d;
            }
        }

        // When that list was last written (Time.unscaledTime). An old list is no longer true: the branch manager is gone or switched off.
        internal static float WantsAt
        {
            get { object o = AppDomain.CurrentDomain.GetData("tikiz.wants.at"); return o is float ? (float)o : -1000f; }
            set { AppDomain.CurrentDomain.SetData("tikiz.wants.at", value); }
        }

        // Single items the branch manager has taken out of the shop's stock and not stored yet: box id, when (Time.unscaledTime).
        // The stock helpers leave them alone for a few minutes, so they do not pack them back while she is called away.
        internal static Dictionary<int, float> Taken
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.taken") as Dictionary<int, float>;
                if (d == null) { d = new Dictionary<int, float>(); AppDomain.CurrentDomain.SetData("tikiz.taken", d); }
                return d;
            }
        }

        internal static bool IsTaken(int box) { return box != 0 && Taken.TryGetValue(box, out float at) && Time.unscaledTime - at < 300f && Time.unscaledTime >= at; }

        // The player looks through the eyes of the branch manager. The game takes that for an open window.
        internal static bool Watching
        {
            get { object o = AppDomain.CurrentDomain.GetData("tikiz.watching"); return o is bool && (bool)o; }
            set { AppDomain.CurrentDomain.SetData("tikiz.watching", value); }
        }

        // Used parts that belong to a bought PC that is being refurbished or waits for it, by machine: part * 4 + condition, how many.
        // Nobody sells them and no other PC takes them.
        internal static Dictionary<int, Dictionary<long, int>> Kept
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.kept") as Dictionary<int, Dictionary<long, int>>;
                if (d == null) { d = new Dictionary<int, Dictionary<long, int>>(); AppDomain.CurrentDomain.SetData("tikiz.kept", d); }
                return d;
            }
        }

        // except: the PC that asks, its own parts are not held against it
        internal static int KeptCount(long code, int except)
        {
            int n = 0;
            foreach (KeyValuePair<int, Dictionary<long, int>> k in Kept) if (k.Key != except && k.Value.TryGetValue(code, out int m)) n += m;
            return n;
        }

        internal static HashSet<object> Busy
        {
            get
            {
                var s = AppDomain.CurrentDomain.GetData("tikiz.busy") as HashSet<object>;
                if (s == null) { s = new HashSet<object>(); AppDomain.CurrentDomain.SetData("tikiz.busy", s); }
                return s;
            }
        }
    }

    // Our files next to the save are named after the slot. The first line says which shop they belong to, so a new shop in a slot
    // that was cleared does not take over the staff of the old one. Files from before that line are accepted.
    internal static class SlotFile
    {
        internal static string Id { get { PcStore.Shop.StoreCareer c = PcStore.Shop.StoreCareer.Instance; return c != null ? c.AnalyticsCareerId ?? "" : ""; } }

        internal static string Head { get { return Id.Length > 0 ? "career " + Id + "\n" : ""; } }

        internal static string[] Read(string path, BepInEx.Logging.ManualLogSource log)
        {
            string[] all = System.IO.File.ReadAllLines(path);
            string id = Id;
            foreach (string l in all)
                if (l.StartsWith("career ", StringComparison.Ordinal) && id.Length > 0 && l.Substring(7).Trim() != id)
                {
                    System.IO.File.Copy(path, path + ".old", true);
                    log.LogInfo(System.IO.Path.GetFileName(path) + " belongs to another shop and is not used");
                    return new string[0];
                }
            return all;
        }
    }

    // Which product groups a carton rack is meant for. Chosen in the window of the storage plan, also followed by the smart helpers.
    // One bit per product group of the game, a rack without an entry takes everything.
    internal static class RackPlan
    {
        internal static Dictionary<int, long> All
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.storageplan") as Dictionary<int, long>;
                if (d == null) { d = new Dictionary<int, long>(); AppDomain.CurrentDomain.SetData("tikiz.storageplan", d); }
                return d;
            }
        }

        internal static long Bit(PartCategory c) { return 1L << (int)c; }

        internal static long Of(int rack) { return All.TryGetValue(rack, out long p) ? p : 0L; }

        internal static bool Has(long plan, PartCategory c) { return (plan & Bit(c)) != 0; }

        internal static bool AnyFor(PartCategory c) { foreach (long p in All.Values) if (Has(p, c)) return true; return false; }

        // May a carton of this group go into this rack
        internal static bool Allows(int rack, PartCategory c) { long p = Of(rack); return p == 0 || Has(p, c); }
    }

    // What a PC storage shelf is meant for. Chosen in the window of the rack signs, followed by the branch manager.
    // A shelf can have several purposes: the value is a set of bits, 0 is no purpose (anything). "Only for me" stands alone.
    internal static class RackUse
    {
        internal const int Any = 0, Bought = 1, Rebuilt = 2, NewJobs = 3, DoneJobs = 4, Parts = 5, Mine = 6, Built = 7;

        // Order of the buttons in the window, new purposes next to their relatives
        internal static readonly int[] Shown = { Any, Bought, Rebuilt, Built, NewJobs, DoneJobs, Parts, Mine };

        // Another key than before, so an older DLL of one mod never reads single purposes as sets
        internal static Dictionary<int, int> All
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.racks2") as Dictionary<int, int>;
                if (d == null) { d = new Dictionary<int, int>(); AppDomain.CurrentDomain.SetData("tikiz.racks2", d); }
                return d;
            }
        }

        internal static int Bit(int use) { return use <= 0 ? 0 : 1 << use; }

        internal static int Of(int shelf) { return All.TryGetValue(shelf, out int k) ? k : 0; }

        // Fits a shelf with this set for that kind of PC. Any: only shelves without a purpose.
        internal static bool Fits(int set, int use) { return use == Any ? set == 0 : (set & Bit(use)) != 0; }

        internal static bool Has(int set, int use) { return (set & Bit(use)) != 0; }

        internal static string Names(int set)
        {
            if (set == 0) return "";
            var l = new List<string>();
            foreach (int i in Shown) if (i != Any && Has(set, i)) l.Add(Name(i));
            return string.Join(", ", l.ToArray());
        }

        // File line value: "m" and the set. Old files hold one purpose as a plain number.
        internal static bool Parse(string v, out int set)
        {
            set = 0;
            if (v.StartsWith("m")) return int.TryParse(v.Substring(1), out set);
            if (!int.TryParse(v, out int one)) return false;
            set = Bit(one);
            return true;
        }

        internal static string Name(int use)
        {
            switch (use)
            {
                case Bought: return Lang.T("Angekauft", "Bought");
                case Rebuilt: return Lang.T("Umgebaut", "Rebuilt");
                case NewJobs: return Lang.T("Neue Aufträge", "New jobs");
                case DoneJobs: return Lang.T("Erledigte Aufträge", "Finished jobs");
                case Parts: return Lang.T("Wartet auf Teile", "Waits for parts");
                case Mine: return Lang.T("Nur für mich", "Only for me");
                case Built: return Lang.T("Neu gebaut", "Newly built");
                default: return Lang.T("Egal", "Anything");
            }
        }
    }

    internal static class Game
    {
        private static readonly AccessTools.FieldRef<BenchInteractor, PcAssembly> Machine = AccessTools.FieldRefAccess<BenchInteractor, PcAssembly>("assembly");
        private static BenchInteractor bench;
        private static float nextFind;

        internal static bool Host(PcAssembly a) { return a != null && a.Object != null && a.Object.IsValid && a.IsDocumentReady && a.HasStateAuthority; }

        // The PC on the bench the player is using right now
        internal static PcAssembly Current()
        {
            PcAssembly a = BenchPc();
            return Host(a) ? a : null;
        }

        // The same for another player than the host: the game sends what is done at the bench to the host by itself
        internal static PcAssembly CurrentWorkable()
        {
            PcAssembly a = BenchPc();
            return Workable(a) ? a : null;
        }

        // May be worked on from here: as the host, or as another player at the bench this PC lies on
        internal static bool Workable(PcAssembly a) { return Host(a) || (a != null && a.Object != null && a.Object.IsValid && a.IsDocumentReady && a == BenchPc()); }

        private static PcAssembly BenchPc()
        {
            if (bench == null || !bench.isActiveAndEnabled)
            {
                bench = null;
                if (Time.unscaledTime < nextFind) return null;
                nextFind = Time.unscaledTime + 0.5f;
                foreach (BenchInteractor b in UnityEngine.Object.FindObjectsByType<BenchInteractor>(FindObjectsInactive.Exclude))
                    if (b.isActiveAndEnabled) { bench = b; break; }
                if (bench == null) return null;
            }
            return Machine(bench);
        }

        internal static string KeyText(UnityEngine.InputSystem.Key k) { string t = k.ToString(); if (t == "NumpadPlus") return "Num +"; if (t == "NumpadMinus") return "Num -"; return t.StartsWith("Digit") ? t.Substring(5) : t.StartsWith("Numpad") ? "Num " + t.Substring(6) : t; }

        internal static string Cut(string t, int n) { return t.Length <= n ? t : t.Substring(0, n - 1).TrimEnd() + "…"; }

        internal static string Money(long cents) { return CommerceText.Money(cents); }

        internal static bool Server(ShopProgress s) { return s != null && s.Object != null && s.Object.IsValid && s.IsReady && s.HasStateAuthority && !s.FreeBuildActive; }

        internal static string Label(PcAssembly a, SlotInfo s)
        {
            PartDefinition d = a.GetInstalledIn(s.Id);
            return d != null ? Kind(s.Category) + ": " + d.displayName : Kind(s.Category);
        }

        internal static string Kind(PartCategory c)
        {
            switch (c)
            {
                case PartCategory.Motherboard: return Lang.T("Mainboard", "Motherboard");
                case PartCategory.Cpu: return "CPU";
                case PartCategory.CpuCooler: return Lang.T("Kühler", "Cooler");
                case PartCategory.Ram: return "RAM";
                case PartCategory.Gpu: return Lang.T("Grafikkarte", "Graphics card");
                case PartCategory.Psu: return Lang.T("Netzteil", "Power supply");
                case PartCategory.Storage: return Lang.T("Laufwerk", "Drive");
                case PartCategory.CaseFan: return Lang.T("Lüfter", "Fan");
                case PartCategory.CasePanel: return Lang.T("Gehäusedeckel", "Case panel");
                case PartCategory.Usb: return Lang.T("USB-Stick", "USB stick");
                default: return c.ToString();
            }
        }

        // Slot that has to be emptied before this one, -1 = none
        internal static int Before(PcAssembly a, SlotInfo s)
        {
            foreach (int b in s.BlockedByIds) if (a.GetInstalledPartId(b) != 0) return b;
            foreach (SlotInfo o in a.Slots)
            {
                if (o.Id == s.Id || a.GetInstalledPartId(o.Id) == 0) continue;
                if (o.HostSlotId == s.Id) return o.Id;
                if (Array.IndexOf(o.PrereqIds, s.Id) >= 0) return o.Id;
            }
            return -1;
        }

        internal static bool AnyStandoff(PcAssembly a, SlotInfo s)
        {
            for (int k = 0; k < s.PreFastenerCount; k++) if (a.GetFastenerProgress(s.Id, k, FastenerPhase.PreInstall) > 0f) return true;
            return false;
        }

        internal static string Why(string reason)
        {
            if (reason == "Power it down first.") return Lang.T("Bitte zuerst den PC ausschalten.", "Power the PC down first.");
            if (reason == "Put it on a bench first.") return Lang.T("Der PC muss auf einer Werkbank stehen.", "The PC has to be on a workbench.");
            return string.IsNullOrEmpty(reason) ? Lang.T("Das geht gerade nicht.", "Not possible right now.") : reason;
        }
    }
}
