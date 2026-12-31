// Eigene Kachel "Umbauen" in der Werkbankleiste, gebaut aus den Bausteinen des Spiels, und Meldungen ueber dessen Einblendung.
using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Interaction;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private ConfigEntry<Key> planKey;
        private static readonly FieldInfo TileShortcut = AccessTools.Field(typeof(WorkshopActionTile), "shortcut");
        private static readonly MethodInfo TileKey = AccessTools.Method(typeof(WorkshopActionTile), "RefreshShortcut");
        private BenchInteractionUI benchUi;
        private WorkshopActionTile tile;
        private string tileText = T("Umbauen", "Rebuild");
        private bool tileOn;
        private float tileNext;
        private PcAssembly tileFor;
        private static readonly FieldInfo TileWords = AccessTools.Field(typeof(WorkshopActionTile), "Words");
        private static readonly MethodInfo TileRefresh = AccessTools.Method(typeof(WorkshopActionTile), "RefreshWords");
        private static readonly MethodInfo HudAnnounce = AccessTools.Method(typeof(StoreCareerHud), "Announce", new[] { typeof(string), typeof(string), typeof(Color) });

        private void InitTile(Harmony h)
        {
            try { h.Patch(AccessTools.Method(typeof(BenchInteractionUI), "Build"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBuild))); }
            catch (Exception e) { L.LogWarning("Bench tile not possible: " + e.Message); }
            if (HudAnnounce == null) L.LogWarning("Game notice not found.");
            planKey.SettingChanged += delegate { try { if (tile != null) { TileShortcut.SetValue(tile, KeyName); TileKey.Invoke(tile, null); } } catch (Exception e) { L.LogWarning(e.Message); } };
            planName.SettingChanged += delegate { planNext = 0f; tileNext = 0f; };
            refurb.SettingChanged += delegate { planNext = 0f; tileNext = 0f; };
        }

        private string KeyName { get { return KeyText(planKey.Value); } }

        // Shift + Taste wechselt die Vorlage direkt an der Werkbank
        private void NextPlan(PcAssembly a)
        {
            string[] all = PlanNames();
            if (Running(a) != null) return;
            planOf.Remove(a.MachineId);
            // A bought PC: refurbishing comes first in the row, then the build plans
            if (a.TradeInId != 0 && a.RepairJobId == 0)
            {
                int at = refurb.Value ? -1 : Array.IndexOf(all, planName.Value);
                if (at + 1 >= all.Length)
                {
                    if (refurb.Value) { Tell(T("Noch keine Vorlage gespeichert. Es bleibt beim Aufbereiten.", "No build plan saved yet. It stays with refurbishing.")); return; }
                    refurb.Value = true;
                    planNext = 0f; tileNext = 0f;
                    Tell(T("Aufbereiten: nur reparieren, was nötig ist", "Refurbish: only repair what is needed"));
                    return;
                }
                refurb.Value = false;
                planName.Value = all[at + 1];
                planNext = 0f; tileNext = 0f;
                Tell(T("Umbau nach Vorlage: ", "Rebuild from plan: ") + planName.Value);
                return;
            }
            if (all.Length == 0) { Tell(T("Noch keine Vorlage gespeichert.", "No build plan saved yet.")); return; }
            planName.Value = all[(Array.IndexOf(all, planName.Value) + 1) % all.Length];
            planNext = 0f; tileNext = 0f;
            Tell(T("Vorlage: ", "Build plan: ") + planName.Value);
        }

        private static void AfterBuild(BenchInteractionUI __instance)
        {
            try { if (I != null) I.AddTile(__instance); }
            catch (Exception e) { L.LogWarning("Umbau-Kachel: " + e); }
        }

        private void AddTile(BenchInteractionUI ui)
        {
            benchUi = ui; tile = null;
            GameObject chrome = (GameObject)AccessTools.Field(typeof(BenchInteractionUI), "chrome").GetValue(ui);
            RectTransform bar = (RectTransform)chrome.transform.Find("Bench controls");
            Transform remove = bar.Find("Remove");
            UnityEngine.Events.UnityAction press = delegate { PressTile(); };
            var make = AccessTools.Method(typeof(WorkshopActionTile), "Create");
            // Since the December 2026 update Create has an extra width parameter with a default. Reflection does not fill defaults, so we do it.
            object[] mine = { bar, "Rebuild", "tikiz.rebuild", T("Umbauen", "Rebuild"), KeyName, WorkshopActionIcon.Tools, press };
            ParameterInfo[] want = make.GetParameters();
            object[] args = new object[want.Length];
            for (int i = 0; i < want.Length; i++)
                args[i] = i < mine.Length ? mine[i] : want[i].HasDefaultValue ? want[i].DefaultValue : want[i].ParameterType.IsValueType ? Activator.CreateInstance(want[i].ParameterType) : null;
            var made = (WorkshopActionTile)make.Invoke(null, args);
            Func<string> words = () => tileText;
            TileWords.SetValue(made, words);
            TileRefresh.Invoke(made, null);
            made.transform.SetSiblingIndex(remove.GetSiblingIndex() + 1);
            bar.sizeDelta = new Vector2(bar.sizeDelta.x + 172f, bar.sizeDelta.y);
            tile = made; tileNext = 0f;
            if (!enabled) made.gameObject.SetActive(false);
            L.LogInfo("Umbau-Kachel eingebaut");
        }

        private void UpdateTile(PcAssembly a)
        {
            if (a != tileFor) { tileFor = a; tileNext = 0f; }
            if (a != null && benchUi != null && Keyboard.current != null && Keyboard.current[planKey.Value].wasPressedThisFrame
                && !benchUi.TextEntryFocused && !benchUi.InventoryOpen && !PcStore.Frontend.SettingsPanel.BlocksInput)
            {
                if (Keyboard.current.shiftKey.isPressed && !IsRepair(a)) NextPlan(a); else PressTile();
            }
            if (tile == null || Time.unscaledTime < tileNext) return;
            tileNext = Time.unscaledTime + 0.15f;
            string t = T("Umbauen", "Rebuild"); bool can = false, on = false;
            if (a != null)
            {
                Rebuild r = Running(a), last = Last(a);
                if (r != null) { on = true; can = true; t = Cut(r.Text, 34); }
                else if (IsRepair(a)) { Look(a); t = RepairTile(a, last, out can); }
                else if (IsRefurb(a)) { Look(a); t = RefurbTile(a, last, out can); }
                else
                {
                    Look(a);
                    bool order = planMissing > 0 && planReason.Length == 0;
                    can = planBlock.Length == 0 || (order && orderUnits > 0);
                    // Angefangener Umbau: neue Teile der Vorlage stecken schon drin, aber der PC ist noch nicht verkaufsbereit. Gilt auch nach einem Neustart.
                    bool ready = planNames.Count > 0 && planOpen == 0 && a.ReadyForSale, begun = planInside > 0 && !a.ReadyForSale;
                    if (begun) t = T("Umbau fortsetzen", "Continue rebuild");
                    if (planNames.Count > 0 && planBlock.Length == 0) t += "\n" + Cut(planUsed, 18);
                    if (order) t = OrderTile();
                    else if (last != null && last.Ok && Time.unscaledTime < last.ShowUntil) t = T("Fertig", "Done");
                    else if (ready) t = T("Fertig umgebaut", "Rebuild done");
                    else if (!begun && last != null && !last.Ok && !a.ReadyForSale) t = T("Angehalten", "Stopped");
                }
            }
            if (tile.interactable != can) tile.interactable = can;
            if (on != tileOn) { tileOn = on; tile.SetModeSelected(on); }
            if (t != tileText) { tileText = t; TileRefresh.Invoke(tile, null); }
        }

        private Rebuild Last(PcAssembly a) { for (int i = rebuilds.Count - 1; i >= 0; i--) if (rebuilds[i].A == a) return rebuilds[i]; return null; }

        private void Tell(string t) { if (benchUi != null) benchUi.ShowMessage(t); }

        private void PressTile()
        {
            PcAssembly a = CurrentWorkable();
            if (a == null || benchUi == null) return;
            tileNext = 0f;
            Rebuild r = Running(a), last = Last(a);
            if (r != null)
            {
                if (Time.unscaledTime < startedAt + 1f) return;
                r.Stop = true;
                Tell((r is Repair ? T("Reparatur angehalten. Weiter geht es mit ", "Repair stopped. Continue with ") : r is Refurbish ? T("Aufbereitung angehalten. Weiter geht es mit ", "Refurbishing stopped. Continue with ") : T("Umbau angehalten. Weiter geht es mit ", "Rebuild stopped. Continue with ")) + KeyName + ".");
                return;
            }
            planNext = 0f; Look(a);
            if (Crew.Owned(a)) { Tell(T("Daran arbeitet gerade die Werkstatt.", "The workshop crew is working on this PC.")); return; }
            if (Shared.Busy.Contains(a)) { Tell(T("Daran arbeitet gerade die Filialleitung.", "The branch manager is working on this PC.")); return; }
            if (IsRepair(a)) { PressRepair(a); return; }
            if (IsRefurb(a)) { PressRefurb(a); return; }
            if (planMissing > 0 && planReason.Length == 0) { PressOrder(a); return; }
            if (planBlock.Length > 0) { Tell(planBlock); return; }
            if (planOpen == 0 && a.ReadyForSale) { Tell(T("Der PC ist schon fertig umgebaut und kann in den Verkauf.", "This PC is already finished and ready for sale.")); return; }
            bool goOn = planInside > 0;
            StartRebuild(a);
            Tell(goOn ? T("Umbau auf ", "Rebuild to ") + planUsed + T(" geht weiter. Du kannst weggehen.", " continues. You can walk away.") : T("Umbau auf ", "Rebuild to ") + planUsed + T(" läuft. Du kannst weggehen.", " started. You can walk away."));
        }

        // Grosse Einblendung des Spiels, auch wenn man nicht an der Werkbank steht
        private void Announce(string head, string line, bool good)
        {
            try
            {
                StoreCareerHud hud = StoreCareerHud.Instance;
                if (hud != null && HudAnnounce != null) HudAnnounce.Invoke(hud, new object[] { head, line, good ? new Color(0.55f, 0.85f, 0.6f) : new Color(1f, 0.7f, 0.45f) });
            }
            catch (Exception e) { L.LogWarning("Einblendung: " + e.Message); }
        }
    }
}
