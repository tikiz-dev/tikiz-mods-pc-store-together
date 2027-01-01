// Screws and removal at the workbench (solo or host). Uses the game's own requests, the game checks every one of them.
using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Interaction;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.ScrewHelper
{
    [BepInPlugin("tikiz.screwhelper", "Tikiz Screw Helper", "1.6.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ManualLogSource L;
        private ConfigEntry<bool> auto;
        private ConfigEntry<float> screwTime, partTime;
        private ConfigEntry<Key> key;
        private bool open, own;
        private Rect win = new Rect(450, 40, 540, 820);
        private ConfigEntry<float> posX, posY;
        private GUIStyle sWin, sText, sRow, sRowOn, sBtn, sNote;
        private Texture2D tBack, tRow, tOn, tBtn, tHover;
        private Vector2 scroll;
        private readonly HashSet<string> marked = new HashSet<string>();
        private ConfigEntry<string> saved;
        private ConfigEntry<bool> keep, sellBroken, sellUsed;
        private readonly List<int> rows = new List<int>();
        private PcAssembly shown;
        private string note = "";
        private Coroutine job;
        private bool cancel, failed;

        private void Awake()
        {
            I = this; L = Logger;
            var pace = new AcceptableValueRange<float>(0.05f, 2f);
            key = Config.Entry("General", "WindowKey", Key.F7, "Ausbau-Fenster öffnen", "Open the removal window", help: "Öffnet an der Werkbank die Liste der Teile, die raus sollen.|Opens the list of parts to remove at the workbench.");
            auto = Config.Entry("General", "AutoScrews", true, "Restliche Schrauben automatisch", "Finish remaining screws automatically", help: "Du drehst die erste Schraube, den Rest macht die Mod. Sobald du den Elektroschrauber des Spiels hast, übernimmt der.|You turn the first screw, the mod does the rest. Once you own the electric screwdriver of the game, it takes over.");
            keep = Config.Entry("General", "RememberSelection", true, "Auswahl merken", "Remember selection", help: "Die Häkchen im Fenster bleiben für den nächsten PC.|The ticks in the window stay for the next PC.");
            sellBroken = Config.Entry("Selling", "SellBroken", false, "Defekte Teile verkaufen", "Sell broken parts", help: "Verkauft ausgebaute defekte Teile gleich.|Sells broken parts right after taking them out.");
            sellUsed = Config.Entry("Selling", "SellUsed", false, "Gebrauchte Teile verkaufen", "Sell used parts", help: "Verkauft ausgebaute gebrauchte Teile gleich.|Sells used parts right after taking them out.");
            screwTime = Config.Entry("Pace", "SecondsPerScrew", 0.35f, "Pause je Schraube", "Delay per screw", pace, help: "Kleiner ist schneller.|Smaller is faster.");
            partTime = Config.Entry("Pace", "SecondsPerPart", 0.5f, "Pause je Teil", "Delay per part", pace, help: "Kleiner ist schneller.|Smaller is faster.");
            saved = Config.Hidden("General", "Selection", "", "Remembered parts, written by the mod.");
            if (keep.Value) foreach (string q in saved.Value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) marked.Add(q);
            posX = Config.Hidden("Window", "X", 450f, "Saved when you move the window.");
            posY = Config.Hidden("Window", "Y", 40f, "Saved when you move the window.");
            win.x = posX.Value; win.y = posY.Value;
            try
            {
                var h = new Harmony("tikiz.screwhelper");
                h.Patch(AccessTools.Method(typeof(PcAssembly), "RequestSetFastener"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeScrew)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterScrew)));
                h.Patch(AccessTools.Method(typeof(BenchInteractor), "UpdateHover"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeHover)));
                SettingsTab.Install(this, L);
                L.LogInfo("Tikiz Screw Helper ready");
            }
            catch (Exception e) { L.LogError("Tikiz Screw Helper could not attach: " + e); enabled = false; }
        }

        private static void BeforeScrew(PcAssembly __instance, int slotId, int index, FastenerPhase phase, bool fitted, out bool __state)
        {
            __state = false;
            try
            {
                if (I == null || I.own || !I.auto.Value || Driver(__instance) || !Host(__instance) || Shared.Busy.Contains(__instance)) return;
                __state = __instance.ValidateFastener(slotId, index, phase, fitted, __instance.Runner.LocalPlayer, out _);
            }
            catch (Exception e) { L.LogWarning(e.Message); }
        }

        // The electric screwdriver of the game turns all screws itself. Once the shop owns it, this mod keeps out.
        private static bool Driver(PcAssembly a) { return a != null && CareerBalance.PowerDriverOwned(a.WorkshopLedger); }

        private static void AfterScrew(PcAssembly __instance, int slotId, int index, FastenerPhase phase, bool fitted, bool __state)
        {
            if (__state && I != null && I.job == null) I.job = I.StartCoroutine(I.Guard(I.RestOfScrews(__instance, slotId, phase, fitted, true)));
        }

        // Klicks im Fenster sollen nicht gleichzeitig am PC landen.
        private static bool BeforeHover() { return I == null || !I.open || !I.OverWindow(); }

        private float Scale { get { return Mathf.Max(0.6f, Screen.height / 1080f); } }

        private bool OverWindow()
        {
            if (Mouse.current == null) return false;
            Vector2 p = Mouse.current.position.ReadValue();
            return win.Contains(new Vector2(p.x, Screen.height - p.y) / Scale);
        }

        private void OnSwitch(bool on) { if (!on) { open = false; cancel = true; } }

        private void Update()
        {
            PcAssembly a = Current();
            if (a != shown) { shown = a; note = ""; if (a != null && !keep.Value) marked.Clear(); }
            if (a == null) { open = false; if (job != null) cancel = true; return; }
            if (Keyboard.current != null && Keyboard.current[key.Value].wasPressedThisFrame && !PcStore.Frontend.SettingsPanel.BlocksInput) open = !open;
        }

        private void OnGUI()
        {
            if (!open || shown == null) return;
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1f));
            Styles();
            try
            {
                GUI.color = Color.white; GUI.backgroundColor = Color.white; GUI.contentColor = Color.white;
                win = GUI.Window(874512, win, Draw, "Tikiz Screw Helper", sWin);
                win.x = Mathf.Clamp(win.x, 0f, Mathf.Max(0f, Screen.width / Scale - win.width));
                win.y = Mathf.Clamp(win.y, 0f, Mathf.Max(0f, Screen.height / Scale - win.height));
                if (Event.current.rawType == EventType.MouseUp && (Mathf.Abs(posX.Value - win.x) > 1f || Mathf.Abs(posY.Value - win.y) > 1f)) { posX.Value = win.x; posY.Value = win.y; }
            }
            finally { GUI.matrix = old; }
        }

        private static Texture2D Flat(float r, float g, float b)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, new Color(r, g, b, 1f)); t.Apply(); return t;
        }

        private static void Fill(GUIStyle s, Texture2D n, Texture2D hover)
        {
            s.normal.background = n; s.onNormal.background = n; s.focused.background = n; s.onFocused.background = n;
            s.hover.background = hover; s.onHover.background = hover; s.active.background = hover; s.onActive.background = hover;
        }

        private void Styles()
        {
            if (sWin != null && tBack != null) return;
            tBack = Flat(0.09f, 0.11f, 0.15f); tRow = Flat(0.15f, 0.18f, 0.24f); tOn = Flat(0.72f, 0.38f, 0.08f); tBtn = Flat(0.20f, 0.32f, 0.50f); tHover = Flat(0.27f, 0.42f, 0.62f);
            sWin = new GUIStyle { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, padding = new RectOffset(16, 16, 42, 14), contentOffset = new Vector2(0, -32) };
            Fill(sWin, tBack, tBack);
            sText = new GUIStyle { fontSize = 17, wordWrap = true, margin = new RectOffset(0, 0, 2, 8) };
            sRow = new GUIStyle { fontSize = 18, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 8, 6, 6), margin = new RectOffset(0, 0, 0, 4), clipping = TextClipping.Clip, wordWrap = true };
            Fill(sRow, tRow, tHover);
            sRowOn = new GUIStyle(sRow) { fontStyle = FontStyle.Bold }; Fill(sRowOn, tOn, tOn);
            sBtn = new GUIStyle { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(8, 8, 8, 8), margin = new RectOffset(2, 2, 2, 4) };
            Fill(sBtn, tBtn, tHover);
            sNote = new GUIStyle(sText) { fontStyle = FontStyle.Bold };
            foreach (GUIStyle s in new[] { sWin, sText, sRow, sRowOn, sBtn, sNote })
                foreach (GUIStyleState q in new[] { s.normal, s.onNormal, s.hover, s.onHover, s.active, s.onActive, s.focused, s.onFocused }) q.textColor = Color.white;
        }

        // Teil unabhaengig vom einzelnen PC benennen, zum Beispiel "Ram2"
        private static string Code(PcAssembly a, SlotInfo s)
        {
            int nr = 1;
            foreach (SlotInfo o in a.Slots) { if (o.Id == s.Id) break; if (o.Category == s.Category) nr++; }
            return s.Category.ToString() + nr;
        }

        private void Remember()
        {
            if (!keep.Value) return;
            var l = new List<string>(marked); l.Sort(StringComparer.Ordinal);
            string t = string.Join(",", l.ToArray());
            if (saved.Value != t) saved.Value = t;
        }

        private void Draw(int id)
        {
            PcAssembly a = shown;
            bool busy = Shared.Busy.Contains(a);
            if (busy) { GUILayout.Label(T("Dieser PC wird gerade umgebaut.", "This PC is being rebuilt right now."), sText); GUI.DragWindow(new Rect(0, 0, 10000, 40)); return; }
            GUILayout.Label(T("Anklicken, was raus soll. Was im Weg ist, wird mit ausgebaut.", "Click what should come out. Anything in the way is removed too."), sText);
            scroll = GUILayout.BeginScrollView(scroll, GUIStyle.none, GUI.skin.verticalScrollbar);
            rows.Clear(); int count = 0;
            IReadOnlyList<SlotInfo> slots = a.Slots;
            for (int i = 0; i < slots.Count; i++) if (a.GetInstalledPartId(slots[i].Id) != 0) rows.Add(i);
            foreach (int i in rows)
            {
                SlotInfo s = slots[i];
                string code = Code(a, s); int nr = 0, all = 0;
                for (int j = 0; j < slots.Count; j++) if (slots[j].Category == s.Category) { all++; if (j <= i) nr++; }
                bool on = marked.Contains(code); if (on) count++;
                if (GUILayout.Button((on ? "[X]  " : "[  ]  ") + Label(a, s) + (all > 1 ? "  (" + nr + ")" : ""), on ? sRowOn : sRow)) { if (on) marked.Remove(code); else marked.Add(code); Remember(); }
            }
            for (int i = 0; i < slots.Count; i++)
            {
                SlotInfo s = slots[i];
                if (s.PreFastenerCount <= 0 || !AnyStandoff(a, s)) continue;
                string code = "Standoff-" + Code(a, s); bool on = marked.Contains(code);
                bool empty = a.GetInstalledPartId(s.Id) == 0;
                if (on && (empty || marked.Contains(Code(a, s)))) count++;
                if (GUILayout.Button((on ? "[X]  " : "[  ]  ") + T("Abstandshalter (", "Standoffs (") + Kind(s.Category) + ")", on ? sRowOn : sRow)) { if (on) marked.Remove(code); else marked.Add(code); Remember(); }
            }
            if (rows.Count == 0) GUILayout.Label(T("Hier ist kein Teil eingebaut.", "No parts fitted here."), sText);
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(T("Alle", "All"), sBtn)) { for (int i = 0; i < slots.Count; i++) if (slots[i].Category != PartCategory.Usb) { marked.Add(Code(a, slots[i])); if (slots[i].PreFastenerCount > 0) marked.Add("Standoff-" + Code(a, slots[i])); } Remember(); }
            if (GUILayout.Button(T("Keine", "None"), sBtn)) { marked.Clear(); Remember(); }
            GUILayout.EndHorizontal();
            if (job == null)
            {
                GUI.enabled = count > 0;
                if (GUILayout.Button(T("Ausbauen (", "Remove (") + count + ")", sBtn, GUILayout.Height(44))) { var ids = new List<int>(); foreach (int i in rows) if (marked.Contains(Code(a, slots[i]))) ids.Add(slots[i].Id); var st = new List<int>(); for (int i = 0; i < slots.Count; i++) if (slots[i].PreFastenerCount > 0 && marked.Contains("Standoff-" + Code(a, slots[i]))) st.Add(slots[i].Id); job = StartCoroutine(Guard(RemoveAndSell(a, ids, st))); }
                GUI.enabled = true;
                if (GUILayout.Button(T("Alle Schrauben festziehen", "Tighten all screws"), sBtn)) job = StartCoroutine(Guard(TightenAll(a)));
            }
            else if (GUILayout.Button(T("Stopp", "Stop"), sRowOn, GUILayout.Height(44))) cancel = true;
            if (!Driver(a) && GUILayout.Button((auto.Value ? "[X]  " : "[  ]  ") + T("Restliche Schrauben automatisch", "Finish remaining screws automatically"), sRow)) auto.Value = !auto.Value;
            if (GUILayout.Button((keep.Value ? "[X]  " : "[  ]  ") + T("Auswahl für alle PCs merken", "Remember selection for all PCs"), sRow)) { keep.Value = !keep.Value; Remember(); }
            if (GUILayout.Button((sellBroken.Value ? "[X]  " : "[  ]  ") + T("Defekte nach Ausbau verkaufen (40 %)", "Sell broken parts after removal (40 %)"), sRow)) sellBroken.Value = !sellBroken.Value;
            if (GUILayout.Button((sellUsed.Value ? "[X]  " : "[  ]  ") + T("Gebrauchte nach Ausbau verkaufen (60 %)", "Sell used parts after removal (60 %)"), sRow)) sellUsed.Value = !sellUsed.Value;
            GUILayout.Label(note.Length > 0 ? note : key.Value + T(" schließt. Oben am Titel verschieben.", " closes this. Drag the title to move it."), sNote);
            GUI.DragWindow(new Rect(0, 0, 10000, 40));
        }

        private IEnumerator Guard(IEnumerator inner)
        {
            cancel = false;
            yield return null;
            var stack = new Stack<IEnumerator>(); stack.Push(inner);
            while (stack.Count > 0)
            {
                object next; bool more;
                try { more = stack.Peek().MoveNext(); next = more ? stack.Peek().Current : null; }
                catch (Exception e) { L.LogError(e); note = T("Fehler, abgebrochen. Siehe Protokoll.", "Error, aborted. See the log."); break; }
                if (!more) { stack.Pop(); continue; }
                if (next is IEnumerator child) { stack.Push(child); continue; }
                yield return next;
            }
            job = null; cancel = false;
        }

        private IEnumerator Wait(float seconds)
        {
            float end = Time.time + Mathf.Max(0.05f, seconds);
            while (Time.time < end && !cancel) yield return null;
        }

        private IEnumerator RestOfScrews(PcAssembly a, int slotId, FastenerPhase phase, bool fitted, bool first)
        {
            if (first) yield return Wait(screwTime.Value);
            if (!Host(a) || !a.TryGetSlot(slotId, out SlotInfo s)) yield break;
            int n = phase == FastenerPhase.PreInstall ? s.PreFastenerCount : s.PostFastenerCount;
            for (int k = 0; k < n; k++)
            {
                if (cancel || !Host(a)) yield break;
                float p = a.GetFastenerProgress(slotId, k, phase);
                if (fitted ? p >= 1f : p <= 0f) continue;
                if (!a.ValidateFastener(slotId, k, phase, fitted, a.Runner.LocalPlayer, out string why)) { note = Why(why); yield break; }
                own = true;
                try { a.RequestSetFastener(slotId, k, phase, fitted); } finally { own = false; }
                yield return Wait(screwTime.Value);
                float until = Time.time + 2f;
                while (Host(a) && Time.time < until && !cancel && (fitted ? a.GetFastenerProgress(slotId, k, phase) < 1f : a.GetFastenerProgress(slotId, k, phase) > 0f)) yield return null;
            }
        }

        private IEnumerator TightenAll(PcAssembly a)
        {
            note = T("Schrauben werden angezogen.", "Tightening screws.");
            var ids = new List<int>();
            foreach (SlotInfo s in a.Slots) if (s.PostFastenerCount > 0 && a.GetInstalledPartId(s.Id) != 0) ids.Add(s.Id);
            foreach (int id in ids)
            {
                if (cancel || !Host(a)) break;
                yield return RestOfScrews(a, id, FastenerPhase.PostInstall, true, false);
            }
            int left = 0;
            if (Host(a)) foreach (SlotInfo s in a.Slots) if (a.TryCountLooseScrews(s, out int n)) left += n;
            note = cancel ? T("Gestoppt.", "Stopped.") : left == 0 ? T("Alle Schrauben sitzen.", "All screws are tight.") : left + T(" Schrauben sind noch verdeckt oder gesperrt.", " screws are still covered or locked.");
        }

        private IEnumerator Remove(PcAssembly a, List<int> targets)
        {
            int done = 0; failed = true;
            var stack = new Stack<int>();
            for (int t = targets.Count - 1; t >= 0; t--) stack.Push(targets[t]);
            int guard = 0;
            while (stack.Count > 0)
            {
                if (cancel) { note = T("Gestoppt.", "Stopped."); yield break; }
                if (!Host(a) || ++guard > 400) { note = T("Abgebrochen.", "Aborted."); yield break; }
                int id = stack.Peek();
                if (a.GetInstalledPartId(id) == 0 || !a.TryGetSlot(id, out SlotInfo s)) { stack.Pop(); continue; }
                int first = Before(a, s);
                if (first >= 0) { stack.Push(first); continue; }
                note = T("Baue aus: ", "Removing: ") + Label(a, s);
                if (!a.ValidateRemovalAccess(id, a.Runner.LocalPlayer, out string why)) { note = Why(why); yield break; }
                yield return RestOfScrews(a, id, FastenerPhase.PostInstall, false, false);
                if (cancel || !Host(a)) continue;
                if (a.AnyPostFastenerEngaged(id)) { note = T("Schraube ging nicht raus: ", "Screw did not come out: ") + note; yield break; }
                if (s.HasLatch && !a.IsLatchOpen(id))
                {
                    if (!a.ValidateLatch(id, true, a.Runner.LocalPlayer, out why)) { note = Why(why); yield break; }
                    a.RequestSetLatch(id, true);
                    float u = Time.time + 2f;
                    while (Host(a) && !a.IsLatchOpen(id) && Time.time < u && !cancel) yield return null;
                    yield return Wait(screwTime.Value);
                    if (cancel || !Host(a)) continue;
                }
                if (!a.ValidateRemove(id, a.Runner.LocalPlayer, out why)) { note = Why(why); yield break; }
                a.RequestRemove(id);
                float until = Time.time + 3f;
                while (Host(a) && a.GetInstalledPartId(id) != 0 && Time.time < until && !cancel) yield return null;
                if (Host(a) && a.GetInstalledPartId(id) != 0) { if (!cancel) note = T("Das Spiel hat den Ausbau abgelehnt: ", "The game refused the removal: ") + Label(a, s); yield break; }
                done++;
                yield return Wait(partTime.Value);
            }
            failed = false;
            note = done + (done == 1 ? T(" Teil ausgebaut.", " part removed.") : T(" Teile ausgebaut.", " parts removed."));
        }

        private IEnumerator RemoveAll(PcAssembly a, List<int> parts, List<int> standoffs)
        {
            failed = false;
            if (parts.Count > 0) yield return Remove(a, parts);
            if (cancel || failed || !Host(a)) yield break;
            int n = 0;
            foreach (int id in standoffs)
            {
                if (cancel || !Host(a)) yield break;
                if (a.GetInstalledPartId(id) != 0 || !a.TryGetSlot(id, out SlotInfo s) || !AnyStandoff(a, s)) continue;
                note = T("Löse Abstandshalter.", "Removing standoffs.");
                yield return RestOfScrews(a, id, FastenerPhase.PreInstall, false, false);
                if (Host(a) && !AnyStandoff(a, s)) n++;
                else if (Host(a) && !cancel) { note = T("Abstandshalter gingen nicht raus. ", "Standoffs did not come out. ") + note; yield break; }
            }
            if (n > 0) note = parts.Count > 0 ? T("Teile und Abstandshalter sind ausgebaut.", "Parts and standoffs are out.") : T("Abstandshalter sind ausgebaut.", "Standoffs are out.");
        }

        private IEnumerator RemoveAndSell(PcAssembly a, List<int> parts, List<int> standoffs)
        {
            ShopProgress s = a.WorkshopLedger;
            bool sell = Server(s) && (sellBroken.Value || sellUsed.Value);
            var had = new Dictionary<long, int>();
            if (sell)
                foreach (PartDefinition p in s.Parts.Parts)
                    if (p != null) foreach (PartCondition c in new[] { PartCondition.Broken, PartCondition.Used }) had[p.partId * 4L + (int)c] = s.PartStock(p.partId).Count(c);
            yield return RemoveAll(a, parts, standoffs);
            if (!sell || cancel || !Server(s)) yield break;
            string done = note;
            var fresh = new Dictionary<long, int>();
            foreach (PartDefinition p in s.Parts.Parts)
                if (p != null) foreach (PartCondition c in new[] { PartCondition.Broken, PartCondition.Used })
                    { int k = s.PartStock(p.partId).Count(c) - had[p.partId * 4L + (int)c]; if (k > 0) fresh[p.partId * 4L + (int)c] = k; }
            if (fresh.Count == 0) yield break;
            var seller = new Seller();
            yield return seller.Sell(s, fresh, sellBroken.Value, sellUsed.Value, () => cancel);
            note = done + " " + seller.Result + "."; L.LogInfo(seller.Result);
        }
    }
}
