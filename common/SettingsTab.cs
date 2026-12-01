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
            if (AppDomain.CurrentDomain.GetData(Mark) != null) return;
            var h = new Harmony("tikiz.settings");
            try
            {
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "BuildSidebar"), postfix: Own(nameof(AfterSidebar)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "TabCaption"), postfix: Own(nameof(AfterCaption)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "SectionDescription"), postfix: Own(nameof(AfterDescription)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "BuildDisplay"), prefix: Own(nameof(BeforeDisplay)));
                h.Patch(AccessTools.Method(typeof(SettingsPanel), "Update"), prefix: Own(nameof(BeforeUpdate)));
                AppDomain.CurrentDomain.SetData(Mark, true);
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

        private static readonly HashSet<string> unfolded = new HashSet<string>();
        private static string notice = "", noticeFor = "";

        private static List<ConfigEntryBase> Options(PluginInfo m)
        {
            var l = new List<ConfigEntryBase>();
            foreach (ConfigDefinition d in m.Instance.Config.Keys) if (Shown(m.Instance.Config[d])) l.Add(m.Instance.Config[d]);
            return l;
        }

        private static bool Unfolded(PluginInfo m) { return unfolded.Contains(m.Metadata.GUID) && Switch.IsOn(m.Instance); }

        // One line per mod. The options only show when it is unfolded, and a mod that is off cannot be unfolded.
        private static void Header(SettingsPanel owner, RectTransform area, PluginInfo m, float y, bool hasOptions)
        {
            string id = m.Metadata.GUID;
            bool on = Switch.IsOn(m.Instance), open = Unfolded(m);
            RectTransform row = SettingsPanel.Rect(area, id + " mod row", 0f, y, 1032f, 76f);
            Face.Invoke(null, new object[] { row, on ? Color.white : Well, false });
            Put(row, id + " name", m.Metadata.Name.StartsWith("Tikiz ") ? m.Metadata.Name.Substring(6) : m.Metadata.Name, 24, 24f, 4f, 440f, 68f, true, on ? Ink : Muted);
            Put(row, id + " version", noticeFor == id ? notice : m.Metadata.Version.ToString(), noticeFor == id ? 18 : 19, 480f, 4f, 250f, 68f, false, Muted);
            if (on && hasOptions)
            {
                Action fold = delegate { noticeFor = ""; if (!unfolded.Remove(id)) unfolded.Add(id); Focus.SetValue(owner, id + " fold"); Rebuild.Invoke(owner, null); };
                var f = (Button)Press.Invoke(null, new object[] { row, id + " fold", "", 952f, 10f, 64f, 56f, fold });
                // Arrow down: unfold, arrow up: fold
                for (int i = 0; i < 2; i++)
                {
                    RectTransform bar = SettingsPanel.Rect(f.transform, "Arrow", 32f + (i == 0 ? -5f : 5f), 28f, 16f, 3f);
                    bar.pivot = new Vector2(0.5f, 0.5f);
                    bar.localRotation = Quaternion.Euler(0f, 0f, (i == 0 ? -45f : 45f) * (open ? -1f : 1f));
                    Image line = bar.gameObject.AddComponent<Image>();
                    line.color = Ink; line.raycastTarget = false;
                }
            }
            Action flip = delegate
            {
                noticeFor = "";
                string why = on ? Switch.Block(m.Instance) : null;
                if (why != null) { noticeFor = id; notice = why; }
                else try { Switch.Set(m.Instance, !on); } catch (Exception e) { log.LogError(e); }
                Focus.SetValue(owner, id + " switch");
                Rebuild.Invoke(owner, null);
            };
            var b = (Button)Press.Invoke(null, new object[] { row, id + " switch", on ? T("An", "On") : T("Aus", "Off"), 752f, 10f, 176f, 56f, flip });
            if (on) Style.Invoke(null, new object[] { b, Lavender, (Color)new Color32(218, 210, 236, 255), Ink });
        }

        private static void Draw(SettingsPanel owner)
        {
            float height = 96f;
            List<PluginInfo> mods = Mods();
            foreach (PluginInfo m in mods) { height += 84f; if (Unfolded(m)) height += Options(m).Count * 84f + 12f; }
            var area = (RectTransform)Scroll.Invoke(owner, new object[] { Content.GetValue(owner), "Tikiz mods", 0f, 600f, height });
            float y = 0f;
            foreach (PluginInfo m in mods)
            {
                List<ConfigEntryBase> options = Options(m);
                Header(owner, area, m, y, options.Count > 0);
                y += 84f;
                if (!Unfolded(m)) continue;
                foreach (ConfigEntryBase e in options)
                {
                    Row(owner, area, m.Metadata.GUID + "." + e.Definition.Key, e, y);
                    y += 84f;
                }
                y += 12f;
            }
            Problem(area, y + 12f, mods);
        }

        // "Report a problem": only writes a file and opens the page, the player sends it
        private static void Problem(RectTransform area, float y, List<PluginInfo> mods)
        {
            RectTransform row = SettingsPanel.Rect(area, "tikiz report row", 0f, y, 1032f, 76f);
            Face.Invoke(null, new object[] { row, Color.white, false });
            TMP_Text text = Put(row, "tikiz report label", T("Problem melden: schreibt einen Bericht, gesendet wird nichts von selbst.", "Report a problem: writes a report, nothing is sent by itself."), 21, 20f, 4f, 448f, 68f, false, Ink);
            Action write = delegate
            {
                try { string path = Report.Write(mods); text.text = T("Gespeichert: ", "Saved: ") + System.IO.Path.GetFileName(path); Report.Show(path); }
                catch (Exception e) { text.text = e.Message; log.LogWarning("Report: " + e); }
            };
            Action page = delegate { Application.OpenURL(Report.IssueUrl); };
            Press.Invoke(null, new object[] { row, "tikiz report write", T("Bericht erstellen", "Create report"), 484f, 8f, 264f, 56f, write });
            Press.Invoke(null, new object[] { row, "tikiz report page", T("Meldeseite öffnen", "Open report page"), 756f, 8f, 264f, 56f, page });
        }

        private static void Row(SettingsPanel owner, RectTransform area, string id, ConfigEntryBase e, float y)
        {
            RectTransform row = SettingsPanel.Rect(area, id + " row", 0f, y, 1032f, 76f);
            Face.Invoke(null, new object[] { row, Color.white, false });
            Put(row, id + " label", Name(e), 22, 60f, 4f, 408f, 68f, false, Ink);
            if (e.SettingType == typeof(Key))
            {
                Action press = delegate
                {
                    capture = e;
                    Focus.SetValue(owner, id + " key");
                    Caption.SetValue(owner, Name(e)); CaptionPad.SetValue(owner, false);
                    Capture.Invoke(owner, null);
                };
                Press.Invoke(null, new object[] { row, id + " key", Game.KeyText((Key)e.BoxedValue), 552f, 8f, 464f, 56f, press });
                return;
            }
            RectTransform well = SettingsPanel.Rect(row, "Value well", 544f, 10f, 400f, 56f);
            Face.Invoke(null, new object[] { well, Well, false });
            TMP_Text value = Put(row, id + " value", Show(e), 23, 552f, 4f, 384f, 68f, true, Ink);
            value.alignment = TextAlignmentOptions.Center;
            Action less = delegate { Change(e, -1); if (value != null) value.text = Show(e); };
            Action more = delegate { Change(e, 1); if (value != null) value.text = Show(e); };
            Arrow.Invoke(null, new object[] { row, "Previous " + id, 476f, -1, less });
            Arrow.Invoke(null, new object[] { row, "Next " + id, 952f, 1, more });
        }

        private static string Show(ConfigEntryBase e)
        {
            if (e.BoxedValue is bool b) return b ? T("An", "On") : T("Aus", "Off");
            if (e.BoxedValue is float f) return f.ToString("0.00", PcStore.Localization.Loc.Culture) + " s";
            string t = Convert.ToString(e.BoxedValue);
            return t.Length > 0 ? t : T("keine", "none");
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
}
