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
    [BepInPlugin("tikiz.benchautopilot", "Tikiz Bench Autopilot", "1.6.1.0")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ManualLogSource L;
        private ConfigEntry<bool> sellBroken, sellUsed, leaveOn, clean, repair, viruses, software;
        private ConfigEntry<bool> byHand;
        private ConfigEntry<float> screwTime, partTime;

        private void Awake()
        {
            I = this; L = Logger;
            var pace = new AcceptableValueRange<float>(0.05f, 2f);
            planKey = Config.Entry("Rebuild", "Key", Key.Digit3, "Taste", "Key", group: "1|Umbauen|Rebuilding", help: "An der Werkbank: starten, anhalten, fortsetzen. Mit Umschalt zur nächsten Vorlage.|At the workbench: start, stop, continue. With Shift: next build plan.");
            planName = Config.Entry("Rebuild", "Plan", "", "Vorlage", "Build plan", null, (Func<string[]>)PlanNames, group: "1|Umbauen|Rebuilding", help: "Nach dieser Vorlage werden deine eigenen PCs umgebaut.|Your own PCs are rebuilt from this plan.");
            refurb = Config.Entry("Rebuild", "Refurbish", planName.Value.Length == 0, "Angekaufte PCs", "Bought PCs", group: "1|Umbauen|Rebuilding", help: "Aufbereiten: reinigen, Defektes ersetzen, Fehlendes ergänzen, Paste erneuern, testen. Der PC bleibt sonst, wie er ist. Oder komplett nach deiner Vorlage umbauen. Umschalt + Taste wechselt an der Werkbank.|Refurbish: clean, replace what is broken, fit what is missing, renew the paste, test. Otherwise the PC stays as it is. Or rebuild it completely from your build plan. Shift + key switches at the bench.", names: "True=Aufbereiten/Refurbish;False=Nach Vorlage umbauen/Rebuild from plan");
            useUsed = Config.Entry("Rebuild", "UseUsed", true, "Gebrauchte Teile verwenden", "Use used parts", group: "1|Umbauen|Rebuilding", help: "Beim Aufbereiten zuerst gebrauchte Teile aus dem Werkstattlager nehmen, dann neue, und erst bestellen, wenn nichts da ist. Aus: nur neue Teile.|When refurbishing, take used parts from the workshop storage first, then new ones, and order only when nothing is there. Off: new parts only.", needs: "Refurbish");
            swap = Config.Entry("Rebuild", "Replacement", "equal", "Ersatzteile", "Replacement parts", null, (Func<string[]>)SwapModes, group: "1|Umbauen|Rebuilding", help: "Womit ein defektes Teil ersetzt wird. Gleichwertig: das gleiche Modell, sonst ein passendes, das mindestens so viel wert ist. Ein Teil, das ganz fehlt, wird immer durch das günstigste passende ergänzt.|What a broken part is replaced with. Equal: the same model, otherwise one that fits and is worth at least as much. A part that is missing altogether is always filled with the cheapest one that fits.", needs: "Refurbish", names: "same=Gleiches Modell/Same model;equal=Gleichwertig/Equal or better;cheapest=Günstigstes passendes/Cheapest that fits");
            spareCase = Config.Entry("Rebuild", "SpareCase", true, "Gehäuse mitbestellen", "Order a case as well", group: "1|Umbauen|Rebuilding", help: "Baust du einen eigenen PC nach Vorlage und bestellst die fehlenden Teile, kommt ein neues Gehäuse derselben Art mit, wenn keins mehr im Werkstattlager ist. So kannst du gleich den nächsten anfangen.|When you build a PC of your own from a plan and order the missing parts, a new case of the same kind comes along if none is left in the workshop storage. So you can start the next one right away.");
            planTest = Config.Entry("Rebuild", "SystemAndStressTest", true, "System und Stresstest", "System and stress test", group: "1|Umbauen|Rebuilding", help: "Installiert danach das System und lässt den Stresstest laufen.|Installs the system afterwards and runs the stress test.");
            clean = Config.Entry("Rebuild", "CleanTradeIn", true, "Vorher reinigen", "Clean first", group: "1|Umbauen|Rebuilding", help: "Schmutzige angekaufte PCs werden zuerst gereinigt.|Dirty bought PCs are cleaned first.");
            leaveOn = Config.Entry("Rebuild", "LeaveOn", true, "PC danach anlassen", "Leave the PC on", group: "1|Umbauen|Rebuilding", help: "Sonst wird der PC nach dem Stresstest ausgeschaltet.|Otherwise the PC is switched off after the stress test.");
            repair = Config.Entry("Repair", "CustomerPCs", true, "Kunden-PCs reparieren", "Repair customer PCs", group: "2|Kunden-PCs|Customer PCs", help: "Dieselbe Taste erledigt auch die Aufträge von Kunden.|The same key also does the jobs of customers.");
            viruses = Config.Entry("Repair", "Viruses", true, "Viren entfernen", "Remove viruses", group: "2|Kunden-PCs|Customer PCs", help: "Sonst entfernst du Viren selbst.|Otherwise you remove viruses yourself.", needs: "CustomerPCs");
            software = Config.Entry("Repair", "Software", true, "Software-Reparaturen", "Software repairs", group: "2|Kunden-PCs|Customer PCs", help: "Passwort, Treiber, Updates und Ransomware (Spielversion 1.4.4). Sonst machst du sie selbst.|Password, drivers, updates and ransomware (game version 1.4.4). Otherwise you do them yourself.", needs: "CustomerPCs");
            InitCooler();
            InitNotify();
            sellBroken = Config.Entry("Selling", "SellBroken", false, "Defekte Teile verkaufen", "Sell broken parts", group: "3|Ausgebaute Teile|Removed parts", help: "Verkauft ausgebaute defekte Teile gleich.|Sells broken parts right after taking them out.");
            sellUsed = Config.Entry("Selling", "SellUsed", false, "Gebrauchte Teile verkaufen", "Sell used parts", group: "3|Ausgebaute Teile|Removed parts", help: "Verkauft ausgebaute gebrauchte Teile gleich.|Sells used parts right after taking them out.");
            byHand = Config.Entry("Pace", "LikeByHand", true, "Arbeitstempo", "Working pace", group: "4|Tempo|Pace", help: "Dauert so lange wie bei dir, oder nach den Zeiten darunter.|Takes as long as you would, or the times below.", names: "True=Wie von Hand/Like by hand;False=Eigene Zeiten/Own times");
            screwTime = Config.Entry("Pace", "SecondsPerScrew", 0.35f, "Pause je Schraube", "Delay per screw", pace, group: "4|Tempo|Pace", needs: "!LikeByHand");
            partTime = Config.Entry("Pace", "SecondsPerPart", 0.5f, "Pause je Teil", "Delay per part", pace, group: "4|Tempo|Pace", needs: "!LikeByHand");
            var h = new Harmony("tikiz.benchautopilot");
            try { h.Patch(AccessTools.Method(typeof(CarriedObject), "CarriedByPlayer"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeCarried))); }
            catch (Exception e) { L.LogWarning("Rebuild while carrying a box not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(PcAssembly), "RequestSetPower"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePower))); }
            catch (Exception e) { L.LogWarning("Power log not possible: " + e.Message); }
            InitTile(h);
            InitViruses(h);
            Book("bench");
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
            if (on) return;
            foreach (Rebuild r in rebuilds) r.Stop = true;
            Crew.LastOne();
        }

        private bool wasOpen;

        private void Update()
        {
            // Back in the menu: what is known about PCs belongs to the save that was open
            var c = PcStore.Shop.StoreCareer.Instance;
            bool open = c != null && c.Initialized;
            if (wasOpen && !open) Forget();
            wasOpen = open;
            if (open) Same(c.Shop);
            PcAssembly a = CurrentWorkable();
            UpdateTile(a);
            LookNotify();
            foreach (Rebuild r in rebuilds) if (!r.Done) r.Show();
        }
    }
}
