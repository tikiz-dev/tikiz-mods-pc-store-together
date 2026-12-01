using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Economy;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using Tikiz.Common;

namespace Tikiz.RealNames
{
    // Real brand and product names. Only texts in memory are changed: no save file, no prices, no part ids. Can be switched off while playing.
    [BepInPlugin("tikiz.realnames", "Tikiz Real Names", "1.3.0.2")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private sealed class Real { internal string Brand, Name, De, En; internal bool HasType; }

        private static Plugin I;
        private static ManualLogSource L;
        private static ConfigEntry<bool> kinds, licences, sockets;
        private static readonly Dictionary<int, Real> real = new Dictionary<int, Real>();
        private static readonly List<KeyValuePair<string, string>> brands = new List<KeyValuePair<string, string>>();
        // Originals, remembered the first time something is changed
        private static readonly Dictionary<PartDefinition, string[]> parts = new Dictionary<PartDefinition, string[]>();
        private static readonly Dictionary<UnlockDefinition, string> unlocks = new Dictionary<UnlockDefinition, string>();
        private static readonly Dictionary<LocaleTable, Dictionary<string, string>> texts = new Dictionary<LocaleTable, Dictionary<string, string>>();
        private static readonly AccessTools.FieldRef<LocaleTable, Dictionary<string, string>> Index = AccessTools.FieldRefAccess<LocaleTable, Dictionary<string, string>>("index");
        private static readonly FieldInfo Changed = AccessTools.Field(typeof(Loc), "LocaleChanged");
        private static bool telling, reported;
        private static bool On { get { return I != null && I.enabled; } }
        private float nextLook;
        private int looks = 4;

        private void Awake()
        {
            I = this; L = Logger;
            kinds = Config.Entry("Names", "ShowKind", true, "Produktart anhängen (z. B. Mauspad)", "Append the kind of product (e.g. Mouse Pad)");
            licences = Config.Entry("Names", "Licences", true, "Auch Marken in Lizenznamen", "Brands in licence names too");
            sockets = Config.Entry("Names", "Sockets", true, "Echte Sockelnamen (LGA1700)", "Real socket names (LGA1700)");
            Read(Names.Table);
            foreach (string pair in Names.Brands.Split(';')) { string[] b = pair.Split('='); brands.Add(new KeyValuePair<string, string>(b[0], b[1])); }
            ReadOwn();
            var h = new Harmony("tikiz.realnames");
            try { h.Patch(AccessTools.Method(typeof(PartEnumText), "Name", new[] { typeof(CpuSocket) }), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterSocket))); }
            catch (Exception e) { L.LogWarning("Socket names not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(Loc), "Register"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRegister))); }
            catch (Exception e) { L.LogWarning("Languages not possible: " + e.Message); }
            SceneManager.sceneLoaded += (s, m) => { nextLook = 0f; looks = 4; };
            Loc.LocaleChanged += OnLocale;
            // The switch of the whole mod comes through OnSwitch, after its patches
            Config.SettingChanged += (s, e) => { if (e.ChangedSetting.Definition.Section != "Mod") Renew(); };
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Real Names ready, " + real.Count + " names");
        }

        private void OnSwitch(bool on) { Collect(); Renew(); looks = 4; nextLook = 0f; }

        // Names already drawn do not change by themselves, shelf labels for example only with a new price or language
        private static void Renew()
        {
            if (lastSockets.Count == 0) lastSockets = Sockets();
            Dictionary<string, string> before = Shown(lastSockets);
            Apply();
            Tell();
            lastSockets = Sockets();
            Dictionary<string, string> now = Shown(lastSockets);
            var swap = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> b in before)
                if (!string.IsNullOrEmpty(b.Value) && now.TryGetValue(b.Key, out string n) && !string.IsNullOrEmpty(n) && n != b.Value) swap[b.Value] = n;
            try { Shelves(); } catch (Exception e) { L.LogWarning("Shelf labels: " + e.Message); }
            try { Redraw(swap, false); } catch (Exception e) { L.LogWarning("Redraw: " + e.Message); }
            if (swap.Count > 0 && I != null) I.StartCoroutine(I.Again(swap));
        }

