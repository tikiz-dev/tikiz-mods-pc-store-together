using System;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Shop;
using Tikiz.Common;

namespace Tikiz.StockManager
{
    // Price complaint mails (game 1.4.4): opening one also opened the price window every time (RepairMailApp.SelectNotice(key)
    // calls SelectNotice(key, openPrice: true)). Players found that annoying (Steam forum, December 2026). With this switch the mail
    // just opens; the mail's own "Set price" button still opens the window (RepairMailApp.OpenNoticePrice).
    // Also here: the restock scanner can be bought before store level 15 (RestockScanner.LevelReached, only used by CanBuyScanner).
    internal static class MailRules
    {
        private static ConfigEntry<bool> quiet, scannerEarly;

        internal static void Init(ConfigFile config, Harmony h)
        {
            // Since the game update of 17.12.2026 SelectNotice(key) no longer opens the price window and the overload with openPrice
            // is gone: then the switch has nothing to do and is hidden from the settings tab.
            // (plain reflection: AccessTools.Method writes a warning into the player's log when the method is missing)
            var select = typeof(RepairMailApp).GetMethod("SelectNotice", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(long), typeof(bool) }, null);
            if (select == null) quiet = config.Hidden("Prices", "ComplaintNoWindow", true, "Not needed any more: the game no longer opens the price window with a complaint mail.");
            else quiet = config.Entry("Prices", "ComplaintNoWindow", true, "Beschwerde-Mails ohne Preisfenster", "Complaint mails without price window", help: "Eine Preisbeschwerde-Mail öffnet nicht mehr jedes Mal das Preisfenster. Den Preis änderst du weiter mit dem Knopf in der Mail.|A price complaint mail no longer opens the price window every time. You still change the price with the button in the mail.");
            scannerEarly = config.Entry("Scanner", "FromLevel1", false, "Scanner schon ab Stufe 1", "Scanner from level 1", group: "5|Scanner|Scanner", help: "Das Spiel verkauft den Nachfüll-Scanner erst ab Ladenstufe 15. Mit diesem Schalter gibt es ihn von Anfang an, zum selben Preis.|The game sells the restock scanner from store level 15 on. With this switch it is there from the start, at the same price.");
            if (select == null) Plugin.L.LogInfo("Complaint mails: the game opens them without the price window by itself");
            else
            {
                try { h.Patch(select, prefix: new HarmonyMethod(typeof(MailRules), nameof(BeforeSelect))); }
                catch (Exception e) { Plugin.L.LogWarning("Complaint mails not possible: " + e.Message); }
            }
            try { h.Patch(AccessTools.Method(typeof(RestockScanner), "LevelReached"), postfix: new HarmonyMethod(typeof(MailRules), nameof(AfterLevel))); }
            catch (Exception e) { Plugin.L.LogWarning("Scanner from level 1 not possible: " + e.Message); }
        }

        private static void BeforeSelect(ref bool openPrice) { if (quiet != null && quiet.Value) openPrice = false; }

        private static void AfterLevel(ShopProgress shop, ref bool __result)
        {
            if (!__result && scannerEarly != null && scannerEarly.Value && shop != null && shop.IsReady) __result = true;
        }
    }
}
