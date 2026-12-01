using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Bench;
using PcStore.World;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Game;

namespace Tikiz.BenchAutopilot
{
    [BepInPlugin("tikiz.benchautopilot", "Tikiz Bench Autopilot", "1.3.0.2")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ManualLogSource L;
        private ConfigEntry<bool> sellBroken, sellUsed, leaveOn, clean, repair, viruses;
        private ConfigEntry<bool> byHand;
        private ConfigEntry<float> screwTime, partTime;

        private void Awake()
        {
            I = this; L = Logger;
            var pace = new AcceptableValueRange<float>(0.05f, 2f);
            planKey = Config.Entry("Rebuild", "Key", Key.Digit3, "Umbau starten (mit Umschalt: Vorlage wechseln)", "Start rebuild (with Shift: next build plan)");
            planName = Config.Entry("Rebuild", "Plan", "", "Vorlage", "Build plan", null, (Func<string[]>)PlanNames);
            planTest = Config.Entry("Rebuild", "SystemAndStressTest", true, "System und Stresstest mitmachen", "Include system install and stress test");
            clean = Config.Entry("Rebuild", "CleanTradeIn", true, "Schmutzige Ankauf-PCs zuerst reinigen", "Clean dirty trade-in PCs first");
            leaveOn = Config.Entry("Rebuild", "LeaveOn", true, "PC nach dem Stresstest anlassen", "Leave the PC on after the stress test");
            repair = Config.Entry("Repair", "CustomerPCs", true, "Kunden-PCs reparieren", "Repair customer PCs");
            viruses = Config.Entry("Repair", "Viruses", true, "Viren dabei von selbst entfernen", "Remove viruses as well");
            InitNotify();
            sellBroken = Config.Entry("Selling", "SellBroken", false, "Ausgebaute defekte Teile verkaufen", "Sell removed broken parts");
            sellUsed = Config.Entry("Selling", "SellUsed", false, "Ausgebaute gebrauchte Teile verkaufen", "Sell removed used parts");
            byHand = Config.Entry("Pace", "LikeByHand", true, "So lange wie von Hand", "Takes as long as by hand");
            screwTime = Config.Entry("Pace", "SecondsPerScrew", 0.35f, "Sonst: Pause je Schraube", "Otherwise: delay per screw", pace);
            partTime = Config.Entry("Pace", "SecondsPerPart", 0.5f, "Sonst: Pause je Teil", "Otherwise: delay per part", pace);
            var h = new Harmony("tikiz.benchautopilot");
            try { h.Patch(AccessTools.Method(typeof(CarriedObject), "CarriedByPlayer"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeCarried))); }
            catch (Exception e) { L.LogWarning("Rebuild while carrying a box not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(PcAssembly), "RequestSetPower"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePower))); }
            catch (Exception e) { L.LogWarning("Power log not possible: " + e.Message); }
            InitTile(h);
            InitViruses(h);
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Bench Autopilot ready");
        }

        // Nur fuers Protokoll: Wurde ein PC waehrend des Umbaus von Hand geschaltet?
        private bool ownPower;
        private static void BeforePower(PcAssembly __instance, bool on)
        {
            if (I != null && !I.ownPower && I.Running(__instance) != null) L.LogInfo("Switched " + (on ? "on" : "off") + " by the player during a rebuild, machine " + __instance.MachineId);
        }

        // The tile stays part of the bench bar, it is only hidden. A running rebuild stops where it is.
        private const bool KeepPatches = true;

        private void OnSwitch(bool on)
        {
            if (tile != null) tile.gameObject.SetActive(on);
            tileNext = 0f;
            if (!on) foreach (Rebuild r in rebuilds) r.Stop = true;
        }

        private void Update()
        {
            PcAssembly a = Current();
            UpdateTile(a);
            LookNotify();
            foreach (Rebuild r in rebuilds) if (!r.Done) r.Show();
        }
    }
}