        private static Dictionary<string, string> lastSockets = new Dictionary<string, string>();

        private static Dictionary<string, string> Sockets()
        {
            var l = new Dictionary<string, string>();
            foreach (CpuSocket s in Enum.GetValues(typeof(CpuSocket))) l["socket " + s] = PartEnumText.Name(s);
            return l;
        }

        private static Dictionary<string, string> Shown(Dictionary<string, string> sockets)
        {
            var l = new Dictionary<string, string>();
            foreach (PartDefinition p in parts.Keys) if (p != null) l["part " + p.partId] = p.displayName;
            foreach (UnlockDefinition u in unlocks.Keys) if (u != null) l["unlock " + u.unlockId] = u.displayName;
            LocaleTable table = Loc.Current;
            Dictionary<string, string> index = table != null && texts.ContainsKey(table) ? Index(table) : null;
            if (index != null) foreach (string k in texts[table].Keys) if (index.TryGetValue(k, out string v)) l["text " + k] = v;
            // The patch for the sockets is already gone or back when the mod is switched
            foreach (KeyValuePair<string, string> s in sockets) l[s.Key] = s.Value;
            return l;
        }

        private static void Shelves()
        {
            FieldInfo labels = AccessTools.Field(typeof(ShelfView), "labels"), seen = AccessTools.Field(typeof(ShelfView), "seenLocale");
            foreach (ShelfView v in FindObjectsByType<ShelfView>(FindObjectsInactive.Include))
            {
                var l = labels.GetValue(v) as System.Collections.IList;
                for (int i = 0; l != null && i < l.Count; i++)
                {
                    object o = l[i];
                    AccessTools.Field(o.GetType(), "shownLocale").SetValue(o, null);
                    l[i] = o;
                }
                seen.SetValue(v, null);
            }
        }

        // A second look, for everything that redraws itself a moment later from its own memory
        private System.Collections.IEnumerator Again(Dictionary<string, string> swap)
        {
            yield return new WaitForSecondsRealtime(1f);
            try { Redraw(swap, true); } catch (Exception e) { L.LogWarning("Redraw: " + e.Message); }
        }

        private static void Redraw(Dictionary<string, string> swap, bool again)
        {
            if (swap.Count == 0) return;
            var names = new List<string>(swap.Keys);
            names.Sort((a, b) => b.Length.CompareTo(a.Length));
            var any = new Regex("(?<!\\w)(?:" + string.Join("|", names.ConvertAll(Regex.Escape)) + ")(?!\\w)");
            int n = 0;
            foreach (TMP_Text t in FindObjectsByType<TMP_Text>(FindObjectsInactive.Include))
            {
                if (t == null || string.IsNullOrEmpty(t.text) || t.GetComponentInParent<TMP_InputField>(true) != null) continue;
                string now = any.Replace(t.text, m => swap[m.Value]);
                if (now == t.text) continue;
                if (again && n < 5) L.LogInfo("Still old: " + t.text.Replace("\n", " / ") + " in " + t.transform.root.name + " ... " + (t.transform.parent != null ? t.transform.parent.name + "/" : "") + t.name);
                t.text = now; n++;
            }
            L.LogInfo("Names " + (On ? "on" : "off") + ", " + swap.Count + " names, " + n + " texts redrawn" + (again ? " at the second look" : ""));
        }

        private static string FilePath { get { return Path.Combine(Paths.ConfigPath, "tikiz.realnames.txt"); } }

