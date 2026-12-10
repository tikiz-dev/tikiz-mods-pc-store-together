using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Interaction;
using PcStore.Parts;
using PcStore.Shop;
using TMPro;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.QuickSell
{
    // Two buttons in the workshop storage window: sell all broken or all used parts.
    // Since game 1.4.4 the storage window has its own "Sell all" (condition row, with a confirmation and a warning for parts
    // a job may need: WorkshopInventoryUI.bulkSell). Then the buttons stay hidden unless KeepButtons is on.
    [BepInPlugin("tikiz.quicksell", "Tikiz Quick Sell", "1.4.4.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ManualLogSource L;
        private ConfigEntry<bool> confirm, keep;
        private static readonly bool GameSells = AccessTools.Field(typeof(WorkshopInventoryUI), "bulkSell") != null;
        private static readonly AccessTools.FieldRef<WorkshopInventoryUI, ShopProgress> SaleShop = AccessTools.FieldRefAccess<WorkshopInventoryUI, ShopProgress>("saleShop");
        private static readonly AccessTools.FieldRef<WorkshopInventoryUI, RectTransform> Panel = AccessTools.FieldRefAccess<WorkshopInventoryUI, RectTransform>("panel");
        private WorkshopInventoryUI store;
        private UnityEngine.UI.Button bBroken, bUsed;
        private TMP_Text tBroken, tUsed;
        private float askBroken, askUsed, nextText, soldUntil;
        private bool running, soldBroken;
        private readonly Seller seller = new Seller();

        private void Awake()
        {
            I = this; L = Logger;
            confirm = Config.Entry("General", "AskFirst", true, "Vor dem Verkauf nachfragen", "Ask before selling", help: "Fragt vor dem Verkauf noch einmal nach.|Asks again before selling.");
            keep = Config.Entry("General", "KeepButtons", false, "Eigene Knöpfe trotzdem zeigen", "Show own buttons anyway", help: "Seit Spielversion 1.4.4 kann das Werkstattlager selbst alle gebrauchten oder defekten Teile verkaufen (Gebraucht oder Defekt wählen, dann Alle verkaufen). Deshalb zeigt Quick Sell seine Knöpfe nur noch, wenn du das hier einschaltest.|Since game 1.4.4 the workshop storage can sell all used or broken parts itself (pick Used or Broken, then Sell all). So Quick Sell only shows its buttons if you switch this on.");
            if (GameSells) L.LogInfo("The game sells used and broken parts in bulk itself (1.4.4), own buttons only with KeepButtons");
            var h = new Harmony("tikiz.quicksell");
            try { h.Patch(AccessTools.Method(typeof(WorkshopInventoryUI), "SetStorageMode"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterStorageMode))); }
            catch (Exception e) { L.LogWarning("Sell buttons not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Quick Sell ready");
        }

        private void Update() { UpdateStore(); }

        private void OnSwitch(bool on)
        {
            nextText = 0f;
            if (!on && bBroken != null && bUsed != null) { bBroken.gameObject.SetActive(false); bUsed.gameObject.SetActive(false); }
        }

        private static void AfterStorageMode(WorkshopInventoryUI __instance)
        {
            try { if (I != null) I.AddButtons(__instance); }
            catch (Exception e) { L.LogWarning("Sell buttons: " + e.Message); }
        }

        private IEnumerator SellStock(ShopProgress s, bool broken)
        {
            IEnumerator work = seller.Sell(s, null, broken, !broken, () => false);
            while (true)
            {
                bool more;
                try { more = work.MoveNext(); } catch (Exception e) { L.LogError(e); break; }
                if (!more) break;
                yield return work.Current;
            }
            soldUntil = Time.unscaledTime + 5f; nextText = 0f; running = false; L.LogInfo(seller.Result);
        }

        private void AddButtons(WorkshopInventoryUI ui)
        {
            var make = AccessTools.Method(typeof(WorkshopInventoryUI).Assembly.GetType("PcStore.Interaction.WorkshopUi", true), "Button");
            var plain = AccessTools.Method(typeof(WorkshopInventoryUI), "RemoveBinding");
            RectTransform panel = Panel(ui);
            UnityEngine.Events.UnityAction a1 = delegate { Ask(true); }, a2 = delegate { Ask(false); };
            bBroken = (UnityEngine.UI.Button)make.Invoke(null, new object[] { panel, "Sell broken", "", T("Defekte verkaufen", "Sell broken"), 32f, 828f, 156f, 56f, a1, false });
            bUsed = (UnityEngine.UI.Button)make.Invoke(null, new object[] { panel, "Sell used", "", T("Gebrauchte verkaufen", "Sell used"), 196f, 828f, 156f, 56f, a2, false });
            plain.Invoke(null, new object[] { bBroken }); plain.Invoke(null, new object[] { bUsed });
            tBroken = bBroken.GetComponentInChildren<TMP_Text>(); tUsed = bUsed.GetComponentInChildren<TMP_Text>();
            foreach (TMP_Text t in new[] { tBroken, tUsed }) { t.textWrappingMode = TextWrappingModes.Normal; t.enableAutoSizing = true; t.fontSizeMin = 10f; t.fontSizeMax = 17f; t.alignment = TextAlignmentOptions.Center; }
            store = ui; nextText = 0f;
        }

        private void Ask(bool broken)
        {
            ShopProgress s = store != null ? SaleShop(store) : null;
            if (running || !Server(s)) return;
            float asked = broken ? askBroken : askUsed;
            askBroken = askUsed = 0f; nextText = 0f;
            if (Time.unscaledTime < asked || !confirm.Value) { soldBroken = broken; running = true; StartCoroutine(SellStock(s, broken)); }
            else if (broken) askBroken = Time.unscaledTime + 4f; else askUsed = Time.unscaledTime + 4f;
        }

        private void UpdateStore()
        {
            if (store == null || tBroken == null || tUsed == null || !store.IsOpen) return;
            if (Time.unscaledTime < nextText) return;
            nextText = Time.unscaledTime + 0.2f;
            ShopProgress s = SaleShop(store);
            bool ok = Server(s) && (!GameSells || keep.Value);
            bBroken.gameObject.SetActive(ok); bUsed.gameObject.SetActive(ok);
            if (!ok) return;
            Write(s, true, bBroken, tBroken, askBroken); Write(s, false, bUsed, tUsed, askUsed);
        }

        private void Write(ShopProgress s, bool broken, UnityEngine.UI.Button b, TMP_Text t, float asked)
        {
            int n = seller.Total(s, broken ? PartCondition.Broken : PartCondition.Used, out long cents);
            b.interactable = n > 0 && !running;
            if (running) t.text = T("Verkaufe ...", "Selling ..."); else if (Time.unscaledTime < soldUntil && broken == soldBroken) t.text = seller.Result;
            else if (Time.unscaledTime < asked) t.text = T("Sicher? Nochmal klicken\n", "Sure? Click again\n") + n + T(" für ", " for ") + Money(cents);
            else t.text = (broken ? T("Defekte verkaufen\n", "Sell broken\n") : T("Gebrauchte verkaufen\n", "Sell used\n")) + n + T(" für ", " for ") + Money(cents);
        }
    }
}
