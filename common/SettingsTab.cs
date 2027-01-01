using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Frontend;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Tikiz.Common.Lang;

namespace Tikiz.Common
{
    // "Tikiz-Mods" tab in the game's settings menu. Every mod contains this file, the first one loaded builds the tab for all of them.
    internal static class SettingsTab
    {
        private const string Id = "tikizmods";
        private const string Mark = "tikiz.settingstab";
        // Raise by one whenever this file changes. The copy with the highest number draws the tab, whichever mod was loaded first,
        // so a single updated mod brings the newest settings page along and the others need no update.
        private const int Level = 10;
        private static ManualLogSource log;
        private static ConfigEntryBase capture;
        private static readonly FieldInfo Panel = AccessTools.Field(typeof(SettingsPanel), "panel");
        private static readonly FieldInfo Tab = AccessTools.Field(typeof(SettingsPanel), "tab");
        private static readonly FieldInfo Content = AccessTools.Field(typeof(SettingsPanel), "content");
        private static readonly FieldInfo Caption = AccessTools.Field(typeof(SettingsPanel), "rebindCaption");
        private static readonly FieldInfo CaptionPad = AccessTools.Field(typeof(SettingsPanel), "rebindGamepad");
        private static readonly FieldInfo Focus = AccessTools.Field(typeof(SettingsPanel), "focusAfterBuild");
        private static readonly MethodInfo Select = AccessTools.Method(typeof(SettingsPanel), "SelectTab");
        private static readonly MethodInfo Rebuild = AccessTools.Method(typeof(SettingsPanel), "Build");
        private static readonly MethodInfo Capture = AccessTools.Method(typeof(SettingsPanel), "BuildRebindCapture");
        private static readonly MethodInfo Scroll = AccessTools.Method(typeof(SettingsPanel), "ScrollArea");
        private static readonly MethodInfo Face = AccessTools.Method(typeof(SettingsPanel), "RoundedFace");
        private static readonly MethodInfo Text = AccessTools.Method(typeof(SettingsPanel), "ContentLabel");
        private static readonly MethodInfo Arrow = AccessTools.Method(typeof(SettingsPanel), "MakeArrow");
        private static readonly MethodInfo Press = AccessTools.Method(typeof(SettingsPanel), "ContentButton");
        private static readonly MethodInfo Style = AccessTools.Method(typeof(SettingsPanel), "StyleButton");
        private static readonly MethodInfo Chevron = AccessTools.Method(typeof(SettingsPanel), "DrawChevron");
        private static readonly Color Ink = new Color32(37, 40, 47, 255), Muted = new Color32(101, 105, 112, 255), Well = new Color32(234, 234, 229, 255), Lavender = new Color32(198, 189, 222, 255);
        // Fixed keys of the game at the workbench
        private static readonly Key[] Taken = { Key.Digit1, Key.Digit2, Key.P, Key.F, Key.W, Key.A, Key.S, Key.D, Key.F2, Key.F3, Key.F9, Key.Enter, Key.LeftShift, Key.RightShift, Key.LeftCtrl, Key.LeftAlt };

