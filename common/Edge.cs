using System.Reflection;
using HarmonyLib;
using PcStore.Shop;
using TMPro;
using UnityEngine;

namespace Tikiz.Common
{
    // Where a plan at the edge of the screen may start, so that nothing of the game lies over it
    internal static class Edge
    {
        private static readonly FieldInfo RepairNotice = AccessTools.Field(typeof(RepairPlayerHud), "notice"), RepairDetails = AccessTools.Field(typeof(RepairPlayerHud), "details"), MailCard = AccessTools.Field(typeof(ShopMailNotification), "group");
        private static readonly FieldInfo Guide = AccessTools.Field(typeof(StoreTutorial), "card"), Reminder = AccessTools.Field(typeof(StoreTutorial), "reminder");
        private static RepairPlayerHud repairHud;
        private static ShopMailNotification mailHud;
        private static StoreTutorial tutorial;
        private static float leftAt = -100f;

        // At the workbench both edges belong to the cards of the game
        internal static bool Bench { get { StoreCareer c = StoreCareer.Instance; return c != null && c.LocalPlayer != null && c.LocalPlayer.InBenchMode; } }

        internal static float Top(bool right)
        {
            StoreCareer c = StoreCareer.Instance;
            if (!right)
            {
                leftAt = Time.unscaledTime;
                if (tutorial == null && c != null) tutorial = c.GetComponent<StoreTutorial>();
                RectTransform guide = tutorial != null ? Guide?.GetValue(tutorial) as RectTransform : null;
                // The guide for new players with its reminder below it
                return guide != null && guide.gameObject.activeInHierarchy ? guide.sizeDelta.y + 104f : 60f;
            }
            // The cash block, its notice, the card about a tip or a new email and the card of the customer PC in view
            StoreCareerHud hud = StoreCareerHud.Instance;
            float top = (hud != null ? hud.NoticeBottom : 220f) + 12f;
            if (repairHud == null && hud != null) repairHud = hud.GetComponent<RepairPlayerHud>();
            if (repairHud != null) { Below(RepairNotice?.GetValue(repairHud) as RectTransform, ref top); Below(RepairDetails?.GetValue(repairHud) as RectTransform, ref top); }
            if (mailHud == null && c != null) mailHud = c.GetComponent<ShopMailNotification>();
            CanvasGroup mail = mailHud != null && MailCard != null ? MailCard.GetValue(mailHud) as CanvasGroup : null;
            if (mail != null && mail.alpha > 0.01f) Below(mail.transform as RectTransform, ref top);
            return top;
        }

        private static void Below(RectTransform card, ref float top)
        {
            if (card != null && card.gameObject.activeInHierarchy) top = Mathf.Max(top, card.sizeDelta.y - card.anchoredPosition.y + 12f);
        }

        // The game writes "a customer is waiting at the till" where the plan stands on the left. While the plan is there, the line stands above it.
        internal static void Attach(Harmony h)
        {
            MethodInfo fit = AccessTools.Method(typeof(StoreTutorial), "FitContent");
            if (fit != null && Guide != null && Reminder != null) h.Patch(fit, postfix: new HarmonyMethod(typeof(Edge), nameof(AfterFit)));
        }

        private static void AfterFit(StoreTutorial __instance)
        {
            if (Time.unscaledTime - leftAt > 1f) return;
            var guide = Guide.GetValue(__instance) as RectTransform;
            var line = Reminder.GetValue(__instance) as TMP_Text;
            if (line == null || guide == null || guide.gameObject.activeInHierarchy) return;
            float high = string.IsNullOrEmpty(line.text) ? 26f : Mathf.Min(52f, line.GetPreferredValues(line.text, 580f, 0f).y);
            line.rectTransform.anchoredPosition = new Vector2(28f, high - 56f);
        }
    }
}