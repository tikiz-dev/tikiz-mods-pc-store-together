using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Shop;
using UnityEngine.InputSystem;
using Tikiz.Common;

namespace Tikiz.SkipIntro
{
    // The three logos before the main menu take 9 seconds. Skips them, or lets any key skip them.
    [BepInPlugin("tikiz.skipintro", "Tikiz Skip Intro", "1.4.0.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static ConfigEntry<bool> always, byKey;
        private static readonly AccessTools.FieldRef<StoreSessionMenu, float> Elapsed = AccessTools.FieldRefAccess<StoreSessionMenu, float>("splashElapsed");

        private void Awake()
        {
            L = Logger;
            always = Config.Entry("Intro", "SkipAlways", true, "Intro immer überspringen", "Always skip the intro", help: "Das Intro wird nie gezeigt.|The intro is never shown.");
            byKey = Config.Entry("Intro", "SkipByKey", true, "Mit jeder Taste überspringen", "Any key skips it", help: "Das Intro läuft, bis du irgendeine Taste drückst.|The intro plays until you press any key.", needs: "!SkipAlways");
            var h = new Harmony("tikiz.skipintro");
            try { h.Patch(AccessTools.Method(typeof(StoreSessionMenu), "Update"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeUpdate))); }
            catch (Exception e) { L.LogWarning("Skipping the intro is not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Skip Intro ready");
        }

        private static bool Pressed()
        {
            if (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame) return true;
            if (Mouse.current != null && (Mouse.current.leftButton.wasPressedThisFrame || Mouse.current.rightButton.wasPressedThisFrame)) return true;
            Gamepad pad = Gamepad.current;
            return pad != null && (pad.buttonSouth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame || pad.startButton.wasPressedThisFrame);
        }

        // The game itself then ends the sequence and opens the menu, music included.
        private static void BeforeUpdate(StoreSessionMenu __instance)
        {
            try
            {
                if (__instance.ScreenName != "splash" || __instance.SplashElapsed >= StoreSessionMenu.SplashDuration) return;
                if (always.Value || (byKey.Value && Pressed())) Elapsed(__instance) = StoreSessionMenu.SplashDuration;
            }
            catch (Exception e) { L.LogWarning(e.Message); }
        }
    }
}
