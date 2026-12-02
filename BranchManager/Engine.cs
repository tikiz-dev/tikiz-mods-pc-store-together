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
        private ConfigEntry<bool> sellBroken, sellUsed, leaveOn, clean, repair, viruses, byHand;
        private ConfigEntry<float> screwTime, partTime;
        private bool ownPower;
        private float tileNext;

        private ConfigFile Config { get { return BranchManager.Plugin.I.Config; } }

        private string KeyName { get { return ""; } }

        internal void Init(Harmony h, ManualLogSource log)
        {
            I = this; L = log;
            planName = Config.Entry("Workshop", "Plan", "", "Vorlage", "Build plan", null, (Func<string[]>)PlanNames, group: "7|Angekaufte PCs umbauen|Rebuilding bought PCs", help: "Nach dieser Vorlage wird gebaut.|The PCs are built from this plan.", needs: "OwnPcs");
            sellBroken = Config.Entry("Workshop", "SellBroken", true, "Defekte Teile verkaufen", "Sell broken parts", group: "7|Angekaufte PCs umbauen|Rebuilding bought PCs", help: "Verkauft ausgebaute defekte Teile gleich.|Sells broken parts right after taking them out.", needs: "OwnPcs");
            sellUsed = Config.Entry("Workshop", "SellUsed", true, "Gebrauchte Teile verkaufen", "Sell used parts", group: "7|Angekaufte PCs umbauen|Rebuilding bought PCs", help: "Verkauft ausgebaute gebrauchte Teile gleich.|Sells used parts right after taking them out.", needs: "OwnPcs");
            planTest = Config.Hidden("Bench", "SystemAndStressTest", true, "Include system install and stress test");
            clean = Config.Hidden("Bench", "CleanTradeIn", true, "Clean dirty trade-in PCs first");
            leaveOn = Config.Hidden("Bench", "LeaveOn", false, "Leave the PC on after the stress test");
            repair = Config.Hidden("Bench", "CustomerPCs", true, "Repair customer PCs");
            viruses = Config.Hidden("Bench", "Viruses", true, "Remove viruses as well");
            byHand = Config.Hidden("Bench", "LikeByHand", true, "Takes as long as by hand");
            screwTime = Config.Hidden("Bench", "SecondsPerScrew", 0.35f, "Otherwise: delay per screw");
            partTime = Config.Hidden("Bench", "SecondsPerPart", 0.5f, "Otherwise: delay per part");
            notifyAuto = Config.Hidden("Bench", "NotifyAfterRepair", true, "Notify the customer after the repair");
            notifyHand = Config.Hidden("Bench", "NotifyAfterHand", false, "Notify the customer for PCs repaired by hand too");
            h.Patch(AccessTools.Method(typeof(CarriedObject), "CarriedByPlayer"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeCarried)));
            InitViruses(h);
        }

        private void Tell(string t) { L.LogInfo(t); }

        private void Announce(string head, string line, bool good) { if (Told != null) Told(head, line, good); }

        private void Update() { foreach (Rebuild r in rebuilds) if (!r.Done) r.Show(); }
    }
}