        private static void Read(string table)
        {
            foreach (string raw in table.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] f = line.Split('|');
                if (f.Length < 3 || !int.TryParse(f[0].Trim(), out int id)) continue;
                string kind = f.Length > 3 ? f[3].Trim() : "";
                int cut = kind.IndexOf('/');
                real[id] = new Real { Brand = f[1].Trim(), Name = f[2].Trim().Replace("\"\"", "\""), HasType = kind.Length > 0, De = cut > 0 ? kind.Substring(0, cut) : "", En = cut > 0 ? kind.Substring(cut + 1) : "" };
            }
        }

        // Own names: BepInEx\config\tikiz.realnames.txt, one line per product
        private static void ReadOwn()
        {
            try
            {
                if (File.Exists(FilePath)) { Read(File.ReadAllText(FilePath)); return; }
                var b = new StringBuilder();
                b.AppendLine("# Own names / Eigene Namen: partId | brand | name | German kind/English kind (optional, - = none)");
                b.AppendLine("# Remove the # in front of a line to change that product. / Das # vor einer Zeile entfernen, um diesen Artikel zu ändern.");
                foreach (string line in Names.Table.Split('\n')) if (line.Trim().Length > 0) b.AppendLine("# " + line.Trim().Replace("\"\"", "\""));
                File.WriteAllText(FilePath, b.ToString(), new UTF8Encoding(true));
            }
            catch (Exception e) { L.LogWarning("Own names: " + e.Message); }
        }

        private static string Word(PartCategory c, bool german)
        {
            switch (c)
            {
                case PartCategory.Keyboard: return german ? "Tastatur" : "Keyboard";
                case PartCategory.Mouse: return german ? "Maus" : "Mouse";
                case PartCategory.Headset: return "Headset";
                case PartCategory.Monitor: return "Monitor";
                case PartCategory.Speakers: return german ? "Lautsprecher" : "Speakers";
                case PartCategory.Gamepad: return "Controller";
                case PartCategory.MousePad: return german ? "Mauspad" : "Mouse Pad";
                case PartCategory.Webcam: return "Webcam";
                case PartCategory.WristSupport: return german ? "Handballenauflage" : "Wrist Rest";
                case PartCategory.Microphone: return german ? "Mikrofon" : "Microphone";
                case PartCategory.Router: return german ? "WLAN-Router" : "Wi-Fi Router";
                case PartCategory.StreamDeck: return german ? "Steuer-Deck" : "Control Deck";
                case PartCategory.Chair: return german ? "Stuhl" : "Chair";
                case PartCategory.Cable: return german ? "Kabel" : "Cable";
                default: return "";
            }
        }

        private static string Full(Real r, PartCategory c, bool german)
        {
            if (!kinds.Value) return r.Name;
            string kind = r.HasType ? (german ? r.De : r.En) : Word(c, german);
            return kind.Length == 0 ? r.Name : r.Name + " " + kind;
        }

        private static bool German(string code) { return code != null && code.StartsWith("de", StringComparison.OrdinalIgnoreCase); }

        private static string Swap(string t)
        {
            foreach (KeyValuePair<string, string> b in brands)
                for (int i = t.IndexOf(b.Key, StringComparison.Ordinal); i >= 0; i = t.IndexOf(b.Key, i + b.Value.Length, StringComparison.Ordinal))
                {
                    bool left = i == 0 || !char.IsLetterOrDigit(t[i - 1]), right = i + b.Key.Length == t.Length || !char.IsLetterOrDigit(t[i + b.Key.Length]);
                    if (left && right) t = t.Substring(0, i) + b.Value + t.Substring(i + b.Key.Length);
                }
            return t;
        }

        private void Update()
        {
            if (looks <= 0 || Time.unscaledTime < nextLook) return;
            // A few looks after every scene change, searching all the time would cost frames
            nextLook = Time.unscaledTime + 1.5f;
            if (parts.Count > 0) looks--;
            if (!Collect()) return;
            Renew();
        }

        private static bool Collect()
        {
            bool fresh = false;
            foreach (PartDefinition p in Resources.FindObjectsOfTypeAll<PartDefinition>())
                if (p != null && p.partId > 0 && !parts.ContainsKey(p)) { parts[p] = new[] { p.displayName, p.brand }; fresh = true; }
            foreach (LicenseDefinition u in Resources.FindObjectsOfTypeAll<LicenseDefinition>())
                if (u != null && !unlocks.ContainsKey(u)) { unlocks[u] = u.displayName; fresh = true; }
            if (fresh) Forget();
            return fresh;
        }

        private static void Forget()
        {
            var dead = new List<PartDefinition>();
            foreach (PartDefinition p in parts.Keys) if (p == null) dead.Add(p);
            foreach (PartDefinition p in dead) parts.Remove(p);
            var gone = new List<UnlockDefinition>();
            foreach (UnlockDefinition u in unlocks.Keys) if (u == null) gone.Add(u);
            foreach (UnlockDefinition u in gone) unlocks.Remove(u);
        }

        private static void AfterRegister() { Apply(); }

        private static void OnLocale() { if (!telling) Apply(); }

        private static void Tell()
        {
            if (telling) return;
            telling = true;
            try
            {
                var all = Changed != null ? Changed.GetValue(null) as Action : null;
                // One by one, so a page with an error does not keep the others from redrawing
                if (all != null) foreach (Delegate d in all.GetInvocationList())
                    try { ((Action)d)(); } catch (Exception e) { L.LogWarning("Refresh: " + e.Message); }
            }
            finally { telling = false; }
        }

        private static void Apply()
        {
            try
            {
                bool german = German(Loc.CurrentCode);
                int n = 0;
                foreach (KeyValuePair<PartDefinition, string[]> p in parts)
                {
                    if (p.Key == null) continue;
                    if (On && real.TryGetValue(p.Key.partId, out Real r)) { p.Key.displayName = Full(r, p.Key.Category, german); p.Key.brand = r.Brand; n++; }
                    else { p.Key.displayName = p.Value[0]; p.Key.brand = p.Value[1]; }
                }
                foreach (KeyValuePair<UnlockDefinition, string> u in unlocks)
                    if (u.Key != null && u.Value != null) u.Key.displayName = On && licences.Value ? Swap(u.Value) : u.Value;
                Translations();
                if (n > 0 && !reported) { reported = true; L.LogInfo("Real names set for " + n + " products"); }
            }
            catch (Exception e) { L.LogError(e); }
        }

        // The game prefers translated names over the name of the product itself, so both have to change.
        private static void Translations()
        {
            LocaleCatalog catalog = Loc.Catalog;
            if (catalog == null) return;
            foreach (LocaleTable table in catalog.Locales)
            {
                if (table == null) continue;
                table.TryGet("category.Mouse.plural", out _);
                Dictionary<string, string> index = Index(table);
                if (index == null) continue;
                if (!texts.TryGetValue(table, out Dictionary<string, string> old))
                {
                    old = new Dictionary<string, string>();
                    foreach (KeyValuePair<string, string> e in index)
                        if (e.Value != null && (e.Key.StartsWith("commerce.product.") || e.Key.StartsWith("commerce.licence.") || e.Key.StartsWith("commerce.stockRange.") || e.Key.StartsWith("commerce.partsRange.") || e.Key == "career.licence.sans")) old[e.Key] = e.Value;
                    texts[table] = old;
                }
                bool german = German(table.code);
                foreach (KeyValuePair<string, string> e in old)
                {
                    string value = e.Value;
                    if (On)
                    {
                        if (!e.Key.StartsWith("commerce.product.")) { if (licences.Value) value = Swap(value); }
                        else if (int.TryParse(e.Key.Substring(17), out int id) && real.TryGetValue(id, out Real r)) value = Full(r, Kind(id), german);
                    }
                    index[e.Key] = value;
                }
            }
        }

        private static PartCategory Kind(int id)
        {
            foreach (PartDefinition p in parts.Keys) if (p != null && p.partId == id) return p.Category;
            return PartCategory.None;
        }

        private static void AfterSocket(CpuSocket socket, ref string __result)
        {
            if (!On || !sockets.Value) return;
            if (socket == CpuSocket.AT300) __result = "LGA1151";
            else if (socket == CpuSocket.XR500) __result = "LGA1200";
            else if (socket == CpuSocket.LGX900) __result = "LGA1700";
        }
    }
}
