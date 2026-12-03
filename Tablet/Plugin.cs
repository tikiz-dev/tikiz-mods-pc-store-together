using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Frontend;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.Tablet
{
    // The shop computer from anywhere, like a tablet in your pocket: one key opens the same screen you get at the desk, without walking there.
    // A second key goes straight to one app (the employees by default), a third one to the settings of the Tikiz mods.
    // Nothing new is drawn: it is the computer of the game, only without the way to it.
    [BepInPlugin("tikiz.tablet", "Tikiz Tablet", "1.3.0.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<Key> open, direct, mods;
        private static ConfigEntry<string> app;
        private static readonly string[] Apps = { "Employees", "Management", "Mail", "PC Parts Store", "Stock Store", "Stock Manager", "Tradeyard", "Bank", "Calendar", "Shop improvements" };

        private static readonly AccessTools.FieldRef<ShopTerminalScreen, float> Flight = AccessTools.FieldRefAccess<ShopTerminalScreen, float>("transitionSeconds");
        private static readonly MethodInfo HudAnnounce = AccessTools.Method(typeof(StoreCareerHud), "Announce", new[] { typeof(string), typeof(string), typeof(Color) });
        private static readonly MethodInfo SettingsAt = AccessTools.Method(typeof(SettingsPanel), "OpenAt");
        // Screens whose camera flight is switched off for this one use, with the value to put back
        private static readonly Dictionary<ShopTerminalScreen, float> flights = new Dictionary<ShopTerminalScreen, float>();
        private static float jumpUntil;
        private string wanted = "";
        private float wantedUntil, wantedAt;

        private void Awake()
        {
            L = Logger; I = this;
            open = Config.Entry("Tablet", "Key", Key.Tab, "Taste: Laden-PC öffnen", "Key: open the shop computer", help: "Öffnet den Laden-PC von überall, ohne hinzulaufen. Dieselbe Taste oder Esc schließt ihn wieder, du stehst danach, wo du warst.|Opens the shop computer from anywhere, without walking to it. The same key or Esc closes it again, and you stand where you were.");
            direct = Config.Entry("Tablet", "DirectKey", Key.M, "Taste: direkt zu einer App", "Key: straight to one app", help: "Öffnet den Laden-PC gleich mit der App darunter.|Opens the shop computer with the app below right away.");
            Func<string[]> all = () => Apps;
            app = Config.Entry("Tablet", "DirectApp", "Employees", "Diese App", "This app", null, all, help: "Mitarbeiter: einstellen, Kasse zuteilen, Schicht der Lagerhelfer und der Filialleitung.|Employees: hiring, assigning a till, the shift of the stock helpers and of the branch manager.", names: "Employees=Mitarbeiter/Employees;Management=Verwaltung/Management;Mail=E-Mail/Mail;PC Parts Store=Teile bestellen/PC parts store;Stock Store=Ware bestellen/Stock store;Stock Manager=Stock Manager/Stock Manager;Tradeyard=Tradeyard/Tradeyard;Bank=Bank/Bank;Calendar=Kalender/Calendar;Shop improvements=Ladenverbesserungen/Shop improvements");
            mods = Config.Entry("Tablet", "ModsKey", Key.F8, "Taste: Einstellungen der Tikiz-Mods", "Key: settings of the Tikiz mods", help: "Öffnet das Einstellungsmenü gleich auf dem Reiter Tikiz-Mods.|Opens the settings menu on the Tikiz-Mods tab right away.");
            var h = new Harmony("tikiz.tablet");
            try
            {
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "BeginEnter"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeEnter)));
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "EndUse"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterEndUse)));
            }
            catch (Exception e) { L.LogWarning("The way to the desk stays visible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Tablet ready");
        }

        // Opened with the key: the camera does not fly across the shop to the desk, the screen is simply there
        private static void BeforeEnter(ShopTerminalScreen __instance)
        {
            if (Time.unscaledTime > jumpUntil || flights.ContainsKey(__instance)) return;
            try { flights[__instance] = Flight(__instance); Flight(__instance) = 0f; }
            catch (Exception) { }
        }

        private static void AfterEndUse(ShopTerminalScreen __instance)
        {
            if (!flights.TryGetValue(__instance, out float was)) return;
            flights.Remove(__instance);
            try { Flight(__instance) = was; } catch (Exception) { }
        }

        private static bool Typing()
        {
            GameObject g = UnityEngine.EventSystems.EventSystem.current != null ? UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject : null;
            return g != null && (g.GetComponent<TMPro.TMP_InputField>() != null || g.GetComponent<UnityEngine.UI.InputField>() != null);
        }

        private static bool Pressed(ConfigEntry<Key> k)
        {
            return Keyboard.current != null && k.Value != Key.None && Keyboard.current[k.Value].wasPressedThisFrame;
        }

        private void Update()
        {
            try
            {
                StoreCareer c = StoreCareer.Instance;
                PlayerController p = c != null && c.Initialized ? c.LocalPlayer : null;
                if (p == null) { wanted = ""; return; }
                Later(p);
                if (Typing()) return;
                if (Pressed(mods)) { Settings(p); return; }
                bool one = Pressed(open), two = Pressed(direct);
                if (!one && !two) return;
                if (p.InTerminalMode)
                {
                    // The same key closes it again. While typing in the computer nothing happens, see above.
                    ShopTerminal used = ShopTerminal.UsedByPlayer(p.Runner.LocalPlayer);
                    if (used != null && used.GetComponent<CustomerPcMonitor>() == null) { if (two) Show(app.Value); else used.RequestLeave(); }
                    return;
                }
                if (SettingsPanel.IsOpen || PricePanel.ModalOpen || p.UiCaptured || p.InBenchMode || p.InCardEntry) return;
                Open(p, two ? app.Value : "");
            }
            catch (Exception e) { L.LogWarning("Tablet: " + e.Message); }
        }

        private void Open(PlayerController p, string then)
        {
            ShopTerminal pick = null;
            string why = "";
            foreach (ShopTerminal t in ShopTerminal.All())
            {
                if (t == null || !t.IsReady || t.GetComponent<CustomerPcMonitor>() != null) continue;
                if (t.ValidateUse(p.Runner.LocalPlayer, out string reason)) { pick = t; break; }
                if (why.Length == 0 && !string.IsNullOrEmpty(reason)) why = reason;
            }
            if (pick == null)
            {
                Say(why.Length > 0 ? Translate(why) : T("Hier gibt es noch keinen Laden-PC.", "There is no shop computer here yet."));
                return;
            }
            jumpUntil = Time.unscaledTime + 2f;
            wanted = then; wantedUntil = Time.unscaledTime + 4f; wantedAt = 0f;
            pick.RequestUse();
        }

        // The app is opened a moment after the screen is up
        private void Later(PlayerController p)
        {
            if (wanted.Length == 0) return;
            if (Time.unscaledTime > wantedUntil) { wanted = ""; return; }
            if (!p.InTerminalMode) return;
            if (wantedAt == 0f) { wantedAt = Time.unscaledTime + 0.35f; return; }
            if (Time.unscaledTime < wantedAt) return;
            string name = wanted;
            wanted = "";
            Show(name);
        }

        private static void Show(string name)
        {
            foreach (CommerceWorkspace w in UnityEngine.Object.FindObjectsByType<CommerceWorkspace>(FindObjectsSortMode.None))
            {
                if (w == null || !w.isActiveAndEnabled) continue;
                try { w.OpenApp(name); return; }
                catch (Exception e) { L.LogInfo("App " + name + ": " + e.Message); }
            }
        }

        private static void Settings(PlayerController p)
        {
            if (SettingsPanel.IsOpen || p.InTerminalMode || p.InBenchMode || p.InCardEntry || PricePanel.ModalOpen || SettingsAt == null) return;
            SettingsAt.Invoke(null, new object[] { "tikizmods", null });
        }

        private static string Translate(string why)
        {
            try { return why.IndexOf(' ') < 0 ? StoreText.Resolve(why) : PcStore.Localization.Loc.TranslateSource(why); }
            catch (Exception) { return why; }
        }

        private static void Say(string text)
        {
            try { if (StoreCareerHud.Instance != null && HudAnnounce != null) HudAnnounce.Invoke(StoreCareerHud.Instance, new object[] { "Tablet", text, new Color(0.55f, 0.75f, 0.95f) }); }
            catch (Exception) { }
        }
    }
}
