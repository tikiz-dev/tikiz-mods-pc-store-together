using System;
using System.Globalization;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Shop;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.AutoDay
{
    // Opens the shop by itself after "next day", and ends the day by itself once it is 21:00 and the last customer has left. Both can be ticked on the daily report. The speed of the clock is in the settings.
    [BepInPlugin("tikiz.autoday", "Tikiz Auto Day", "1.4.0.2")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private const string Normal = "1×";
        private static readonly string[] Speeds = { "0.25×", "0.5×", "0.75×", Normal, "1.5×", "2×", "3×", "5×", "10×", "20×" };
        private static readonly MethodInfo StartTick = AccessTools.PropertySetter(typeof(ShopClock), "PhaseStartTick");
        private static readonly AccessTools.FieldRef<StoreCareerHud, TMP_Text> DayLine = AccessTools.FieldRefAccess<StoreCareerHud, TMP_Text>("dayLine");
        private static ConfigEntry<bool> start, end, skip;
        private static ConfigEntry<string> speed;
        private static float rest;
        private static bool broken;
        private static readonly AccessTools.FieldRef<StoreCareerHud, RectTransform> Panel = AccessTools.FieldRefAccess<StoreCareerHud, RectTransform>("panel");
        private ShopClock last;
        private ShopPhase phase;
        private int day;
        private bool open;
        private float openUntil, readySince, next;

        private void Awake()
        {
            L = Logger;
            start = Config.Entry("Day", "AutoStart", false, "Laden selbst öffnen", "Open the shop automatically", help: "Der Laden öffnet morgens von selbst.|The shop opens by itself in the morning.");
            end = Config.Entry("Day", "AutoEnd", false, "Tag selbst beenden", "End the day automatically", help: "Der Tag endet von selbst, sobald du ihn nach Ladenschluss auch selbst beenden könntest. Autopilot und Filialleitung machen am nächsten Tag weiter.|The day ends by itself as soon as you could end it yourself after closing time. The autopilot and the branch manager go on the next day.");
            skip = Config.Entry("Day", "SkipReport", false, "Tagesbericht überspringen", "Skip the daily report", help: "Statt des Berichts kommt eine kurze Nacht: Es wird dunkel, du siehst den Umsatz des Tages, dann beginnt der nächste Morgen. Mit den beiden Schaltern darüber läuft der Laden Tag für Tag durch.|Instead of the report there is a short night: the screen goes dark, you see the revenue of the day, then the next morning begins. With the two switches above the shop runs day after day.");
            Func<string[]> steps = () => Speeds;
            speed = Config.Entry("Day", "Speed", Normal, "Tempo der Uhr", "Speed of the clock", null, steps, help: "Nur die Uhr wird schneller. Kunden und Personal behalten ihr Tempo.|Only the clock changes. Customers and staff keep their pace.");
            InitJobs();
            InitKeys();
            var h = new Harmony("tikiz.autoday");
            InitNight(h);
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreCareerHud), "ShowReportSummary"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterReport)));
                h.Patch(AccessTools.Method(typeof(StoreCareerHud), "ShowReportDetails"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterReport)));
            }
            catch (Exception e) { L.LogWarning("Ticks on the report not possible: " + e.Message); }
            try
            {
                h.Patch(AccessTools.Method(typeof(ShopClock), "FixedUpdateNetwork"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterTick)));
                h.Patch(AccessTools.Method(typeof(StoreCareerHud), "RefreshStatus"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterStatus)));
            }
            catch (Exception e) { L.LogWarning("Speed of the clock not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Auto Day ready");
        }

        private void OnSwitch(bool on) { last = null; open = false; readySince = 0f; rest = 0f; broken = false; Hide(); EndNight(); }

        private static float Factor()
        {
            return Array.IndexOf(Speeds, speed.Value) >= 0 && float.TryParse(speed.Value.TrimEnd('×'), NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 1f;
        }

        // Moves the start of the running phase, so only the clock runs faster or slower. Customers, staff and walking keep their pace.
        private static void AfterTick(ShopClock __instance)
        {
            float f = Factor();
            if (f == 1f || broken) { rest = 0f; return; }
            try
            {
                if (Clock() != __instance || __instance.OpenFraction >= 1f) return;
                if (__instance.Phase != ShopPhase.Open && __instance.Phase != ShopPhase.Closing && __instance.Phase != ShopPhase.AfterHours) { rest = 0f; return; }
                rest += f - 1f;
                int whole = (int)rest;
                if (whole == 0) return;
                rest -= whole;
                int now = __instance.Runner.Tick;
                StartTick.Invoke(__instance, new object[] { Math.Min(now, __instance.PhaseStartTick - whole) });
            }
            catch (Exception e) { broken = true; L.LogWarning("Speed of the clock: " + e); }
        }

        private static void AfterStatus(StoreCareerHud __instance)
        {
            if (Clock() == null) return;
            string add = (Factor() != 1f ? "  " + speed.Value : "") + WaitingText();
            if (add.Length == 0) return;
            TMP_Text t = DayLine(__instance);
            if (t != null) t.text += add;
        }

        private static ShopClock Clock()
        {
            StoreCareer c = StoreCareer.Instance;
            ShopClock k = c != null ? c.Clock : null;
            return k != null && k.Object != null && k.Object.IsValid && k.IsReady && k.HasStateAuthority && c.Initialized && Game.Server(c.Shop) && (bool)c.Shop.Seeded ? k : null;
        }

        // The player is not pulled out of a window, the computer or a bench. Autopilot and branch manager go on the next day.
        private static bool Free()
        {
            StoreCareer c = StoreCareer.Instance;
            PcStore.Player.PlayerController p = c.LocalPlayer;
            return p != null && !PricePanel.ModalOpen && (!p.UiCaptured || Shared.Watching) && !p.InTerminalMode && !p.InCardEntry && !p.InBenchMode;
        }

        private void Update()
        {
            Keys();
            if (nightCanvas != null && Time.unscaledTime > nightUntil) EndNight();
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.25f;
            try
            {
                ShopClock k = Clock();
                if (k == null) { last = null; open = false; readySince = 0f; return; }
                // Only the step from the report into the next morning counts, not a loaded save and not a shop closed by hand
                if (last == k && phase == ShopPhase.DailyReport && k.Phase == ShopPhase.Closed && k.Day == day + 1) { open = start.Value; openUntil = Time.unscaledTime + 60f; }
                // Only a day that has just ended here is skipped, not a save that was loaded into its report
                if (last == k && phase != ShopPhase.DailyReport && k.Phase == ShopPhase.DailyReport && skip.Value && nightCanvas == null) StartCoroutine(Night(k));
                last = k; phase = k.Phase; day = k.Day;
                if (open) Open(k);
                End(k);
            }
            catch (Exception e) { next = Time.unscaledTime + 5f; L.LogWarning("Day: " + e.Message); }
        }

        private void Open(ShopClock k)
        {
            if (!start.Value || k.Phase != ShopPhase.Closed || Time.unscaledTime > openUntil) { open = false; return; }
            if (StoreCareer.Instance.LocalPlayer == null || StoreCareer.Instance.LocalPlayer.UiCaptured || !k.ValidateOpen(k.Runner.LocalPlayer, out _)) return;
            open = false;
            k.RequestOpen();
            L.LogInfo("Day " + k.Day + " opened");
        }

        private void End(ShopClock k)
        {
            if (!end.Value || k.Phase != ShopPhase.AfterHours || k.ClockMinutes < 1260) { readySince = 0f; ShowWaiting(0); return; }
            // with "only once all jobs are finished" the workshop comes first; the clock stands still meanwhile
            int left = waitJobs.Value ? OpenJobs(StoreCareer.Instance.Shop) : 0;
            ShowWaiting(left);
            if (left > 0 || !Free() || !k.ValidateEndDay(k.Runner.LocalPlayer, out _)) { readySince = 0f; return; }
            if (readySince == 0f) { readySince = Time.unscaledTime; return; }
            if (Time.unscaledTime - readySince < 2f) return;
            readySince = 0f;
            k.RequestEndDay();
            L.LogInfo("Day " + k.Day + " ended");
        }

        private static void AfterReport(StoreCareerHud __instance)
        {
            try
            {
                RectTransform panel = Panel(__instance);
                if (panel == null || Clock() == null) return;
                float h = panel.rect.height > 1f ? panel.rect.height : panel.sizeDelta.y;
                Tick(panel, start, h - 104f);
                Tick(panel, end, h - 60f);
            }
            catch (Exception e) { L.LogWarning("Report: " + e.Message); }
        }

        private static void Tick(RectTransform panel, ConfigEntry<bool> entry, float y)
        {
            RectTransform row = StoreUi.Rect("Tikiz " + entry.Definition.Key, panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(404f, 40f), new Vector2(40f, -y));
            Image hit = row.gameObject.AddComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f); hit.raycastTarget = true;
            RectTransform box = StoreUi.Rect("Box", row, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(28f, 28f), Vector2.zero);
            StoreUi.Surface(box, TerminalUi.Theme.SurfaceRaised);
            RectTransform mark = StoreUi.Rect("Mark", box, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(16f, 16f), Vector2.zero);
            Image face = mark.gameObject.AddComponent<Image>();
            face.color = TerminalUi.Theme.Accent; face.raycastTarget = false;
            mark.gameObject.SetActive(entry.Value);
            TMP_Text text = StoreUi.Text("Label", row, entry == start ? T("Laden morgens automatisch öffnen", "Open the shop automatically") : T("Tag abends automatisch beenden", "End the day automatically"), 19, false);
            text.rectTransform.anchorMin = Vector2.zero; text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.offsetMin = new Vector2(42f, 0f); text.rectTransform.offsetMax = Vector2.zero;
            text.alignment = TextAlignmentOptions.MidlineLeft; text.color = TerminalUi.Theme.Text;
            text.textWrappingMode = TextWrappingModes.NoWrap; text.overflowMode = TextOverflowModes.Ellipsis; text.raycastTarget = false;
            Button b = row.gameObject.AddComponent<Button>();
            b.targetGraphic = hit; b.transition = Selectable.Transition.None;
            b.onClick.AddListener(new UnityAction(delegate { entry.Value = !entry.Value; if (mark != null) mark.gameObject.SetActive(entry.Value); }));
        }
    }
}