        // Every mod calls this at the end of its Awake: builds the tab once and applies its own on/off switch.
        internal static void Install(BaseUnityPlugin plugin, ManualLogSource logger)
        {
            log = logger;
            try { if (!Switch.IsOn(plugin)) Switch.Set(plugin, false); } catch (Exception e) { log.LogWarning("Switch: " + e.Message); }
            object now = AppDomain.CurrentDomain.GetData(Mark + ".level");
            int level = now is int n ? n : AppDomain.CurrentDomain.GetData(Mark) != null ? 0 : -1;
            if (level >= Level) return;
            var h = new Harmony("tikiz.settings");
            try
            {
                // An older copy was first: its patches go, this one takes over
                if (level >= 0) { Harmony.UnpatchID("tikiz.settings"); log.LogInfo("Settings tab: newer page takes over"); }
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "BuildSidebar"), postfix: Own(nameof(AfterSidebar)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "TabCaption"), postfix: Own(nameof(AfterCaption)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "SectionDescription"), postfix: Own(nameof(AfterDescription)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "BuildDisplay"), prefix: Own(nameof(BeforeDisplay)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "Update"), prefix: Own(nameof(BeforeUpdate)));
                AppDomain.CurrentDomain.SetData(Mark, true);
                AppDomain.CurrentDomain.SetData(Mark + ".level", Level);
                log.LogInfo("Settings tab ready");
            }
            catch (Exception e) { log.LogWarning("Settings tab not possible: " + e.Message); }
        }

        private static HarmonyMethod Own(string name) { return new HarmonyMethod(typeof(SettingsTab), name); }

        private static bool Mine(SettingsPanel p) { return (string)Tab.GetValue(p) == Id; }

        private static void AfterCaption(string id, ref string __result) { if (id == Id) __result = "Tikiz-Mods"; }

        private static void AfterDescription(SettingsPanel __instance, ref string __result)
        {
            if (Mine(__instance)) __result = T("Tasten und Optionen deiner Tikiz-Mods.", "Keys and options of your Tikiz mods.");
        }

        private static void AfterSidebar(SettingsPanel __instance)
        {
            try
            {
                capture = null;
                bool on = Mine(__instance);
                var panel = (RectTransform)Panel.GetValue(__instance);
                Transform side = panel.Find("Settings sidebar");
                SettingsPanel owner = __instance;
                Button b = SettingsPanel.MakeButton(side, "Tab " + Id, "Tikiz-Mods", 16f, 272 + 6 * 86, 248f, 72f, delegate { Select.Invoke(owner, new object[] { Id }); });
                Style.Invoke(null, new object[] { b, on ? Lavender : (Color)new Color32(52, 61, 75, 255), on ? (Color)new Color32(218, 210, 236, 255) : (Color)new Color32(68, 72, 85, 255), on ? Ink : SettingsPanel.Foreground });
                TMP_Text t = b.GetComponentInChildren<TMP_Text>();
                t.alignment = TextAlignmentOptions.MidlineLeft;
                t.fontSize = t.fontSizeMax = 24f; t.fontSizeMin = 22f;
                t.rectTransform.anchoredPosition = new Vector2(20f, -8f);
                t.rectTransform.sizeDelta = new Vector2(184f, 56f);
                if (on) Chevron.Invoke(null, new object[] { b.transform, "Selected category", 224f, 36f, 1, Ink });
            }
            catch (Exception e) { log.LogWarning("Settings tab: " + e.Message); }
        }

        private static bool BeforeDisplay(SettingsPanel __instance)
        {
            if (!Mine(__instance)) return true;
            try { Draw(__instance); } catch (Exception e) { log.LogError(e); }
            return false;
        }

        private static string Tag(ConfigEntryBase e, string prefix)
        {
            foreach (object o in e.Description.Tags) if (o is string s && s.StartsWith(prefix)) return s.Substring(prefix.Length);
            return null;
        }

        private static bool Shown(ConfigEntryBase e) { return Tag(e, "hidden") == null; }

        // One of the two halves of "German|English"
        private static string Half(string t, char sep) { if (t == null) return null; int i = t.IndexOf(sep); return i < 0 ? t : T(t.Substring(0, i), t.Substring(i + 1)); }

        private static string Help(ConfigEntryBase e) { return Half(Tag(e, "help:"), '|'); }

        private static string Group(ConfigEntryBase e) { return Tag(e, "group:") ?? ""; }

        private static string GroupName(string g) { return Half(g.Substring(g.IndexOf('|') + 1), '|'); }

        // Only options that have an effect right now
        private static bool Useful(PluginInfo m, ConfigEntryBase e, int depth = 0)
        {
            string need = Tag(e, "needs:");
            if (need == null || depth > 4) return true;
            bool want = !need.StartsWith("!");
            // A switch that is hidden itself hides what hangs on it
            foreach (ConfigDefinition d in m.Instance.Config.Keys)
                if (d.Key == need.TrimStart('!') && m.Instance.Config[d].BoxedValue is bool b) return b == want && Useful(m, m.Instance.Config[d], depth + 1);
            return true;
        }

        private static bool HasDependents(PluginInfo m, ConfigEntryBase e)
        {
            foreach (ConfigDefinition d in m.Instance.Config.Keys)
            {
                string need = Tag(m.Instance.Config[d], "needs:");
                if (need != null && need.TrimStart('!') == e.Definition.Key) return true;
            }
            return false;
        }

        // Every stretch of the list with its height, in the order it is drawn
        private static List<string> Groups(List<ConfigEntryBase> l)
        {
            var g = new List<string>();
            foreach (ConfigEntryBase e in l) if (!g.Contains(Group(e))) g.Add(Group(e));
            g.Sort(string.CompareOrdinal);
            return g;
        }

        private static string Name(ConfigEntryBase e) { return T(Tag(e, "de:"), Tag(e, "en:")) ?? e.Definition.Key; }

        private static List<PluginInfo> Mods()
        {
            var l = new List<PluginInfo>();
            foreach (PluginInfo p in Chainloader.PluginInfos.Values) if (p.Instance != null && p.Metadata.GUID.StartsWith("tikiz.")) l.Add(p);
            l.Sort((a, b) => string.CompareOrdinal(a.Metadata.GUID, b.Metadata.GUID));
            return l;
        }

        private static TMP_Text Put(Transform parent, string name, string value, int size, float x, float y, float w, float h, bool bold, Color c)
        {
            return (TMP_Text)Text.Invoke(null, new object[] { parent, name, value, size, x, y, w, h, bold, (Color?)c });
        }

        private static string notice = "", noticeFor = "";
        private static readonly Color Line = new Color32(220, 221, 217, 255), Pale = new Color32(218, 210, 236, 255);

        // Where we are: mod, or mod/group, or report
        private static string here = "";

        private const float NavW = 288f, PageX = 312f, PageW = 712f;

        private static string About(string guid)
        {
            switch (guid)
            {
                case "tikiz.autoday": return T("Öffnet morgens, beendet abends, stellt das Tempo der Uhr.", "Opens in the morning, ends the day, sets the pace of the clock.");
                case "tikiz.benchautopilot": return T("Baut und repariert PCs auf Tastendruck.", "Builds and repairs PCs with one key press.");
                case "tikiz.branchmanager": return T("Eine Filialleitung, die den Laden für dich führt.", "A branch manager who runs the shop for you.");
                case "tikiz.crate": return T("Eine Tragekiste für zehn verschiedene Artikel.", "A carry crate for ten different items.");
                case "tikiz.quicksell": return T("Alle defekten oder gebrauchten Teile auf einmal verkaufen.", "Sell all broken or used parts at once.");
                case "tikiz.racksigns": return T("Eigene Schilder über den PC-Regalen.", "Your own signs above the PC storage shelves.");
                case "tikiz.rackfix": return T("Volle Lagerregale aufnehmen, Fächer genau treffen.", "Pick up full storage racks, hit the bay you aim at.");
                case "tikiz.smarthelpers": return T("Regeln für die Lagerhelfer.", "Rules for the stock helpers.");
                case "tikiz.tablet": return T("Der Laden-PC von überall, ohne hinzulaufen.", "The shop computer from anywhere, without walking to it.");
                case "tikiz.realnames": return T("Echte Marken- und Produktnamen.", "Real brand and product names.");
                case "tikiz.screwhelper": return T("Schrauben und Ausbauen mit weniger Klicks.", "Screwing and removing with fewer clicks.");
                case "tikiz.skipintro": return T("Überspringt die Logos beim Start.", "Skips the logos at the start.");
                case "tikiz.stockmanager": return T("Neue App am Laden-PC für Bestand und Preise.", "A new app on the shop computer for stock and prices.");
                case "tikiz.trolleybay": return T("Zwei Parkbuchten für die Rollwagen.", "Two parking slots for the box trolleys.");
                case "tikiz.bank": return T("Ein Kreditrahmen, der mit deinem Laden wächst, zurückgezahlt in deinem Tempo.", "A credit line that grows with your shop, paid back at your own pace.");
                case "tikiz.buildplans": return T("Vorlagen neu anlegen und ändern, mit Bildern wie im Teile-Shop.", "Create and change build plans, with pictures like in the parts shop.");
                case "tikiz.pcxray": return T("Zeigt, was in einem PC steckt, ohne ihn zu öffnen.", "Shows what is inside a PC without opening it.");
                case "tikiz.workshopcrew": return T("Bis zu drei Werkstatt-Mitarbeiter bauen und reparieren PCs.", "Up to three workshop workers build and repair PCs.");
                case "tikiz.workshopjobs": return T("Mehr Reparaturaufträge und Abholen nach Ladenschluss.", "More repair jobs and collection after closing time.");
                default: return "";
            }
        }

        private static string Short(PluginInfo m) { return m.Metadata.Name.StartsWith("Tikiz ") ? m.Metadata.Name.Substring(6) : m.Metadata.Name; }

        private static List<ConfigEntryBase> Options(PluginInfo m)
        {
            var all = new List<ConfigEntryBase>();
            foreach (ConfigDefinition d in m.Instance.Config.Keys) if (Shown(m.Instance.Config[d])) all.Add(m.Instance.Config[d]);
            all.RemoveAll(e => !Useful(m, e));
            // What depends on a switch stands right below it
            var l = new List<ConfigEntryBase>();
            foreach (ConfigEntryBase e in all)
            {
                string need = Tag(e, "needs:");
                if (need != null && all.Exists(x => x.Definition.Key == need.TrimStart('!'))) continue;
                Below(all, e, l, 0);
            }
            return l;
        }

        // The option, then everything that hangs on it, and what hangs on that
        private static void Below(List<ConfigEntryBase> all, ConfigEntryBase e, List<ConfigEntryBase> l, int depth)
        {
            if (l.Contains(e)) return;
            l.Add(e);
            if (depth > 4) return;
            foreach (ConfigEntryBase c in all) { string n = Tag(c, "needs:"); if (n != null && n.TrimStart('!') == e.Definition.Key) Below(all, c, l, depth + 1); }
        }

        private static void Go(SettingsPanel owner, string where, string focus)
        {
            // The game keeps the scroll position when it builds the page again, another page starts at its top
            if (here != where && pageView != null && pageView.content != null) { pageView.StopMovement(); pageView.content.anchoredPosition = Vector2.zero; }
            here = where; noticeFor = ""; Focus.SetValue(owner, focus); Rebuild.Invoke(owner, null);
        }

        // The page on the right
        private static ScrollRect pageView;

        // ---- How high a text really gets, in the font, size and width it is drawn with. Remembered per text, width and language.
        private static readonly Dictionary<string, float> highs = new Dictionary<string, float>();
        private static Transform probeIn;
        private static TMP_Text probe, probeBold;

        private static float High(string text, int size, float width, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            string id = PcStore.Localization.Loc.CurrentCode + "/" + size + (bold ? "b/" : "/") + width + "/" + text;
            if (highs.TryGetValue(id, out float high)) return high;
            TMP_Text t = bold ? probeBold : probe;
            if (t == null)
            {
                // Same way as every text of the page, so it has the same font. Empty, gone after drawing.
                t = Put(probeIn, "Tikiz measure", "", size, 0f, 0f, width, 10f, bold, Ink);
                if (bold) probeBold = t; else probe = t;
            }
            t.enableAutoSizing = false; t.fontSize = size; t.textWrappingMode = TextWrappingModes.Normal;
            // One unit narrower than drawn: a line that only just fits never breaks differently on the page
            high = Mathf.Ceil(t.GetPreferredValues(text, width - 1f, 0f).y);
            if (high <= 0f) return size * 1.4f;   // font not ready yet, measured again next time
            if (highs.Count > 600) highs.Clear();
            highs[id] = high;
            return high;
        }

        private static void DropProbes()
        {
            foreach (TMP_Text t in new[] { probe, probeBold }) if (t != null) { t.gameObject.SetActive(false); UnityEngine.Object.Destroy(t.gameObject); }
            probe = probeBold = null; probeIn = null;
        }

        // A text of several lines at its full size, never shrunk
        private static TMP_Text Lines(Transform parent, string name, string value, int size, float x, float y, float w, float h, bool bold, Color c)
        {
            TMP_Text t = Put(parent, name, value, size, x, y, w, h, bold, c);
            t.enableAutoSizing = false; t.fontSize = size;
            t.alignment = TextAlignmentOptions.TopLeft; t.textWrappingMode = TextWrappingModes.Normal;
            return t;
        }

        // One line on the left
        private static void Nav(SettingsPanel owner, RectTransform parent, string id, string text, float y, float h, float indent, int size, bool on, bool faint, Action click)
        {
            var b = (Button)Press.Invoke(null, new object[] { parent, id + " nav", text, indent, y, NavW - indent, h, click });
            Style.Invoke(null, new object[] { b, on ? Lavender : indent > 0f ? new Color(1f, 1f, 1f, 0f) : Color.white, on ? Pale : Lavender, faint ? Muted : Ink });
            TMP_Text t = b.GetComponentInChildren<TMP_Text>();
            t.alignment = TextAlignmentOptions.MidlineLeft;
            t.enableAutoSizing = true; t.fontSize = t.fontSizeMax = size; t.fontSizeMin = size - 4;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.rectTransform.anchoredPosition = new Vector2(14f, 0f);
            t.rectTransform.sizeDelta = new Vector2(NavW - indent - 24f, h);
        }

        // The list on the left, for its position after redrawing, and what was chosen then
        private static ScrollRect navList;
        private static string navFor;

        // An area of the page that scrolls if its content is higher than the page
        private static RectTransform Area(SettingsPanel owner, RectTransform root, string name, float x, float w, float gap, float high)
        {
            var area = (RectTransform)Scroll.Invoke(owner, new object[] { root, name, 0f, 600f, high });
            var view = (RectTransform)area.parent;
            var outer = (RectTransform)view.parent;
            outer.anchoredPosition = new Vector2(x, 0f); outer.sizeDelta = new Vector2(w + gap + 12f, 600f);
            view.sizeDelta = new Vector2(w, 600f); area.sizeDelta = new Vector2(w, area.sizeDelta.y);
            var bar = (RectTransform)outer.Find("Scrollbar");
            if (bar != null) { bar.anchoredPosition = new Vector2(w + gap, 0f); if (high <= 600.5f) { outer.GetComponent<ScrollRect>().verticalScrollbar = null; bar.gameObject.SetActive(false); } }
            return area;
        }

        private static void Draw(SettingsPanel owner)
        {
            var root = (RectTransform)Content.GetValue(owner);
            probeIn = root;
            try { DrawPage(owner, root); } finally { DropProbes(); }
        }

        private static void DrawPage(SettingsPanel owner, RectTransform root)
        {
            List<PluginInfo> mods = Mods();
            PluginInfo sel = null;
            foreach (PluginInfo m in mods) if (here == m.Metadata.GUID || here.StartsWith(m.Metadata.GUID + "/")) sel = m;
            if (sel == null && here != "report" && mods.Count > 0) { sel = mods[0]; here = sel.Metadata.GUID; }
            string group = "";
            if (sel != null && Switch.IsOn(sel.Instance))
            {
                List<string> g = Groups(Options(sel));
                if (here.Length > sel.Metadata.GUID.Length) group = here.Substring(sel.Metadata.GUID.Length + 1);
                if (!g.Contains(group)) group = g.Count > 0 ? g[0] : "";
            }

            // Left: the mods, and the parts of the one that is chosen
            int groups = sel != null && Switch.IsOn(sel.Instance) ? Groups(Options(sel)).FindAll(x => x.Length > 0).Count : 0;
            int lines = groups == 0 ? 0 : Groups(Options(sel)).Count;
            // Never too flat to read and to hit: with many mods the list scrolls instead
            float modH = Mathf.Clamp((600f - lines * 30f - (mods.Count + 1) * 4f) / (mods.Count + 1), 26f, 44f);
            float listH = lines * 30f + (mods.Count + 1) * (modH + 4f);
            // The game destroys the old page only at the end of the frame, so its position can still be read
            bool again = navList != null && navFor == here;
            float listY = navList != null ? navList.content.anchoredPosition.y : 0f, top = 0f, bottom = 0f;
            RectTransform list = Area(owner, root, "Tikiz list", 0f, NavW, 4f, listH);
            navList = list.GetComponentInParent<ScrollRect>(); navFor = here;
            float y = 0f;
            foreach (PluginInfo m in mods)
            {
                string id = m.Metadata.GUID;
                bool on = Switch.IsOn(m.Instance);
                if (m == sel) { top = y; bottom = y + modH + lines * 30f; }
                Nav(owner, list, id, Short(m) + (on ? "" : T("  (aus)", "  (off)")), y, modH, 0f, 20, m == sel && groups == 0, !on, delegate { Go(owner, id, id + " nav"); });
                y += modH + 4f;
                if (m != sel || groups == 0) continue;
                foreach (string g in Groups(Options(m)))
                {
                    string to = id + "/" + g;
                    // (options without a group stood under an empty entry when the mod also had groups, Stock Manager 17.12.2026)
                    if (here == to) { top = y; bottom = y + 30f; }
                    Nav(owner, list, to, g.Length == 0 ? T("Allgemein", "General") : GroupName(g), y - 2f, 28f, 20f, 17, g == group, false, delegate { Go(owner, to, to + " nav"); });
                    y += 30f;
                }
            }
            if (sel == null) { top = y; bottom = y + modH; }
            Nav(owner, list, "report", T("Problem melden", "Report a problem"), y, modH, 0f, 20, here == "report", false, delegate { Go(owner, "report", "report nav"); });

            // What was just chosen is in sight, otherwise the list stays where it was
            if (!again) listY = Mathf.Min(Mathf.Max(listY, bottom - 600f), top);
            list.anchoredPosition = new Vector2(0f, Mathf.Clamp(listY, 0f, Mathf.Max(0f, listH - 600f)));

            // Right: one card
            var rows = new List<ConfigEntryBase>();
            if (sel != null && Switch.IsOn(sel.Instance)) foreach (ConfigEntryBase e in Options(sel)) if (Group(e) == group) rows.Add(e);
            float top0 = sel == null ? 0f : TitleHeight(sel, GroupName(group)), total = 16f;
            foreach (ConfigEntryBase e in rows) total += RowHeight(e);
            float high = sel == null ? 640f : top0 + total;   // Meldeseite: Formular plus Mod-Knoepfe, mit Scrollen
            // Created last, so the game keeps the position of this one by itself
            RectTransform area = Area(owner, root, "Tikiz page", PageX, PageW + 8f, 12f, high);
            pageView = area.GetComponentInParent<ScrollRect>();
            if (sel == null) { Problem(area, mods); return; }

            Title(owner, area, sel, GroupName(group));
            if (rows.Count == 0)
            {
                Put(area, "Tikiz none", Switch.IsOn(sel.Instance) ? T("Hier gibt es nichts einzustellen.", "There is nothing to set here.") : T("Diese Mod ist aus.", "This mod is off."), 20, 0f, top0 + 8f, PageW, 40f, false, Muted);
                return;
            }
            RectTransform card = SettingsPanel.Rect(area, "Tikiz card", 0f, top0, PageW, total);
            Face.Invoke(null, new object[] { card, Color.white, false });
            float at = 8f;
            for (int i = 0; i < rows.Count; i++)
            {
                bool child = Tag(rows[i], "needs:") != null;
                if (i > 0 && !child) Bar(card, 20f, at, PageW - 40f, 1f, Line);
                Row(owner, card, sel, sel.Metadata.GUID + "." + rows[i].Definition.Key, rows[i], at, child);
                at += RowHeight(rows[i]);
            }
        }

        private static void Bar(Transform parent, float x, float y, float w, float h, Color c)
        {
            Image i = SettingsPanel.Rect(parent, "Line", x, y, w, h).gameObject.AddComponent<Image>();
            i.color = c; i.raycastTarget = false;
        }

        // Name of the mod with its section, below it what the mod does, or why it cannot be switched off. Next to both the switch.
        private const float TitleW = 590f;

        private static string Head(PluginInfo m, string group) { return Short(m) + (group.Length > 0 && Switch.IsOn(m.Instance) ? ": " + group : ""); }

        private static string Sub(PluginInfo m) { string id = m.Metadata.GUID; return noticeFor == id ? notice : About(id) + "  " + T("Version ", "Version ") + m.Metadata.Version; }

        private static float NameHeight(PluginInfo m, string group) { return Mathf.Max(40f, High(Head(m, group), 26, TitleW, true) + 4f); }

        private static float SubHeight(PluginInfo m) { return Mathf.Max(30f, High(Sub(m), 17, TitleW, false) + 6f); }

        // Where the card below begins: 84 with one line each
        private static float TitleHeight(PluginInfo m, string group) { return NameHeight(m, group) + SubHeight(m) + 14f; }

        private static void Title(SettingsPanel owner, RectTransform area, PluginInfo m, string group)
        {
            string id = m.Metadata.GUID;
            bool on = Switch.IsOn(m.Instance);
            float nameH = NameHeight(m, group), subH = SubHeight(m);
            Lines(area, id + " name", Head(m, group), 26, 0f, 0f, TitleW, nameH, true, Ink).alignment = TextAlignmentOptions.MidlineLeft;
            Lines(area, id + " about", Sub(m), 17, 0f, nameH, TitleW, subH, false, Muted).alignment = TextAlignmentOptions.MidlineLeft;
            Action flip = delegate
            {
                noticeFor = "";
                string why = on ? Switch.Block(m.Instance) : null;
                if (why != null) { noticeFor = id; notice = why; }
                else try { Switch.Set(m.Instance, !on); } catch (Exception e) { log.LogError(e); }
                Focus.SetValue(owner, id + " switch");
                Rebuild.Invoke(owner, null);
            };
            Toggle(area, id + " switch", PageW - 84f, 16f, () => Switch.IsOn(m.Instance), flip);
        }

        // Two states, drawn as a slider
        private static void Toggle(Transform parent, string name, float x, float y, Func<bool> state, Action flip)
        {
            Button b = null; RectTransform knob = null;
            Action paint = delegate
            {
                bool v = state();
                Style.Invoke(null, new object[] { b, (Color)(v ? new Color32(150, 132, 198, 255) : new Color32(203, 204, 200, 255)), (Color)(v ? new Color32(168, 152, 212, 255) : new Color32(186, 187, 183, 255)), Ink });
                if (knob != null) knob.anchoredPosition = new Vector2(v ? 40f : 4f, -4f);
            };
            Action click = delegate { flip(); if (b != null) paint(); };
            b = (Button)Press.Invoke(null, new object[] { parent, name, "", x, y, 72f, 36f, click });
            knob = SettingsPanel.Rect(b.transform, "Knob", 4f, 4f, 28f, 28f);
            Face.Invoke(null, new object[] { knob, Color.white, false });
            paint();
        }

        private static bool Wide(ConfigEntryBase e) { return !(e.BoxedValue is bool) || Tag(e, "names:") != null; }

        private static float TextWidth(ConfigEntryBase e) { return LabelWidth(e) - (Tag(e, "needs:") != null ? 24f : 0f); }

        // Measured, so every line of the help has its place. 0 without a help.
        private static float HelpHeight(ConfigEntryBase e) { return High(Help(e), 15, TextWidth(e), false); }

        private static float LabelWidth(ConfigEntryBase e) { return Ordered(e) ? 660f : Wide(e) ? 372f : 580f; }

        private static float HeadHeight(ConfigEntryBase e) { float h = HelpHeight(e); return h <= 0f ? 44f : 48f + h; }

        private static float RowHeight(ConfigEntryBase e) { return HeadHeight(e) + (Ordered(e) ? Items(e).Length * 40f + 8f : 0f); }

        // A list whose order is the setting: the value is its keys with commas, the names come from "names"
        private static bool Ordered(ConfigEntryBase e) { return e.BoxedValue is string && Tag(e, "order") != null; }

        private static string[] Items(ConfigEntryBase e)
        {
            var l = new List<string>();
            foreach (string p in Convert.ToString(e.BoxedValue).Split(',')) if (p.Trim().Length > 0) l.Add(p.Trim());
            return l.ToArray();
        }

        private static string ItemName(ConfigEntryBase e, string key)
        {
            string all = Tag(e, "names:");
            if (all != null)
                foreach (string one in all.Split(';'))
                {
                    int i = one.IndexOf('=');
                    if (i > 0 && one.Substring(0, i) == key) return Half(one.Substring(i + 1), '/');
                }
            return key;
        }

        // Cards that are dragged with the mouse or moved with their arrows
        private static void OrderList(SettingsPanel owner, RectTransform row, string id, ConfigEntryBase e, float x, float top)
        {
            string[] items = Items(e);
            float w = PageW - 20f - x;
            Action<int, int> move = delegate (int from, int to)
            {
                if (to != from && from >= 0 && from < items.Length && to >= 0 && to < items.Length)
                {
                    var l = new List<string>(items);
                    string it = l[from];
                    l.RemoveAt(from); l.Insert(to, it);
                    e.BoxedValue = string.Join(",", l.ToArray());
                }
                Rebuild.Invoke(owner, null);
            };
            var cards = new RectTransform[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                int at = i;
                RectTransform card = SettingsPanel.Rect(row, id + " card " + i, x, top + i * 40f, w, 36f);
                cards[i] = card;
                Face.Invoke(null, new object[] { card, Well, true });
                TMP_Text t = Put(card, id + " item " + i, (i + 1) + ".  " + ItemName(e, items[i]), 18, 14f, 0f, w - 110f, 36f, true, Ink);
                t.alignment = TextAlignmentOptions.MidlineLeft; t.textWrappingMode = TextWrappingModes.NoWrap; t.raycastTarget = false;
                DragCard drag = card.gameObject.AddComponent<DragCard>();
                drag.Index = i; drag.Count = items.Length; drag.Step = 40f; drag.Moved = move; drag.All = cards;
                if (i > 0) Turn(card, id + " up " + i, w - 84f, true, delegate { Focus.SetValue(owner, id + (at - 1 > 0 ? " up " + (at - 1) : " down 0")); move(at, at - 1); });
                if (i < items.Length - 1) Turn(card, id + " down " + i, w - 44f, false, delegate { Focus.SetValue(owner, id + (at + 1 < items.Length - 1 ? " down " + (at + 1) : " up " + (at + 1))); move(at, at + 1); });
            }
        }

        private static void Turn(Transform parent, string name, float x, bool up, Action act)
        {
            var b = (Button)Press.Invoke(null, new object[] { parent, name, "", x, 2f, 36f, 32f, act });
            Style.Invoke(null, new object[] { b, Color.white, Lavender, Ink });
            for (int i = 0; i < 2; i++)
            {
                RectTransform r = SettingsPanel.Rect(b.transform, "Chevron", 14f + i * 8f, 16f, 12f, 2f);
                r.pivot = new Vector2(0.5f, 0.5f);
                r.localRotation = Quaternion.Euler(0f, 0f, (i == 0 ? 45f : -45f) * (up ? 1f : -1f));
                SettingsPanel.Paint(r, Ink);
            }
        }

        private static void Row(SettingsPanel owner, RectTransform card, PluginInfo m, string id, ConfigEntryBase e, float y, bool child)
        {
            float high = RowHeight(e), x = child ? 44f : 20f;
            float help = HelpHeight(e);
            RectTransform row = SettingsPanel.Rect(card, id + " row", 0f, y, PageW, high);
            if (child) Bar(row, 24f, 6f, 3f, high - 12f, Lavender);
            float w = TextWidth(e);
            Put(row, id + " label", Name(e), 20, x, help > 0f ? 8f : 2f, w, help > 0f ? 28f : 40f, true, Ink).textWrappingMode = TextWrappingModes.NoWrap;
            if (help > 0f) Lines(row, id + " help", Help(e), 15, x, 36f, w, help + 2f, false, Muted);
            if (Ordered(e)) { OrderList(owner, row, id, e, x, HeadHeight(e)); return; }
            float mid = high / 2f;
            Action after = delegate { if (HasDependents(m, e)) Rebuild.Invoke(owner, null); };
            if (!Wide(e))
            {
                Toggle(row, id + " switch", PageW - 92f, mid - 18f, () => (bool)e.BoxedValue, delegate { Change(e, 1); after(); });
                return;
            }
            float left = PageW - 20f - 292f;
            if (e.SettingType == typeof(Key))
            {
                Action press = delegate
                {
                    capture = e;
                    Focus.SetValue(owner, id + " key");
                    Caption.SetValue(owner, Name(e)); CaptionPad.SetValue(owner, false);
                    Capture.Invoke(owner, null);
                };
                Press.Invoke(null, new object[] { row, id + " key", Game.KeyText((Key)e.BoxedValue), left + 44f, mid - 18f, 204f, 36f, press });
                return;
            }
            RectTransform well = SettingsPanel.Rect(row, "Value well", left + 40f, mid - 18f, 212f, 36f);
            Face.Invoke(null, new object[] { well, Well, false });
            TMP_Text value = Put(row, id + " value", Show(e), 18, left + 44f, mid - 18f, 204f, 36f, true, Ink);
            value.alignment = TextAlignmentOptions.Center; value.textWrappingMode = TextWrappingModes.NoWrap; value.fontSizeMin = 12f;
            Action less = delegate { Change(e, -1); if (value != null) value.text = Show(e); after(); };
            Action more = delegate { Change(e, 1); if (value != null) value.text = Show(e); after(); };
            Step(row, "Previous " + id, left, mid - 18f, -1, less);
            Step(row, "Next " + id, left + 256f, mid - 18f, 1, more);
        }

        private static void Step(Transform parent, string name, float x, float y, int direction, Action act)
        {
            var b = (Button)Press.Invoke(null, new object[] { parent, name, "", x, y, 36f, 36f, act });
            Chevron.Invoke(null, new object[] { b.transform, "Chevron", 18f, 18f, direction, Ink });
        }

        // "Report a problem" in zwei Schritten: 1. Mods waehlen (mehrere moeglich), "Weiter". 2. Art, Name (freiwillig), Titel, Beschreibung, "Senden".
        // Ohne den Klick auf Senden geht nichts raus. Das Protokoll geht immer mit (ohne persoenliche Daten).
        private static int kind;   // 0 = bug, 1 = suggestion
        private static readonly List<PluginInfo> chosen = new List<PluginInfo>();
        private static TMP_InputField userBox, titleBox, descBox;
        private static RectTransform stepOne, stepTwo; private static Action restart;
        private static RectTransform Box(RectTransform area, string name)
        {
            var go = new GameObject(name, typeof(RectTransform)); var rt = (RectTransform)go.transform; rt.SetParent(area, false);
            rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(1f, 1f); rt.pivot = new Vector2(0f, 1f); rt.anchoredPosition = Vector2.zero; rt.sizeDelta = new Vector2(0f, 1000f);
            return rt;
        }
        private static string ChosenNames() { var l = new List<string>(); foreach (var p in chosen) l.Add(p.Metadata.Name.Replace("Tikiz ", "")); return string.Join(", ", l.ToArray()); }

        private static void Problem(RectTransform area, List<PluginInfo> mods)
        {
            chosen.Clear();
            stepOne = Box(area, "tikiz report step one"); stepTwo = Box(area, "tikiz report step two");
            // ---- Schritt 1: Mods waehlen
            Put(stepOne, "tikiz report title", T("Problem melden oder Vorschlag machen", "Report a problem or suggest something"), 26, 0f, 0f, PageW, 40f, true, Ink);
            TMP_Text hint1 = Put(stepOne, "tikiz report pick label", T("Um welche Mod geht es? Du kannst mehrere wählen.", "Which mod is it about? You can pick several."), 18, 0f, 44f, PageW, 30f, false, Muted);
            var modButtons = new List<KeyValuePair<Button, PluginInfo>>();
            Action markMods = delegate { foreach (var kv in modButtons) kv.Key.GetComponentInChildren<TMP_Text>().text = (chosen.Contains(kv.Value) ? "● " : "") + kv.Value.Metadata.Name.Replace("Tikiz ", ""); };
            int n = 0;
            foreach (PluginInfo p in mods)
            {
                PluginInfo m = p;
                Action toggle = delegate { if (chosen.Contains(m)) chosen.Remove(m); else chosen.Add(m); markMods(); };
                var mb = (Button)Press.Invoke(null, new object[] { stepOne, "tikiz report mod " + n, m.Metadata.Name.Replace("Tikiz ", ""), (n % 3) * 240f, 84f + (n / 3) * 54f, 232f, 46f, toggle });
                modButtons.Add(new KeyValuePair<Button, PluginInfo>(mb, m));
                n++;
            }
            float y1 = 84f + ((n + 2) / 3) * 54f + 10f;
            TMP_Text chosenLine = null; TMP_Text text = null;
            Action next = delegate
            {
                if (chosen.Count == 0) { hint1.text = T("Bitte mindestens eine Mod wählen.", "Please pick at least one mod."); return; }
                chosenLine.text = T("Betrifft: ", "About: ") + ChosenNames();
                stepOne.gameObject.SetActive(false); stepTwo.gameObject.SetActive(true);
            };
            Accent((Button)Press.Invoke(null, new object[] { stepOne, "tikiz report next", T("Weiter", "Next"), 0f, y1, 472f, 52f, next }));
            Action info = delegate { Application.OpenURL(Report.InfoUrl); };
            Press.Invoke(null, new object[] { stepOne, "tikiz report info", T("Was wird gesendet?", "What is sent?"), 480f, y1, 232f, 52f, info });

            // ---- Schritt 2: Formular
            Action back = delegate { stepTwo.gameObject.SetActive(false); stepOne.gameObject.SetActive(true); };
            Press.Invoke(null, new object[] { stepTwo, "tikiz report back", T("‹ Zurück", "‹ Back"), 0f, 0f, 160f, 40f, back });
            chosenLine = Put(stepTwo, "tikiz report chosen", "", 18, 176f, 6f, PageW - 176f, 30f, true, Ink);
            text = Put(stepTwo, "tikiz report label", T("Ohne deinen Klick auf Senden geht nichts raus. Das Protokoll geht mit (ohne persönliche Daten), das hilft uns beim Verstehen.", "Nothing is sent until you click Send. The log goes along (no personal data), it helps us understand."), 16, 0f, 50f, PageW, 50f, false, Muted);
            text.alignment = TextAlignmentOptions.TopLeft; text.textWrappingMode = TextWrappingModes.Normal;
            Button bug = null, idea = null;
            Action mark = delegate
            {
                if (bug != null) bug.GetComponentInChildren<TMP_Text>().text = (kind == 0 ? "● " : "○ ") + T("Fehler", "Bug");
                if (idea != null) idea.GetComponentInChildren<TMP_Text>().text = (kind == 1 ? "● " : "○ ") + T("Vorschlag", "Suggestion");
            };
            bug = (Button)Press.Invoke(null, new object[] { stepTwo, "tikiz report kind bug", "", 0f, 106f, 232f, 46f, (Action)delegate { kind = 0; mark(); } });
            idea = (Button)Press.Invoke(null, new object[] { stepTwo, "tikiz report kind idea", "", 240f, 106f, 232f, 46f, (Action)delegate { kind = 1; mark(); } });
            mark();
            TMP_FontAsset font = text.font;
            Put(stepTwo, "tikiz report user label", T("Nutzername (freiwillig)", "User name (optional)"), 18, 0f, 164f, PageW, 26f, true, Ink);
            userBox = Field(stepTwo, "tikiz report user box", 0f, 192f, PageW - 10f, 44f, T("z. B. dein Name auf Nexus Mods, dann können wir dir dort antworten", "e.g. your Nexus Mods name, so we can reply to you there"), false, 60, font);
            Put(stepTwo, "tikiz report title label", T("Titel", "Title"), 18, 0f, 246f, PageW, 26f, true, Ink);
            titleBox = Field(stepTwo, "tikiz report title box", 0f, 274f, PageW - 10f, 44f, T("Kurz, worum es geht", "In short, what it is about"), false, 120, font);
            Put(stepTwo, "tikiz report desc label", T("Beschreibung", "Description"), 18, 0f, 328f, PageW, 26f, true, Ink);
            descBox = Field(stepTwo, "tikiz report desc box", 0f, 356f, PageW - 10f, 120f, T("Was ist passiert oder was wünschst du dir? Wann tritt es auf?", "What happened or what would you like? When does it happen?"), true, 2000, font);
            Action submit = delegate { if (chosen.Count > 0) Send(text, mods, chosen[0], false); };
            Accent((Button)Press.Invoke(null, new object[] { stepTwo, "tikiz report send", T("Senden", "Send"), 0f, 492f, 472f, 52f, submit }));
            restart = delegate { chosen.Clear(); markMods(); stepTwo.gameObject.SetActive(false); stepOne.gameObject.SetActive(true); hint1.text = T("Um welche Mod geht es? Du kannst mehrere wählen.", "Which mod is it about? You can pick several."); };
            stepTwo.gameObject.SetActive(false);
        }
        // Hervorgehobener Knopf in der Farbe des Fertig-Knopfs der Einstellungen
        private static void Accent(Button b)
        {
            if (b == null) return;
            var img = b.GetComponent<Image>(); if (img != null) img.color = new Color32(244, 178, 136, 255);
            var cb = b.colors; cb.normalColor = Color.white; cb.highlightedColor = new Color(1.06f, 1.06f, 1.06f); b.colors = cb;
        }
        // Eingabefeld im Stil der Einstellungen (helles Feld, dunkle Schrift)
        private static TMP_InputField Field(RectTransform parent, string name, float x, float y, float w, float h, string hint, bool multi, int limit, TMP_FontAsset font)
        {
            var go = new GameObject(name, typeof(RectTransform)); var rt = (RectTransform)go.transform; rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f); rt.pivot = new Vector2(0f, 1f); rt.anchoredPosition = new Vector2(x, -y); rt.sizeDelta = new Vector2(w, h);
            var bg = go.AddComponent<Image>(); bg.color = new Color32(250, 250, 248, 255);
            var ol = go.AddComponent<UnityEngine.UI.Outline>(); ol.effectColor = Line; ol.effectDistance = new Vector2(1f, -1f);
            var areaGo = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D)); var art = (RectTransform)areaGo.transform; art.SetParent(rt, false);
            art.anchorMin = Vector2.zero; art.anchorMax = Vector2.one; art.offsetMin = new Vector2(12f, 8f); art.offsetMax = new Vector2(-12f, -8f);
            TextMeshProUGUI Make(string n, Color col, bool italic)
            {
                var tg = new GameObject(n, typeof(RectTransform)); var tr = (RectTransform)tg.transform; tr.SetParent(art, false);
                tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one; tr.offsetMin = tr.offsetMax = Vector2.zero;
                var t = tg.AddComponent<TextMeshProUGUI>(); if (font != null) t.font = font; t.fontSize = 18; t.color = col;
                t.alignment = multi ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.Left; t.textWrappingMode = multi ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
                if (italic) t.fontStyle = FontStyles.Italic;
                return t;
            }
            var ph = Make("Placeholder", Muted, true); ph.text = hint;
            var txt = Make("Text", Ink, false);
            var input = go.AddComponent<TMP_InputField>();
            input.textViewport = art; input.textComponent = txt; input.placeholder = ph; input.characterLimit = limit;
            input.lineType = multi ? TMP_InputField.LineType.MultiLineNewline : TMP_InputField.LineType.SingleLine;
            if (font != null) input.fontAsset = font; input.pointSize = 18; input.targetGraphic = bg; go.AddComponent<PassScroll>();   // Mausrad ueber dem Feld scrollt trotzdem die Seite
            return input;
        }
        // Gibt das Mausrad an die umgebende Seite weiter (Eingabefelder wuerden es sonst schlucken)
        internal sealed class PassScroll : MonoBehaviour, UnityEngine.EventSystems.IScrollHandler
        {
            public void OnScroll(UnityEngine.EventSystems.PointerEventData data)
            {
                var sr = transform.parent != null ? transform.parent.GetComponentInParent<ScrollRect>() : null;
                if (sr != null) sr.OnScroll(data);
            }
        }
        private static PluginInfo reported;
        private static string lastCode;
        private static bool sending;

        // One click does everything that can be done for the player: report sent, code in the clipboard, the right page open.
        // If sending fails, the report goes to the desktop and a short version into the clipboard instead.
        private static void Send(TMP_Text text, List<PluginInfo> mods, PluginInfo about, bool github)
        {
            if (sending) return;
            try
            {
                if (!github) { reported = about; lastCode = null; }
                // GitHub after a mod click: the report is already there, sending it twice only counts against the limit
                if (github && lastCode != null) { Done(text, about, lastCode, true); return; }
                string user = userBox != null ? userBox.text.Trim() : "", title = titleBox != null ? titleBox.text.Trim() : "", desc = descBox != null ? descBox.text.Trim() : "";
                if (!github && (title.Length == 0 || desc.Length == 0)) { text.text = T("Bitte Titel und Beschreibung eintragen, damit wir wissen, worum es geht.", "Please enter a title and a description so we know what it is about."); return; }
                string full = github && title.Length == 0 ? Report.Build(mods) : Report.Build(mods, kind == 1 ? "Suggestion" : "Bug", title, desc, user, ChosenNames());
                sending = true;
                text.text = T("Wird gesendet ...", "Sending ...");
                Report.Upload(full, about, delegate (string code, string why)
                {
                    sending = false;
                    try
                    {
                        if (code != null) { lastCode = code; log.LogInfo("Report sent, code " + code); Done(text, about, code, github); return; }
                        log.LogWarning("Report could not be sent: " + why);
                        string path = Report.Save(full), file = System.IO.Path.GetFileName(path);
                        string where = Report.OnDesktop(path) ? T("auf deinem Desktop", "on your desktop") : T("im Spielordner unter BepInEx/Tikiz-Reports", "in the game folder under BepInEx/Tikiz-Reports");
                        bool copied = Report.Copy(Report.Short(about));
                        Application.OpenURL(github ? Report.GitHubUrl(about, null) : Report.NexusUrl(about));
                        string paste = copied
                            ? (github ? T("Dort ins Feld Bericht klicken und Strg+V drücken.", "Click into the report field there and press Ctrl+V.") : T("Dort ins Kommentarfeld klicken, Strg+V drücken, dazuschreiben was passiert ist, absenden.", "Click into the comment box there, press Ctrl+V, add what happened, send."))
                            : T("Bitte die Datei öffnen und ihren Anfang einfügen.", "Please open the file and paste its beginning.");
                        if (text != null) text.text = T("Senden hat gerade nicht geklappt (", "Sending did not work right now (") + why + T("). Die Seite ist trotzdem offen und eine Kurzfassung kopiert. ", "). The page is open anyway and a short version is copied. ") + paste + T(" Der ausführliche Bericht liegt ", " The full report is ") + where + ": " + file;
                    }
                    catch (Exception e) { if (text != null) text.text = e.Message; log.LogWarning("Report: " + e); }
                });
            }
            catch (Exception e) { sending = false; text.text = e.Message; log.LogWarning("Report: " + e); }
        }

        private static void Done(TMP_Text text, PluginInfo about, string code, bool github)
        {
            string name = about == null ? "Tikiz Mods" : about.Metadata.Name + " " + about.Metadata.Version;
            bool copied = Report.Copy("Tikiz report code " + code + " (" + name + ", game " + Application.version + ")\nWhat happened: ");
            if (!github)
            {
                // Formular: Titel und Beschreibung sind schon im Bericht, kein Browser noetig. Felder leeren, damit nichts doppelt geht.
                bool named = userBox != null && userBox.text.Trim().Length > 0;
                if (titleBox != null) titleBox.text = ""; if (descBox != null) descBox.text = "";
                Thanks(text, about, code, named);
                return;
            }
            Application.OpenURL(Report.GitHubUrl(about, code));
            string paste = github
                ? T("Der Code ist dort schon eingetragen. Noch kurz schreiben, was passiert ist, und absenden.", "The code is already filled in there. Write briefly what happened and send.")
                : copied ? T("Dort ins Kommentarfeld klicken, Strg+V drücken, dazuschreiben was passiert ist, absenden.", "Click into the comment box there, press Ctrl+V, add what happened, send.")
                : T("Bitte den Code in deinen Kommentar schreiben und dazuschreiben, was passiert ist.", "Please write the code in your comment and add what happened.");
            if (text != null) text.text = T("Gesendet, danke! Dein Code: ", "Sent, thank you! Your code: ") + code + ". " + T("Die Seite ist im Browser offen. ", "The page is open in your browser. ") + paste;
        }

        // Dankeseite statt Formular: Code, kurzer Text, "Weitere Meldung" bringt das leere Formular zurueck
        private static void Thanks(TMP_Text text, PluginInfo about, string code, bool named)
        {
            if (text == null) return;
            var area = (RectTransform)text.transform.parent;
            var hidden = new List<GameObject>();
            foreach (Transform ch in area) if (ch.gameObject.activeSelf) { ch.gameObject.SetActive(false); hidden.Add(ch.gameObject); }
            var made = new List<GameObject>();
            made.Add(Put(area, "tikiz thanks title", T("Danke für deine Meldung!", "Thank you for your report!"), 26, 0f, 0f, PageW, 40f, true, Ink).gameObject);
            var body = Put(area, "tikiz thanks text", T("Sie ist bei uns angekommen. Dein Code: ", "It has arrived. Your code: ") + code + "\n\n" + (named
                ? T("Wir schauen sie uns an und antworten dir auf Nexus Mods.", "We will look into it and reply to you on Nexus Mods.")
                : T("Wir schauen sie uns an. Wenn du eine Antwort möchtest, poste den Code auf der Seite der Mod.", "We will look into it. If you would like an answer, post the code on the mod page.")), 20, 0f, 56f, PageW, 140f, false, Muted);
            body.alignment = TextAlignmentOptions.TopLeft; body.textWrappingMode = TextWrappingModes.Normal; made.Add(body.gameObject);
            Action again = delegate
            {
                foreach (var g in made) if (g != null) UnityEngine.Object.Destroy(g);
                foreach (var g in hidden) if (g != null) g.SetActive(true);
                if (restart != null) restart();
                text.text = T("Art wählen, Titel und Beschreibung eintragen (Nutzername freiwillig), die Mod wählen und auf Absenden klicken. Ohne deinen Klick wird nichts gesendet. Das Protokoll geht mit (ohne persönliche Daten), das hilft uns beim Verstehen.", "Pick the kind, enter a title and a description (user name optional), pick the mod and click Send. Nothing is sent without your click. The log goes along (no personal data), it helps us understand.");
            };
            Action page = delegate { if (about != null) Application.OpenURL(Report.NexusUrl(about)); };
            made.Add(((Button)Press.Invoke(null, new object[] { area, "tikiz thanks again", T("Weitere Meldung", "Another report"), 0f, 210f, 300f, 46f, again })).gameObject);
            made.Add(((Button)Press.Invoke(null, new object[] { area, "tikiz thanks page", T("Mod-Seite öffnen", "Open the mod page"), 316f, 210f, 300f, 46f, page })).gameObject);
        }
        private static string Show(ConfigEntryBase e)
        {
            string all = Tag(e, "names:");
            if (all != null)
            {
                string now = Convert.ToString(e.BoxedValue), any = null;
                foreach (string one in all.Split(';'))
                {
                    int i = one.IndexOf('=');
                    if (one.Substring(0, i) == now) return Half(one.Substring(i + 1), '/');
                    if (one.Substring(0, i) == "*") any = Half(one.Substring(i + 1), '/').Replace("#", now);
                }
                if (any != null) return any;
            }
            if (e.BoxedValue is bool b) return b ? T("An", "On") : T("Aus", "Off");
            if (e.BoxedValue is float f) return f.ToString("0.00", PcStore.Localization.Loc.Culture) + " s";
            string t = Convert.ToString(e.BoxedValue);
            // Amounts like "$500" follow the game's currency option (game update of 17.12.2026: $ or €, only the sign changes)
            return t.Length > 0 ? PcStore.Economy.MoneyFormat.Present(t) : T("keine", "none");
        }

        private static void Change(ConfigEntryBase e, int step)
        {
            if (e.BoxedValue is bool b) { e.BoxedValue = !b; return; }
            if (e.BoxedValue is float f)
            {
                float lo = 0.05f, hi = 2f;
                if (e.Description.AcceptableValues is AcceptableValueRange<float> r) { lo = r.MinValue; hi = r.MaxValue; }
                e.BoxedValue = Mathf.Clamp(Mathf.Round((f + step * 0.05f) * 20f) / 20f, lo, hi);
                return;
            }
            foreach (object o in e.Description.Tags)
            {
                var choices = o as Func<string[]>;
                string[] all = choices != null ? choices() : null;
                if (all == null || all.Length == 0) continue;
                int i = Array.IndexOf(all, Convert.ToString(e.BoxedValue));
                e.BoxedValue = all[i < 0 ? 0 : (i + step + all.Length) % all.Length];
            }
        }

        // While a key is being chosen the menu itself must not react (Esc would close it).
        private static bool BeforeUpdate(SettingsPanel __instance)
        {
            if (capture == null) return true;
            try
            {
                if (Keyboard.current == null) return false;
                foreach (var k in Keyboard.current.allKeys)
                {
                    if (k == null || !k.wasPressedThisFrame) continue;
                    Key key = k.keyCode;
                    if (key != Key.Escape)
                    {
                        if (Array.IndexOf(Taken, key) >= 0) return false;
                        Key old = (Key)capture.BoxedValue;
                        foreach (PluginInfo m in Mods()) foreach (ConfigDefinition d in m.Instance.Config.Keys)
                            { ConfigEntryBase o = m.Instance.Config[d]; if (o != capture && o.SettingType == typeof(Key) && (Key)o.BoxedValue == key) o.BoxedValue = old; }
                        capture.BoxedValue = key;
                    }
                    capture = null;
                    SettingsPanel.ConsumeInput();
                    Rebuild.Invoke(__instance, null);
                    return false;
                }
            }
            catch (Exception e) { capture = null; log.LogWarning("Key: " + e.Message); }
            return capture == null;
        }
    }
    // One card of an ordered list: follows the mouse up and down, and says where it was dropped
    internal sealed class DragCard : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        internal int Index, Count;
        internal float Step;
        internal Action<int, int> Moved;
        internal RectTransform[] All;
        private RectTransform card;
        private float startY, grab;

        public void OnBeginDrag(PointerEventData e)
        {
            card = (RectTransform)transform;
            startY = card.anchoredPosition.y;
            card.SetAsLastSibling();
            grab = Local(e, out float y) ? y - startY : 0f;
        }

        public void OnDrag(PointerEventData e)
        {
            if (card == null || !Local(e, out float y)) return;
            card.anchoredPosition = new Vector2(card.anchoredPosition.x, Mathf.Clamp(y - grab, startY - (Count - 1 - Index) * Step, startY + Index * Step));
            // The others make room where the card would land
            int to = Target();
            for (int i = 0; All != null && i < All.Length; i++)
            {
                if (i == Index || All[i] == null) continue;
                int place = Index < to && i > Index && i <= to ? i - 1 : to < Index && i >= to && i < Index ? i + 1 : i;
                All[i].anchoredPosition = new Vector2(All[i].anchoredPosition.x, startY + (Index - place) * Step);
            }
        }

        public void OnEndDrag(PointerEventData e)
        {
            if (card == null || Moved == null) return;
            Moved(Index, Target());
        }

        private int Target() { return Mathf.Clamp(Index + Mathf.RoundToInt((startY - card.anchoredPosition.y) / Step), 0, Count - 1); }

        private bool Local(PointerEventData e, out float y)
        {
            bool ok = RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)card.parent, e.position, e.pressEventCamera, out Vector2 p);
            y = p.y;
            return ok;
        }
    }
}