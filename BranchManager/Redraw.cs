using System;
using HarmonyLib;
using PcStore.Shop;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Tikiz.BranchManager
{
    // The management pages compare the shop's change counter every 0.25 s and are thrown away and built again whenever it moved
    // (StoreManagementApp.Update). Every part that goes into or out of the workshop storage moves it, so while the branch manager
    // rebuilds a PC the open page was built again about once a second, and each time all its buttons flashed: a new button starts
    // white and fades to its colour within 0.09 s. Now a new button has its colour at once, and such a rebuild waits two seconds.
    // After a click everything is shown at the game's own pace: a purchase has to be visible at once.
    public sealed partial class Plugin
    {
        private const float CalmSeconds = 2f, AfterClick = 3f;
        private static AccessTools.FieldRef<StoreManagementApp, float> NextRefreshOf;
        private static float lastClick = -100f;

        private static void InitRedraw(Harmony h)
        {
            try { h.Patch(AccessTools.Method(typeof(StoreManagementApp), "Render"), postfix: new HarmonyMethod(typeof(Plugin), nameof(NoFlash))); }
            catch (Exception e) { L.LogWarning("Buttons keep flashing: " + e.Message); }
            try
            {
                NextRefreshOf = AccessTools.FieldRefAccess<StoreManagementApp, float>("nextRefresh");
                h.Patch(AccessTools.Method(typeof(StoreManagementApp), "Update"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePageUpdate)));
                h.Patch(AccessTools.Method(typeof(StoreManagementApp), "Render"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterPageRender)));
            }
            catch (Exception e) { L.LogWarning("Calm management pages not possible: " + e.Message); }
        }

        // Every button of the page gets the colour of its state at once, without the fade from white
        private static void NoFlash(StoreManagementApp __instance)
        {
            if (I == null || !I.enabled) return;
            Mouse m = Mouse.current;
            GameObject chosen = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            foreach (Selectable s in __instance.GetComponentsInChildren<Selectable>(false))
            {
                Graphic g = s.targetGraphic;
                if (g == null || s.transition != Selectable.Transition.ColorTint) continue;
                ColorBlock c = s.colors;
                Canvas canvas = g.canvas;
                bool under = m != null && Cursor.visible && RectTransformUtility.RectangleContainsScreenPoint(g.rectTransform, m.position.ReadValue(), canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null);
                Color to = !s.IsInteractable() ? c.disabledColor : s.gameObject == chosen ? c.selectedColor : under ? c.highlightedColor : c.normalColor;
                g.CrossFadeColor(to * c.colorMultiplier, 0f, true, true);
            }
        }

        private static bool Touched()
        {
            Mouse m = Mouse.current; Keyboard k = Keyboard.current; Gamepad g = Gamepad.current;
            return (m != null && (m.leftButton.isPressed || m.leftButton.wasReleasedThisFrame)) || (k != null && k.anyKey.wasPressedThisFrame) || (g != null && g.buttonSouth.wasPressedThisFrame);
        }

        // A click ends the waiting, so what it changes is drawn with the next check of the game
        private static void BeforePageUpdate(StoreManagementApp __instance)
        {
            if (!Touched()) return;
            lastClick = Time.unscaledTime;
            ref float next = ref NextRefreshOf(__instance);
            if (next > lastClick + 0.25f) next = lastClick + 0.25f;
        }

        // Only while she is hired and on shift. Runs after the game has set its own 0.25 s
        private static void AfterPageRender(StoreManagementApp __instance)
        {
            if (I == null || !I.enabled || !I.hired || !I.shift || Time.unscaledTime < lastClick + AfterClick) return;
            NextRefreshOf(__instance) = Time.unscaledTime + CalmSeconds;
        }
    }
}
