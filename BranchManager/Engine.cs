using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Bench;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

// The working steps at the bench are the same source as in the bench autopilot, built into this DLL. So the branch manager needs no other mod.
namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin : MonoBehaviour
    {
        internal static Plugin I;
        internal static ManualLogSource L;
        internal Action<string, string, bool> Told;
        private ConfigEntry<bool> sellBroken, sellUsed, leaveOn, clean, repair, viruses, software, byHand;
        private ConfigEntry<float> screwTime, partTime;
        private bool ownPower;
        private float tileNext;

        private ConfigFile Config { get { return BranchManager.Plugin.I.Config; } }

        private string KeyName { get { return ""; } }

        internal void Init(Harmony h, ManualLogSource log)
        {
            I = this; L = log;
            // Whoever has rebuilt from a plan so far keeps that. Only new installs start with refurbishing.
            planName = Config.Entry("Workshop", "Plan", "", "Vorlage", "Build plan", null, (Func<string[]>)PlanNames, group: "7|Angekaufte PCs|Bought PCs", help: "Nach dieser Vorlage wird umgebaut.|The PCs are rebuilt from this plan.", needs: "!Refurbish");
            refurb = Config.Entry("Workshop", "Refurbish", planName.Value.Length == 0, "Was mit ihnen geschieht", "What is done with them", group: "7|Angekaufte PCs|Bought PCs", help: "Aufbereiten: reinigen, Defektes ersetzen, Fehlendes ergänzen, Paste erneuern, testen. Der PC bleibt sonst, wie er ist. Oder komplett nach deiner Vorlage umbauen.|Refurbish: clean, replace what is broken, fit what is missing, renew the paste, test. Otherwise the PC stays as it is. Or rebuild it completely from your build plan.", needs: "OwnPcs", names: "True=Aufbereiten/Refurbish;False=Nach Vorlage umbauen/Rebuild from plan");
            useUsed = Config.Entry("Workshop", "UseUsed", true, "Gebrauchte Teile verwenden", "Use used parts", group: "7|Angekaufte PCs|Bought PCs", help: "Beim Aufbereiten zuerst gebrauchte Teile aus dem Werkstattlager nehmen, dann neue, und erst bestellen, wenn nichts da ist. Aus: nur neue Teile.|When refurbishing, take used parts from the workshop storage first, then new ones, and order only when nothing is there. Off: new parts only.", needs: "Refurbish");
            swap = Config.Entry("Workshop", "Replacement", "equal", "Ersatzteile", "Replacement parts", null, (Func<string[]>)SwapModes, group: "7|Angekaufte PCs|Bought PCs", help: "Womit ein defektes Teil ersetzt wird. Gleichwertig: das gleiche Modell, sonst ein passendes, das mindestens so viel wert ist. Ein Teil, das ganz fehlt, wird immer durch das günstigste passende ergänzt.|What a broken part is replaced with. Equal: the same model, otherwise one that fits and is worth at least as much. A part that is missing altogether is always filled with the cheapest one that fits.", needs: "Refurbish", names: "same=Gleiches Modell/Same model;equal=Gleichwertig/Equal or better;cheapest=Günstigstes passendes/Cheapest that fits");
            sellBroken = Config.Entry("Workshop", "SellBroken", true, "Defekte Teile verkaufen", "Sell broken parts", group: "7|Angekaufte PCs|Bought PCs", help: "Verkauft ausgebaute defekte Teile gleich.|Sells broken parts right after taking them out.", needs: "OwnPcs");
            sellUsed = Config.Entry("Workshop", "SellUsed", true, "Gebrauchte Teile verkaufen", "Sell used parts", group: "7|Angekaufte PCs|Bought PCs", help: "Beim Umbau nach Vorlage: verkauft ausgebaute gebrauchte Teile gleich. Beim Aufbereiten wird nichts Gebrauchtes verkauft, das wieder hineinkommt.|When rebuilding from a plan: sells used parts right after taking them out. When refurbishing, nothing used that goes back in is sold.", needs: "!Refurbish");
            planTest = Config.Hidden("Bench", "SystemAndStressTest", true, "Include system install and stress test");
            clean = Config.Hidden("Bench", "CleanTradeIn", true, "Clean dirty trade-in PCs first");
            leaveOn = Config.Hidden("Bench", "LeaveOn", false, "Leave the PC on after the stress test");
            repair = Config.Hidden("Bench", "CustomerPCs", true, "Repair customer PCs");
            viruses = Config.Hidden("Bench", "Viruses", true, "Remove viruses as well");
            software = Config.Hidden("Bench", "Software", true, "Do software repairs as well");
            byHand = Config.Hidden("Bench", "LikeByHand", true, "Takes as long as by hand");
            screwTime = Config.Hidden("Bench", "SecondsPerScrew", 0.35f, "Otherwise: delay per screw");
            partTime = Config.Hidden("Bench", "SecondsPerPart", 0.5f, "Otherwise: delay per part");
            notifyAuto = Config.Hidden("Bench", "NotifyAfterRepair", true, "Notify the customer after the repair");
            notifyHand = Config.Hidden("Bench", "NotifyAfterHand", false, "Notify the customer for PCs repaired by hand too");
            h.Patch(AccessTools.Method(typeof(CarriedObject), "CarriedByPlayer"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeCarried)));
            InitViruses(h);
            Book("manager"); Lend();
        }

        private void Tell(string t) { L.LogInfo(t); }

        private void Announce(string head, string line, bool good) { if (Told != null) Told(head, line, good); }

        private void Update() { foreach (Rebuild r in rebuilds) if (!r.Done) r.Show(); }
    }
}