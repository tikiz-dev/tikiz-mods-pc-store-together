using System;
using System.Collections;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Shop;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.AutoDay
{
    // Skipping the daily report: a short night instead of the report, then the next morning. And the choice to stay where you are when the new day begins.
    public sealed partial class Plugin
    {
        private static ConfigEntry<bool> stay;
        private static Plugin me;
        private static bool unsticking;
        private Canvas nightCanvas;
        private float nightUntil;

        private void InitNight(Harmony h)
        {
            me = this;
            stay = Config.Entry("Day", "StayPut", false, "Morgens stehen bleiben", "Stay where you are in the morning", help: "Das Spiel stellt dich zu jedem neuen Tag vor den Laden. Mit diesem Schalter bleibst du, wo du gerade bist. Befreien im Pausenmenü bringt dich weiter nach draußen.|The game puts you in front of the shop at every new day. With this switch you stay where you are. Unstick in the pause menu still takes you outside.");
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreCareer), "PlaceAtMorning"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeMorning)));
                h.Patch(AccessTools.Method(typeof(StoreCareer), "UnstickLocalPlayer"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeUnstick)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(AfterUnstick)));
            }
            catch (Exception e) { L.LogWarning("Staying in place not possible: " + e.Message); }
        }

        // Only the step into a new day is held back. A new career and the unstick button place the player as always.
        private static bool BeforeMorning(StoreCareer __instance)
        {
            return !(stay.Value && me != null && me.enabled && __instance.Initialized && !unsticking);
        }

        private static void BeforeUnstick() { unsticking = true; }

        private static void AfterUnstick() { unsticking = false; }

        private void EndNight() { if (nightCanvas != null) Destroy(nightCanvas.gameObject); nightCanvas = null; }

        // The screen goes dark, the day changes behind it the way the button on the report does it, and it gets light again
        private IEnumerator Night(ShopClock k)
        {
            int done = k.Day;
            StoreDayReport r = StoreCareer.Instance.Shop.LastReport;
            nightCanvas = StoreUi.Canvas("Tikiz night", 4000);
            nightUntil = Time.unscaledTime + 8f;
            RectTransform box = StoreUi.Rect("Dark", nightCanvas.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            StoreUi.Fill(box);
            Image dark = box.gameObject.AddComponent<Image>();
            dark.color = new Color(0f, 0f, 0f, 0f); dark.raycastTarget = false;
            TMP_Text text = StoreUi.Text("Text", box, T("Tag ", "Day ") + done + T(" ist geschafft", " is done") + "\n<size=60%>" + T("Umsatz ", "Revenue ") + Game.Money(r.Revenue) + "</size>", 46, true);
            StoreUi.Fill(text.rectTransform);
            text.alignment = TextAlignmentOptions.Center; text.raycastTarget = false; text.color = new Color(1f, 1f, 1f, 0f);
            for (float t = 0f; t < 0.6f && nightCanvas != null; t += Time.unscaledDeltaTime) { Shade(dark, text, t / 0.6f); yield return null; }
            if (nightCanvas == null) yield break;
            Shade(dark, text, 1f);
            yield return new WaitForSecondsRealtime(1.1f);
            if (nightCanvas == null) yield break;
            if (skip.Value && k != null && k.Phase == ShopPhase.DailyReport) { k.RequestNextDay(); L.LogInfo("Report of day " + done + " skipped"); }
            yield return new WaitForSecondsRealtime(0.3f);
            if (nightCanvas == null) yield break;
            text.text = T("Tag ", "Day ") + (done + 1);
            yield return new WaitForSecondsRealtime(0.9f);
            for (float t = 0f; t < 0.7f && nightCanvas != null; t += Time.unscaledDeltaTime) { Shade(dark, text, 1f - t / 0.7f); yield return null; }
            EndNight();
        }

        private static void Shade(Image dark, TMP_Text text, float a)
        {
            a = Mathf.Clamp01(a);
            dark.color = new Color(0f, 0f, 0f, a);
            text.color = new Color(1f, 1f, 1f, a);
        }
    }
}