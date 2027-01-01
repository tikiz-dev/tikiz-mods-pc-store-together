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
    // that was cleared does not take over the data of the old one. What belongs to another shop is put aside under the id of that
    // shop and comes back with it, nothing is deleted. Files from before that line belong to the shop that is loaded first, but
    // not to one that has only just been started. An older save of the same shop has the same id.
    internal static class SlotFile
    {
        private const string Mark = "career ";
        // The save the shop was read from. Still empty for a shop started in this session.
        private static readonly System.Reflection.FieldInfo ReadFrom = AccessTools.Field(typeof(StoreCareer), "readFrom");
        // Which shop each file was last read for. On the way back to the menu the game no longer knows the id.
        private static readonly Dictionary<string, string> readFor = new Dictionary<string, string>();
        // Files that could not be read (locked by another program): not written either, or an empty list would replace what is in them.
        private static readonly HashSet<string> unread = new HashSet<string>();

        internal static string Id { get { StoreCareer c = StoreCareer.Instance; return c != null ? c.AnalyticsCareerId ?? "" : ""; } }

        internal static string Head { get { return Line(Id); } }

        // The lines without the one with the id, empty if there is no file for this shop. To be called at every loading, also if the file is missing.
        // save: needed while the game is still restoring a save, it sets the id of the shop only at the end of that.
        internal static string[] Read(string path, BepInEx.Logging.ManualLogSource log, StoreSaveData save = null)
        {
            string id = Valid(save != null ? save.analyticsCareerId : Id);
            readFor[path] = id;
            unread.Add(path);
            if (id.Length > 0)
            {
                string owner = System.IO.File.Exists(path) ? Owner(path) : id;
                if (owner != id && (Foreign(owner, save) || (owner.Length > 0 && System.IO.File.Exists(path + "." + id))))   // or its own file lies aside
                {
                    Aside(path, owner);
                    log.LogInfo(System.IO.Path.GetFileName(path) + " belongs to another shop and is put aside");
                }
                string mine = path + "." + id;
                if (!System.IO.File.Exists(path) && System.IO.File.Exists(mine))
                {
                    System.IO.File.Move(mine, path);
                    log.LogInfo(System.IO.Path.GetFileName(path) + " of this shop is used again");
                }
                // The id goes in right away, not only with the next change
                if (System.IO.File.Exists(path) && Owner(path) != id)
                    try { Claim(path, id); } catch (Exception e) { log.LogWarning(System.IO.Path.GetFileName(path) + " could not be marked: " + e.Message); }
            }
            string[] lines = System.IO.File.Exists(path) ? Lines(path) : new string[0];
            unread.Remove(path);
            return lines;
        }

        // For the file of another mod: the same lines, but nothing is moved or changed
        // unmarked: a file without an id counts too. For an older version of the other mod that is running and writes it that way.
        internal static string[] Peek(string path, bool unmarked = false)
        {
            string id = Valid(Id), mine = path + "." + id;
            bool here = System.IO.File.Exists(path), aside = id.Length > 0 && System.IO.File.Exists(mine);
            string owner = here ? Owner(path) : "";
            if (aside && (!here || (owner.Length > 0 && owner != id))) return Lines(mine);   // its own file lies aside
            return !here || (id.Length > 0 && owner != id && !(unmarked && owner.Length == 0) && Foreign(owner, null)) ? new string[0] : Lines(path);
        }

        // Writes the text under the id of the shop it was read for
        internal static void Write(string path, string text, System.Text.Encoding encoding = null)
        {
            if (unread.Contains(path)) return;
            if (!readFor.TryGetValue(path, out string id) || id.Length == 0) id = Valid(Id);
            if (System.IO.File.Exists(path))
            {
                string owner = Owner(path);
                if (id.Length == 0) id = owner;
                else if (owner.Length > 0 && owner != id) Aside(path, owner);
            }
            System.IO.File.WriteAllText(path, Line(id) + text, encoding ?? new System.Text.UTF8Encoding(false));
        }

        private static string Line(string id) { return id.Length > 0 ? Mark + id + "\n" : ""; }

        private static string Valid(string id) { return id != null && Guid.TryParseExact(id, "N", out _) ? id : ""; }

        private static string Owner(string path)
        {
            using (var r = new System.IO.StreamReader(path))
            {
                string first = r.ReadLine();
                return first != null && first.StartsWith(Mark, StringComparison.Ordinal) ? Valid(first.Substring(Mark.Length).Trim()) : "";
            }
        }

        private static string[] Lines(string path) { return Array.FindAll(System.IO.File.ReadAllLines(path), l => !l.StartsWith(Mark, StringComparison.Ordinal)); }

        // owner: the id in the file, another one than that of the shop, or none
        private static bool Foreign(string owner, StoreSaveData save)
        {
            StoreCareer c = StoreCareer.Instance;
            if (owner.Length == 0) return save == null && c != null && c.ActiveSlot > 0 && ReadFrom != null && ReadFrom.GetValue(c) == null;
            // A shop from before the game had ids gets a new one each time a save without an id is loaded: then the other id may be its own.
            // As soon as the save has one, the shop keeps it for good.
            return save != null || (c != null && (c.AnalyticsOrigin == "new" || SavedWithId(c)));
        }

        // Whether the save the shop was loaded from already had this id. The game keeps a copy of it before it saves for the first time.
        private static string idAsked;
        private static bool idSaved;

        private static bool SavedWithId(StoreCareer c)
        {
            try
            {
                string f = StoreSaveStorage.LoadedPath(c.ActiveSlot);
                if (!System.IO.File.Exists(f)) return false;
                string asked = c.AnalyticsCareerId + " " + f + " " + System.IO.File.GetLastWriteTimeUtc(f).Ticks;
                if (asked == idAsked) return idSaved;
                idSaved = StoreSaveStorage.TryReadFile(f, out StoreSaveData d, out _) && d != null && d.analyticsCareerId == c.AnalyticsCareerId;
                idAsked = asked;
                return idSaved;
            }
            catch (Exception) { return false; }
        }

        private static void Aside(string path, string owner)
        {
            string to = path + "." + owner;
            if (owner.Length == 0) to = Free(path + ".old");
            else if (System.IO.File.Exists(to)) System.IO.File.Move(to, Free(to + ".old"));
            System.IO.File.Move(path, to);
        }

        private static string Free(string path) { string p = path; for (int n = 2; System.IO.File.Exists(p); n++) p = path + n; return p; }

        // Puts the id into the first line and leaves everything else as it is. If there is another id, a copy stays under that one.
        private static void Claim(string path, string id)
        {
            string owner = Owner(path);
            string to = path + "." + owner;
            if (owner.Length > 0 && System.IO.File.Exists(to)) System.IO.File.Move(to, Free(to + ".old"));
            if (owner.Length > 0) System.IO.File.Copy(path, to);
            byte[] all = System.IO.File.ReadAllBytes(path), head = System.Text.Encoding.UTF8.GetBytes(Line(id));
            int start = all.Length >= 3 && all[0] == 0xEF && all[1] == 0xBB && all[2] == 0xBF ? 3 : 0, rest = start;
            if (owner.Length > 0) while (rest < all.Length && all[rest++] != '\n') { }
            var text = new byte[start + head.Length + all.Length - rest];
            Array.Copy(all, 0, text, 0, start);
            Array.Copy(head, 0, text, start, head.Length);
            Array.Copy(all, rest, text, start + head.Length, all.Length - rest);
            System.IO.File.WriteAllBytes(path, text);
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
